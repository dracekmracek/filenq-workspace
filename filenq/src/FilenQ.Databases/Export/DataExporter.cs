// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using FilenQ.Sql.PostgreSql;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilenQ.Databases.Export;

/// <summary>
/// The logic of an export of rows to a CSV file: one at a time, shown as one immutable <see cref="ExportSnapshot"/> that a pane draws, with the rows and bytes written so far while it runs and how it
/// ended when it is over. The pane asks for the export of a table or of a statement, stops it, and listens; it never has to work out whether an export may start, how a failure is told, or
/// whether a file was kept.
/// </summary>
/// <remarks>
/// <para>
/// The rows are read as they come, on a connection of the pool of the session, in a transaction that can only read, and are written to a file beside the one that was asked for, which
/// takes its place only when it is whole: a failure, a cancellation or a lost connection never leaves a half-written file under the chosen name and never loses a file that was to be replaced. The
/// memory that an export holds does not depend on the number of rows or on the size of a value.
/// </para>
/// <para>
/// Every call is safe from any thread. Nothing here throws for what the server, the network, the disk or the person did: how an export ended, and why it did not give a file, is its
/// <see cref="ExportResult"/>, in words that are safe to show, and what it was is logged by its type. The calls throw only for misuse of the API. <see cref="Changed"/> is raised on the thread
/// that made the change, outside the internal lock: a handler that touches a window moves to the window's thread first. Nothing is raised after <see cref="Dispose"/>.
/// </para>
/// </remarks>
public sealed class DataExporter : IDisposable
{
	private readonly ILogger _logger;
	private readonly object _gate = new();

	private IDatabaseExporter? _source;
	private CancellationTokenSource? _job;
	private ExportFailureKind? _stopReason;
	private long _startedAt;
	private long _revision;
	private int _disposed;
	private ExportSnapshot _snapshot = new();

	/// <param name="logger">Receives how exports ended, counts and durations; never a path, a name or a value.</param>
	public DataExporter(ILogger? logger = null)
	{
		_logger = logger ?? NullLogger.Instance;
	}

	/// <summary>Raised when the state changes, from the thread that made the change; see the remarks of the class.</summary>
	public event EventHandler<ExportChangedEventArgs>? Changed;

	/// <summary>The state now. Reading it is cheap and never blocks for long.</summary>
	public ExportSnapshot Snapshot
	{
		get
		{
			lock (_gate)
				return _snapshot;
		}
	}

	/// <summary>
	/// Makes the exporter read through <paramref name="exporter"/>. An export that runs through another one is stopped, because the connection it reads on is gone. Does nothing when
	/// <paramref name="exporter"/> is the one that is attached.
	/// </summary>
	public void Attach(IDatabaseExporter exporter)
	{
		ArgumentNullException.ThrowIfNull(exporter);

		CancellationTokenSource? stop;
		ExportSnapshot? changed;

		lock (_gate)
		{
			if (Volatile.Read(ref _disposed) is 1 || ReferenceEquals(_source, exporter))
				return;

			_source = exporter;
			stop = StopJob(ExportFailureKind.ConnectionEnded);
			changed = Change(_snapshot with { Attached = true });
		}

		TryCancel(stop);
		Raise(changed);
	}

	/// <summary>Stops the export that runs, if there is one: the connection it reads on is gone. What ended stays in the snapshot. Does nothing when no connection is attached.</summary>
	public void Detach()
	{
		CancellationTokenSource? stop;
		ExportSnapshot? changed;

		lock (_gate)
		{
			if (Volatile.Read(ref _disposed) is 1 || _source is null)
				return;

			_source = null;
			stop = StopJob(ExportFailureKind.ConnectionEnded);
			changed = Change(_snapshot with { Attached = false });
		}

		TryCancel(stop);
		Raise(changed);
	}

	/// <summary>
	/// Exports every row of a table or a view. Not started, and told so in the result, when there is no connection or another export runs; a path that cannot be used, a table that is not there and
	/// every failure of the database or of the disk are told in the result as well.
	/// </summary>
	/// <param name="schema">The schema of the table.</param>
	/// <param name="relation">The name of the table or view.</param>
	/// <param name="request">Where the file goes and how it is written.</param>
	/// <param name="cancellationToken">Stops the export; the file is not kept.</param>
	/// <exception cref="ArgumentException">A name is not a possible name, see <see cref="PostgreSqlIdentifier.IsName"/>, or the request is not valid.</exception>
	/// <returns>A task that completes when the export is over; it does not fail for what the server, the network or the disk did.</returns>
	public Task<ExportResult> ExportTableAsync(string schema, string relation, ExportRequest request, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(schema);
		ArgumentNullException.ThrowIfNull(relation);

		if (!PostgreSqlIdentifier.IsName(schema))
			throw new ArgumentException("A name must not be empty, hold a NUL character or half of a surrogate pair.", nameof(schema));

		if (!PostgreSqlIdentifier.IsName(relation))
			throw new ArgumentException("A name must not be empty, hold a NUL character or half of a surrogate pair.", nameof(relation));

		return RunAsync(new ExportSource(ExportSourceKind.Table, schema, relation), sql: null, request, cancellationToken);
	}

	/// <summary>
	/// Runs one statement again and exports every row of its result, in a transaction that can only read, so a statement that changes data is refused by the server and nothing is changed. Told in
	/// the result, like <see cref="ExportTableAsync"/>, and a text that is not exactly one statement as well.
	/// </summary>
	/// <param name="sql">The statement.</param>
	/// <param name="request">Where the file goes and how it is written.</param>
	/// <param name="cancellationToken">Stops the export; the file is not kept.</param>
	/// <exception cref="ArgumentException">The request is not valid.</exception>
	/// <returns>A task that completes when the export is over; it does not fail for what the server, the network or the disk did.</returns>
	public Task<ExportResult> ExportStatementAsync(string sql, ExportRequest request, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(sql);

		return RunAsync(new ExportSource(ExportSourceKind.Statement), sql, request, cancellationToken);
	}

	/// <summary>
	/// Whether the result of <paramref name="sql"/> can be exported: it is exactly one statement, which is what can be run again and read to a file. A pane offers the export only for such a
	/// text; for another one <see cref="ExportStatementAsync"/> answers with <see cref="ExportFailureKind.InvalidStatement"/>. That the statement only reads is not known from its text; the server refuses
	/// a statement that changes something when it is run for the export.
	/// </summary>
	/// <param name="sql">The statement as it was run; <see langword="null"/> is not a statement.</param>
	public static bool CanExportStatement(string? sql)
		=> PostgreSqlStatementText.IsOneStatement(sql);

	/// <summary>Stops the export that runs; no file is kept. Does nothing when none runs.</summary>
	public void Cancel()
	{
		CancellationTokenSource? job;

		lock (_gate)
			job = _job;

		TryCancel(job);
	}

	/// <summary>Drops the result of the export that ended, so that a pane stops showing it. Does nothing while an export runs or when there is no result.</summary>
	public void Dismiss()
	{
		ExportSnapshot? changed;

		lock (_gate)
		{
			if (Volatile.Read(ref _disposed) is 1 || _snapshot.State is not ExportState.Finished)
				return;

			changed = Change(new ExportSnapshot { State = ExportState.Idle, Attached = _snapshot.Attached });
		}

		Raise(changed);
	}

	/// <summary>Stops the export that runs and closes the exporter. Nothing is raised afterwards, and a call that follows is refused with <see cref="ObjectDisposedException"/>.</summary>
	public void Dispose()
	{
		CancellationTokenSource? job;

		lock (_gate)
		{
			if (Interlocked.Exchange(ref _disposed, 1) is 1)
				return;

			_source = null;
			job = _job;
			_snapshot = new ExportSnapshot { Revision = ++_revision, State = ExportState.Disposed };
		}

		TryCancel(job);
	}

	private async Task<ExportResult> RunAsync(ExportSource source, string? sql, ExportRequest request, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		request.Validate();

		IDatabaseExporter? exporter;
		CancellationTokenSource? job = null;
		ExportSnapshot? started = null;
		ExportFailureKind? rejection = null;

		lock (_gate)
		{
			ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) is 1, this);

			exporter = _source;

			if (exporter is null)
			{
				rejection = ExportFailureKind.NotConnected;
			}
			else if (_job is not null)
			{
				rejection = ExportFailureKind.Busy;
			}
			else
			{
				job = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
				_job = job;
				_stopReason = null;
				_startedAt = Stopwatch.GetTimestamp();
				started = Change(new ExportSnapshot { State = ExportState.Running, Attached = true, Source = source, Path = request.Path });
			}
		}

		if (rejection is { } kind)
		{
			ExportLog.Rejected(_logger, kind);

			return new ExportResult(ExportOutcome.Rejected, 0, 0, 0, TimeSpan.Zero, ExportFailures.For(kind));
		}

		Raise(started);
		ExportLog.Started(_logger, source.Kind);

		ExportResult result;

		try
		{
			result = await ExportJob.RunAsync(exporter!, source, sql, request, OnProgress, _logger, job!.Token).ConfigureAwait(false);
		}
		finally
		{
			// The job is over, whatever became of it: the next export may start, and nothing may wait on a job that is gone.
			lock (_gate)
				_job = null;
		}

		ExportSnapshot? finished;

		lock (_gate)
		{
			// A connection that ended while the export ran stopped it, and the person did not: it is not a cancellation, and it is told as what it was.
			if (result.Outcome is ExportOutcome.Canceled && _stopReason is { } reason)
				result = result with { Outcome = ExportOutcome.Failed, Failure = ExportFailures.For(reason) };

			finished = Volatile.Read(ref _disposed) is 1
				? null
				: Change(new ExportSnapshot
				{
					State = ExportState.Finished,
					Attached = _snapshot.Attached,
					Source = source,
					Path = request.Path,
					Rows = result.Rows,
					Bytes = result.Bytes,
					Elapsed = result.Elapsed,
					Result = result,
				});
		}

		job!.Dispose();
		Raise(finished);

		return result;
	}

	/// <summary>Takes note of the rows and bytes written so far, from the thread of the export.</summary>
	private void OnProgress(long rows, long bytes)
	{
		ExportSnapshot? changed;

		lock (_gate)
		{
			if (Volatile.Read(ref _disposed) is 1 || _snapshot.State is not ExportState.Running)
				return;

			changed = Change(_snapshot with { Rows = rows, Bytes = bytes, Elapsed = Stopwatch.GetElapsedTime(_startedAt) });
		}

		Raise(changed);
	}

	/// <summary>Takes the running export out of the state it is in, to be stopped outside the lock; <paramref name="reason"/> is what the export is told when it ends because of it.</summary>
	private CancellationTokenSource? StopJob(ExportFailureKind reason)
	{
		if (_job is null)
			return null;

		_stopReason ??= reason;

		return _job;
	}

	/// <summary>Makes <paramref name="next"/> the state and gives it the next revision. Called with the lock held.</summary>
	private ExportSnapshot Change(ExportSnapshot next)
	{
		_snapshot = next with { Revision = ++_revision };

		return _snapshot;
	}

	private void Raise(ExportSnapshot? snapshot)
	{
		EventHandler<ExportChangedEventArgs>? handlers = Changed;

		if (snapshot is null || handlers is null || Volatile.Read(ref _disposed) is 1)
			return;

		ExportChangedEventArgs args = new(snapshot);

		// Each handler on its own: one that throws (a window that is gone) does not keep the others from being told.
		foreach (EventHandler<ExportChangedEventArgs> handler in handlers.GetInvocationList())
		{
			try
			{
				handler(this, args);
			}
#pragma warning disable CA1031 // A handler of the window that fails must not stop the logic: it is logged by its type.
			catch (Exception ex)
			{
				ExportLog.Unexpected(_logger, "A handler of the changed event", ex.GetType());
			}
#pragma warning restore CA1031
		}
	}

	private void TryCancel(CancellationTokenSource? source)
	{
		if (source is null)
			return;

		try
		{
			source.Cancel();
		}
		catch (ObjectDisposedException)
		{
			// The export ended and disposed its source between the moment it was taken and now.
		}
#pragma warning disable CA1031 // The registrations of the export run inside this call, and one that throws must not take down the call of the window that stopped it: it is logged by its type.
		catch (Exception ex)
		{
			ExportLog.Unexpected(_logger, "Stopping an export", ex.GetType());
		}
#pragma warning restore CA1031
	}
}
