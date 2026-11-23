// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using FilenQ.Sql.PostgreSql;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilenQ.Databases;

/// <summary>
/// The logic of a table viewer: one table or view of a database, read a page at a time, shown as one immutable <see cref="TableViewerSnapshot"/> that a window draws. The window asks
/// for the next page, the previous one, the first, another page size or a fresh read, and listens; it never has to work out what to read or whether an answer is still wanted, because the
/// viewer does.
/// </summary>
/// <remarks>
/// <para>
/// What the person opened (which table, which page, how many rows to a page) belongs to the viewer and outlives a connection: when the connection is lost and made again, the same
/// page is read again. What was read belongs to the connection that is attached and is forgotten with it.
/// </para>
/// <para>
/// One page is read at a time, and what is asked for last is what counts. A command that changes the page that is wanted stops the request that reads the old one, and an answer that
/// arrives for a page that is not wanted any more is dropped, whenever it arrives. While the page that is wanted is read, the page that was shown stays (see
/// <see cref="TableViewerSnapshot.IsBusy"/>), so that the window does not flicker; it goes when the table, the page size or the connection changes, which makes what it shows wrong. Going
/// forward needs the answer that tells where the next page starts, so it does nothing while a page is read; going back, to the first page, to another table, to another page size and
/// reading again take over from whatever is being read. Going back returns to the page that was left, exactly, even when a page was cut short by the budget of characters.
/// </para>
/// <para>
/// Every call is safe from any thread. Nothing here throws for what the server, the network or the person did: a failure is part of the snapshot, in words that are safe to show, and what
/// it was is logged by its type. The calls throw only for misuse of the API. A call returns a task that completes when what it set going has ended or was replaced; a window need not
/// await it. <see cref="Changed"/> is raised on the thread that made the change, outside the internal lock: a handler that touches a window moves to the window's thread first.
/// Nothing is raised after <see cref="Dispose"/>.
/// </para>
/// </remarks>
public sealed class TableViewer : IDisposable
{
	/// <summary>How many pages of the way back are remembered; the oldest are forgotten, and going back from there is by the page size.</summary>
	private const int MaxHistory = 1_000;

	private readonly ILogger _logger;
	private readonly object _gate = new();

	// What the person opened; kept across connections.
	private readonly List<long> _history = [];
	private bool _isOpen;
	private string _schema = string.Empty;
	private string _relation = string.Empty;
	private long _offset;
	private int _pageSize = PostgreSqlTablePageLimits.DefaultPageSize;

	// What was read for the connection that is attached; forgotten with it.
	private readonly Slot _page = new();
	private IDatabaseTableReader? _reader;

	/// <summary>The number of the last invalidation of the page; no two have the same, so an answer can tell whether it is still the one that is wanted.</summary>
	private long _invalidations;

	private long _revision;
	private int _disposed;
	private TableViewerSnapshot _snapshot;

	/// <param name="logger">Receives how requests ended, counts and durations; never a name or a value.</param>
	public TableViewer(ILogger? logger = null)
	{
		_logger = logger ?? NullLogger.Instance;
		_snapshot = Build();
	}

	/// <summary>Raised when the state changes, from the thread that made the change; see the remarks of the class.</summary>
	public event EventHandler<TableViewerChangedEventArgs>? Changed;

	/// <summary>The state now. Reading it is cheap and never blocks for long.</summary>
	public TableViewerSnapshot Snapshot
	{
		get
		{
			lock (_gate)
				return _snapshot;
		}
	}

	/// <summary>
	/// Makes the viewer read through <paramref name="reader"/>: what was read through another reader is forgotten, and the page of the table that is open is read. Does nothing when
	/// <paramref name="reader"/> is the one that is attached.
	/// </summary>
	/// <returns>A task that completes when what this call set going has ended or was replaced; it does not fail.</returns>
	public Task AttachAsync(IDatabaseTableReader reader)
	{
		ArgumentNullException.ThrowIfNull(reader);

		Aftermath after = new();

		lock (_gate)
		{
			if (Volatile.Read(ref _disposed) is 1 || ReferenceEquals(_reader, reader))
				return Task.CompletedTask;

			_reader = reader;
			Invalidate(keepData: false, after);
			Settle(after);
		}

		return Finish(after);
	}

	/// <summary>Forgets what was read and stops the request that is reading it. What was opened stays for the next connection. Does nothing when no connection is attached.</summary>
	public void Detach()
	{
		Aftermath after = new();

		lock (_gate)
		{
			if (Volatile.Read(ref _disposed) is 1 || _reader is null)
				return;

			_reader = null;
			Invalidate(keepData: false, after);
			after.Changed = Change();
		}

		_ = Finish(after);
	}

	/// <summary>
	/// Opens a table or a view at its first page, whatever was open. What was shown is dropped. The table is read when a connection is attached, and again when another is.
	/// </summary>
	/// <exception cref="ArgumentException">A name is not a possible name, see <see cref="PostgreSqlIdentifier.IsName"/>.</exception>
	/// <returns>A task that completes when what this call set going has ended or was replaced; it does not fail.</returns>
	public Task OpenAsync(string schema, string relation)
	{
		ArgumentNullException.ThrowIfNull(schema);
		ArgumentNullException.ThrowIfNull(relation);

		if (!PostgreSqlIdentifier.IsName(schema))
			throw new ArgumentException("A name must not be empty, hold a NUL character or half of a surrogate pair.", nameof(schema));

		if (!PostgreSqlIdentifier.IsName(relation))
			throw new ArgumentException("A name must not be empty, hold a NUL character or half of a surrogate pair.", nameof(relation));

		Aftermath after = new();

		lock (_gate)
		{
			if (Volatile.Read(ref _disposed) is 1)
				return Task.CompletedTask;

			_isOpen = true;
			_schema = schema;
			_relation = relation;
			_offset = 0;
			_history.Clear();
			Invalidate(keepData: false, after);
			Settle(after);
		}

		return Finish(after);
	}

	/// <summary>Closes the table: nothing is shown, and the request that reads it is stopped. Does nothing when none is open.</summary>
	public void Close()
	{
		Aftermath after = new();

		lock (_gate)
		{
			if (Volatile.Read(ref _disposed) is 1 || !_isOpen)
				return;

			_isOpen = false;
			_schema = string.Empty;
			_relation = string.Empty;
			_offset = 0;
			_history.Clear();
			Invalidate(keepData: false, after);
			after.Changed = Change();
		}

		_ = Finish(after);
	}

	/// <summary>
	/// Goes on to the page that follows the one that is shown. Does nothing while a page is read, when the shown page is the last one, or when no page is shown: the answer that
	/// tells where the next page starts is the one of the page that is shown.
	/// </summary>
	/// <returns>A task that completes when what this call set going has ended or was replaced; it does not fail.</returns>
	public Task NextAsync()
	{
		Aftermath after = new();

		lock (_gate)
		{
			if (Volatile.Read(ref _disposed) is 1 || _reader is null || !_isOpen || _page is not { HasData: true, Pending: null, Data: { HasMore: true } shown })
				return Task.CompletedTask;

			if (_history.Count >= MaxHistory)
				_history.RemoveAt(0);

			_history.Add(_offset);
			_offset = shown.NextOffset;
			Invalidate(keepData: true, after);
			Settle(after);
		}

		return Finish(after);
	}

	/// <summary>
	/// Goes back to the page that was left, exactly where it started. When nothing is remembered (the page size was changed, or the way back is longer than is kept) it goes back by the page
	/// size, and not before the first row. Does nothing at the first page or when no reader is attached. It takes over from a page that is being read.
	/// </summary>
	/// <returns>A task that completes when what this call set going has ended or was replaced; it does not fail.</returns>
	public Task PreviousAsync()
	{
		Aftermath after = new();

		lock (_gate)
		{
			if (Volatile.Read(ref _disposed) is 1 || _reader is null || !_isOpen || _offset is 0)
				return Task.CompletedTask;

			if (_history.Count > 0)
			{
				_offset = _history[^1];
				_history.RemoveAt(_history.Count - 1);
			}
			else
			{
				_offset = Math.Max(0, _offset - _pageSize);
			}

			Invalidate(keepData: true, after);
			Settle(after);
		}

		return Finish(after);
	}

	/// <summary>Goes to the first page. Does nothing at the first page or when no reader is attached. It takes over from a page that is being read.</summary>
	/// <returns>A task that completes when what this call set going has ended or was replaced; it does not fail.</returns>
	public Task FirstAsync()
	{
		Aftermath after = new();

		lock (_gate)
		{
			if (Volatile.Read(ref _disposed) is 1 || _reader is null || !_isOpen || _offset is 0)
				return Task.CompletedTask;

			_offset = 0;
			_history.Clear();
			Invalidate(keepData: true, after);
			Settle(after);
		}

		return Finish(after);
	}

	/// <summary>
	/// Changes how many rows a page holds, from the row that the page starts at now. What is shown is dropped, because it is not a page of the new size, and the way back is forgotten, because
	/// it was made of pages of the old one. Does nothing when the size does not change.
	/// </summary>
	/// <exception cref="ArgumentOutOfRangeException">The size is not between 1 and <see cref="PostgreSqlTablePageLimits.MaxPageSize"/>.</exception>
	/// <returns>A task that completes when what this call set going has ended or was replaced; it does not fail.</returns>
	public Task SetPageSizeAsync(int pageSize)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, PostgreSqlTablePageLimits.MaxPageSize);

		Aftermath after = new();

		lock (_gate)
		{
			if (Volatile.Read(ref _disposed) is 1 || _pageSize == pageSize)
				return Task.CompletedTask;

			_pageSize = pageSize;
			_history.Clear();
			Invalidate(keepData: false, after);
			Settle(after);
		}

		return Finish(after);
	}

	/// <summary>
	/// Reads the page again. What was shown stays until the new answer comes, and is replaced by the failure when it fails. A page that failed or was not found is asked for again.
	/// Does nothing when no table is open or no connection is attached.
	/// </summary>
	/// <returns>A task that completes when what this call set going has ended or was replaced; it does not fail.</returns>
	public Task RefreshAsync()
	{
		Aftermath after = new();

		lock (_gate)
		{
			if (Volatile.Read(ref _disposed) is 1 || _reader is null || !_isOpen)
				return Task.CompletedTask;

			Invalidate(keepData: true, after);
			Settle(after);
		}

		return Finish(after);
	}

	/// <summary>Stops the request that is reading and ends the viewer. Nothing is raised afterwards, and every call that is made afterwards does nothing. Calling it twice is fine.</summary>
	public void Dispose()
	{
		Aftermath after = new();

		lock (_gate)
		{
			if (Interlocked.Exchange(ref _disposed, 1) is 1)
				return;

			_reader = null;
			Invalidate(keepData: false, after);
			_ = Change();
		}

		_ = Finish(after);
	}

	/// <summary>
	/// Makes the viewer ask for the page that is wanted, when there is a table open and a reader to ask. It is called right after the page was invalidated, so nothing is being read: the
	/// request that was has been stopped. Called with the lock held; the request is started by <see cref="Finish"/> after the lock is let go.
	/// </summary>
	private void Begin(Aftermath after)
	{
		if (_reader is not { } reader || !_isOpen)
			return;

		string schema = _schema;
		string relation = _relation;
		long offset = _offset;
		int pageSize = _pageSize;

		CancellationTokenSource source = new();
		long id = _page.Id;

		_page.Pending = source;

		after.Start = () => RunAsync(reader, schema, relation, offset, pageSize, id, source);
	}

	/// <summary>Asks the reader, and uses the answer if it is still the one that is wanted. Never throws: what went wrong is part of the snapshot, and logged by its type.</summary>
	private async Task RunAsync(IDatabaseTableReader reader, string schema, string relation, long offset, int pageSize, long id, CancellationTokenSource source)
	{
		long begin = Stopwatch.GetTimestamp();
		PostgreSqlTablePage? page = null;
		DatabaseFailureDescription? failure = null;
		ObjectRequestOutcome outcome;

		try
		{
			page = await reader.ReadTablePageAsync(schema, relation, offset, pageSize, source.Token).ConfigureAwait(false);
			outcome = ObjectRequestOutcome.Succeeded;
		}
		catch (Exception ex) when (source.IsCancellationRequested && ex is OperationCanceledException or ObjectDisposedException)
		{
			outcome = ObjectRequestOutcome.Canceled;
		}
#pragma warning disable CA1031 // Whatever failed is told to the person in the words of DescribeTablePage and logged by its type: the viewer must not crash for a request that failed.
		catch (Exception ex)
		{
			failure = DatabaseFailureDescription.DescribeTablePage(ex);
			outcome = ObjectRequestOutcome.Failed;

			if (ex is not PostgreSqlException)
				TableViewerLog.Unexpected(_logger, "Reading a page", ex.GetType());
		}
#pragma warning restore CA1031

		Aftermath after = new();
		bool used = false;

		lock (_gate)
		{
			if (_page.Id == id)
			{
				used = true;
				_page.Pending = null;
				_page.HasData = outcome is ObjectRequestOutcome.Succeeded;
				_page.Data = page;
				_page.Failure = failure;
				after.Changed = Change();
			}
		}

		// Nothing refers to the source any more: a request that was replaced is no longer the pending one, and one that ended was cleared above.
		source.Dispose();

		long elapsed = (long)Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
		TableViewerLog.PageEnded(_logger, outcome, used, page?.Result.Rows.Count ?? 0, page?.HasMore ?? false, elapsed);

		await Finish(after).ConfigureAwait(false);
	}

	/// <summary>Makes the page count for nothing: it is read again, and the request that was reading it is stopped. Called with the lock held.</summary>
	/// <param name="keepData">Keep showing what was read until the new answer comes.</param>
	private void Invalidate(bool keepData, Aftermath after)
	{
		if (_page.Pending is { } pending)
		{
			after.Canceled.Add(pending);
			_page.Pending = null;
		}

		// A new number: the answer of the request that was stopped may still arrive, and must be told from the answer to a request that is made next.
		_page.Id = ++_invalidations;
		_page.Failure = null;

		// A table that was not there has nothing to keep showing: it is read again as if for the first time.
		if (!keepData || _page.Data is null)
		{
			_page.HasData = false;
			_page.Data = null;
		}
	}

	/// <summary>Asks for the page that is wanted and takes the snapshot that says so. Called with the lock held.</summary>
	private void Settle(Aftermath after)
	{
		Begin(after);
		after.Changed = Change();
	}

	/// <summary>Replaces the snapshot with the current one, a revision later. Called with the lock held; the caller raises the event after it let go.</summary>
	private TableViewerSnapshot Change()
	{
		_snapshot = Build();

		return _snapshot;
	}

	private TableViewerSnapshot Build()
	{
		TableViewerState state;

		if (Volatile.Read(ref _disposed) is 1)
			state = TableViewerState.Disposed;
		else if (!_isOpen)
			state = TableViewerState.Closed;
		else if (_reader is null)
			state = TableViewerState.NotConnected;
		else if (_page.Failure is not null)
			state = TableViewerState.Failed;
		else if (!_page.HasData)
			state = TableViewerState.Loading;
		else if (_page.Data is null)
			state = TableViewerState.Missing;
		else
			state = TableViewerState.Ready;

		return new TableViewerSnapshot(
			++_revision,
			state,
			_schema,
			_relation,
			_offset,
			_pageSize,
			_page.Pending is not null,
			state is TableViewerState.Ready ? _page.Data : null,
			state is TableViewerState.Failed ? _page.Failure : null);
	}

	/// <summary>Does what the change left to do now that the lock is let go: stops the request that is not wanted, announces the change, starts the request that is.</summary>
	private Task Finish(Aftermath after)
	{
		foreach (CancellationTokenSource source in after.Canceled)
			TryCancel(source);

		Raise(after.Changed);

		return after.Start?.Invoke() ?? Task.CompletedTask;
	}

	private void Raise(TableViewerSnapshot? snapshot)
	{
		EventHandler<TableViewerChangedEventArgs>? handlers = Changed;

		if (snapshot is null || handlers is null || Volatile.Read(ref _disposed) is 1)
			return;

		TableViewerChangedEventArgs args = new(snapshot);

		// Each handler on its own: one that throws (a window that is gone) does not keep the others from being told.
		foreach (EventHandler<TableViewerChangedEventArgs> handler in handlers.GetInvocationList())
		{
			try
			{
				handler(this, args);
			}
#pragma warning disable CA1031 // A handler of the window that fails must not stop the logic: it is logged by its type.
			catch (Exception ex)
			{
				TableViewerLog.Unexpected(_logger, "A handler of the changed event", ex.GetType());
			}
#pragma warning restore CA1031
		}
	}

	private void TryCancel(CancellationTokenSource source)
	{
		try
		{
			source.Cancel();
		}
		catch (ObjectDisposedException)
		{
			// The request ended and disposed its source between the moment it was taken and now.
		}
#pragma warning disable CA1031 // The registrations of the reader run inside this call, and one that throws must not take down the call of the window that stopped the request: it is logged by its type.
		catch (Exception ex)
		{
			TableViewerLog.Unexpected(_logger, "Stopping a request", ex.GetType());
		}
#pragma warning restore CA1031
	}

	/// <summary>The page that is read: what the last read gave, and the request that is reading it.</summary>
	private sealed class Slot
	{
		/// <summary>The last read answered; <see cref="Data"/> is <see langword="null"/> for a table that is not there.</summary>
		public bool HasData { get; set; }

		public PostgreSqlTablePage? Data { get; set; }

		/// <summary>The last read failed; it never comes with data, and invalidating clears it.</summary>
		public DatabaseFailureDescription? Failure { get; set; }

		/// <summary>The source of the request that reads it; <see langword="null"/> when none does.</summary>
		public CancellationTokenSource? Pending { get; set; }

		/// <summary>The number of the last invalidation: a request carries the number that the slot had when it began, so an answer that carries another is the answer to a question that is not asked any more.</summary>
		public long Id { get; set; }
	}

	/// <summary>What a change made with the lock held leaves to do after the lock is let go.</summary>
	private sealed class Aftermath
	{
		public List<CancellationTokenSource> Canceled { get; } = [];

		public Func<Task>? Start { get; set; }

		public TableViewerSnapshot? Changed { get; set; }
	}
}
