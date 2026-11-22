// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Sql.PostgreSql;

/// <summary>
/// Where the transaction of a session that keeps one connection of its own stands (<see cref="PostgreSqlConnectionOptions.DedicatedConnection"/>), as the server sees
/// it. A session that takes a connection from the pool for each request has no transaction that outlives a request, so it is always <see cref="Idle"/>.
/// </summary>
public enum PostgreSqlTransactionState
{
	/// <summary>No transaction block is open: each request is a transaction of its own and is committed when it succeeds.</summary>
	Idle,

	/// <summary>A transaction block is open (<c>BEGIN</c> ran, and neither <c>COMMIT</c> nor <c>ROLLBACK</c> since): what ran in it is not committed and other sessions do not see it.</summary>
	InTransaction,

	/// <summary>A statement failed inside the open block. The server refuses everything but <c>ROLLBACK</c> (and <c>ROLLBACK TO SAVEPOINT</c>) until the block ends, and <c>COMMIT</c> rolls it back.</summary>
	InFailedTransaction,
}
