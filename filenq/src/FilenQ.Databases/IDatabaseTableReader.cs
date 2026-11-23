// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases;

/// <summary>
/// What a table viewer asks of a database: pages of the rows of a table or a view. Like <see cref="IDatabaseCatalog"/> it is its own seam, so that the logic of a viewer can be tested
/// with readers that answer late, fail and hang exactly when a test says so, which a real server does only by timing.
/// </summary>
/// <remarks>
/// Every request reads, and every request is safe to make from any thread and beside a statement that runs on the same connection: it uses a connection of the pool and never the one that
/// holds a person's transaction, so it sees only what is committed. See <see cref="PostgreSqlSession.ReadTablePageAsync"/> for the bounds and the failures of the request.
/// </remarks>
public interface IDatabaseTableReader
{
	/// <summary>
	/// One page of the rows of a table or a view, or <see langword="null"/> when the schema has no such relation (any more); see <see cref="PostgreSqlSession.ReadTablePageAsync"/>.
	/// </summary>
	Task<PostgreSqlTablePage?> ReadTablePageAsync(string schema, string relation, long offset, int pageSize, CancellationToken cancellationToken = default);
}
