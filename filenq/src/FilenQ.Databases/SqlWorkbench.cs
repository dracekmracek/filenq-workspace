// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using FilenQ.Databases.Export;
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

	/// <summary>A transaction is open and <see cref="SqlWorkbench.BeginAsync"/> was asked: a transaction does not nest.</summary>
	AlreadyInTransaction,

	/// <summary>No transaction is open and a commit or a rollback was asked: there is nothing to keep or to take back.</summary>
	NoTransaction,

	/// <summary>The transaction failed and a commit was asked: the server would roll it back and report it in the words of a commit, which would mislead. A rollback ends it.</summary>
	TransactionFailed,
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
/// <param name="IsTransactionControl">It was made by <see cref="SqlWorkbench.BeginAsync"/>, <see cref="SqlWorkbench.CommitAsync"/> or <see cref="SqlWorkbench.RollbackAsync"/>, not typed by the person: what the window shows of the last statement that returned rows is not replaced by it.</param>
public sealed record SqlRun(long Number, SqlRunOutcome Outcome, QueryExecutionResult? Result, DatabaseFailureDescription? Failure, SqlRejection? Rejection, TimeSpan Elapsed, bool IsTransactionControl = false);

/// <summary>Everything a window needs to draw itself, as one immutable value.</summary>
/// <param name="Revision">Grows with every change. Changes are announced from whichever thread made them, so two announcements can arrive in the wrong order; the one with the higher revision is the newer.</param>
/// <param name="State">Where the window stands.</param>
/// <param name="Target">What the connection is to; <see langword="null"/> until one was made, and kept after it was lost.</param>
/// <param name="Server">What the server said about itself; <see langword="null"/> until connected.</param>
/// <param name="AllowsWrites">Whether the connection can change data.</param>
/// <param name="ConnectionFailure">Why the last attempt to connect failed, or why the connection was lost; <see langword="null"/> otherwise.</param>
/// <param name="LastRun">The statement that ended last; <see langword="null"/> before the first.</param>
/// <param name="Transaction">Where the transaction of the connection stands after the last statement: open, failed, or none. A connection that is gone has none.</param>
public sealed record SqlWorkbenchSnapshot(
	long Revision,
	SqlWorkbenchState State,
	DatabaseTarget? Target,
	PostgreSqlServerInfo? Server,
	bool AllowsWrites,
	DatabaseFailureDescription? ConnectionFailure,
	SqlRun? LastRun,
	PostgreSqlTransactionState Transaction = PostgreSqlTransactionState.Idle)
{
	/// <summary>
	/// A connection can be made (again): none is being made, nothing runs, and the window is not disposed. Not while a transaction is open: a new connection would end it, and
	/// what it did would be lost; <see cref="CanRollback"/> says when it can be ended.
	/// </summary>
	public bool CanConnect => State is SqlWorkbenchState.Disconnected or SqlWorkbenchState.Lost || (State is SqlWorkbenchState.Ready && Transaction is PostgreSqlTransactionState.Idle);

	/// <summary>A statement can be run.</summary>
	public bool CanRun => State is SqlWorkbenchState.Ready;

	/// <summary>A transaction can be opened: the window is ready and none is open.</summary>
	public bool CanBegin => State is SqlWorkbenchState.Ready && Transaction is PostgreSqlTransactionState.Idle;

	/// <summary>An open transaction can be committed: the window is ready and the transaction has not failed.</summary>
	public bool CanCommit => State is SqlWorkbenchState.Ready && Transaction is PostgreSqlTransactionState.InTransaction;

	/// <summary>An open transaction can be rolled back, whether it failed or not: the window is ready and a transaction is open.</summary>
	public bool CanRollback => State is SqlWorkbenchState.Ready && Transaction is not PostgreSqlTransactionState.Idle;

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

	/// <summary>
	/// How many connections the session may keep. At least two: the window's own session holds one for as long as it is connected, and what runs beside it (the cancel request of
	/// a statement that runs, and the reading of the objects of the database for the object explorer) needs another. An export holds one for as long as it runs, so with two the lists
	/// and pages of the objects wait for it; the default has a third for them.
	/// </summary>
	public int MaxConnections { get; init; } = DatabaseConnectOptions.DefaultMaxConnections;
}

/// <summary>
/// The logic of a SQL window for one PostgreSQL endpoint of a host profile, with nothing of the window in it: it connects, runs one statement at a time, cancels, keeps a
/// transaction open from one statement to the next (<see cref="BeginAsync"/>, <see cref="CommitAsync"/>, <see cref="RollbackAsync"/>), notices that the connection or the SSH server
/// that carries it is gone, and keeps all of it in one immutable <see cref="SqlWorkbenchSnapshot"/> that a window draws. The window asks and listens; it never has to work out
/// whether a button may be pressed, because the snapshot says.
/// </summary>
/// <remarks>
/// Every call is safe from any thread. Nothing here throws for what the server, the network or the person did: a failure is a value (<see cref="SqlConnectOutcome"/>,
/// <see cref="SqlRun"/>) with words that are safe to show, and what it was is logged by its type. The calls throw only for misuse of the API (a consent for another host,
/// a connection asked for while one is being made). <see cref="Changed"/> is raised on the thread that made the change, outside the internal lock: a handler that touches a
/// window moves to the window's thread first. Nothing is raised after <see cref="DisposeAsync"/>.
/// </remarks>
public sealed class SqlWorkbench : IAsyncDisposable
{
	/// <summary>What a person is told about a lost connection when it said nothing of its own.</summary>
	private const string DefaultLostDetail = "The connection to the database was lost.";

	private readonly IDatabaseConnector _connector;
	private readonly HostProfile _profile;
	private readonly PostgreSqlEndpoint _endpoint;
	private readonly SqlWorkbenchOptions _options;
	private readonly ILogger _logger;
	private readonly object _gate = new();

	/// <summary>Serializes what is told to the object explorer and the table viewer, so that they follow the connections in the order in which they came; see <see cref="FollowWithPanes"/>.</summary>
	private readonly object _explorerGate = new();

	private SqlWorkbenchSnapshot _snapshot = new(0, SqlWorkbenchState.Disconnected, null, null, false, null, null);
	private IDatabaseConnection? _connection;

	/// <summary>The token source of what is going on: the connection being made, or the statement that runs.</summary>
	private CancellationTokenSource? _operation;

	/// <summary>What the connection said about its loss; kept for the statement that was running when it came.</summary>
	private string _lostDetail = string.Empty;

	/// <summary>Whether a transaction was open when the connection was lost; kept for the same statement.</summary>
	private bool _lostHadTransaction;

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
		ArgumentOutOfRangeException.ThrowIfLessThan(_options.MaxConnections, 2);

		Explorer = new ObjectExplorer(_logger);
		Tables = new TableViewer(_logger);
		Exports = new DataExporter(_logger);
	}

	/// <summary>The name of the host profile.</summary>
	public string ProfileName => _profile.Name;

	/// <summary>How the host profile is marked; a production host is visibly distinguished.</summary>
	public HostEnvironment Environment => _profile.Environment;

	/// <summary>
	/// The objects of the database, for a tree beside the editor. It reads the catalog on connections of the pool, beside the window's own connection and its transaction, and is attached to
	/// the connection of the window whenever there is one that can be used: the schemas are read when the window becomes ready, and the explorer is emptied when the connection is lost, is
	/// replaced or ends. What the person opened in it is kept for the next connection. The window ends it with itself.
	/// </summary>
	public ObjectExplorer Explorer { get; }

	/// <summary>
	/// One table or view of the database, read a page at a time, for a pane beside the tree. It is attached and detached with the explorer, on the same terms: it reads on connections of the
	/// pool, beside the window's own connection and its transaction, shows only what is committed, forgets what it read when the connection is lost, and reads the same page again for the
	/// next connection. The window ends it with itself.
	/// </summary>
	public TableViewer Tables { get; }

	/// <summary>
	/// The export of the rows of a table, or of the result of one statement, to a CSV file. It is attached and detached with the explorer, on the same terms, and reads on a connection of the pool,
	/// beside the window's own connection and its transaction, so it never sees what a transaction of the window has not committed: an export that is to hold what the window's transaction did must
	/// wait for the commit. One export runs at a time, and one that is running when the connection is lost, replaced or ended is stopped, and keeps no file. The window ends it with itself.
	/// </summary>
	public DataExporter Exports { get; }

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

			if (_snapshot.Transaction is not PostgreSqlTransactionState.Idle)
				throw new InvalidOperationException("A connection cannot be made while a transaction is open: commit it or roll it back first.");

			previous = _connection;
			_connection = null;
			operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			_operation = operation;
			connecting = Change(snapshot => snapshot with { State = SqlWorkbenchState.Connecting, Target = null, Server = null, AllowsWrites = false, ConnectionFailure = null, Transaction = PostgreSqlTransactionState.Idle });
		}

		Raise(connecting);
		FollowWithPanes();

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

				// A person's window is one session: its transaction, its settings and its temporary tables last from one statement to the next.
				DedicatedConnection = true,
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
					Transaction = connected.TransactionState,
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
		FollowWithPanes();

		return outcome;
	}

	/// <summary>
	/// Runs SQL on the connection, one request at a time. What the server returns is kept within <see cref="SqlWorkbenchOptions.Limits"/>. Never throws for what the statement or the
	/// server did: the result says whether it succeeded, failed, was canceled, or was not sent. The connection is the person's own for as long as it lasts, so a transaction that
	/// one statement opens is open for the next (<see cref="SqlWorkbenchSnapshot.Transaction"/>), and a statement that fails inside it undoes only itself.
	/// </summary>
	/// <param name="sql">The text; several statements are one request, and their result sets come in order.</param>
	/// <param name="cancellationToken">Stops the statement on the server; the same as <see cref="Cancel"/>.</param>
	public async Task<SqlRun> RunAsync(string sql, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(sql);

		return await RunCoreAsync(sql, isTransactionControl: false, null, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>Opens a transaction: what is run from now on is kept only when <see cref="CommitAsync"/> says so. Not sent when one is open already (<see cref="SqlRejection.AlreadyInTransaction"/>).</summary>
	/// <param name="cancellationToken">Stops the statement; the same as <see cref="Cancel"/>.</param>
	public Task<SqlRun> BeginAsync(CancellationToken cancellationToken = default)
		=> RunCoreAsync("BEGIN", isTransactionControl: true, static snapshot => snapshot.Transaction is PostgreSqlTransactionState.Idle ? null : SqlRejection.AlreadyInTransaction, cancellationToken);

	/// <summary>
	/// Keeps what the open transaction did. Not sent when none is open (<see cref="SqlRejection.NoTransaction"/>), nor when it failed (<see cref="SqlRejection.TransactionFailed"/>): the server
	/// would roll a failed transaction back and report it in the words of a commit.
	/// </summary>
	/// <param name="cancellationToken">Stops the statement; the same as <see cref="Cancel"/>.</param>
	public Task<SqlRun> CommitAsync(CancellationToken cancellationToken = default)
		=> RunCoreAsync(
			"COMMIT",
			isTransactionControl: true,
			static snapshot => snapshot.Transaction switch
			{
				PostgreSqlTransactionState.InTransaction => null,
				PostgreSqlTransactionState.InFailedTransaction => SqlRejection.TransactionFailed,
				_ => SqlRejection.NoTransaction,
			},
			cancellationToken);

	/// <summary>Takes back everything the open transaction did, a failed one included. Not sent when none is open (<see cref="SqlRejection.NoTransaction"/>).</summary>
	/// <param name="cancellationToken">Stops the statement; the same as <see cref="Cancel"/>.</param>
	public Task<SqlRun> RollbackAsync(CancellationToken cancellationToken = default)
		=> RunCoreAsync("ROLLBACK", isTransactionControl: true, static snapshot => snapshot.Transaction is PostgreSqlTransactionState.Idle ? SqlRejection.NoTransaction : null, cancellationToken);

	/// <param name="sql">What to run.</param>
	/// <param name="isTransactionControl">The statement is a begin, a commit or a rollback that the window made (<see cref="SqlRun.IsTransactionControl"/>).</param>
	/// <param name="precondition">Asked with the lock held, after the window is known to be ready; the reason why the statement may not be sent, or <see langword="null"/>.</param>
	/// <param name="cancellationToken">Stops the statement on the server.</param>
	private async Task<SqlRun> RunCoreAsync(string sql, bool isTransactionControl, Func<SqlWorkbenchSnapshot, SqlRejection?>? precondition, CancellationToken cancellationToken)
	{
		IDatabaseConnection connection;
		CancellationTokenSource operation;
		SqlWorkbenchSnapshot started;
		long number;
		bool writable;
		PostgreSqlTransactionState before;

		lock (_gate)
		{
			if (_snapshot.State is not SqlWorkbenchState.Ready || _connection is null)
				return Reject(SqlRejection.NotReady);

			if (precondition?.Invoke(_snapshot) is { } refused)
				return Reject(refused);

			if (string.IsNullOrWhiteSpace(sql))
				return Reject(SqlRejection.NothingToRun);

			if (sql.Length > _options.MaxStatementChars)
				return Reject(SqlRejection.TooLong);

			number = ++_runNumber;
			connection = _connection;
			writable = _snapshot.AllowsWrites;
			before = _snapshot.Transaction;
			operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			_operation = operation;
			started = Change(snapshot => snapshot with { State = SqlWorkbenchState.Running });
		}

		SqlWorkbenchLog.RunStarted(_logger, number, sql.Length, writable);
		Raise(started);

		long begin = Stopwatch.GetTimestamp();
		QueryExecutionResult? result = null;
		DatabaseFailureDescription? failure = null;
		string? lostDetail = null;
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

			if (ex is PostgreSqlException { Reason: PostgreSqlFailureReason.ConnectionLost } lost)
				lostDetail = lost.Message;
			else if (ex is not PostgreSqlException)
				SqlWorkbenchLog.Unexpected(_logger, "Running a statement", ex.GetType());
		}
#pragma warning restore CA1031

		TimeSpan elapsed = Stopwatch.GetElapsedTime(begin);

		// Asked after the statement ended and before the lock: where the transaction stands, and whether the server connection is still there, are the connection's to say.
		PostgreSqlTransactionState transaction = connection.TransactionState;
		bool broken = connection.IsBroken;
		SqlWorkbenchSnapshot? ended = null;
		bool becameLost = false;

		lock (_gate)
		{
			_operation = null;

			// The connection of the session was lost while the statement ran, or just after it: the window cannot be used before it is connected again, the open transaction is
			// gone, and a statement that did not end because the person asked must be told so, and that the server may have carried it out.
			becameLost = broken && _snapshot.State is SqlWorkbenchState.Running or SqlWorkbenchState.Canceling;

			if (becameLost)
			{
				_lostDetail = lostDetail ?? DefaultLostDetail;
				_lostHadTransaction = before is not PostgreSqlTransactionState.Idle;

				if (outcome is not SqlRunOutcome.Succeeded)
				{
					failure = DatabaseFailureDescription.DescribeLostDuringStatement(_lostDetail, _lostHadTransaction);
					outcome = SqlRunOutcome.Failed;
				}
			}
			else if (_snapshot.State is SqlWorkbenchState.Lost && outcome is SqlRunOutcome.Canceled)
			{
				// The SSH connection that carries the database connection went away while the statement ran.
				failure = DatabaseFailureDescription.DescribeLostDuringStatement(_lostDetail, _lostHadTransaction);
				outcome = SqlRunOutcome.Failed;
			}

			SqlRun run = new(number, outcome, result, failure, null, elapsed, isTransactionControl);

			if (Volatile.Read(ref _disposed) is 0)
			{
				ended = Change(snapshot => snapshot with
				{
					State = becameLost
						? SqlWorkbenchState.Lost
						: snapshot.State is SqlWorkbenchState.Running or SqlWorkbenchState.Canceling ? SqlWorkbenchState.Ready : snapshot.State,
					LastRun = run,
					ConnectionFailure = becameLost ? DatabaseFailureDescription.DescribeLost(_lostDetail, _lostHadTransaction) : snapshot.ConnectionFailure,

					// A connection that is gone has no transaction.
					Transaction = becameLost || snapshot.State is SqlWorkbenchState.Lost ? PostgreSqlTransactionState.Idle : transaction,
				});
			}

			operation.Dispose();
		}

		SqlRun finished = ended?.LastRun ?? new SqlRun(number, outcome, result, failure, null, elapsed, isTransactionControl);

		SqlWorkbenchLog.RunFinished(_logger, number, outcome, result?.ResultSets.Count ?? 0, (long)elapsed.TotalMilliseconds);

		if (ended is not null && ended.Transaction != before)
			SqlWorkbenchLog.TransactionChanged(_logger, ended.Transaction);

		Raise(ended);

		if (becameLost)
			FollowWithPanes();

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

		Explorer.Dispose();
		Tables.Dispose();
		Exports.Dispose();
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
			_lostHadTransaction = _snapshot.Transaction is not PostgreSqlTransactionState.Idle;

			// The transaction went with the connection: the server rolls it back, and the window must not offer to commit or roll back what is not there.
			lost = Change(snapshot => snapshot with
			{
				State = SqlWorkbenchState.Lost,
				ConnectionFailure = DatabaseFailureDescription.DescribeLost(e.Message, _lostHadTransaction),
				Transaction = PostgreSqlTransactionState.Idle,
			});
		}

		Raise(lost);
		FollowWithPanes();

		// A statement that runs on a connection that is gone ends by itself at some point; asking it to stop makes that now.
		TryCancel(operation);
	}

	/// <summary>
	/// Makes the object explorer, the table viewer and the exporter follow the connection of the window: attached to it while it can be used, detached when there is none, when it was lost or when the
	/// window ended. It asks what the connection is now instead of trusting the order in which the changes arrived, so a loss that comes between the announcement that the window is ready
	/// and this call is not undone by it, and a connect that finished late cannot attach what a newer one has replaced. The panes are told with their own locks held, which nothing else
	/// takes, and never with the window's: their handlers run here, as the window's do.
	/// </summary>
	private void FollowWithPanes()
	{
		lock (_explorerGate)
		{
			IDatabaseConnection? current;

			lock (_gate)
				current = _snapshot.State is SqlWorkbenchState.Ready or SqlWorkbenchState.Running or SqlWorkbenchState.Canceling ? _connection : null;

			if (current is null)
			{
				Explorer.Detach();
				Tables.Detach();
				Exports.Detach();
			}
			else
			{
				_ = Explorer.AttachAsync(current);
				_ = Tables.AttachAsync(current);
				Exports.Attach(current);
			}
		}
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
