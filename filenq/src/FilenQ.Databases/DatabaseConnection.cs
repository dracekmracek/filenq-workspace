// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.Ssh;
using FilenQ.Sql.PostgreSql;
using Microsoft.Extensions.Logging;

namespace FilenQ.Databases;

/// <summary>The connection was lost for good: the SSH server that carried it went away. A new connection is the only way on.</summary>
public sealed class DatabaseConnectionLostEventArgs(string message) : EventArgs
{
	/// <summary>What happened, in words that are safe to show.</summary>
	public string Message { get; } = message;
}

/// <summary>
/// An open connection to a PostgreSQL database: the session, which keeps up to <see cref="DatabaseConnectOptions.MaxConnections"/> connections to the server, and
/// the forward through an SSH server when there is one. The connection owns both and closes them together, the session first, so that a query that runs is stopped
/// on the server before the forward goes away.
/// </summary>
public sealed class DatabaseConnection : IDatabaseConnection
{
	private readonly PostgreSqlSession _session;
	private readonly SshTunnel? _tunnel;
	private readonly ILogger _logger;
	private int _disposed;
	private int _lostRaised;

	internal DatabaseConnection(DatabaseTarget target, bool allowsWrites, PostgreSqlServerInfo server, PostgreSqlSession session, SshTunnel? tunnel, ILogger logger)
	{
		Target = target;
		AllowsWrites = allowsWrites;
		Server = server;
		_session = session;
		_tunnel = tunnel;
		_logger = logger;

		if (tunnel is not null)
			tunnel.Faulted += OnTunnelFaulted;
	}

	public DatabaseTarget Target { get; }

	/// <summary>Whether the connections of this session may change data. Read-only otherwise (a convenience, not a security boundary).</summary>
	public bool AllowsWrites { get; }

	/// <summary>What the server said about itself when the connection was made: its version and the TLS that protects it.</summary>
	public PostgreSqlServerInfo Server { get; }

	/// <summary>Where the transaction of this connection stands, as far as the session knows after the last statement; see <see cref="PostgreSqlSession.TransactionState"/>.</summary>
	public PostgreSqlTransactionState TransactionState => _session.TransactionState;

	/// <summary>Whether the server connection of the session was lost, and with it any open transaction; see <see cref="PostgreSqlSession.IsBroken"/>.</summary>
	public bool IsBroken => _session.IsBroken;

	/// <summary>
	/// Raised at most once, when the SSH connection that carries this one is lost. It is raised on a thread of the SSH library; a handler that touches a window moves to
	/// the window's thread first. A direct connection never raises it: a lost server shows when the next query fails, and in <see cref="IsBroken"/>.
	/// </summary>
	public event EventHandler<DatabaseConnectionLostEventArgs>? Lost;

	/// <summary>Runs SQL within <paramref name="limits"/>; see <see cref="PostgreSqlSession.ExecuteAsync"/> for what the call does and throws.</summary>
	public Task<QueryExecutionResult> ExecuteAsync(string sql, QueryLimits? limits = null, CancellationToken cancellationToken = default)
		=> _session.ExecuteAsync(sql, limits, cancellationToken);

	/// <summary>The schemas of the database; see <see cref="PostgreSqlSession.ListSchemasAsync"/> for what the call does and throws.</summary>
	public Task<PostgreSqlCatalogPage<PostgreSqlSchemaInfo>> ListSchemasAsync(CancellationToken cancellationToken = default)
		=> _session.ListSchemasAsync(cancellationToken);

	/// <summary>The relations of a schema; see <see cref="PostgreSqlSession.ListRelationsAsync"/> for what the call does and throws.</summary>
	public Task<PostgreSqlCatalogPage<PostgreSqlRelationInfo>> ListRelationsAsync(string schema, string? nameContains = null, CancellationToken cancellationToken = default)
		=> _session.ListRelationsAsync(schema, nameContains, cancellationToken);

	/// <summary>What the catalog says about one relation; see <see cref="PostgreSqlSession.DescribeRelationAsync"/> for what the call does and throws.</summary>
	public Task<PostgreSqlRelationDetails?> DescribeRelationAsync(string schema, string relation, CancellationToken cancellationToken = default)
		=> _session.DescribeRelationAsync(schema, relation, cancellationToken);

	/// <summary>One page of the rows of a table or a view; see <see cref="PostgreSqlSession.ReadTablePageAsync"/> for what the call does and throws.</summary>
	public Task<PostgreSqlTablePage?> ReadTablePageAsync(string schema, string relation, long offset, int pageSize, CancellationToken cancellationToken = default)
		=> _session.ReadTablePageAsync(schema, relation, offset, pageSize, cancellationToken);

	/// <summary>Every row of a table or a view, as it arrives; see <see cref="PostgreSqlSession.StreamTableAsync"/> for what the call does and throws.</summary>
	public Task<bool> StreamTableAsync(string schema, string relation, Func<IPostgreSqlRowCursor, CancellationToken, Task> consume, PostgreSqlStreamOptions? options = null, CancellationToken cancellationToken = default)
		=> _session.StreamTableAsync(schema, relation, consume, options, cancellationToken);

	/// <summary>Every row of the result of one statement, as it arrives; see <see cref="PostgreSqlSession.StreamStatementAsync"/> for what the call does and throws.</summary>
	public Task StreamStatementAsync(string sql, Func<IPostgreSqlRowCursor, CancellationToken, Task> consume, PostgreSqlStreamOptions? options = null, CancellationToken cancellationToken = default)
		=> _session.StreamStatementAsync(sql, consume, options, cancellationToken);

	public async ValueTask DisposeAsync()
	{
		if (Interlocked.Exchange(ref _disposed, 1) is 1)
			return;

		if (_tunnel is not null)
			_tunnel.Faulted -= OnTunnelFaulted;

		try
		{
			// What runs is canceled on the server first; the forward must still be there for that.
			await _session.DisposeAsync().ConfigureAwait(false);
		}
		finally
		{
			if (_tunnel is not null)
				await _tunnel.DisposeAsync().ConfigureAwait(false);

			DatabaseLog.Closed(_logger, Target.Host, Target.Port, Target.Database);
		}
	}

	private void OnTunnelFaulted(object? sender, SshTunnelFaultedEventArgs e)
	{
		if (Volatile.Read(ref _disposed) is 1 || Interlocked.Exchange(ref _lostRaised, 1) is 1)
			return;

		DatabaseLog.TunnelLost(_logger, Target.Host, Target.Port);

		EventHandler<DatabaseConnectionLostEventArgs>? handlers = Lost;

		if (handlers is null)
			return;

		DatabaseConnectionLostEventArgs args = new($"The SSH connection to {Target.SshHost} that carried the database connection was lost.");

		// Each handler on its own: one that throws (a window that is gone) does not keep the others from being told.
		foreach (EventHandler<DatabaseConnectionLostEventArgs> handler in handlers.GetInvocationList())
		{
			try
			{
				handler(this, args);
			}
			catch (Exception ex) when (ex is not OutOfMemoryException)
			{
				DatabaseLog.LostHandlerFailed(_logger, Target.Host, Target.Port, ex.GetType());
			}
		}
	}
}
