// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Sql.PostgreSql;
using FilenQ.TestSupport;

namespace FilenQ.Databases.Tests;

/// <summary>
/// The catalog of a connection is the catalog of its session, with the arguments that were given and what the session says, against a real PostgreSQL server: every argument has a
/// value of its own here, so that one that is passed in the place of another, or not passed, shows.
/// </summary>
[TestClass]
public sealed class DatabaseConnectionCatalogServerTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_connection_lists_schemas_and_relations_and_describes_a_relation_with_the_arguments_it_was_given()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		string schema = "catalog_" + Guid.NewGuid().ToString("N")[..12];

		_ = await pg.RunPsqlAsync($"create schema {schema} authorization {PostgreSqlFixture.AppUser}", database: PostgreSqlFixture.DatabaseName);

		try
		{
			_ = await pg.RunPsqlAsync(
				$"create table {schema}.orders (id int primary key, total numeric); create table {schema}.customers (id int primary key, name text); create view {schema}.order_totals as select total from {schema}.orders",
				user: PostgreSqlFixture.AppUser,
				database: PostgreSqlFixture.DatabaseName);

			await using DatabaseConnection connection = await ConnectAsync(pg, authority, new DatabaseConnectOptions(), Token);

			PostgreSqlCatalogPage<PostgreSqlSchemaInfo> schemas = await connection.ListSchemasAsync(Token);

			Assert.IsFalse(schemas.IsTruncated);
			Assert.IsTrue(schemas.Items.Any(item => item.Name == schema && !item.IsSystem), "the schema is listed");
			Assert.IsTrue(schemas.Items.Any(static item => item is { Name: "pg_catalog", IsSystem: true }), "a schema of the server itself is listed and says so");

			PostgreSqlCatalogPage<PostgreSqlRelationInfo> all = await connection.ListRelationsAsync(schema, cancellationToken: Token);

			CollectionAssert.AreEquivalent(new[] { "customers", "order_totals", "orders" }, all.Items.Select(static item => item.Name).ToArray());
			Assert.IsTrue(all.Items.All(item => item.Schema == schema), "the relations are those of the schema that was asked for");

			PostgreSqlCatalogPage<PostgreSqlRelationInfo> matching = await connection.ListRelationsAsync(schema, "order", Token);

			CollectionAssert.AreEquivalent(new[] { "order_totals", "orders" }, matching.Items.Select(static item => item.Name).ToArray(), "the filter selects by name");

			PostgreSqlRelationDetails? orders = await connection.DescribeRelationAsync(schema, "orders", Token);

			Assert.IsNotNull(orders);
			Assert.AreEqual("orders", orders.Relation.Name);
			Assert.AreEqual(schema, orders.Relation.Schema);
			CollectionAssert.AreEqual(new[] { "id", "total" }, orders.Columns.Select(static column => column.Name).ToArray());

			PostgreSqlRelationDetails? view = await connection.DescribeRelationAsync(schema, "order_totals", Token);

			Assert.AreEqual(PostgreSqlRelationKind.View, view!.Relation.Kind);

			Assert.IsNull(await connection.DescribeRelationAsync(schema, "no_such_relation", Token), "a relation that is not there is none");
			Assert.IsNull(await connection.DescribeRelationAsync("no_such_schema", "orders", Token), "and a schema that is not there has none");
		}
		finally
		{
			_ = await pg.RunPsqlAsync($"drop schema if exists {schema} cascade", database: PostgreSqlFixture.DatabaseName);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_request_that_is_canceled_is_canceled_and_a_connection_that_is_closed_refuses_every_request()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);
		DatabaseConnection connection = await ConnectAsync(pg, authority, new DatabaseConnectOptions(), Token);

		using CancellationTokenSource canceled = new();

		await canceled.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => connection.ListSchemasAsync(canceled.Token));
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => connection.ListRelationsAsync("public", cancellationToken: canceled.Token));
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => connection.DescribeRelationAsync("public", "anything", canceled.Token));

		Assert.IsNotNull(await connection.ListSchemasAsync(Token), "a request that was not canceled is not affected by one that was");

		await connection.DisposeAsync();

		_ = await Assert.ThrowsAsync<ObjectDisposedException>(() => connection.ListSchemasAsync(Token));
		_ = await Assert.ThrowsAsync<ObjectDisposedException>(() => connection.ListRelationsAsync("public", cancellationToken: Token));
		_ = await Assert.ThrowsAsync<ObjectDisposedException>(() => connection.DescribeRelationAsync("public", "anything", Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_of_one_connection_that_keeps_a_connection_of_its_own_cannot_read_the_catalog_and_the_connection_says_so_as_the_session_does()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		using AuthorityFile authority = new(pg.Pki.RootCertificatePem);

		await using DatabaseConnection connection = await ConnectAsync(pg, authority, new DatabaseConnectOptions { DedicatedConnection = true, MaxConnections = 1 }, Token);

		InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(() => connection.ListSchemasAsync(Token));

		Assert.Contains("MaxConnections", refused.Message, StringComparison.Ordinal);
	}

	private static async Task<DatabaseConnection> ConnectAsync(PostgreSqlFixture pg, AuthorityFile authority, DatabaseConnectOptions options, CancellationToken cancellationToken)
	{
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = TestDatabases.Direct(pg, authority.Path, withSavedPassword: true);

		await harness.CountingSecrets.SaveAsync(TestDatabases.PasswordOf(profile, endpoint), pg.AppPassword, cancellationToken);

		return await harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, options, cancellationToken);
	}
}
