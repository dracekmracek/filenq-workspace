// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases;

/// <summary>
/// An open connection to a database, as a window uses it. The seam lets the logic of a SQL window be tested with connections that fail, hang and are lost exactly when a
/// test says so, which a real server does only by timing.
/// </summary>
public interface IDatabaseConnection : IDatabaseCatalog, IDatabaseTableReader, IDatabaseExporter, IAsyncDisposable
{
	/// <summary>What the connection is to, for a window to show.</summary>
	DatabaseTarget Target { get; }

	/// <summary>Whether the connections of the session may change data.</summary>
	bool AllowsWrites { get; }

	/// <summary>What the server said about itself when the connection was made.</summary>
	PostgreSqlServerInfo Server { get; }

	/// <summary>Where the transaction of a connection with a session of its own stands; always <see cref="PostgreSqlTransactionState.Idle"/> otherwise. See <see cref="PostgreSqlSession.TransactionState"/>.</summary>
	PostgreSqlTransactionState TransactionState { get; }

	/// <summary>Whether the server connection of the session was lost, and with it any open transaction. See <see cref="PostgreSqlSession.IsBroken"/>.</summary>
	bool IsBroken { get; }

	/// <summary>Raised at most once, when the SSH connection that carries this one is lost; see <see cref="DatabaseConnection.Lost"/>.</summary>
	event EventHandler<DatabaseConnectionLostEventArgs>? Lost;

	/// <summary>Runs SQL within <paramref name="limits"/>; see <see cref="PostgreSqlSession.ExecuteAsync"/> for what the call does and throws.</summary>
	Task<QueryExecutionResult> ExecuteAsync(string sql, QueryLimits? limits = null, CancellationToken cancellationToken = default);
}

/// <summary>Opens connections to the PostgreSQL endpoints of host profiles; <see cref="DatabaseConnector"/> is the one that does it for real.</summary>
public interface IDatabaseConnector
{
	/// <summary>Opens a connection. The caller owns it and disposes it; see <see cref="DatabaseConnector.ConnectPostgreSqlAsync"/> for what it throws.</summary>
	Task<IDatabaseConnection> ConnectPostgreSqlAsync(HostProfile profile, PostgreSqlEndpoint endpoint, DatabaseConnectOptions? options = null, CancellationToken cancellationToken = default);
}
