// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases.Tests;

/// <summary>A host profile with one PostgreSQL endpoint, for tests that connect to nothing.</summary>
internal static class SqlTestHosts
{
	public const string ProfileName = "reports-db";

	public static (HostProfile Profile, PostgreSqlEndpoint Endpoint) Make(HostEnvironment environment = HostEnvironment.Development, string name = ProfileName)
	{
		PostgreSqlEndpoint endpoint = new()
		{
			Id = Guid.NewGuid(),
			Name = "main",
			Host = "db.example.test",
			UserName = "app",
			Database = "reports",
		};

		HostProfile profile = new()
		{
			Id = Guid.NewGuid(),
			Name = name,
			Address = "db.example.test",
			Environment = environment,
			Endpoints = [endpoint],
		};

		return (profile, endpoint);
	}
}

/// <summary>Results as the PostgreSQL library returns them, made by hand.</summary>
internal static class SqlTestResults
{
	public static QueryExecutionResult Empty()
		=> new([], false, TimeSpan.Zero);

	/// <summary>A result of one result set; a row is its cells, <see langword="null"/> for SQL NULL.</summary>
	public static QueryExecutionResult Table(string[] columns, params string?[][] rows)
		=> new([Set(columns, rows)], false, TimeSpan.FromMilliseconds(5));

	public static QueryResultSet Set(string[] columns, params string?[][] rows)
		=> new()
		{
			Columns = [.. columns.Select(static name => new QueryColumn(name, "text"))],
			Rows = [.. rows.Select(static row => (IReadOnlyList<QueryCell>)[.. row.Select(static text => new QueryCell(text, false))])],
		};
}

/// <summary>A connection that does what a test says, and is lost when a test says so.</summary>
internal sealed class FakeDatabaseConnection(DatabaseTarget target, bool allowsWrites) : IDatabaseConnection
{
	private readonly object _gate = new();
	private readonly List<string> _statements = [];
	private readonly List<QueryLimits?> _limits = [];
	private readonly List<EventHandler<DatabaseConnectionLostEventArgs>> _everSubscribed = [];
	private EventHandler<DatabaseConnectionLostEventArgs>? _lost;
	private int _disposals;
	private int _transaction;
	private int _broken;

	public DatabaseTarget Target { get; } = target;

	public bool AllowsWrites { get; } = allowsWrites;

	/// <summary>What the catalog of this connection answers; by default it is empty and answers at once.</summary>
	public FakeCatalog Catalog { get; } = new();

	/// <summary>What the pages of tables of this connection answer; by default there are no tables.</summary>
	public FakeTableReader Tables { get; } = new();

	/// <summary>What the exports of this connection read; by default there are no columns and no rows.</summary>
	public FakeExporter Exports { get; } = new();

	public PostgreSqlServerInfo Server { get; } = new("PostgreSQL 17.0 (synthetic)", "TLSv1.3", "TLS_AES_256_GCM_SHA384");

	/// <summary>What the connection says about its transaction; a test sets it, as the real connection would after a statement.</summary>
	public PostgreSqlTransactionState TransactionState
	{
		get => (PostgreSqlTransactionState)Volatile.Read(ref _transaction);
		set => Volatile.Write(ref _transaction, (int)value);
	}

	/// <summary>Whether the connection says that its server connection was lost; a test sets it.</summary>
	public bool IsBroken
	{
		get => Volatile.Read(ref _broken) is not 0;
		set => Volatile.Write(ref _broken, value ? 1 : 0);
	}

	public event EventHandler<DatabaseConnectionLostEventArgs>? Lost
	{
		add
		{
			lock (_gate)
			{
				_lost += value;

				if (value is not null)
					_everSubscribed.Add(value);
			}
		}
		remove
		{
			lock (_gate)
				_lost -= value;
		}
	}

	/// <summary>How many handlers listen for the loss now.</summary>
	public int LostSubscribers
	{
		get
		{
			lock (_gate)
				return _lost?.GetInvocationList().Length ?? 0;
		}
	}

	/// <summary>What a statement does. By default it returns at once with no result set.</summary>
	public Func<string, QueryLimits?, CancellationToken, Task<QueryExecutionResult>> OnExecute { get; set; } = static (_, _, _) => Task.FromResult(SqlTestResults.Empty());

	/// <summary>What closing does. May throw.</summary>
	public Func<ValueTask> OnDispose { get; set; } = static () => ValueTask.CompletedTask;

	public IReadOnlyList<string> Statements
	{
		get
		{
			lock (_gate)
				return _statements.ToArray();
		}
	}

	public IReadOnlyList<QueryLimits?> Limits
	{
		get
		{
			lock (_gate)
				return _limits.ToArray();
		}
	}

	public int Disposals
		=> Volatile.Read(ref _disposals);

	public Task<QueryExecutionResult> ExecuteAsync(string sql, QueryLimits? limits = null, CancellationToken cancellationToken = default)
	{
		lock (_gate)
		{
			_statements.Add(sql);
			_limits.Add(limits);
		}

		return OnExecute(sql, limits, cancellationToken);
	}

	public Task<PostgreSqlCatalogPage<PostgreSqlSchemaInfo>> ListSchemasAsync(CancellationToken cancellationToken = default)
		=> Catalog.ListSchemasAsync(cancellationToken);

	public Task<PostgreSqlCatalogPage<PostgreSqlRelationInfo>> ListRelationsAsync(string schema, string? nameContains = null, CancellationToken cancellationToken = default)
		=> Catalog.ListRelationsAsync(schema, nameContains, cancellationToken);

	public Task<PostgreSqlRelationDetails?> DescribeRelationAsync(string schema, string relation, CancellationToken cancellationToken = default)
		=> Catalog.DescribeRelationAsync(schema, relation, cancellationToken);

	public Task<PostgreSqlTablePage?> ReadTablePageAsync(string schema, string relation, long offset, int pageSize, CancellationToken cancellationToken = default)
		=> Tables.ReadTablePageAsync(schema, relation, offset, pageSize, cancellationToken);

	public Task<bool> StreamTableAsync(string schema, string relation, Func<IPostgreSqlRowCursor, CancellationToken, Task> consume, PostgreSqlStreamOptions? options = null, CancellationToken cancellationToken = default)
		=> Exports.StreamTableAsync(schema, relation, consume, options, cancellationToken);

	public Task StreamStatementAsync(string sql, Func<IPostgreSqlRowCursor, CancellationToken, Task> consume, PostgreSqlStreamOptions? options = null, CancellationToken cancellationToken = default)
		=> Exports.StreamStatementAsync(sql, consume, options, cancellationToken);

	public ValueTask DisposeAsync()
	{
		_ = Interlocked.Increment(ref _disposals);

		return OnDispose();
	}

	public void RaiseLost(string message)
	{
		EventHandler<DatabaseConnectionLostEventArgs>? handlers;

		lock (_gate)
			handlers = _lost;

		handlers?.Invoke(this, new DatabaseConnectionLostEventArgs(message));
	}

	/// <summary>
	/// Tells the loss to every handler that ever listened, also to those that have stopped since: a loss that was already on its way to a handler when the handler stopped
	/// listening arrives like this.
	/// </summary>
	public void RaiseLostToEveryoneWhoEverListened(string message)
	{
		EventHandler<DatabaseConnectionLostEventArgs>[] handlers;

		lock (_gate)
			handlers = [.. _everSubscribed];

		DatabaseConnectionLostEventArgs args = new(message);

		foreach (EventHandler<DatabaseConnectionLostEventArgs> handler in handlers)
			handler(this, args);
	}
}

/// <summary>Opens fake connections, or does what a test says instead.</summary>
internal sealed class FakeDatabaseConnector : IDatabaseConnector
{
	private readonly object _gate = new();
	private readonly List<FakeDatabaseConnection> _connections = [];
	private readonly List<DatabaseConnectOptions?> _options = [];
	private int _calls;

	/// <summary>What connecting does. By default it returns a new connection at once.</summary>
	public Func<HostProfile, PostgreSqlEndpoint, DatabaseConnectOptions?, CancellationToken, Task<IDatabaseConnection>>? OnConnect { get; set; }

	public int Calls
		=> Volatile.Read(ref _calls);

	public IReadOnlyList<FakeDatabaseConnection> Connections
	{
		get
		{
			lock (_gate)
				return _connections.ToArray();
		}
	}

	public IReadOnlyList<DatabaseConnectOptions?> Options
	{
		get
		{
			lock (_gate)
				return _options.ToArray();
		}
	}

	public Task<IDatabaseConnection> ConnectPostgreSqlAsync(HostProfile profile, PostgreSqlEndpoint endpoint, DatabaseConnectOptions? options = null, CancellationToken cancellationToken = default)
	{
		_ = Interlocked.Increment(ref _calls);

		lock (_gate)
			_options.Add(options);

		return OnConnect is { } custom
			? custom(profile, endpoint, options, cancellationToken)
			: Task.FromResult<IDatabaseConnection>(Make(profile, endpoint, options));
	}

	/// <summary>A connection as the real connector would describe it, kept in <see cref="Connections"/>.</summary>
	public FakeDatabaseConnection Make(HostProfile profile, PostgreSqlEndpoint endpoint, DatabaseConnectOptions? options)
	{
		FakeDatabaseConnection connection = new(
			new DatabaseTarget(profile.Name, endpoint.Name, profile.Environment, endpoint.Host ?? string.Empty, endpoint.Port, endpoint.Database, endpoint.UserName ?? string.Empty, SshHost: null),
			options?.AllowWrites ?? false);

		lock (_gate)
			_connections.Add(connection);

		return connection;
	}
}

/// <summary>Waits for what another thread is to do, without sleeping for longer than needed.</summary>
internal static class Until
{
	public static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

	public static readonly TimeSpan Absence = TimeSpan.FromMilliseconds(250);

	public static async Task Async(Func<bool> condition, string what, CancellationToken cancellationToken)
	{
		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

		timeout.CancelAfter(Patience);

		try
		{
			while (!condition())
				await Task.Delay(10, timeout.Token).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
		{
			Assert.Fail($"Waited for {what} for {Patience.TotalSeconds:0} seconds.");
		}
	}
}

/// <summary>A SQL window's logic with a fake connector, and everything it announced.</summary>
internal sealed class WorkbenchHarness : IAsyncDisposable
{
	private readonly object _gate = new();
	private readonly List<SqlWorkbenchSnapshot> _events = [];

	public WorkbenchHarness(HostEnvironment environment = HostEnvironment.Development, SqlWorkbenchOptions? options = null)
	{
		(Profile, Endpoint) = SqlTestHosts.Make(environment);
		Workbench = new SqlWorkbench(Connector, Profile, Endpoint, options, Logger);
		Workbench.Changed += (_, e) =>
		{
			lock (_gate)
				_events.Add(e.Snapshot);
		};
	}

	public HostProfile Profile { get; }

	public PostgreSqlEndpoint Endpoint { get; }

	public FakeDatabaseConnector Connector { get; } = new();

	public CapturingLogger Logger { get; } = new();

	public SqlWorkbench Workbench { get; }

	public IReadOnlyList<SqlWorkbenchSnapshot> Events
	{
		get
		{
			lock (_gate)
				return _events.ToArray();
		}
	}

	public IReadOnlyList<SqlWorkbenchState> States
		=> [.. Events.Select(static snapshot => snapshot.State)];

	/// <summary>Connects, requires that it worked, and returns the connection that the connector made.</summary>
	public async Task<FakeDatabaseConnection> ReadyAsync(SqlWriteConsent? consent = null, CancellationToken cancellationToken = default)
	{
		Assert.AreEqual(SqlConnectOutcome.Connected, await Workbench.ConnectAsync(consent, cancellationToken));

		return Connector.Connections[^1];
	}

	public ValueTask DisposeAsync()
		=> Workbench.DisposeAsync();
}
