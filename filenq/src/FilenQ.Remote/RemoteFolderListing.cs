// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles;

namespace FilenQ.Remote;

/// <summary>
/// One remote folder, read the way a file manager asks for it: "items 0 to 7", then "items 8 to 307", then the next 300, page after page. All pages come
/// from one listing that the server delivers once, so a folder of a hundred thousand entries costs one listing and not one for every page.
/// </summary>
/// <remarks>
/// <para>
/// A page that starts where the last one ended continues the listing. A page that starts at zero lists the folder afresh (so that a refresh sees what
/// changed), and so does a page that starts before the place the listing has reached. A page that starts further on skips ahead in the listing. A listing
/// that ended answers every further page with nothing. A listing that is open holds a lease of the shared session of its login; it lets go when the
/// listing ended, failed or was canceled, when no page was asked for during <see cref="DefaultIdleTimeout"/> (the idle time can be set), and when this
/// object is disposed. A page that follows such a close lists the folder anew and skips what was delivered before, so a folder that changed meanwhile
/// can show an entry twice or miss one: this is a view of a folder, not a snapshot of it.
/// </para>
/// <para>An entry that the filter rejects is not counted, so every page but the last has as many entries as were asked for.</para>
/// <para>Reads are served one after the other. The object can be used from several threads.</para>
/// </remarks>
public sealed class RemoteFolderListing : IAsyncDisposable
{
	/// <summary>How long an open listing waits for the next page before it lets go of its session.</summary>
	public static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromSeconds(30);

	/// <summary>The most entries one page can hold.</summary>
	public const int MaxPageSize = 10_000;

	private static readonly TimeSpan MaxIdleTimeout = TimeSpan.FromHours(1);

	/// <summary>How long a read that was canceled waits for the request it abandoned to end before it lets go of it.</summary>
	private static readonly TimeSpan AbortGrace = TimeSpan.FromSeconds(5);

	private readonly Func<CancellationToken, ValueTask<RemoteSessionLease>> _openLease;
	private readonly string _path;
	private readonly Func<RemoteEntry, bool>? _include;
	private readonly TimeSpan _idleTimeout;
	private readonly TimeProvider _time;
	private readonly SemaphoreSlim _gate = new(1, 1);
	private readonly CancellationTokenSource _disposing = new();
	private int _disposeStarted;

	// The state below is read and changed only while the gate is held.
	private Cursor? _cursor;
	private long _position;
	private bool _ended;
	private int _idleVersion;

	/// <param name="openLease">Leases the session to list with, for as long as the listing is open; it may ask the person what has to be asked. Each lease is given back by disposing it.</param>
	/// <param name="path">The folder.</param>
	/// <param name="include">Decides which entries are listed; all of them when <see langword="null"/>.</param>
	/// <param name="idleTimeout">How long an open listing waits for the next page; <see cref="DefaultIdleTimeout"/> when <see langword="null"/>.</param>
	/// <param name="timeProvider">The clock of the idle time.</param>
	public RemoteFolderListing(Func<CancellationToken, ValueTask<RemoteSessionLease>> openLease, string path, Func<RemoteEntry, bool>? include = null, TimeSpan? idleTimeout = null, TimeProvider? timeProvider = null)
	{
		ArgumentNullException.ThrowIfNull(openLease);
		ArgumentException.ThrowIfNullOrEmpty(path);

		TimeSpan idle = idleTimeout ?? DefaultIdleTimeout;
		ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(idle, TimeSpan.Zero, nameof(idleTimeout));
		ArgumentOutOfRangeException.ThrowIfGreaterThan(idle, MaxIdleTimeout, nameof(idleTimeout));

		_openLease = openLease;
		_path = path;
		_include = include;
		_idleTimeout = idle;
		_time = timeProvider ?? TimeProvider.System;
	}

	/// <summary>Reads up to <paramref name="maxItems"/> entries, the ones after the first <paramref name="startIndex"/> that the filter lets through. Fewer than asked for means that the listing ended.</summary>
	/// <exception cref="ArgumentOutOfRangeException">The start is negative, or the size of the page is not between 1 and <see cref="MaxPageSize"/>.</exception>
	/// <exception cref="ObjectDisposedException">The object was disposed.</exception>
	/// <exception cref="OperationCanceledException">The token was canceled, the object was disposed during the read, or the person canceled a question.</exception>
	/// <exception cref="RemoteConnectionException">The connection could not be made.</exception>
	/// <exception cref="RemoteFileException">The folder cannot be listed (it is not there, not allowed, or the connection was lost). The next page lists the folder anew.</exception>
	public async ValueTask<IReadOnlyList<RemoteEntry>> ReadAsync(long startIndex, int maxItems, CancellationToken cancellationToken = default)
	{
		ArgumentOutOfRangeException.ThrowIfNegative(startIndex);
		ArgumentOutOfRangeException.ThrowIfLessThan(maxItems, 1);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(maxItems, MaxPageSize);
		ObjectDisposedException.ThrowIf(_disposing.IsCancellationRequested, this);
		cancellationToken.ThrowIfCancellationRequested();

		using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposing.Token);
		CancellationToken token = linked.Token;

		await _gate.WaitAsync(token).ConfigureAwait(false);

		try
		{
			if (startIndex == 0 || startIndex < _position)
			{
				await BeginAgainAsync(token).ConfigureAwait(false);
			}
			else if (_ended)
			{
				return [];
			}
			else if (_cursor is null)
			{
				await BeginAgainAsync(token).ConfigureAwait(false);
			}

			Cursor cursor = _cursor!;

			try
			{
				List<RemoteEntry> page = new(Math.Min(maxItems, 512));

				while (!_ended && page.Count < maxItems)
				{
					if (!await MoveNextAsync(cursor, token).ConfigureAwait(false))
					{
						_ended = true;

						break;
					}

					RemoteEntry entry = cursor.Entries.Current;

					if (_include is not null && !_include(entry))
						continue;

					// What is before the first entry that was asked for is skipped.
					if (_position >= startIndex)
						page.Add(entry);

					_position++;
				}

				if (_ended)
					await CloseCursorAsync().ConfigureAwait(false);
				else
					ArmIdleTimer(cursor);

				return page;
			}
			catch
			{
				await CloseCursorAsync().ConfigureAwait(false);

				throw;
			}
		}
		finally
		{
			_ = _gate.Release();
		}
	}

	/// <summary>Lets go of the session and ends the listing. A read that is in progress is canceled. Calling it again does nothing.</summary>
	public async ValueTask DisposeAsync()
	{
		if (Interlocked.Exchange(ref _disposeStarted, 1) != 0)
			return;

		// A read that waits for the server must not keep this from finishing.
		await _disposing.CancelAsync().ConfigureAwait(false);
		await _gate.WaitAsync().ConfigureAwait(false);

		try
		{
			await CloseCursorAsync().ConfigureAwait(false);
		}
		finally
		{
			_ = _gate.Release();
		}
	}

	/// <summary>Closes the listing that is open and opens a new one at its start.</summary>
	private async ValueTask BeginAgainAsync(CancellationToken cancellationToken)
	{
		await CloseCursorAsync().ConfigureAwait(false);

		_position = 0;
		_ended = false;

		RemoteSessionLease lease = await _openLease(cancellationToken).ConfigureAwait(false);
		CancellationTokenSource cancel = new();

		// The listing starts when the first entry is asked for.
		IRemoteFileSession session = lease.Session;
		_cursor = new Cursor(lease, cancel, session.ListAsync(_path, cancel.Token).GetAsyncEnumerator(cancel.Token));
	}

	/// <summary>Moves to the next entry. A read that is canceled while the server is being waited for ends the listing: what was asked of the server is abandoned.</summary>
	private static async ValueTask<bool> MoveNextAsync(Cursor cursor, CancellationToken cancellationToken)
	{
		ValueTask<bool> pending = cursor.Entries.MoveNextAsync();

		if (pending.IsCompleted)
			return pending.Result;

		Task<bool> waiting = pending.AsTask();

		try
		{
			return await waiting.WaitAsync(cancellationToken).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			// An iterator cannot be disposed while it is moving: abort the request, and give it a moment to end.
			await cursor.Cancel.CancelAsync().ConfigureAwait(false);

#pragma warning disable CA1031 // What the aborted request ends with, or that it has not ended, is of no interest: the read is being canceled and the listing is closed.
			try
			{
				_ = await waiting.WaitAsync(AbortGrace, TimeProvider.System, CancellationToken.None).ConfigureAwait(false);
			}
			catch (Exception)
			{
			}
#pragma warning restore CA1031

			throw;
		}
	}

	private void ArmIdleTimer(Cursor cursor)
	{
		cursor.IdleTimer?.Dispose();

		int armed = ++_idleVersion;

		cursor.IdleTimer = _time.CreateTimer(
			static state =>
			{
				(RemoteFolderListing listing, int version) = ((RemoteFolderListing, int))state!;

				_ = listing.CloseWhenIdleAsync(version);
			},
			(this, armed),
			_idleTimeout,
			Timeout.InfiniteTimeSpan);
	}

	private async Task CloseWhenIdleAsync(int version)
	{
		await _gate.WaitAsync().ConfigureAwait(false);

		try
		{
			// A page that was read while this waited has armed the timer again: the listing is not idle.
			if (version == _idleVersion)
				await CloseCursorAsync().ConfigureAwait(false);
		}
		finally
		{
			_ = _gate.Release();
		}
	}

	/// <summary>Ends the listing that is open, if there is one, and gives its session back. It does not throw: the listing is abandoned, and what its clean-up reports changes nothing.</summary>
	private async ValueTask CloseCursorAsync()
	{
		Cursor? cursor = _cursor;
		_cursor = null;

		if (cursor is null)
			return;

		cursor.IdleTimer?.Dispose();

#pragma warning disable CA1031 // See the summary: a failing clean-up must neither hide the failure that ended the listing nor keep the session leased.
		try
		{
			await cursor.Cancel.CancelAsync().ConfigureAwait(false);
			await cursor.Entries.DisposeAsync().ConfigureAwait(false);
		}
		catch (Exception)
		{
		}
		finally
		{
			cursor.Cancel.Dispose();

			try
			{
				await cursor.Lease.DisposeAsync().ConfigureAwait(false);
			}
			catch (Exception)
			{
			}
		}
#pragma warning restore CA1031
	}

	private sealed class Cursor(RemoteSessionLease lease, CancellationTokenSource cancel, IAsyncEnumerator<RemoteEntry> entries)
	{
		public RemoteSessionLease Lease { get; } = lease;

		public CancellationTokenSource Cancel { get; } = cancel;

		public IAsyncEnumerator<RemoteEntry> Entries { get; } = entries;

		public ITimer? IdleTimer { get; set; }
	}
}
