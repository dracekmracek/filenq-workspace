// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Sql.PostgreSql;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilenQ.Databases;

/// <summary>Where a SQL window stands.</summary>
public enum SqlWorkbenchState
{
	/// <summary>No connection: it was never made, it failed, or it was closed. <see cref="SqlWorkbench.ConnectAsync"/> makes one.</summary>
	Disconnected,

	/// <summary>A connection is being made. The person may be asked a question on the way.</summary>
	Connecting,

	/// <summary>Connected and idle: a statement can be run.</summary>
	Ready,

	/// <summary>A statement is running.</summary>
	Running,

	/// <summary>A statement was asked to stop and has not stopped yet.</summary>
	Canceling,

	/// <summary>The SSH connection that carried the database connection is gone. A new connection is the only way on.</summary>
	Lost,

	/// <summary>The window logic was disposed; nothing is raised any more.</summary>
	Disposed,
}

/// <summary>How a statement ended.</summary>
public enum SqlRunOutcome
{
	/// <summary>The server ran it; <see cref="SqlRun.Result"/> holds what it returned.</summary>
	Succeeded,

	/// <summary>It did not run, or did not finish; <see cref="SqlRun.Failure"/> says why.</summary>
	Failed,

	/// <summary>The person stopped it, or the window closed. No error.</summary>
	Canceled,

	/// <summary>It was not sent: <see cref="SqlRun.Rejection"/> says why. The state did not change.</summary>
	Rejected,
}

/// <summary>Why a statement was not sent.</summary>
public enum SqlRejection
{
	/// <summary>The text is empty or only white space.</summary>
	NothingToRun,

	/// <summary>The text is longer than <see cref="SqlWorkbenchOptions.MaxStatementChars"/>.</summary>
	TooLong,

	/// <summary>The window is not <see cref="SqlWorkbenchState.Ready"/>: not connected, or busy.</summary>
	NotReady,
}

/// <summary>How an attempt to connect ended.</summary>
public enum SqlConnectOutcome
{
	/// <summary>The window is <see cref="SqlWorkbenchState.Ready"/>.</summary>
	Connected,

	/// <summary>It failed; <see cref="SqlWorkbenchSnapshot.ConnectionFailure"/> says why.</summary>
	Failed,

	/// <summary>The person canceled (the attempt, or a question on the way), or the window closed. No error.</summary>
	Canceled,
}

/// <summary>A statement that was run, and what came of it.</summary>
/// <param name="Number">The count of statements of this window, from 1; 0 for a rejection, which is not counted.</param>
/// <param name="Outcome">How it ended.</param>
/// <param name="Result">What the server returned, within the limits; only for <see cref="SqlRunOutcome.Succeeded"/>.</param>
/// <param name="Failure">What to tell the person; only for <see cref="SqlRunOutcome.Failed"/>.</param>
/// <param name="Rejection">Why it was not sent; only for <see cref="SqlRunOutcome.Rejected"/>.</param>
/// <param name="Elapsed">How long it ran, as the window measured it (zero for a rejection).</param>
public sealed record SqlRun(long Number, SqlRunOutcome Outcome, QueryExecutionResult? Result, DatabaseFailureDescription? Failure, SqlRejection? Rejection, TimeSpan Elapsed);

/// <summary>Everything a window needs to draw itself, as one immutable value.</summary>
/// <param name="Revision">Grows with every change. Changes are announced from whichever thread made them, so two announcements can arrive in the wrong order; the one with the higher revision is the newer.</param>
/// <param name="State">Where the window stands.</param>
/// <param name="Target">What the connection is to; <see langword="null"/> until one was made, and kept after it was lost.</param>
/// <param name="Server">What the server said about itself; <see langword="null"/> until connected.</param>
/// <param name="AllowsWrites">Whether the connection can change data.</param>
/// <param name="ConnectionFailure">Why the last attempt to connect failed, or why the connection was lost; <see langword="null"/> otherwise.</param>
/// <param name="LastRun">The statement that ended last; <see langword="null"/> before the first.</param>
public sealed record SqlWorkbenchSnapshot(
	long Revision,
	SqlWorkbenchState State,
	DatabaseTarget? Target,
	PostgreSqlServerInfo? Server,
	bool AllowsWrites,
	DatabaseFailureDescription? ConnectionFailure,
	SqlRun? LastRun)
{
	/// <summary>A connection can be made (again): none is being made, nothing runs, and the window is not disposed.</summary>
	public bool CanConnect => State is SqlWorkbenchState.Disconnected or SqlWorkbenchState.Ready or SqlWorkbenchState.Lost;

	/// <summary>A statement can be run.</summary>
	public bool CanRun => State is SqlWorkbenchState.Ready;

	/// <summary>There is something to stop: a statement runs, or a connection is being made.</summary>
	public bool CanCancel => State is SqlWorkbenchState.Running or SqlWorkbenchState.Connecting;
}

/// <summary>Announces a change; <see cref="Snapshot"/> is the state after it.</summary>
public sealed class SqlWorkbenchChangedEventArgs(SqlWorkbenchSnapshot snapshot) : EventArgs
{
	public SqlWorkbenchSnapshot Snapshot { get; } = snapshot;
}

/// <summary>Settings of a SQL window's logic.</summary>
public sealed record SqlWorkbenchOptions
{
	/// <summary>The most characters of SQL that are sent in one go.</summary>
	public const int DefaultMaxStatementChars = 1_000_000;

	/// <summary>
	/// The bounds on what a statement may bring back. A person who runs a report waits longer for the first row than a program would, so the wait is five minutes here (the
	/// library's own default is thirty seconds); the Cancel button and the row and size limits are what stop a statement that should not run.
	/// </summary>
	public QueryLimits Limits { get; init; } = new() { CommandTimeout = TimeSpan.FromMinutes(5) };

	/// <summary>The most characters of SQL that are sent in one go; longer text is not sent.</summary>
	public int MaxStatementChars { get; init; } = DefaultMaxStatementChars;

	/// <summary>How long a connection may take to be made.</summary>
	public TimeSpan ConnectTimeout { get; init; } = new DatabaseConnectOptions().ConnectTimeout;

	/// <summary>How many connections the session may keep: a statement that runs holds one, and the cancel request of another needs one more.</summary>
	public int MaxConnections { get; init; } = DatabaseConnectOptions.DefaultMaxConnections;
}

/// <summary>
/// The logic of a SQL window for one PostgreSQL endpoint of a host profile, with nothing of the window in it: it connects, runs one statement at a time, cancels, notices that
/// the SSH server that carries the connection is gone, and keeps all of it in one immutable <see cref="SqlWorkbenchSnapshot"/> that a window draws. The window asks and
/// listens; it never has to work out whether a button may be pressed, because the snapshot says.
/// </summary>
/// <remarks>
/// Every call is safe from any thread. Nothing here throws for what the server, the network or the person did: a failure is a value (<see cref="SqlConnectOutcome"/>,
/// <see cref="SqlRun"/>) with words that are safe to show, and what it was is logged by its type. The calls throw only for misuse of the API (a consent for another host,
/// a connection asked for while one is being made). <see cref="Changed"/> is raised on the thread that made the change, outside the internal lock: a handler that touches a
/// window moves to the window's thread first. Nothing is raised after <see cref="DisposeAsync"/>.
/// </remarks>
public sealed class SqlWorkbench : IAsyncDisposable
{
	private readonly IDatabaseConnector _connector;
	private readonly HostProfile _profile;
	private readonly PostgreSqlEndpoint _endpoint;
	private readonly SqlWorkbenchOptions _options;
	private readonly ILogger _logger;
	private readonly object _gate = new();

	private SqlWorkbenchSnapshot _snapshot = new(0, SqlWorkbenchState.Disconnected, null, null, false, null, null);
	private IDatabaseConnection? _connection;

	/// <summary>The token source of what is going on: the connection being made, or the statement that runs.</summary>
	private CancellationTokenSource? _operation;

	/// <summary>What the connection said about its loss; kept for the statement that was running when it came.</summary>
	private string _lostDetail = string.Empty;

	private long _revision;
	private long _runNumber;
	private int _disposed;

	/// <param name="connector">Makes the connection.</param>
	/// <param name="profile">The host profile.</param>
	/// <param name="endpoint">The PostgreSQL endpoint of the profile.</param>
	/// <param name="options">The settings; the defaults when null.</param>
	/// <param name="logger">Receives outcomes, counts and durations; never SQL text or what a statement returned.</param>
	public SqlWorkbench(IDatabaseConnector connector, HostProfile profile, PostgreSqlEndpoint endpoint, SqlWorkbenchOptions? options = null, ILogger? logger = null)
	{
		ArgumentNullException.ThrowIfNull(connector);
		ArgumentNullException.ThrowIfNull(profile);
		ArgumentNullException.ThrowIfNull(endpoint);

		_connector = connector;
		_profile = profile;
		_endpoint = endpoint;
		_options = options ?? new SqlWorkbenchOptions();
		_logger = logger ?? NullLogger.Instance;

		ArgumentOutOfRangeException.ThrowIfLessThan(_options.MaxStatementChars, 1);
	}

	/// <summary>The name of the host profile.</summary>
	public string ProfileName => _profile.Name;

	/// <summary>How the host profile is marked; a production host is visibly distinguished.</summary>
	public HostEnvironment Environment => _profile.Environment;

	/// <summary>The state now. Reading it is cheap and never blocks for long.</summary>
	public SqlWorkbenchSnapshot Snapshot
	{
		get
		{
			lock (_gate)
				return _snapshot;
		}
	}

	/// <summary>Raised after every change of the snapshot, on the thread that made it, never while a lock is held, and never after the window logic was disposed.</summary>
	public event EventHandler<SqlWorkbenchChangedEventArgs>? Changed;

	/// <summary>
	/// Makes a connection, closing the one that exists (a lost one, or one that is to be made again with another consent). The person may be asked about the host key of an SSH
	/// server and about the password; see <see cref="DatabaseConnector"/>.
	/// </summary>
	/// <param name="writeConsent">The person's agreement that the connection may change data (see <see cref="SqlWritePolicy"/>); <see langword="null"/> for a read-only connection.</param>
	/// <param name="cancellationToken">Stops the attempt; the same as <see cref="Cancel"/>.</param>
	/// <exception cref="ArgumentException"><paramref name="writeConsent"/> is for another host profile.</exception>
	/// <exception cref="InvalidOperationException">A connection is being made, or a statement runs.</exception>
	public async Task<SqlConnectOutcome> ConnectAsync(SqlWriteConsent? writeConsent = null, CancellationToken cancellationToken = default)
	{
		if (writeConsent is not null && writeConsent.ProfileId != _profile.Id)
			throw new ArgumentException("The consent is for another host profile.", nameof(writeConsent));

		bool allowWrites = writeConsent is not null;
		IDatabaseConnection? previous;
		CancellationTokenSource operation;
		SqlWorkbenchSnapshot connecting;

		lock (_gate)
		{
			if (Volatile.Read(ref _disposed) is 1)
				return SqlConnectOutcome.Canceled;

			if (_snapshot.State is SqlWorkbenchState.Connecting or SqlWorkbenchState.Running or SqlWorkbenchState.Canceling)
				throw new InvalidOperationException($"A connection cannot be made while the window is {_snapshot.State}.");

			previous = _connection;
			_connection = null;
			operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			_operation = operation;
			connecting = Change(snapshot => snapshot with { State = SqlWorkbenchState.Connecting, Target = null, Server = null, AllowsWrites = false, ConnectionFailure = null });
		}

		Raise(connecting);

		if (previous is not null)
		{
			previous.Lost -= OnLost;

			await CloseAsync(previous).ConfigureAwait(false);
		}

		IDatabaseConnection? connection = null;
		DatabaseFailureDescription? failure = null;
		SqlConnectOutcome outcome;

		try
		{
			DatabaseConnectOptions connectOptions = new()
			{
				AllowWrites = allowWrites,
				ConnectTimeout = _options.ConnectTimeout,
				MaxConnections = _options.MaxConnections,
			};

			connection = await _connector.ConnectPostgreSqlAsync(_profile, _endpoint, connectOptions, operation.Token).ConfigureAwait(false);
			outcome = SqlConnectOutcome.Connected;
		}
		catch (OperationCanceledException)
		{
			// The caller's token, Cancel(), a question that the person canceled, or the disposal: none of them is an error.
			outcome = SqlConnectOutcome.Canceled;
		}
#pragma warning disable CA1031 // Whatever failed is told to the person in the words of Describe and logged by its type: the window must not crash for a connection that failed.
		catch (Exception ex)
		{
			failure = DatabaseFailureDescription.Describe(ex);
			outcome = SqlConnectOutcome.Failed;

			if (ex is not DatabaseConnectionException)
				SqlWorkbenchLog.Unexpected(_logger, "Connecting", ex.GetType());
		}
#pragma warning restore CA1031

		SqlWorkbenchSnapshot? ended = null;
		IDatabaseConnection? discarded = null;

		lock (_gate)
		{
			_operation = null;

			if (Volatile.Read(ref _disposed) is 1)
			{
				discarded = connection;
				outcome = SqlConnectOutcome.Canceled;
			}
			else if (outcome is SqlConnectOutcome.Connected && connection is { } connected)
			{
				_connection = connected;

				// Subscribed before the window is announced as ready: a loss that comes at once waits for this lock and then finds the connection that it belongs to.
				connected.Lost += OnLost;
				ended = Change(snapshot => snapshot with
				{
					State = SqlWorkbenchState.Ready,
					Target = connected.Target,
					Server = connected.Server,
					AllowsWrites = connected.AllowsWrites,
				});
			}
			else
			{
				ended = Change(snapshot => snapshot with { State = SqlWorkbenchState.Disconnected, ConnectionFailure = failure });
			}
		}

		operation.Dispose();

		if (discarded is not null)
			await CloseAsync(discarded).ConfigureAwait(false);

		SqlWorkbenchLog.ConnectEnded(_logger, outcome);
		Raise(ended);

		return outcome;
	}

	/// <summary>
	/// Runs SQL on the connection, one request at a time. What the server returns is kept within <see cref="SqlWorkbenchOptions.Limits"/>. Never throws for what the statement or the
	/// server did: the result says whether it succeeded, failed, was canceled, or was not sent.
	/// </summary>
	/// <param name="sql">The text; several statements are one request, and their result sets come in order.</param>
	/// <param name="cancellationToken">Stops the statement on the server; the same as <see cref="Cancel"/>.</param>
	public async Task<SqlRun> RunAsync(string sql, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(sql);

		IDatabaseConnection connection;
		CancellationTokenSource operation;
		SqlWorkbenchSnapshot started;
		long number;
		bool writable;

		lock (_gate)
		{
			if (_snapshot.State is not SqlWorkbenchState.Ready || _connection is null)
				return Reject(SqlRejection.NotReady);

			if (string.IsNullOrWhiteSpace(sql))
				return Reject(SqlRejection.NothingToRun);

			if (sql.Length > _options.MaxStatementChars)
				return Reject(SqlRejection.TooLong);

			number = ++_runNumber;
			connection = _connection;
			writable = _snapshot.AllowsWrites;
			operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			_operation = operation;
			started = Change(snapshot => snapshot with { State = SqlWorkbenchState.Running });
		}

		SqlWorkbenchLog.RunStarted(_logger, number, sql.Length, writable);
		Raise(started);

		long begin = Stopwatch.GetTimestamp();
		QueryExecutionResult? result = null;
		DatabaseFailureDescription? failure = null;
		SqlRunOutcome outcome;

		try
		{
			result = await connection.ExecuteAsync(sql, _options.Limits, operation.Token).ConfigureAwait(false);
			outcome = SqlRunOutcome.Succeeded;
		}
		catch (Exception ex) when (operation.IsCancellationRequested && ex is OperationCanceledException or ObjectDisposedException)
		{
			outcome = SqlRunOutcome.Canceled;
		}
#pragma warning disable CA1031 // Whatever failed is told to the person in the words of DescribeStatement and logged by its type: the window must not crash for a statement that failed.
		catch (Exception ex)
		{
			failure = DatabaseFailureDescription.DescribeStatement(ex);
			outcome = SqlRunOutcome.Failed;

			if (ex is not PostgreSqlException)
				SqlWorkbenchLog.Unexpected(_logger, "Running a statement", ex.GetType());
		}
#pragma warning restore CA1031

		TimeSpan elapsed = Stopwatch.GetElapsedTime(begin);
		SqlWorkbenchSnapshot? ended = null;

		lock (_gate)
		{
			_operation = null;

			// The connection was lost while the statement ran: the statement did not end because the person asked, and the person must be told why, and that the server may
			// have carried it out.
			if (_snapshot.State is SqlWorkbenchState.Lost && outcome is SqlRunOutcome.Canceled)
			{
				failure = DatabaseFailureDescription.DescribeLostDuringStatement(_lostDetail);
				outcome = SqlRunOutcome.Failed;
			}

			SqlRun run = new(number, outcome, result, failure, null, elapsed);

			if (Volatile.Read(ref _disposed) is 0)
			{
				ended = Change(snapshot => snapshot with
				{
					State = snapshot.State is SqlWorkbenchState.Running or SqlWorkbenchState.Canceling ? SqlWorkbenchState.Ready : snapshot.State,
					LastRun = run,
				});
			}

			operation.Dispose();
		}

		SqlRun finished = ended?.LastRun ?? new SqlRun(number, outcome, result, failure, null, elapsed);

		SqlWorkbenchLog.RunFinished(_logger, number, outcome, result?.ResultSets.Count ?? 0, (long)elapsed.TotalMilliseconds);
		Raise(ended);

		return finished;
	}

	/// <summary>
	/// Asks the statement that runs to stop, or the connection that is being made to give up. Returns at once: the call that runs the statement or makes the connection returns
	/// when it has stopped. Does nothing in any other state.
	/// </summary>
	public void Cancel()
	{
		CancellationTokenSource? operation = null;
		SqlWorkbenchSnapshot? canceling = null;
		SqlWorkbenchState state;

		lock (_gate)
		{
			state = _snapshot.State;

			switch (state)
			{
				case SqlWorkbenchState.Running:
					operation = _operation;
					canceling = Change(snapshot => snapshot with { State = SqlWorkbenchState.Canceling });
					break;

				case SqlWorkbenchState.Connecting:
					operation = _operation;
					break;

				default:
					return;
			}
		}

		SqlWorkbenchLog.CancelRequested(_logger, state);
		Raise(canceling);
		TryCancel(operation);
	}

	/// <summary>
	/// Stops what runs, closes the connection (a statement that runs is stopped on the server first) and ends the window's logic. Nothing is raised afterwards, and every call
	/// that is made afterwards is refused or does nothing. Calling it twice is fine.
	/// </summary>
	public async ValueTask DisposeAsync()
	{
		IDatabaseConnection? connection;
		CancellationTokenSource? operation;

		lock (_gate)
		{
			if (Interlocked.Exchange(ref _disposed, 1) is 1)
				return;

			connection = _connection;
			_connection = null;
			operation = _operation;
			_snapshot = _snapshot with { Revision = ++_revision, State = SqlWorkbenchState.Disposed };
		}

		TryCancel(operation);

		if (connection is not null)
		{
			connection.Lost -= OnLost;

			await CloseAsync(connection).ConfigureAwait(false);
		}
	}

	private SqlRun Reject(SqlRejection reason)
	{
		SqlWorkbenchLog.RunRejected(_logger, reason);

		return new SqlRun(0, SqlRunOutcome.Rejected, null, null, reason, TimeSpan.Zero);
	}

	/// <summary>Replaces the snapshot with the changed one, a revision later. Called with the lock held; the caller raises the event after it let go.</summary>
	private SqlWorkbenchSnapshot Change(Func<SqlWorkbenchSnapshot, SqlWorkbenchSnapshot> change)
	{
		_snapshot = change(_snapshot) with { Revision = ++_revision };

		return _snapshot;
	}

	private void OnLost(object? sender, DatabaseConnectionLostEventArgs e)
	{
		CancellationTokenSource? operation = null;
		SqlWorkbenchSnapshot lost;

		lock (_gate)
		{
			if (Volatile.Read(ref _disposed) is 1 || !ReferenceEquals(sender, _connection))
				return;

			if (_snapshot.State is SqlWorkbenchState.Running or SqlWorkbenchState.Canceling)
				operation = _operation;

			_lostDetail = e.Message;
			lost = Change(snapshot => snapshot with { State = SqlWorkbenchState.Lost, ConnectionFailure = DatabaseFailureDescription.DescribeLost(e.Message) });
		}

		Raise(lost);

		// A statement that runs on a connection that is gone ends by itself at some point; asking it to stop makes that now.
		TryCancel(operation);
	}

	private void Raise(SqlWorkbenchSnapshot? snapshot)
	{
		EventHandler<SqlWorkbenchChangedEventArgs>? handlers = Changed;

		if (snapshot is null || handlers is null || Volatile.Read(ref _disposed) is 1)
			return;

		SqlWorkbenchChangedEventArgs args = new(snapshot);

		// Each handler on its own: one that throws (a window that is gone) does not keep the others from being told.
		foreach (EventHandler<SqlWorkbenchChangedEventArgs> handler in handlers.GetInvocationList())
		{
			try
			{
				handler(this, args);
			}
#pragma warning disable CA1031 // A handler of the window that fails must not stop the logic: it is logged by its type.
			catch (Exception ex)
			{
				SqlWorkbenchLog.Unexpected(_logger, "A handler of the changed event", ex.GetType());
			}
#pragma warning restore CA1031
		}
	}

	private async Task CloseAsync(IDatabaseConnection connection)
	{
		try
		{
			await connection.DisposeAsync().ConfigureAwait(false);
		}
#pragma warning disable CA1031 // Closing is the end of the connection: what went wrong is logged by its type and costs nothing else.
		catch (Exception ex)
		{
			SqlWorkbenchLog.Unexpected(_logger, "Closing the connection", ex.GetType());
		}
#pragma warning restore CA1031
	}

	private static void TryCancel(CancellationTokenSource? source)
	{
		try
		{
			source?.Cancel();
		}
		catch (ObjectDisposedException)
		{
			// The operation ended and disposed its source between the moment it was taken and now.
		}
	}
}
