// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases;

/// <summary>
/// What an object explorer asks of a database: the catalog, which says what the database holds. It is its own seam, narrower than <see cref="IDatabaseConnection"/>, so that the
/// logic of an explorer can be tested with catalogs that answer late, fail and hang exactly when a test says so, which a real server does only by timing.
/// </summary>
/// <remarks>
/// Every request reads, and every request is safe to make from any thread and beside a statement that runs on the same connection: it uses a connection of the pool and never the one that
/// holds a person's transaction, so it sees only what is committed. See <see cref="PostgreSqlSession.ListSchemasAsync"/> for the bounds and the failures of the requests.
/// </remarks>
public interface IDatabaseCatalog
{
	/// <summary>The schemas of the database, user schemas first; see <see cref="PostgreSqlSession.ListSchemasAsync"/>.</summary>
	Task<PostgreSqlCatalogPage<PostgreSqlSchemaInfo>> ListSchemasAsync(CancellationToken cancellationToken = default);

	/// <summary>The relations of <paramref name="schema"/> whose name contains <paramref name="nameContains"/>, by name; see <see cref="PostgreSqlSession.ListRelationsAsync"/>.</summary>
	Task<PostgreSqlCatalogPage<PostgreSqlRelationInfo>> ListRelationsAsync(string schema, string? nameContains = null, CancellationToken cancellationToken = default);

	/// <summary>What the catalog says about one relation, or <see langword="null"/> when there is none; see <see cref="PostgreSqlSession.DescribeRelationAsync"/>.</summary>
	Task<PostgreSqlRelationDetails?> DescribeRelationAsync(string schema, string relation, CancellationToken cancellationToken = default);
}
