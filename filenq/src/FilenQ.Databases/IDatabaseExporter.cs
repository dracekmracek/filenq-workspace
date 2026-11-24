// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases;

/// <summary>
/// What an export asks of a database: every row of a table or a view, or of one statement, as they arrive. Like <see cref="IDatabaseCatalog"/> it is its own seam, so that the logic of an export can be
/// tested with sources that fail, hang and answer late exactly when a test says so, which a real server does only by timing.
/// </summary>
/// <remarks>
/// Every request reads, never on the connection that holds a person's transaction, and never changes anything on the server. See <see cref="PostgreSqlSession.StreamTableAsync"/> for the bounds,
/// the locks and the failures of a stream, and for what happens when the delegate stops early or throws.
/// </remarks>
public interface IDatabaseExporter
{
	/// <summary>
	/// Hands every row of a table or a view to <paramref name="consume"/>; <see langword="false"/> when the schema has no such relation (any more). See <see cref="PostgreSqlSession.StreamTableAsync"/>.
	/// </summary>
	Task<bool> StreamTableAsync(string schema, string relation, Func<IPostgreSqlRowCursor, CancellationToken, Task> consume, PostgreSqlStreamOptions? options = null, CancellationToken cancellationToken = default);

	/// <summary>Runs one statement again and hands every row of its result to <paramref name="consume"/>. See <see cref="PostgreSqlSession.StreamStatementAsync"/>.</summary>
	Task StreamStatementAsync(string sql, Func<IPostgreSqlRowCursor, CancellationToken, Task> consume, PostgreSqlStreamOptions? options = null, CancellationToken cancellationToken = default);
}
