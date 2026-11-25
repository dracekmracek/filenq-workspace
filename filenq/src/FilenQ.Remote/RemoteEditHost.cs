// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles;
using FilenQ.Sftp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilenQ.Remote;

/// <summary>
/// The files of servers that are edited in programs of this computer. A file is downloaded into a working copy (<see cref="OpenAsync"/>), a program opens the copy, and
/// the host sends the changes back by itself once the copy has been quiet for a moment, without replacing what somebody else did in the meantime. What it does is told
/// by <see cref="Changed"/>; what needs a decision (a conflict) waits for it, and nothing is ever dropped quietly.
/// </summary>
/// <remarks>
/// <para>
/// A file is opened once: opening it again gives the edit that is open (and brings a copy without changes up to what the server has now), so that a second double-click
/// can never replace changes that a program has not saved yet or that are not on the server yet. A connection is leased for every download and every save and given back
/// afterwards; a connection that was lost meanwhile is replaced by the next lease, so an edit survives a server that restarts.
/// </para>
/// <para>
/// The working copies are looked at on a timer (<see cref="RemoteEditHostOptions.PollInterval"/>), not watched: programs write a file by replacing it, in several
/// steps, or hold it open, and a watcher reports all of that in a way that has to be sorted out by looking at the file anyway. A copy is saved when it differs from what was
/// downloaded or saved last and has not changed for <see cref="RemoteEditHostOptions.SaveDelay"/>. A failed save is repeated later and later (an hour of a server that is
/// away costs a few attempts), and told once.
/// </para>
/// </remarks>
public sealed class RemoteEditHost : IAsyncDisposable
{
	/// <summary>How many names are tried for a copy that is saved beside a file before the attempt is given up.</summary>
	private const int MaxCopyNameAttempts = 100;

	private readonly Func<RemoteTarget, CancellationToken, ValueTask<RemoteSessionLease>> _lease;
	private readonly RemoteEditHostOptions _options;
	private readonly TimeProvider _time;
	private readonly ILogger _logger;
	private readonly Lock _gate = new();
	private readonly Dictionary<string, RemoteEdit> _edits = new(StringComparer.Ordinal);
	private readonly Dictionary<string, Task<RemoteEdit>> _opening = new(StringComparer.Ordinal);
	private readonly CancellationTokenSource _stop = new();
	private Task? _loop;
	private bool _disposed;

	/// <param name="lease">Leases a session to a login for one operation: a download, a save, a look at the server.</param>
	public RemoteEditHost(Func<RemoteTarget, CancellationToken, ValueTask<RemoteSessionLease>> lease, RemoteEditHostOptions options, TimeProvider? time = null, ILogger? logger = null)
	{
		ArgumentNullException.ThrowIfNull(lease);
		ArgumentNullException.ThrowIfNull(options);
		options.Validate();

		_lease = lease;
		_options = options;
		_time = time ?? TimeProvider.System;
		_logger = logger ?? NullLogger.Instance;
	}

	/// <summary>Uses the transfer sessions of <paramref name="sessions"/>: a save has a connection of its own and does not hold up the browsing of the server.</summary>
	public RemoteEditHost(RemoteSessions sessions, RemoteEditHostOptions options, TimeProvider? time = null, ILogger? logger = null)
		: this(TransferLeases(sessions), options, time, logger)
	{
	}

	private static Func<RemoteTarget, CancellationToken, ValueTask<RemoteSessionLease>> TransferLeases(RemoteSessions sessions)
	{
		ArgumentNullException.ThrowIfNull(sessions);

		return (target, cancellationToken) => sessions.LeaseTransferAsync(target, cancellationToken);
	}

	/// <summary>
	/// Raised on the thread that made the change (a save runs on the thread of the timer). A handler that throws is logged and ignored; one that blocks holds up the
	/// saves of the other files, so it should hand the work over and return.
	/// </summary>
	public event EventHandler<RemoteEditChangedEventArgs>? Changed;

	/// <summary>For tests: runs after a folder was taken up and before its edit is registered, which is where a file can be opened or the host can end.</summary>
	internal Func<Task>? AfterRecoveredAttach { get; set; }

	/// <summary>The edits that are open now.</summary>
	public IReadOnlyList<RemoteEdit> Edits
	{
		get
		{
			lock (_gate)
				return [.. _edits.Values];
		}
	}

	/// <summary>
	/// Downloads <paramref name="remotePath"/> into a working copy and returns the edit, or returns the edit that is open for the file already. Opening the same file at the
	/// same time twice downloads it once.
	/// </summary>
	/// <param name="progress">Told how far the download is. Only the call that starts the download is told: one that joins a download that is under way is not.</param>
	/// <exception cref="RemoteEditException">The file is larger than <see cref="RemoteEditHostOptions.MaxFileSize"/>, or changed while it was downloaded.</exception>
	/// <exception cref="RemoteFileException">The path does not exist, is no regular file, or the server failed.</exception>
	/// <exception cref="RemoteConnectionException">No connection could be made.</exception>
	public async ValueTask<RemoteEdit> OpenAsync(RemoteTarget target, string remotePath, IProgress<RemoteTransferProgress>? progress = null, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(target);
		ArgumentException.ThrowIfNullOrEmpty(remotePath);

		string path = RemotePaths.Normalize(remotePath);
		string key = string.Concat(target.Key, "\n", path);

		while (true)
		{
			RemoteEdit? existing;
			Task<RemoteEdit>? opening = null;
			TaskCompletionSource<RemoteEdit>? started = null;

			lock (_gate)
			{
				ObjectDisposedException.ThrowIf(_disposed, this);

				if (_edits.TryGetValue(key, out existing) && existing.State is RemoteEditState.Closed)
				{
					_ = _edits.Remove(key);
					existing = null;
				}

				if (existing is null && !_opening.TryGetValue(key, out opening))
				{
					started = new TaskCompletionSource<RemoteEdit>(TaskCreationOptions.RunContinuationsAsynchronously);
					opening = started.Task;
					_opening[key] = opening;
				}
			}

			if (started is not null)
			{
				// The download belongs to the host, not to the caller: a caller that stops waiting must not take the download from the one that waits too.
				_ = started.Task.ContinueWith(static task => _ = task.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
				_ = RunOpenAsync(target, path, key, progress, started);
			}

			if (existing is null)
				return await opening!.WaitAsync(cancellationToken).ConfigureAwait(false);

			if (await TryReuseAsync(existing, cancellationToken).ConfigureAwait(false))
				return existing;

			// The working copy was removed by somebody: there is nothing to reuse, and nothing in it to lose.
			_ = await CloseAsync(existing, discardChanges: true, cancellationToken).ConfigureAwait(false);
		}
	}

	internal async Task<RemoteEditSaveOutcome> SaveAsync(RemoteEdit edit, CancellationToken cancellationToken)
	{
		await edit.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			return await SaveHeldAsync(edit, cancellationToken).ConfigureAwait(false);
		}
		finally
		{
			_ = edit.Gate.Release();
		}
	}

	internal async Task<RemoteEntry?> InspectRemoteAsync(RemoteEdit edit, CancellationToken cancellationToken)
	{
		await edit.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			return await WithSessionAsync(edit, session => session.InspectRemoteAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
		}
		finally
		{
			_ = edit.Gate.Release();
		}
	}

	internal async Task<RemoteEditSaveOutcome> ResolveConflictAsync(RemoteEdit edit, RemoteEditResolution resolution, CancellationToken cancellationToken)
	{
		await edit.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			RemoteEditSaveOutcome outcome = await WithSessionAsync(edit, session => session.ResolveConflictAsync(resolution, cancellationToken), cancellationToken).ConfigureAwait(false);

			// Whatever went wrong before is the past; what stands now is what the decision made it.
			edit.Failures = 0;
			edit.FailedAt = null;
			edit.StableSince = null;

			if (outcome is RemoteEditSaveOutcome.Saved)
				edit.MarkSaved(_time.GetUtcNow());

			Raise(edit, outcome is RemoteEditSaveOutcome.Conflict ? RemoteEditChange.Conflict : RemoteEditChange.Resolved);

			return outcome;
		}
		finally
		{
			_ = edit.Gate.Release();
		}
	}

	internal async Task<RemoteEditSaveOutcome> AllowWriteInPlaceAsync(RemoteEdit edit, CancellationToken cancellationToken)
	{
		await edit.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			if (!edit.CanWriteInPlace)
				throw new InvalidOperationException("The changes are not held back by a refusal to create a file next to the original, so there is nothing to allow.");

			edit.Session.SetWriteInPlace(true);
			RemoteLog.EditWritesInPlace(_logger);

			try
			{
				return await SaveHeldAsync(edit, cancellationToken).ConfigureAwait(false);
			}
			catch (RemoteFileException ex) when (ex.Reason is RemoteFailureReason.PermissionDenied)
			{
				// The file itself cannot be written either: what was allowed does not help, so it is not left on.
				edit.Session.SetWriteInPlace(false);
				RemoteLog.EditWriteInPlaceRefused(_logger);

				throw;
			}
		}
		finally
		{
			_ = edit.Gate.Release();
		}
	}

	internal async Task<RemoteEntry> SaveCopyAsync(RemoteEdit edit, string remoteCopyPath, CancellationToken cancellationToken)
	{
		await edit.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			return await WithSessionAsync(edit, session => session.SaveCopyAsync(remoteCopyPath, cancellationToken), cancellationToken).ConfigureAwait(false);
		}
		finally
		{
			_ = edit.Gate.Release();
		}
	}

	internal async Task<string> SaveCopyBesideAsync(RemoteEdit edit, string label, CancellationToken cancellationToken)
	{
		string folder = RemotePaths.GetParent(edit.RemotePath) ?? "/";
		string name = RemotePaths.GetName(edit.RemotePath);

		// Checked here, before anything is sent: a name that is taken would otherwise be found out only when the whole file has been uploaded.
		_ = RemoteNaming.WithLabel(name, label);

		await edit.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			await using RemoteSessionLease lease = await _lease(edit.Target, cancellationToken).ConfigureAwait(false);
			await edit.Session.UseSessionAsync(lease.Session, cancellationToken).ConfigureAwait(false);

			// Asked as the edit session asks, so that every failure of the server comes as one kind.
			IRemoteFileSession server = lease.Session;

			for (int attempt = 1; attempt <= MaxCopyNameAttempts; attempt++)
			{
				string candidate = RemotePaths.Combine(folder, RemoteNaming.WithLabel(name, label, attempt));

				if (await server.ExistsAsync(candidate, cancellationToken).ConfigureAwait(false))
					continue;

				try
				{
					_ = await edit.Session.SaveCopyAsync(candidate, cancellationToken).ConfigureAwait(false);

					return candidate;
				}
				catch (RemoteFileException ex) when (ex.Reason is RemoteFailureReason.AlreadyExists)
				{
					// Somebody took the name between the look and the upload: the next name is tried.
				}
			}

			throw new RemoteFileException(RemoteFailureReason.AlreadyExists, $"No free name was found for a copy after {MaxCopyNameAttempts} tries.", edit.RemotePath);
		}
		finally
		{
			_ = edit.Gate.Release();
		}
	}

	internal async Task<bool> CloseAsync(RemoteEdit edit, bool discardChanges, CancellationToken cancellationToken)
	{
		await edit.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			if (!await edit.Session.CloseAsync(discardChanges, cancellationToken).ConfigureAwait(false))
				return false;
		}
		finally
		{
			_ = edit.Gate.Release();
		}

		lock (_gate)
		{
			if (_edits.TryGetValue(edit.Key, out RemoteEdit? current) && ReferenceEquals(current, edit))
				_ = _edits.Remove(edit.Key);
		}

		Raise(edit, RemoteEditChange.Closed);

		return true;
	}

	/// <summary>
	/// Sends the changes of every working copy now, without waiting for them to rest: for the moment before the application ends. Nothing is thrown for a copy that
	/// cannot be saved; it is returned, and its changes stay in its folder.
	/// </summary>
	/// <returns>The edits whose changes are still not on the server (a conflict, a server that cannot be reached, a program that holds the working copy).</returns>
	public async Task<IReadOnlyList<RemoteEdit>> FlushAsync(CancellationToken cancellationToken = default)
	{
		List<RemoteEdit> unsaved = [];

		foreach (RemoteEdit edit in Edits)
		{
			await edit.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);

			try
			{
				if (!await TryFlushHeldAsync(edit, cancellationToken).ConfigureAwait(false))
					unsaved.Add(edit);
			}
			finally
			{
				_ = edit.Gate.Release();
			}
		}

		return unsaved;
	}

	/// <summary>
	/// Looks at every working copy once and sends the changes of those that rest. The timer calls this; a test calls it to move one step with a clock that it moves itself.
	/// </summary>
	internal async Task TickAsync(CancellationToken cancellationToken)
	{
		foreach (RemoteEdit edit in Edits)
		{
			cancellationToken.ThrowIfCancellationRequested();

			// A save or a decision is under way for this one: it will be looked at the next time.
			if (!await edit.Gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
				continue;

			try
			{
				await TickHeldAsync(edit, cancellationToken).ConfigureAwait(false);
			}
			finally
			{
				_ = edit.Gate.Release();
			}
		}
	}

	public async ValueTask DisposeAsync()
	{
		Task? loop;
		RemoteEdit[] edits;
		Task<RemoteEdit>[] opening;

		lock (_gate)
		{
			if (_disposed)
				return;

			_disposed = true;
			loop = _loop;
			edits = [.. _edits.Values];
			opening = [.. _opening.Values];
		}

		await _stop.CancelAsync().ConfigureAwait(false);

		if (loop is not null)
			await loop.ConfigureAwait(false);

		// A download that was under way ends canceled or complete; a complete one is an edit like the others.
		foreach (Task<RemoteEdit> task in opening)
		{
			try
			{
				edits = [.. edits, await task.ConfigureAwait(false)];
			}
			catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or RemoteFileException or RemoteConnectionException or RemoteEditException or IOException)
			{
				// Nothing was opened.
			}
		}

		foreach (RemoteEdit edit in edits)
		{
			// The folder of a working copy without changes goes, and one with changes that are not on the server stays with them.
			await edit.Session.DisposeAsync().ConfigureAwait(false);
		}

		_stop.Dispose();
	}

	/// <summary>Runs the download that <paramref name="started"/> stands for and tells whoever waits for it how it ended.</summary>
	private async Task RunOpenAsync(RemoteTarget target, string path, string key, IProgress<RemoteTransferProgress>? progress, TaskCompletionSource<RemoteEdit> started)
	{
		RemoteEdit edit;

#pragma warning disable CA1031 // The failure is not swallowed: it is handed to everybody who waits for this download.
		try
		{
			edit = await OpenCoreAsync(target, path, key, progress).ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			// Removed before the waiters are told: one that asks again at once must start another download, not get this failure again.
			lock (_gate)
				_ = _opening.Remove(key);

			_ = started.TrySetException(ex);

			return;
		}
#pragma warning restore CA1031

		lock (_gate)
			_ = _opening.Remove(key);

		_ = started.TrySetResult(edit);
	}

	private async Task<RemoteEdit> OpenCoreAsync(RemoteTarget target, string path, string key, IProgress<RemoteTransferProgress>? progress)
	{
		CancellationToken token = _stop.Token;
		RemoteEditSession session;

		await using (RemoteSessionLease lease = await _lease(target, token).ConfigureAwait(false))
		{
			session = await RemoteEditSession.OpenAsync(
				lease.Session,
				path,
				new RemoteEditOptions { WorkFolder = _options.WorkFolder, MaxFileSize = _options.MaxFileSize, WriteInPlace = _options.WriteInPlace, Context = ContextOf(target) },
				progress,
				token).ConfigureAwait(false);
		}

		RemoteEdit edit = new(this, target, key, session);
		bool disposed;

		lock (_gate)
		{
			disposed = _disposed;

			if (!disposed)
			{
				_edits[key] = edit;
				_loop ??= Task.Run(() => RunAsync(_stop.Token));
			}
		}

		if (disposed)
		{
			// The host ended while the file was downloaded: the working copy has no changes, and nobody is left to open it.
			await session.DisposeAsync().ConfigureAwait(false);

			throw new ObjectDisposedException(nameof(RemoteEditHost));
		}

		Raise(edit, RemoteEditChange.Opened);

		return edit;
	}

	/// <summary>
	/// The working folders that an earlier run left behind (it crashed, was killed, or ended while a save could not be made). Looking changes nothing and asks no server.
	/// A folder that an edit of this host (or of another process) holds is among them as <see cref="RemoteEditLeftoverKind.InUse"/>.
	/// </summary>
	public Task<IReadOnlyList<RemoteEditLeftover>> FindLeftoversAsync(CancellationToken cancellationToken = default)
		=> RemoteEditRecovery.FindAsync(_options.WorkFolder, cancellationToken);

	/// <summary>
	/// Takes up a working folder that an earlier run left behind as an edit again: <paramref name="leftover"/> is <see cref="RemoteEditLeftoverKind.Unsent"/> (its changes are sent
	/// like those of any edit, and a file that somebody else changed meanwhile is a conflict) or <see cref="RemoteEditLeftoverKind.Unchanged"/> (a program that was started before
	/// the application ended may still save into it). No connection is made: a save leases one, as for every edit, and the person is asked for what the login needs then.
	/// </summary>
	/// <param name="target">
	/// The login that the file belongs to: <see cref="RemoteTargets.Resolve"/> of <see cref="RemoteEditLeftover.Context"/> says which. Changes are never sent to another
	/// server than the one they came from, so a target that does not name the server (and the user, when the note has one) of the note is refused.
	/// </param>
	/// <exception cref="RemoteEditException"><see cref="RemoteEditFailure.AlreadyOpen"/> when the file is open in another edit; <see cref="RemoteEditFailure.FolderInUse"/> and <see cref="RemoteEditFailure.NotRecoverable"/> as for <see cref="RemoteEditSession.AttachAsync"/>. A folder with changes stays as it is; one without may go with the edit that did not take it up.</exception>
	/// <exception cref="ArgumentException"><paramref name="leftover"/> is not one that can be taken up, or not one of this host's work folder; <paramref name="target"/> is another login than the working copy's.</exception>
	public async ValueTask<RemoteEdit> RecoverAsync(RemoteEditLeftover leftover, RemoteTarget target, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(leftover);
		ArgumentNullException.ThrowIfNull(target);

		if (leftover.Kind is not (RemoteEditLeftoverKind.Unsent or RemoteEditLeftoverKind.Unchanged) || leftover.RemotePath is not { } remotePath)
			throw new ArgumentException("Only a working copy that is Unsent or Unchanged can be taken up.", nameof(leftover));

		if (leftover.Context is { Length: > 0 } context && !Describes(context, target))
			throw new ArgumentException("The working copy belongs to another login.", nameof(target));

		string key = string.Concat(target.Key, "\n", remotePath);

		lock (_gate)
		{
			ObjectDisposedException.ThrowIf(_disposed, this);

			if (IsTaken(key))
				throw new RemoteEditException(RemoteEditFailure.AlreadyOpen, "The file is open in another edit.");
		}

		RemoteEditSession session = await RemoteEditSession.AttachAsync(
			new RemoteEditOptions { WorkFolder = _options.WorkFolder, MaxFileSize = _options.MaxFileSize, WriteInPlace = _options.WriteInPlace },
			leftover,
			cancellationToken).ConfigureAwait(false);

		if (AfterRecoveredAttach is { } hook)
			await hook().ConfigureAwait(false);

		RemoteEdit edit = new(this, target, key, session);
		bool disposed;
		bool taken;

		lock (_gate)
		{
			disposed = _disposed;
			taken = IsTaken(key);

			if (!disposed && !taken)
			{
				_edits[key] = edit;
				_loop ??= Task.Run(() => RunAsync(_stop.Token), CancellationToken.None);
			}
		}

		if (disposed || taken)
		{
			// Somebody opened the file while the folder was taken up, or the host ended: the folder stays as it was (a working copy with changes is kept by its disposal).
			await session.DisposeAsync().ConfigureAwait(false);

			ObjectDisposedException.ThrowIf(disposed, this);

			throw new RemoteEditException(RemoteEditFailure.AlreadyOpen, "The file is open in another edit.");
		}

		Raise(edit, RemoteEditChange.Opened);

		return edit;
	}

	/// <summary>Removes a working folder that nobody uses; see <see cref="RemoteEditRecovery.DiscardAsync"/> for what goes without <paramref name="discardChanges"/>.</summary>
	/// <returns><see langword="true"/> when the folder is gone.</returns>
	public Task<bool> DiscardLeftoverAsync(RemoteEditLeftover leftover, bool discardChanges = false, CancellationToken cancellationToken = default)
		=> RemoteEditRecovery.DiscardAsync(leftover, _options.WorkFolder, discardChanges, cancellationToken);

	/// <summary>Whether an edit of the file is open or being opened. The caller holds <see cref="_gate"/>.</summary>
	private bool IsTaken(string key)
		=> _opening.ContainsKey(key) || (_edits.TryGetValue(key, out RemoteEdit? existing) && existing.State is not RemoteEditState.Closed);

	/// <summary>
	/// Whether <paramref name="target"/> is the server that <paramref name="context"/> (the note of <see cref="ContextOf"/>) names: the same rule as for an address that is
	/// matched to a saved login (<see cref="RemoteTargets.TryFind"/>, <see cref="RemoteTargets.TryFindFtp"/>), so what the person's saved hosts resolve the note to is accepted.
	/// The scheme counts: a note that names a server with TLS is not the server without it, and an FTP server is not the SFTP server of the same host and port.
	/// </summary>
	internal static bool Describes(string context, RemoteTarget target)
	{
		if (!RemoteUrl.TryParse(context, out RemoteUrl? named, out _))
			return false;

		RemoteUrl server;

		try
		{
			server = target.ToServerUrl();
		}
		catch (ArgumentException)
		{
			return false;
		}

		return named.Scheme == server.Scheme
			&& string.Equals(named.Host, server.Host, StringComparison.Ordinal)
			&& named.Port == server.Port
			&& (named.UserName is null || string.Equals(named.UserName, server.UserName, StringComparison.Ordinal));
	}

	/// <summary>What a folder that is found after a crash needs to be connected to its login again; <see langword="null"/> for a login whose address cannot be written.</summary>
	internal static string? ContextOf(RemoteTarget target)
	{
		try
		{
			return target.ToServerUrl().ToString();
		}
		catch (ArgumentException)
		{
			return null;
		}
	}

	/// <summary>
	/// Brings an edit that is open up to date for somebody who opens the file again. Nothing that has changes is touched. A server that cannot be asked, or a program that
	/// holds the working copy, leaves the copy as it is: the person sees what there is.
	/// </summary>
	/// <returns><see langword="false"/> when the working copy is gone and the edit cannot be used.</returns>
	private async Task<bool> TryReuseAsync(RemoteEdit edit, CancellationToken cancellationToken)
	{
		await edit.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			if (!File.Exists(edit.LocalPath))
				return edit.HasUnsavedChanges;

			if (edit.State is not RemoteEditState.Clean)
				return true;

			try
			{
				_ = await WithSessionAsync(edit, async session => await session.RefreshFromServerAsync(progress: null, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
			}
			catch (Exception ex) when (ex is IOException or RemoteFileException or RemoteConnectionException or RemoteEditException)
			{
				Type errorType = ex.GetType();
				RemoteLog.ReopenKeptCopy(_logger, errorType);
			}

			return true;
		}
		finally
		{
			_ = edit.Gate.Release();
		}
	}

	/// <summary>Runs <paramref name="operation"/> with a connection that is leased for it. The gate of the edit is held by the caller.</summary>
	private async Task<T> WithSessionAsync<T>(RemoteEdit edit, Func<RemoteEditSession, Task<T>> operation, CancellationToken cancellationToken)
	{
		await using RemoteSessionLease lease = await _lease(edit.Target, cancellationToken).ConfigureAwait(false);
		await edit.Session.UseSessionAsync(lease.Session, cancellationToken).ConfigureAwait(false);

		return await operation(edit.Session).ConfigureAwait(false);
	}

	/// <summary>Saves and keeps the books of the failures and of what the person is to be told. The gate of the edit is held by the caller.</summary>
	private async Task<RemoteEditSaveOutcome> SaveHeldAsync(RemoteEdit edit, CancellationToken cancellationToken)
	{
		RemoteEditSaveOutcome outcome;

		try
		{
			outcome = await WithSessionAsync(edit, session => session.SaveAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
		{
			// A question that the person declined ends in an OperationCanceledException of a token that was not canceled: that is a failure, and it is not asked again at once.
			RecordFailure(edit, ex);

			throw;
		}

		edit.Failures = 0;
		edit.FailedAt = null;
		edit.StableSince = null;

		switch (outcome)
		{
			case RemoteEditSaveOutcome.Saved:
				edit.MarkSaved(_time.GetUtcNow());
				RemoteLog.EditSaved(_logger);
				Raise(edit, RemoteEditChange.Saved);

				break;

			case RemoteEditSaveOutcome.Conflict:
				RemoteLog.EditConflict(_logger);
				Raise(edit, RemoteEditChange.Conflict);

				break;
		}

		return outcome;
	}

	private void RecordFailure(RemoteEdit edit, Exception error)
	{
		edit.Failures++;
		edit.FailedAt = _time.GetTimestamp();

		TimeSpan delay = RetryDelay(edit.Failures);
		RemoteLog.EditSaveFailed(_logger, error.GetType(), edit.Failures, delay);

		// Said once for a run: a server that is away for an hour must not give a message a minute.
		if (edit.Failures == 1)
			Raise(edit, RemoteEditChange.SaveFailed, error);
	}

	private TimeSpan RetryDelay(int failures)
	{
		long ticks = _options.FirstRetryDelay.Ticks << Math.Clamp(failures - 1, 0, 20);

		return TimeSpan.FromTicks(Math.Min(ticks, _options.MaxRetryDelay.Ticks));
	}

	/// <summary>Sends what the working copy has now. The gate of the edit is held by the caller.</summary>
	/// <returns><see langword="true"/> when nothing is left that is not on the server.</returns>
	private async Task<bool> TryFlushHeldAsync(RemoteEdit edit, CancellationToken cancellationToken)
	{
		if (edit.Session.State is RemoteEditState.Closed)
			return true;

		try
		{
			RemoteEditState state = edit.Session.State is RemoteEditState.Conflict
				? RemoteEditState.Conflict
				: await edit.Session.RefreshAsync(cancellationToken).ConfigureAwait(false);

			if (state is RemoteEditState.Conflict)
				return false;

			if (state is not RemoteEditState.Modified)
				return true;

			return await SaveHeldAsync(edit, cancellationToken).ConfigureAwait(false) is not RemoteEditSaveOutcome.Conflict;
		}
		catch (Exception ex) when (ex is RemoteFileException or RemoteConnectionException or RemoteEditException or IOException
			|| (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
		{
			return false;
		}
	}

	/// <summary>One look at one working copy. The gate of the edit is held by the caller.</summary>
	private async Task TickHeldAsync(RemoteEdit edit, CancellationToken cancellationToken)
	{
		if (edit.Session.State is RemoteEditState.Closed or RemoteEditState.Conflict or RemoteEditState.Saving)
			return;

		RemoteEditState state;

		try
		{
			state = await edit.Session.RefreshAsync(cancellationToken).ConfigureAwait(false);
		}
		catch (IOException)
		{
			// A program holds the working copy, or is replacing it this very moment: it is looked at again.
			return;
		}

		if (state is not RemoteEditState.Modified)
		{
			edit.LastStamp = null;
			edit.StableSince = null;

			return;
		}

		(long Length, DateTime ModifiedUtc) stamp;

		try
		{
			FileInfo info = new(edit.LocalPath);
			stamp = (info.Length, info.LastWriteTimeUtc);
		}
		catch (IOException)
		{
			return;
		}

		long now = _time.GetTimestamp();

		// A copy is saved when it has not changed between two looks and for as long as the delay says.
		if (edit.StableSince is null || edit.LastStamp != stamp)
		{
			edit.LastStamp = stamp;
			edit.StableSince = now;

			return;
		}

		if (_time.GetElapsedTime(edit.StableSince.Value, now) < _options.SaveDelay)
			return;

		if (edit.FailedAt is { } failedAt && _time.GetElapsedTime(failedAt, now) < RetryDelay(edit.Failures))
			return;

		try
		{
			_ = await SaveHeldAsync(edit, cancellationToken).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is RemoteFileException or RemoteConnectionException or RemoteEditException or IOException
			|| (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
		{
			// Told and remembered by SaveHeldAsync; the next try is later.
		}
	}

	private async Task RunAsync(CancellationToken cancellationToken)
	{
		using PeriodicTimer timer = new(_options.PollInterval, _time);

		try
		{
			while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
			{
				try
				{
					await TickAsync(cancellationToken).ConfigureAwait(false);
				}
				catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
				{
					throw;
				}
				catch (Exception ex)
				{
					// What went wrong with one working copy is not what stops the others from being saved.
					RemoteLog.EditLookFailed(_logger, ex.GetType());
				}
			}
		}
		catch (OperationCanceledException)
		{
			// The host is being disposed.
		}
	}

	private void Raise(RemoteEdit edit, RemoteEditChange change, Exception? error = null)
	{
		EventHandler<RemoteEditChangedEventArgs>? handlers = Changed;

		if (handlers is null)
			return;

		RemoteEditChangedEventArgs args = new(edit, change, error);

		foreach (EventHandler<RemoteEditChangedEventArgs> handler in handlers.GetInvocationList())
		{
#pragma warning disable CA1031 // A handler belongs to the application; what it does wrong must not stop a save.
			try
			{
				handler(this, args);
			}
			catch (Exception ex)
			{
				RemoteLog.EditHandlerFailed(_logger, ex.GetType());
			}
#pragma warning restore CA1031
		}
	}
}
