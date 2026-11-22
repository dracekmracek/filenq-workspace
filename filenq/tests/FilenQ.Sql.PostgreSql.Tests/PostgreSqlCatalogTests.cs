// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using FilenQ.TestSupport;

namespace FilenQ.Sql.PostgreSql.Tests;

/// <summary>
/// What the catalog of a real server says about the schemas, the relations and the columns, indexes and constraints of a relation, as the explorer of a SQL window reads it. Every test makes
/// its own schema, so tests do not see each other's objects.
/// </summary>
[TestClass]
public sealed class PostgreSqlCatalogTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Schemas_are_listed_with_the_user_ones_first_and_without_the_internal_ones()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using Scope scope = await Scope.CreateAsync(pg);
		await AppSqlAsync(pg, $"comment on schema {PostgreSqlIdentifier.Quote(scope.Name)} is 'for the catalog test'");

		// A temporary table with a column that needs TOAST makes the server create the schemas of the temporary tables and of their TOAST tables in this database; they stay.
		await AppSqlAsync(pg, "create temp table catalog_probe (a int, b text)");
		Assert.IsGreaterThan(0, await CountAsync(pg, "pg_namespace where left(nspname, 8) = 'pg_temp_'"), "the database has schemas of temporary tables, so that leaving them out means something");
		Assert.IsGreaterThan(0, await CountAsync(pg, "pg_namespace where left(nspname, 14) = 'pg_toast_temp_'"));
		Assert.IsGreaterThan(0, await CountAsync(pg, "pg_namespace where nspname = 'pg_toast'"));

		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));
		PostgreSqlCatalogPage<PostgreSqlSchemaInfo> page = await session.ListSchemasAsync(Token);

		Assert.IsFalse(page.IsTruncated);
		PostgreSqlSchemaInfo mine = page.Items.Single(schema => schema.Name == scope.Name);
		Assert.IsFalse(mine.IsSystem);
		Assert.AreEqual(PostgreSqlFixture.AppUser, mine.Owner);
		Assert.AreEqual("for the catalog test", mine.Comment);
		Assert.IsFalse(page.Items.Single(schema => schema.Name == "public").IsSystem);
		Assert.IsTrue(page.Items.Single(schema => schema.Name == "pg_catalog").IsSystem);
		Assert.IsTrue(page.Items.Single(schema => schema.Name == "information_schema").IsSystem);
		Assert.IsFalse(page.Items.Any(static schema => schema.Name is "pg_toast" || schema.Name.StartsWith("pg_temp_", StringComparison.Ordinal) || schema.Name.StartsWith("pg_toast_temp_", StringComparison.Ordinal)));

		int firstSystem = page.Items.ToList().FindIndex(static schema => schema.IsSystem);
		Assert.IsGreaterThan(0, firstSystem);
		Assert.IsTrue(page.Items.Skip(firstSystem).All(static schema => schema.IsSystem), "no user schema follows a system one");
		AssertOrdinalOrder(page.Items.Take(firstSystem).Select(static schema => schema.Name));
		AssertOrdinalOrder(page.Items.Skip(firstSystem).Select(static schema => schema.Name));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_relations_of_a_schema_are_listed_by_name_with_their_kind_and_without_indexes()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using Scope scope = await Scope.CreateAsync(pg);
		string foreignWrapper = PgTest.UniqueName("fdw");
		string foreignServer = PgTest.UniqueName("srv");
		try
		{
			await AdminSqlAsync(pg, $"create foreign data wrapper {foreignWrapper}; create server {foreignServer} foreign data wrapper {foreignWrapper}; grant usage on foreign server {foreignServer} to {PostgreSqlFixture.AppUser}");
			await AppSqlAsync(
				pg,
				$"""
				create table {scope.Q("t_main")} (id int primary key, name text);
				comment on table {scope.Q("t_main")} is 'a table with a comment';
				insert into {scope.Q("t_main")} values (1, 'a'), (2, 'b'), (3, 'c');
				create index i_name on {scope.Q("t_main")} (name);
				analyze {scope.Q("t_main")};
				create table {scope.Q("t_fresh")} (id int);
				create table {scope.Q("t_empty")} (id int);
				analyze {scope.Q("t_empty")};
				create table {scope.Q("t_parted")} (id int, region text) partition by list (region);
				create table {scope.Q("t_part1")} partition of {scope.Q("t_parted")} for values in ('a');
				insert into {scope.Q("t_parted")} values (1, 'a'), (2, 'a');
				analyze {scope.Q("t_parted")};
				create view {scope.Q("v_view")} as select id from {scope.Q("t_main")};
				create materialized view {scope.Q("m_view")} as select id from {scope.Q("t_main")};
				analyze {scope.Q("m_view")};
				create sequence {scope.Q("s_seq")};
				create foreign table {scope.Q("f_foreign")} (a int) server {foreignServer};
				""");

			// What ANALYZE of a foreign table stores (the wrapper here has no handler, so the number is put there), and what a view reads as before PostgreSQL 14 (0, not -1).
			await AdminSqlAsync(pg, $"update pg_class set reltuples = 42 where oid = '{scope.Q("f_foreign")}'::regclass; update pg_class set reltuples = 0 where oid = '{scope.Q("v_view")}'::regclass");

			await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));
			PostgreSqlCatalogPage<PostgreSqlRelationInfo> page = await session.ListRelationsAsync(scope.Name, cancellationToken: Token);

			Assert.IsFalse(page.IsTruncated);
			CollectionAssert.AreEqual(
				new[] { "f_foreign", "m_view", "s_seq", "t_empty", "t_fresh", "t_main", "t_part1", "t_parted", "v_view" },
				page.Items.Select(static relation => relation.Name).ToArray(),
				"the six kinds, by name; the index, the TOAST tables and the types are not relations of the list");
			Assert.IsTrue(page.Items.All(relation => relation.Schema == scope.Name && relation.Owner == PostgreSqlFixture.AppUser));

			Assert.AreEqual(PostgreSqlRelationKind.ForeignTable, Of(page, "f_foreign").Kind);
			Assert.AreEqual(PostgreSqlRelationKind.MaterializedView, Of(page, "m_view").Kind);
			Assert.AreEqual(PostgreSqlRelationKind.Sequence, Of(page, "s_seq").Kind);
			Assert.AreEqual(PostgreSqlRelationKind.Table, Of(page, "t_fresh").Kind);
			Assert.AreEqual(PostgreSqlRelationKind.Table, Of(page, "t_main").Kind);
			Assert.AreEqual(PostgreSqlRelationKind.Table, Of(page, "t_part1").Kind);
			Assert.AreEqual(PostgreSqlRelationKind.PartitionedTable, Of(page, "t_parted").Kind);
			Assert.AreEqual(PostgreSqlRelationKind.View, Of(page, "v_view").Kind);

			Assert.IsTrue(Of(page, "t_part1").IsPartition);
			Assert.IsFalse(Of(page, "t_parted").IsPartition);
			Assert.IsFalse(Of(page, "t_main").IsPartition);

			Assert.AreEqual(3L, Of(page, "t_main").EstimatedRows, "what ANALYZE counted");
			Assert.AreEqual(3L, Of(page, "m_view").EstimatedRows, "a materialized view has storage and statistics like a table");
			Assert.AreEqual(2L, Of(page, "t_parted").EstimatedRows, "ANALYZE of a partitioned table counts the rows of all its partitions");
			Assert.AreEqual(2L, Of(page, "t_part1").EstimatedRows);
			Assert.IsNull(Of(page, "t_fresh").EstimatedRows, "a table that was never analyzed has no estimate, which is not zero rows");
			Assert.AreEqual(0L, Of(page, "t_empty").EstimatedRows, "a table that was analyzed and is empty has an estimate of zero, which is not unknown");
			Assert.AreEqual(42L, Of(page, "f_foreign").EstimatedRows, "a foreign table has an estimate when its wrapper counted");
			Assert.IsNull(Of(page, "v_view").EstimatedRows, "a view has no rows of its own, whatever the catalog holds for it");
			Assert.IsNull(Of(page, "s_seq").EstimatedRows, "the catalog says 1 for a sequence");

			Assert.AreEqual("a table with a comment", Of(page, "t_main").Comment);
			Assert.IsNull(Of(page, "t_fresh").Comment);

			Assert.IsTrue(Of(page, "t_main").CanBrowse);
			Assert.IsTrue(Of(page, "v_view").CanBrowse);
			Assert.IsTrue(Of(page, "f_foreign").CanBrowse);
			Assert.IsFalse(Of(page, "s_seq").CanBrowse);

			foreach (PostgreSqlRelationInfo listed in page.Items.Where(static relation => relation.Kind is not PostgreSqlRelationKind.ForeignTable))
			{
				PostgreSqlRelationDetails described = (await session.DescribeRelationAsync(scope.Name, listed.Name, Token))!;
				Assert.AreEqual(listed, described.Relation, $"the details of {listed.Name} say about the relation what the list says");
			}

			PostgreSqlRelationDetails foreign = (await session.DescribeRelationAsync(scope.Name, "f_foreign", Token))!;
			Assert.AreEqual(Of(page, "f_foreign"), foreign.Relation);
			Assert.AreEqual(PostgreSqlRelationKind.ForeignTable, foreign.Relation.Kind);
			Assert.AreEqual("a", foreign.Columns.Single().Name);
			Assert.IsNull(foreign.TotalSizeBytes, "a foreign table has no storage of its own");
			Assert.IsNull(foreign.ViewDefinition);
		}
		finally
		{
			await AdminSqlAsync(pg, $"drop schema if exists {PostgreSqlIdentifier.Quote(scope.Name)} cascade; drop server if exists {foreignServer} cascade; drop foreign data wrapper if exists {foreignWrapper} cascade");
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_filter_keeps_the_relations_whose_name_contains_it_in_any_case_and_its_wildcards_mean_themselves()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using Scope scope = await Scope.CreateAsync(pg);
		string[] names = ["Alpha_One", "alpha1", "beta%x", "gamma", "a!b", "Delta"];
		await AppSqlAsync(pg, string.Join("; ", names.Select(name => $"create table {scope.Q(name)} (id int)")));

		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		Assert.AreEqual(names.Length, (await session.ListRelationsAsync(scope.Name, null, Token)).Items.Count);
		Assert.AreEqual(names.Length, (await session.ListRelationsAsync(scope.Name, string.Empty, Token)).Items.Count, "an empty filter keeps everything");
		await AssertNamesAsync(session, scope, "ALPHA", "Alpha_One", "alpha1");
		await AssertNamesAsync(session, scope, "alpha_", "Alpha_One");
		await AssertNamesAsync(session, scope, "%", "beta%x");
		await AssertNamesAsync(session, scope, "_", "Alpha_One");
		await AssertNamesAsync(session, scope, "!", "a!b");
		await AssertNamesAsync(session, scope, "a!b", "a!b");
		await AssertNamesAsync(session, scope, "ta%", "beta%x");
		await AssertNamesAsync(session, scope, "DELTA", "Delta");
		await AssertNamesAsync(session, scope, "'; drop table x; --");
		await AssertNamesAsync(session, scope, "\\");
		await AssertNamesAsync(session, scope, "nothing like it");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Names_with_quotes_semicolons_comment_marks_and_any_language_come_back_exactly_and_work_in_quoted_sql()
	{
		string[] names =
		[
			"a b",
			"A\"B",
			"x;y",
			"--c",
			"/*d*/",
			"e\\f",
			"'g'",
			"\u011b\u0161\u010d\u0159 \u65e5\u672c",
			"select",
			"table",
			"$h$",
			"\"",
			"\U0001F600 x",
			"line\nbreak",
		];
		string schemaName = "S\"ch;ema -- \\ '\u011b\u65e5";

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using Scope scope = await Scope.CreateAsync(pg, schemaName);
		await AppSqlAsync(pg, string.Join("; ", names.Select(name => $"create table {scope.Q(name)} (\"c\"\"ol;umn\" int)")));

		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));
		PostgreSqlCatalogPage<PostgreSqlSchemaInfo> schemas = await session.ListSchemasAsync(Token);
		PostgreSqlCatalogPage<PostgreSqlRelationInfo> relations = await session.ListRelationsAsync(schemaName, cancellationToken: Token);

		Assert.IsTrue(schemas.Items.Any(schema => schema.Name == schemaName), "the schema comes back with exactly its name");
		CollectionAssert.AreEquivalent(names, relations.Items.Select(static relation => relation.Name).ToArray());

		foreach (PostgreSqlRelationInfo relation in relations.Items)
		{
			string qualified = PostgreSqlIdentifier.Qualify(relation.Schema, relation.Name);
			Assert.AreEqual("0", PgTest.Only(await session.ExecuteAsync($"select count(*) from {qualified}", cancellationToken: Token)), $"the server reads {qualified} as that very table");

			PostgreSqlRelationDetails? details = await session.DescribeRelationAsync(relation.Schema, relation.Name, Token);
			Assert.IsNotNull(details, relation.Name);
			Assert.AreEqual("c\"ol;umn", details.Columns.Single().Name);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_name_longer_than_the_server_keeps_does_not_find_the_object_whose_name_is_its_beginning()
	{
		string schemaName = (Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"))[..63];
		string tableName = new('t', 63);

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using Scope scope = await Scope.CreateAsync(pg, schemaName);
		await AppSqlAsync(pg, $"create table {scope.Q(tableName)} (id int); create table {scope.Q("short")} (id int)");

		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		Assert.HasCount(2, (await session.ListRelationsAsync(schemaName, cancellationToken: Token)).Items, "with the whole name, the schema is found");
		Assert.IsNotNull(await session.DescribeRelationAsync(schemaName, tableName, Token));

		Assert.IsEmpty((await session.ListRelationsAsync(schemaName + "zzz", cancellationToken: Token)).Items, "a name that only begins like the schema's does not name it");
		Assert.IsNull(await session.DescribeRelationAsync(schemaName, tableName + "zzz", Token), "a name that only begins like the table's does not name it");
		Assert.IsNull(await session.DescribeRelationAsync(schemaName + "zzz", tableName, Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_details_of_a_table_say_its_columns_indexes_constraints_and_size()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using Scope scope = await Scope.CreateAsync(pg);
		await AppSqlAsync(
			pg,
			$"""
			create table {scope.Q("parent")} (id int primary key);
			create table {scope.Q("child")} (
				id bigint generated always as identity primary key,
				code varchar(20) not null default 'x',
				amount numeric(10,2) generated always as (id * 1.5) stored,
				created timestamptz default now(),
				parent_id int references {scope.Q("parent")} (id),
				tags text[],
				note text,
				alt int generated by default as identity
			);
			comment on column {scope.Q("child")}.note is 'free text';
			comment on table {scope.Q("child")} is 'the child';
			create unique index child_code_key on {scope.Q("child")} (code) where code <> 'none';
			create index child_tags on {scope.Q("child")} using gin (tags);
			alter table {scope.Q("child")} add constraint child_amount_check check (amount >= 0);
			alter table {scope.Q("child")} add constraint child_code_note unique (code, note);
			alter table {scope.Q("child")} add constraint child_zz_check check (id < 1000000);
			alter table {scope.Q("child")} add constraint child_aa_check check (id > 0);
			insert into {scope.Q("child")} (code, note) values ('a', 'b');
			""");

		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));
		PostgreSqlRelationDetails? details = await session.DescribeRelationAsync(scope.Name, "child", Token);

		Assert.IsNotNull(details);
		Assert.AreEqual(PostgreSqlRelationKind.Table, details.Relation.Kind);
		Assert.AreEqual("child", details.Relation.Name);
		Assert.AreEqual(scope.Name, details.Relation.Schema);
		Assert.AreEqual("the child", details.Relation.Comment);
		Assert.IsNull(details.ViewDefinition);
		Assert.IsFalse(details.IsTruncated);
		Assert.IsGreaterThan(0L, details.TotalSizeBytes ?? 0);

		CollectionAssert.AreEqual(new[] { "id", "code", "amount", "created", "parent_id", "tags", "note", "alt" }, details.Columns.Select(static column => column.Name).ToArray());
		CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 5, 6, 7, 8 }, details.Columns.Select(static column => column.Position).ToArray());
		CollectionAssert.AreEqual(
			new[] { "bigint", "character varying(20)", "numeric(10,2)", "timestamp with time zone", "integer", "text[]", "text", "integer" },
			details.Columns.Select(static column => column.DataType).ToArray());

		PostgreSqlColumnInfo id = Column(details, "id");
		Assert.IsTrue(id.IsPrimaryKey);
		Assert.IsTrue(id.IsNotNull, "a primary key is not null");
		Assert.AreEqual(PostgreSqlIdentityKind.Always, id.Identity);
		Assert.IsFalse(id.IsGenerated);

		PostgreSqlColumnInfo code = Column(details, "code");
		Assert.IsTrue(code.IsNotNull);
		Assert.IsFalse(code.IsPrimaryKey);
		Assert.Contains("'x'", code.Default ?? string.Empty, StringComparison.Ordinal);
		Assert.AreEqual(PostgreSqlIdentityKind.None, code.Identity);

		PostgreSqlColumnInfo amount = Column(details, "amount");
		Assert.IsTrue(amount.IsGenerated);
		Assert.Contains("id", amount.Default ?? string.Empty, StringComparison.Ordinal);

		Assert.Contains("now()", Column(details, "created").Default ?? string.Empty, StringComparison.Ordinal);
		Assert.IsFalse(Column(details, "parent_id").IsNotNull);
		Assert.IsNull(Column(details, "parent_id").Default);
		Assert.AreEqual("free text", Column(details, "note").Comment);
		Assert.IsNull(Column(details, "tags").Comment);
		Assert.AreEqual(PostgreSqlIdentityKind.ByDefault, Column(details, "alt").Identity);

		Assert.AreEqual("child_pkey", details.Indexes[0].Name, "the primary key comes first");
		Assert.IsTrue(details.Indexes[0].IsPrimary);
		Assert.IsTrue(details.Indexes[0].IsUnique);
		Assert.IsTrue(details.Indexes.All(static index => index.IsValid));
		CollectionAssert.AreEqual(new[] { "child_pkey", "child_code_key", "child_code_note", "child_tags" }, details.Indexes.Select(static index => index.Name).ToArray());
		PostgreSqlIndexInfo partial = details.Indexes.Single(static index => index.Name == "child_code_key");
		Assert.IsTrue(partial.IsUnique);
		Assert.IsFalse(partial.IsPrimary);
		Assert.Contains("CREATE UNIQUE INDEX", partial.Definition, StringComparison.Ordinal);
		Assert.Contains("WHERE", partial.Definition, StringComparison.Ordinal);
		Assert.Contains("USING gin", details.Indexes.Single(static index => index.Name == "child_tags").Definition, StringComparison.Ordinal);
		Assert.IsFalse(details.Indexes.Single(static index => index.Name == "child_tags").IsUnique);

		PostgreSqlConstraintInfo[] constraints = [.. details.Constraints.Where(static constraint => constraint.Kind is not PostgreSqlConstraintKind.NotNull)];
		CollectionAssert.AreEqual(
			new[] { "child_pkey", "child_code_note", "child_parent_id_fkey", "child_aa_check", "child_amount_check", "child_zz_check" },
			constraints.Select(static constraint => constraint.Name).ToArray(),
			"primary key, unique, foreign key, then the checks, and each kind by name");
		CollectionAssert.AreEqual(
			new[] { PostgreSqlConstraintKind.PrimaryKey, PostgreSqlConstraintKind.Unique, PostgreSqlConstraintKind.ForeignKey, PostgreSqlConstraintKind.Check, PostgreSqlConstraintKind.Check, PostgreSqlConstraintKind.Check },
			constraints.Select(static constraint => constraint.Kind).ToArray());
		Assert.Contains("PRIMARY KEY (id)", constraints[0].Definition, StringComparison.Ordinal);
		Assert.Contains("UNIQUE (code, note)", constraints[1].Definition, StringComparison.Ordinal);
		Assert.Contains("FOREIGN KEY (parent_id) REFERENCES", constraints[2].Definition, StringComparison.Ordinal);
		Assert.AreEqual("CHECK (id > 0)", constraints[3].Definition, "printed for people: without the parentheses that only the machine needs");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_details_of_a_view_carry_its_query_and_no_size_and_those_of_a_materialized_view_carry_both()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using Scope scope = await Scope.CreateAsync(pg);
		await AppSqlAsync(
			pg,
			$"""
			create table {scope.Q("t")} (a int, b text);
			create view {scope.Q("v")} as select a, upper(b) as shouted from {scope.Q("t")} where a > 0;
			create materialized view {scope.Q("m")} as select a from {scope.Q("t")};
			create unique index m_a on {scope.Q("m")} (a);
			create sequence {scope.Q("s")};
			create table {scope.Q("parted")} (id int) partition by range (id);
			create table {scope.Q("part")} partition of {scope.Q("parted")} for values from (0) to (10);
			""");

		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		PostgreSqlRelationDetails view = (await session.DescribeRelationAsync(scope.Name, "v", Token))!;
		Assert.AreEqual(PostgreSqlRelationKind.View, view.Relation.Kind);
		Assert.Contains("SELECT", view.ViewDefinition ?? string.Empty, StringComparison.Ordinal);
		Assert.Contains("shouted", view.ViewDefinition ?? string.Empty, StringComparison.Ordinal);
		Assert.Contains("a > 0", view.ViewDefinition ?? string.Empty, StringComparison.Ordinal);
		Assert.DoesNotContain("(a > 0)", view.ViewDefinition ?? string.Empty, StringComparison.Ordinal, "printed for people: without the parentheses that only the machine needs");
		Assert.IsNull(view.TotalSizeBytes);
		Assert.IsEmpty(view.Indexes);
		CollectionAssert.AreEqual(new[] { "a", "shouted" }, view.Columns.Select(static column => column.Name).ToArray());
		Assert.AreEqual("text", Column(view, "shouted").DataType);

		PostgreSqlRelationDetails materialized = (await session.DescribeRelationAsync(scope.Name, "m", Token))!;
		Assert.AreEqual(PostgreSqlRelationKind.MaterializedView, materialized.Relation.Kind);
		Assert.Contains("SELECT", materialized.ViewDefinition ?? string.Empty, StringComparison.Ordinal);
		Assert.IsGreaterThan(0L, materialized.TotalSizeBytes ?? 0, "an index is at least a page");
		Assert.AreEqual("m_a", materialized.Indexes.Single().Name);

		PostgreSqlRelationDetails sequence = (await session.DescribeRelationAsync(scope.Name, "s", Token))!;
		Assert.AreEqual(PostgreSqlRelationKind.Sequence, sequence.Relation.Kind);
		Assert.IsNotEmpty(sequence.Columns);
		Assert.IsNull(sequence.TotalSizeBytes);
		Assert.IsNull(sequence.ViewDefinition);

		PostgreSqlRelationDetails parted = (await session.DescribeRelationAsync(scope.Name, "parted", Token))!;
		Assert.AreEqual(PostgreSqlRelationKind.PartitionedTable, parted.Relation.Kind);
		Assert.IsNull(parted.TotalSizeBytes, "the size of the parent alone would mislead");

		PostgreSqlRelationDetails part = (await session.DescribeRelationAsync(scope.Name, "part", Token))!;
		Assert.IsTrue(part.Relation.IsPartition);
		Assert.IsGreaterThanOrEqualTo(0L, part.TotalSizeBytes ?? -1);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_relation_that_does_not_exist_has_no_details_and_neither_has_an_index_or_a_type()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using Scope scope = await Scope.CreateAsync(pg);
		await AppSqlAsync(pg, $"create table {scope.Q("t")} (id int primary key); create type {PostgreSqlIdentifier.Quote(scope.Name)}.mood as enum ('a', 'b')");

		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		Assert.IsNull(await session.DescribeRelationAsync(scope.Name, "missing", Token));
		Assert.IsNull(await session.DescribeRelationAsync("missing_" + scope.Name, "t", Token));
		Assert.IsNull(await session.DescribeRelationAsync(scope.Name, "t_pkey", Token), "an index is not a relation of the list");
		Assert.IsNull(await session.DescribeRelationAsync(scope.Name, "mood", Token), "neither is a type");
		Assert.IsEmpty((await session.ListRelationsAsync("missing_" + scope.Name, cancellationToken: Token)).Items);
		Assert.IsNotNull(await session.DescribeRelationAsync(scope.Name, "t", Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_dropped_column_leaves_a_gap_in_the_positions_and_no_column()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using Scope scope = await Scope.CreateAsync(pg);
		await AppSqlAsync(pg, $"create table {scope.Q("t")} (a int, b int, c int); alter table {scope.Q("t")} drop column b");

		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));
		PostgreSqlRelationDetails details = (await session.DescribeRelationAsync(scope.Name, "t", Token))!;

		CollectionAssert.AreEqual(new[] { "a", "c" }, details.Columns.Select(static column => column.Name).ToArray());
		CollectionAssert.AreEqual(new[] { 1, 3 }, details.Columns.Select(static column => column.Position).ToArray());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_list_is_cut_at_its_bound_and_says_so_and_a_list_of_exactly_the_bound_is_not_cut()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using Scope scope = await Scope.CreateAsync(pg);
		int over = PostgreSqlCatalogLimits.MaxRelations + 1;
		try
		{
			// A transaction of the test server holds at most a few thousand locks, so the views are made, and later dropped, in batches.
			await AppSqlAsync(
				pg,
				$"""
				do $$
				begin
					for i in 1..{over} loop
						execute format('create view %I.%I as select 1', '{scope.Name}', 'v' || lpad(i::text, 5, '0'));
						if i % 500 = 0 then commit; end if;
					end loop;
				end
				$$
				""");

			await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));
			PostgreSqlCatalogPage<PostgreSqlRelationInfo> cut = await session.ListRelationsAsync(scope.Name, cancellationToken: Token);

			Assert.HasCount(PostgreSqlCatalogLimits.MaxRelations, cut.Items);
			Assert.IsTrue(cut.IsTruncated);
			Assert.AreEqual("v00001", cut.Items[0].Name);
			Assert.AreEqual("v05000", cut.Items[^1].Name, "the cut is at the end of the order, not in the middle");

			await AppSqlAsync(pg, $"drop view {scope.Q("v" + over.ToString("D5", System.Globalization.CultureInfo.InvariantCulture))}");
			PostgreSqlCatalogPage<PostgreSqlRelationInfo> exact = await session.ListRelationsAsync(scope.Name, cancellationToken: Token);

			Assert.HasCount(PostgreSqlCatalogLimits.MaxRelations, exact.Items);
			Assert.IsFalse(exact.IsTruncated, "a result of exactly the bound is complete");

			PostgreSqlCatalogPage<PostgreSqlRelationInfo> filtered = await session.ListRelationsAsync(scope.Name, "v049", Token);
			Assert.HasCount(100, filtered.Items, "v04900 to v04999");
			Assert.IsFalse(filtered.IsTruncated);
		}
		finally
		{
			await AppSqlAsync(
				pg,
				$"""
				do $$
				declare r record; n int := 0;
				begin
					for r in select c.relname from pg_class c join pg_namespace s on s.oid = c.relnamespace where s.nspname = '{scope.Name}' and c.relkind = 'v' loop
						execute format('drop view %I.%I', '{scope.Name}', r.relname);
						n := n + 1;
						if n % 500 = 0 then commit; end if;
					end loop;
				end
				$$
				""");
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_indexes_and_the_constraints_of_a_relation_are_each_cut_at_their_bounds_and_the_details_say_so()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using Scope scope = await Scope.CreateAsync(pg);
		int overIndexes = PostgreSqlCatalogLimits.MaxIndexes + 1;
		int overConstraints = PostgreSqlCatalogLimits.MaxConstraints + 1;
		await AppSqlAsync(pg, $"create table {scope.Q("with_indexes")} (a int); create table {scope.Q("with_checks")} (a int)");
		await AppSqlAsync(
			pg,
			$"""
			do $$
			begin
				for i in 1..{overIndexes} loop
					execute format('create index %I on %I.%I (a)', 'i' || lpad(i::text, 5, '0'), '{scope.Name}', 'with_indexes');
					if i % 100 = 0 then commit; end if;
				end loop;
				for i in 1..{overConstraints} loop
					execute format('alter table %I.%I add constraint %I check (a > %s)', '{scope.Name}', 'with_checks', 'c' || lpad(i::text, 5, '0'), -i);
					if i % 100 = 0 then commit; end if;
				end loop;
			end
			$$
			""");

		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));
		PostgreSqlRelationDetails indexes = (await session.DescribeRelationAsync(scope.Name, "with_indexes", Token))!;
		PostgreSqlRelationDetails checks = (await session.DescribeRelationAsync(scope.Name, "with_checks", Token))!;

		Assert.HasCount(PostgreSqlCatalogLimits.MaxIndexes, indexes.Indexes);
		Assert.IsEmpty(indexes.Constraints);
		Assert.IsTrue(indexes.IsTruncated, "the indexes alone were cut");
		Assert.AreEqual("i00001", indexes.Indexes[0].Name);

		Assert.HasCount(PostgreSqlCatalogLimits.MaxConstraints, checks.Constraints);
		Assert.IsEmpty(checks.Indexes);
		Assert.IsTrue(checks.IsTruncated, "the constraints alone were cut");
		Assert.AreEqual("c00001", checks.Constraints[0].Name);

		await AppSqlAsync(
			pg,
			$"drop index {scope.Q("i" + overIndexes.ToString("D5", System.Globalization.CultureInfo.InvariantCulture))}; alter table {scope.Q("with_checks")} drop constraint {PostgreSqlIdentifier.Quote("c" + overConstraints.ToString("D5", System.Globalization.CultureInfo.InvariantCulture))}");
		PostgreSqlRelationDetails indexesExact = (await session.DescribeRelationAsync(scope.Name, "with_indexes", Token))!;
		PostgreSqlRelationDetails checksExact = (await session.DescribeRelationAsync(scope.Name, "with_checks", Token))!;

		Assert.HasCount(PostgreSqlCatalogLimits.MaxIndexes, indexesExact.Indexes);
		Assert.IsFalse(indexesExact.IsTruncated, "exactly the bound of indexes is complete");
		Assert.HasCount(PostgreSqlCatalogLimits.MaxConstraints, checksExact.Constraints);
		Assert.IsFalse(checksExact.IsTruncated, "exactly the bound of constraints is complete");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_columns_of_a_relation_are_cut_at_their_bound_in_the_order_of_the_table_and_the_details_say_so()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using Scope scope = await Scope.CreateAsync(pg);
		int over = PostgreSqlCatalogLimits.MaxColumns + 1;
		Assert.IsLessThanOrEqualTo(1_600, over, "PostgreSQL does not allow a table with more columns than this, so the test could not make one");
		await AppSqlAsync(
			pg,
			$"do $$ begin execute 'create table {scope.Q("wide")} (' || (select string_agg(format('%I int', 'c' || lpad(i::text, 4, '0')), ', ') from generate_series(1, {over}) i) || ')'; end $$");

		// A change of a column writes a new version of its row in the catalog behind the rows that were not changed, so what is read without an order of its own comes in the order of storage.
		await AppSqlAsync(pg, $"alter table {scope.Q("wide")} alter column c0001 set not null, alter column c0002 set not null, alter column c0500 set not null");

		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));
		PostgreSqlRelationDetails cut = (await session.DescribeRelationAsync(scope.Name, "wide", Token))!;

		Assert.HasCount(PostgreSqlCatalogLimits.MaxColumns, cut.Columns);
		Assert.IsTrue(cut.IsTruncated);
		CollectionAssert.AreEqual(Enumerable.Range(1, PostgreSqlCatalogLimits.MaxColumns).ToArray(), cut.Columns.Select(static column => column.Position).ToArray(), "the first columns of the table, in its order");
		Assert.AreEqual("c0001", cut.Columns[0].Name);
		Assert.IsTrue(cut.Columns[0].IsNotNull);

		await AppSqlAsync(pg, $"alter table {scope.Q("wide")} drop column {PostgreSqlIdentifier.Quote("c" + over.ToString("D4", System.Globalization.CultureInfo.InvariantCulture))}");
		PostgreSqlRelationDetails exact = (await session.DescribeRelationAsync(scope.Name, "wide", Token))!;

		Assert.HasCount(PostgreSqlCatalogLimits.MaxColumns, exact.Columns);
		Assert.IsFalse(exact.IsTruncated, "exactly the bound of columns is complete");

		// With no index to deliver the rows in the order of the columns, they come out in the order of storage unless the query asks for the other order. The tests run one after the other,
		// so a setting of the role that the next sessions of the role take over is not seen by any other test, and it is taken away again below.
		await AdminSqlAsync(pg, $"alter role {PostgreSqlFixture.AppUser} set enable_indexscan = off; alter role {PostgreSqlFixture.AppUser} set enable_bitmapscan = off");
		try
		{
			await using PostgreSqlSession stored = PostgreSqlSession.Create(PgTest.Options(pg));
			PostgreSqlRelationDetails inStorageOrder = (await stored.DescribeRelationAsync(scope.Name, "wide", Token))!;

			CollectionAssert.AreEqual(Enumerable.Range(1, PostgreSqlCatalogLimits.MaxColumns).ToArray(), inStorageOrder.Columns.Select(static column => column.Position).ToArray(), "the order of the table, not the order of storage");
			Assert.IsFalse(inStorageOrder.IsTruncated);
		}
		finally
		{
			await AdminSqlAsync(pg, $"alter role {PostgreSqlFixture.AppUser} reset enable_indexscan; alter role {PostgreSqlFixture.AppUser} reset enable_bitmapscan");
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_list_of_schemas_is_cut_at_its_bound_and_says_so_and_a_list_of_exactly_the_bound_is_not_cut()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		string prefix = PgTest.UniqueName("sch");
		int listed = await CountAsync(pg, "pg_namespace where nspname <> 'pg_toast' and left(nspname, 8) <> 'pg_temp_' and left(nspname, 14) <> 'pg_toast_temp_'");
		int create = PostgreSqlCatalogLimits.MaxSchemas + 1 - listed;
		try
		{
			await AppSqlAsync(pg, $"do $$ begin for i in 1..{create} loop execute format('create schema %I', '{prefix}_' || lpad(i::text, 4, '0')); end loop; end $$");

			await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));
			PostgreSqlCatalogPage<PostgreSqlSchemaInfo> cut = await session.ListSchemasAsync(Token);

			Assert.HasCount(PostgreSqlCatalogLimits.MaxSchemas, cut.Items);
			Assert.IsTrue(cut.IsTruncated);
			Assert.IsTrue(cut.Items.Any(schema => schema.Name == prefix + "_0001"), "the user schemas come first, so the cut falls on the system ones");

			await AppSqlAsync(pg, $"drop schema {PostgreSqlIdentifier.Quote(prefix + "_" + create.ToString("D4", System.Globalization.CultureInfo.InvariantCulture))}");
			PostgreSqlCatalogPage<PostgreSqlSchemaInfo> exact = await session.ListSchemasAsync(Token);

			Assert.HasCount(PostgreSqlCatalogLimits.MaxSchemas, exact.Items);
			Assert.IsFalse(exact.IsTruncated, "a result of exactly the bound is complete");
		}
		finally
		{
			await AppSqlAsync(
				pg,
				$"""
				do $$
				declare r record; n int := 0;
				begin
					for r in select nspname from pg_namespace where left(nspname, {prefix.Length + 1}) = '{prefix}_' loop
						execute format('drop schema %I', r.nspname);
						n := n + 1;
						if n % 250 = 0 then commit; end if;
					end loop;
				end
				$$
				""");
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_index_that_is_not_valid_is_reported_as_not_valid()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using Scope scope = await Scope.CreateAsync(pg);
		await AppSqlAsync(pg, $"create table {scope.Q("t")} (a int primary key, b int); create index t_b on {scope.Q("t")} (b)");

		// What a CREATE INDEX CONCURRENTLY that failed leaves behind.
		await AdminSqlAsync(pg, $"update pg_index set indisvalid = false where indexrelid = '{scope.Q("t_b")}'::regclass");

		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));
		PostgreSqlRelationDetails details = (await session.DescribeRelationAsync(scope.Name, "t", Token))!;

		Assert.IsTrue(details.Indexes.Single(static index => index.Name == "t_pkey").IsValid);
		Assert.IsFalse(details.Indexes.Single(static index => index.Name == "t_b").IsValid);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Exclusion_constraints_and_constraint_triggers_are_named_for_what_they_are_and_never_as_a_check()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using Scope scope = await Scope.CreateAsync(pg);
		await AppSqlAsync(
			pg,
			$"""
			create table {scope.Q("t")} (id int primary key, ex int, constraint t_ex exclude using btree (ex with =), constraint t_chk check (id > 0));
			create function {scope.Q("trg")}() returns trigger language plpgsql as $$ begin return null; end $$;
			create constraint trigger t_ctrig after insert on {scope.Q("t")} deferrable initially deferred for each row execute function {scope.Q("trg")}();
			""");

		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));
		PostgreSqlRelationDetails details = (await session.DescribeRelationAsync(scope.Name, "t", Token))!;

		PostgreSqlConstraintInfo[] constraints = [.. details.Constraints.Where(static constraint => constraint.Kind is not PostgreSqlConstraintKind.NotNull)];
		CollectionAssert.AreEqual(new[] { "t_pkey", "t_chk", "t_ctrig", "t_ex" }, constraints.Select(static constraint => constraint.Name).ToArray(), "the primary key, then a check, then the kinds that have no place of their own, by name");
		Assert.AreEqual(PostgreSqlConstraintKind.PrimaryKey, constraints[0].Kind);
		Assert.AreEqual(PostgreSqlConstraintKind.Check, constraints[1].Kind);
		Assert.AreEqual(PostgreSqlConstraintKind.Other, constraints[2].Kind, "a constraint trigger is a constraint of no kind the application knows");
		Assert.Contains("TRIGGER", constraints[2].Definition, StringComparison.Ordinal);
		Assert.AreEqual(PostgreSqlConstraintKind.Exclusion, constraints[3].Kind);
		Assert.Contains("EXCLUDE USING btree (ex WITH =)", constraints[3].Definition, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_details_of_a_relation_are_read_in_one_snapshot_even_when_a_commit_comes_between_the_questions()
	{
		string application = PgTest.UniqueName("fq");

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using Scope scope = await Scope.CreateAsync(pg);
		await AppSqlAsync(pg, $"create table {scope.Q("t")} (a int default 1)");
		await using PostgreSqlSession reader = PostgreSqlSession.Create(PgTest.Options(pg, applicationName: application));
		await using PostgreSqlSession writer = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: true, dedicated: true));
		_ = await writer.ConnectAsync(Token);

		// The writer holds the table exclusively and changes what two of the reader's questions are about: a column and an index.
		_ = await writer.ExecuteAsync("begin", cancellationToken: Token);
		_ = await writer.ExecuteAsync($"alter table {scope.Q("t")} add column d int default 5", cancellationToken: Token);
		_ = await writer.ExecuteAsync($"create index t_new on {scope.Q("t")} (a)", cancellationToken: Token);

		Task<PostgreSqlRelationDetails?> request = reader.DescribeRelationAsync(scope.Name, "t", Token);
		Assert.IsTrue(await ServerActivity.BecomesWaitingForLockAsync(pg, application, TimeSpan.FromSeconds(10)), "the question about the columns waits for the lock of the writer");
		_ = await writer.ExecuteAsync("commit", cancellationToken: Token);
		PostgreSqlRelationDetails? details = await request;

		// The snapshot was taken before the commit, so what the commit brought is in none of the answers. With a snapshot for each question, the index would be in one and the column in none.
		Assert.IsNotNull(details);
		CollectionAssert.AreEqual(new[] { "a" }, details.Columns.Select(static column => column.Name).ToArray());
		Assert.IsEmpty(details.Indexes);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_query_of_a_view_of_exactly_the_bound_is_complete_and_one_character_more_is_cut()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using Scope scope = await Scope.CreateAsync(pg);
		await AppSqlAsync(pg, $"create view {scope.Q("probe")} as select 'x'::text as c");
		int overhead = await DefinitionLengthAsync(pg, scope, "probe") - 1;
		int exact = PostgreSqlCatalogLimits.MaxDefinitionLength - overhead;
		await AppSqlAsync(
			pg,
			$"do $$ begin execute 'create view {scope.Q("exact")} as select ' || quote_literal(repeat('x', {exact})) || '::text as c'; execute 'create view {scope.Q("over")} as select ' || quote_literal(repeat('x', {exact + 1})) || '::text as c'; end $$");
		Assert.AreEqual(PostgreSqlCatalogLimits.MaxDefinitionLength, await DefinitionLengthAsync(pg, scope, "exact"), "the view was built to print exactly as long as the bound");
		Assert.AreEqual(PostgreSqlCatalogLimits.MaxDefinitionLength + 1, await DefinitionLengthAsync(pg, scope, "over"));

		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));
		PostgreSqlRelationDetails complete = (await session.DescribeRelationAsync(scope.Name, "exact", Token))!;
		PostgreSqlRelationDetails cut = (await session.DescribeRelationAsync(scope.Name, "over", Token))!;

		Assert.AreEqual(PostgreSqlCatalogLimits.MaxDefinitionLength, complete.ViewDefinition!.Length);
		Assert.IsFalse(complete.ViewDefinition.EndsWith('\u2026'));
		Assert.IsFalse(complete.IsTruncated);
		Assert.AreEqual(PostgreSqlCatalogLimits.MaxDefinitionLength + 1, cut.ViewDefinition!.Length);
		Assert.IsTrue(cut.ViewDefinition.EndsWith('\u2026'));
		Assert.IsTrue(cut.IsTruncated);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_text_that_is_too_long_is_cut_and_the_cut_is_marked()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using Scope scope = await Scope.CreateAsync(pg);
		string longComment = new('c', PostgreSqlCatalogLimits.MaxTextLength + 500);
		string exactComment = new('e', PostgreSqlCatalogLimits.MaxTextLength);
		await AppSqlAsync(
			pg,
			$"""
			create table {scope.Q("long")} (a int default 1, b text);
			comment on table {scope.Q("long")} is '{longComment}';
			create table {scope.Q("exact")} (a int);
			comment on table {scope.Q("exact")} is '{exactComment}';
			comment on column {scope.Q("long")}.b is '{longComment}';
			""");

		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));
		PostgreSqlCatalogPage<PostgreSqlRelationInfo> page = await session.ListRelationsAsync(scope.Name, cancellationToken: Token);

		string cut = Of(page, "long").Comment!;
		Assert.AreEqual(PostgreSqlCatalogLimits.MaxTextLength + 1, cut.Length);
		Assert.IsTrue(cut.EndsWith('\u2026'));
		Assert.AreEqual(exactComment, Of(page, "exact").Comment, "a text of exactly the bound is complete and not marked");

		PostgreSqlRelationDetails details = (await session.DescribeRelationAsync(scope.Name, "long", Token))!;
		Assert.IsTrue(Column(details, "b").Comment!.EndsWith('\u2026'));
		Assert.AreEqual(longComment[..PostgreSqlCatalogLimits.MaxTextLength] + "\u2026", Column(details, "b").Comment);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_query_of_a_view_is_cut_at_its_bound_and_the_details_say_so()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using Scope scope = await Scope.CreateAsync(pg);
		await AppSqlAsync(pg, $"do $$ begin execute 'create view {scope.Q("wide")} as select ' || (select string_agg(format('%L::text as %I', repeat('x', 150), 'column_' || i), ', ') from generate_series(1, {PostgreSqlCatalogLimits.MaxColumns}) i); end $$");

		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));
		PostgreSqlRelationDetails? details = await session.DescribeRelationAsync(scope.Name, "wide", Token);

		Assert.IsNotNull(details);
		Assert.IsTrue(details.IsTruncated);
		Assert.AreEqual(PostgreSqlCatalogLimits.MaxDefinitionLength + 1, details.ViewDefinition!.Length);
		Assert.IsTrue(details.ViewDefinition.EndsWith('\u2026'));
		Assert.Contains("SELECT", details.ViewDefinition, StringComparison.Ordinal);
		Assert.HasCount(PostgreSqlCatalogLimits.MaxColumns, details.Columns, "the columns are not cut, so the query alone is what the details say was cut");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_catalog_is_read_beside_the_transaction_of_a_dedicated_session_and_neither_sees_nor_disturbs_it()
	{
		string application = PgTest.UniqueName("fq");

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using Scope scope = await Scope.CreateAsync(pg);
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: true, dedicated: true, applicationName: application));
		_ = await session.ConnectAsync(Token);

		_ = await session.ExecuteAsync("begin", cancellationToken: Token);
		_ = await session.ExecuteAsync($"create table {scope.Q("inside")} (id int)", cancellationToken: Token);
		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, session.TransactionState);

		Assert.IsNull(await session.DescribeRelationAsync(scope.Name, "inside", Token), "what the person has not committed is not in the catalog that the explorer reads");
		Assert.IsEmpty((await session.ListRelationsAsync(scope.Name, cancellationToken: Token)).Items);
		Assert.AreEqual(PostgreSqlTransactionState.InTransaction, session.TransactionState, "reading the catalog neither ended nor failed the transaction");
		Assert.AreEqual(2, await ServerActivity.CountBackendsAsync(pg, application), "the person's connection and a second one for the catalog");

		_ = await session.ExecuteAsync("commit", cancellationToken: Token);

		Assert.IsNotNull(await session.DescribeRelationAsync(scope.Name, "inside", Token));
		Assert.AreEqual(PostgreSqlTransactionState.Idle, session.TransactionState);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_failed_transaction_of_a_dedicated_session_does_not_stop_the_catalog_from_being_read()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using Scope scope = await Scope.CreateAsync(pg);
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, dedicated: true));
		_ = await session.ConnectAsync(Token);

		_ = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ExecuteAsync("begin; select 1/0", cancellationToken: Token));

		Assert.AreEqual(PostgreSqlTransactionState.InFailedTransaction, session.TransactionState, "the person's own statement failed the block");
		Assert.IsNotEmpty((await session.ListSchemasAsync(Token)).Items);
		Assert.AreEqual(PostgreSqlTransactionState.InFailedTransaction, session.TransactionState, "reading the catalog did not change that");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_dedicated_session_that_allows_one_connection_cannot_read_the_catalog_beside_its_own()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, dedicated: true, maxConnections: 1));
		_ = await session.ConnectAsync(Token);

		InvalidOperationException refused = await Assert.ThrowsAsync<InvalidOperationException>(() => session.ListSchemasAsync(Token));

		Assert.Contains("MaxConnections", refused.Message, StringComparison.Ordinal);
		Assert.AreEqual("1", PgTest.Only(await session.ExecuteAsync("select 1", cancellationToken: Token)), "the session itself is as it was");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_pooled_session_that_allows_one_connection_reads_the_catalog_one_request_after_another()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using Scope scope = await Scope.CreateAsync(pg);
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, maxConnections: 1));

		Assert.IsNotEmpty((await session.ListSchemasAsync(Token)).Items);
		Assert.IsEmpty((await session.ListRelationsAsync(scope.Name, cancellationToken: Token)).Items);
		Assert.AreEqual("1", PgTest.Only(await session.ExecuteAsync("select 1", cancellationToken: Token)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_request_that_is_canceled_throws_and_the_session_keeps_working()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => session.ListSchemasAsync(canceled.Token));
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => session.ListRelationsAsync("public", cancellationToken: canceled.Token));
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => session.DescribeRelationAsync("public", "t", canceled.Token));

		Assert.IsNotEmpty((await session.ListSchemasAsync(Token)).Items);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_that_is_closed_refuses_catalog_requests()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));
		await session.DisposeAsync();

		await AssertSessionClosedAsync(() => session.ListSchemasAsync(Token));
		await AssertSessionClosedAsync(() => session.ListRelationsAsync("public", cancellationToken: Token));
		await AssertSessionClosedAsync(() => session.DescribeRelationAsync("public", "t", Token));
	}

	private static async Task AssertSessionClosedAsync(Func<Task> call)
	{
		ObjectDisposedException closed = await Assert.ThrowsExactlyAsync<ObjectDisposedException>(call);
		Assert.AreEqual(typeof(PostgreSqlSession).FullName, closed.ObjectName, "the session refused it; the driver below it was not asked");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_failure_that_is_not_about_the_server_passes_through_as_it_is_and_is_not_reported_as_one()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		CapturingLogger logger = new();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, logger: logger));
		InvalidOperationException defect = new("a defect of the reader");

		InvalidOperationException caught = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => session.ReadCatalogAsync<int>("test", (_, _) => throw defect, Token));

		Assert.AreSame(defect, caught, "the exception itself, not a copy and not a failure of the server");
		Assert.IsFalse(logger.Messages.Any(static message => message.Contains("operation failed", StringComparison.OrdinalIgnoreCase)), "a defect is not logged as a failure of the server");
		Assert.IsNotEmpty((await session.ListSchemasAsync(Token)).Items, "the connection went back to the pool");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_refuses_the_login_is_reported_as_for_a_statement()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, password: "not the password"));

		PostgreSqlException failure = await Assert.ThrowsAsync<PostgreSqlException>(() => session.ListSchemasAsync(Token));

		Assert.AreEqual(PostgreSqlFailureReason.AuthenticationFailed, failure.Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_relation_that_another_session_holds_locked_is_reported_in_seconds_while_the_lists_answer_and_its_details_come_back_with_the_commit()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using Scope scope = await Scope.CreateAsync(pg);
		await AppSqlAsync(pg, $"create table {scope.Q("t")} (a int primary key); insert into {scope.Q("t")} values (1)");
		CapturingLogger logger = new();
		await using PostgreSqlSession reader = PostgreSqlSession.Create(PgTest.Options(pg, maxConnections: 1, logger: logger));
		await using PostgreSqlSession writer = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: true, dedicated: true));
		_ = await writer.ConnectAsync(Token);

		// A change of the structure keeps the table exclusively locked until its commit, and what prints definitions and measures sizes needs a lock on the table.
		_ = await writer.ExecuteAsync("begin", cancellationToken: Token);
		_ = await writer.ExecuteAsync($"alter table {scope.Q("t")} add column b text", cancellationToken: Token);

		Stopwatch stopwatch = Stopwatch.StartNew();
		PostgreSqlException failure = await Assert.ThrowsAsync<PostgreSqlException>(() => reader.DescribeRelationAsync(scope.Name, "t", Token));
		TimeSpan took = stopwatch.Elapsed;

		Assert.AreEqual(PostgreSqlFailureReason.ServerError, failure.Reason);
		Assert.AreEqual("55P03", failure.SqlState);
		Assert.IsNotNull(failure.InnerException, "what the server said stays with the failure");
		Assert.Contains("Another session holds a lock", failure.Message, StringComparison.Ordinal);
		Assert.IsLessThan(TimeSpan.FromSeconds(10), took, "it gave up after its own timeout, not after the one of a command");
		Assert.HasCount(1, logger.Messages.Where(static message => message.Contains("operation failed: ServerError, SQLSTATE 55P03", StringComparison.Ordinal)), "the failure is logged with its SQLSTATE");
		Assert.DoesNotContain(scope.Name, logger.AllText, StringComparison.Ordinal);

		Assert.AreEqual("t", (await reader.ListRelationsAsync(scope.Name, cancellationToken: Token)).Items.Single().Name, "the lists need no such lock");
		Assert.IsNotEmpty((await reader.ListSchemasAsync(Token)).Items);
		Assert.AreEqual("0", PgTest.Only(await reader.ExecuteAsync("show lock_timeout", cancellationToken: Token)), "the timeout ended with the request; the only connection of the pool is back as it was");

		_ = await writer.ExecuteAsync("commit", cancellationToken: Token);
		PostgreSqlRelationDetails? after = await reader.DescribeRelationAsync(scope.Name, "t", Token);

		Assert.IsNotNull(after);
		Assert.HasCount(2, after.Columns);
		Assert.IsGreaterThan(0L, after.TotalSizeBytes ?? 0, "with the lock gone, the size is there");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_request_that_waits_for_a_lock_on_the_server_is_canceled_by_its_caller_at_once_and_the_session_goes_on()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using Scope scope = await Scope.CreateAsync(pg);
		await AppSqlAsync(pg, $"create table {scope.Q("t")} (a int primary key)");
		string application = PgTest.UniqueName("cancel");
		await using PostgreSqlSession reader = PostgreSqlSession.Create(PgTest.Options(pg, applicationName: application));
		await using PostgreSqlSession writer = PostgreSqlSession.Create(PgTest.Options(pg, allowWrites: true, dedicated: true));
		_ = await writer.ConnectAsync(Token);
		_ = await writer.ExecuteAsync("begin", cancellationToken: Token);
		_ = await writer.ExecuteAsync($"alter table {scope.Q("t")} add column b text", cancellationToken: Token);

		using CancellationTokenSource canceling = CancellationTokenSource.CreateLinkedTokenSource(Token);
		Task<PostgreSqlRelationDetails?> request = reader.DescribeRelationAsync(scope.Name, "t", canceling.Token);
		Assert.IsTrue(await ServerActivity.BecomesWaitingForLockAsync(pg, application, TimeSpan.FromSeconds(10)), "the request never waited for the lock, so there is nothing to cancel");

		// The request gives up by itself after two seconds, and with the caller's cancellation unheard it would end as canceled all the same, only later.
		Stopwatch stopwatch = Stopwatch.StartNew();
		await canceling.CancelAsync();
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => request);
		TimeSpan took = stopwatch.Elapsed;

		Assert.IsLessThan(TimeSpan.FromMilliseconds(1_500), took, "the cancellation reached the server");
		Assert.IsTrue(await ServerActivity.StopsWaitingForLockAsync(pg, application, TimeSpan.FromSeconds(10)), "the server went on waiting for a lock that nobody wants any more");
		Assert.AreEqual("t", (await reader.ListRelationsAsync(scope.Name, cancellationToken: Token)).Items.Single().Name, "the session goes on");

		_ = await writer.ExecuteAsync("rollback", cancellationToken: Token);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_request_that_waits_for_the_only_connection_of_the_pool_is_canceled_by_its_caller_and_the_session_goes_on()
	{
		const string Fragment = "pg_sleep(64)";

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, maxConnections: 1));
		using CancellationTokenSource sleeping = CancellationTokenSource.CreateLinkedTokenSource(Token);
		Task<QueryExecutionResult> holder = session.ExecuteAsync($"select {Fragment}", cancellationToken: sleeping.Token);
		Assert.IsTrue(await ServerActivity.BecomesActiveAsync(pg, Fragment, TimeSpan.FromSeconds(15)), "the statement that keeps the only connection never started");

		using CancellationTokenSource waiting = CancellationTokenSource.CreateLinkedTokenSource(Token);
		Task<PostgreSqlCatalogPage<PostgreSqlSchemaInfo>> request = session.ListSchemasAsync(waiting.Token);
		await Task.Delay(300, Token);
		Assert.IsFalse(request.IsCompleted, "there is no connection for it, so it waits; canceling it below proves something");

		// A request that did not hear its cancellation would wait for the connect timeout of ten seconds, and then be called canceled all the same.
		await waiting.CancelAsync();
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => request.WaitAsync(TimeSpan.FromSeconds(5), Token));

		await sleeping.CancelAsync();
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => holder.WaitAsync(TimeSpan.FromSeconds(15), Token));
		Assert.IsTrue(await ServerActivity.BecomesIdleAsync(pg, Fragment, TimeSpan.FromSeconds(15)));
		Assert.IsNotEmpty((await session.ListSchemasAsync(Token)).Items, "the connection is back in the pool and the request that gave up did not take it");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Disposing_the_session_ends_a_catalog_request_that_waits_for_a_connection()
	{
		const string Fragment = "pg_sleep(65)";

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, maxConnections: 1));
		Task<QueryExecutionResult> holder = session.ExecuteAsync($"select {Fragment}", cancellationToken: Token);
		Assert.IsTrue(await ServerActivity.BecomesActiveAsync(pg, Fragment, TimeSpan.FromSeconds(15)), "the statement that keeps the only connection never started");

		Task<PostgreSqlRelationDetails?> request = session.DescribeRelationAsync("public", "t", Token);
		await Task.Delay(300, Token);
		Assert.IsFalse(request.IsCompleted, "there is no connection for it, so it waits; disposing below proves something");

		Stopwatch stopwatch = Stopwatch.StartNew();
		await session.DisposeAsync();
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => request.WaitAsync(TimeSpan.FromSeconds(15), Token));
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => holder.WaitAsync(TimeSpan.FromSeconds(15), Token));
		stopwatch.Stop();

		Assert.IsLessThan(10_000L, stopwatch.ElapsedMilliseconds);
		Assert.IsTrue(await ServerActivity.BecomesIdleAsync(pg, Fragment, TimeSpan.FromSeconds(15)), "disposal left the statement running on the server");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Requests_made_at_the_same_time_share_the_connections_of_the_pool_and_all_complete()
	{
		string application = PgTest.UniqueName("fq");

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using Scope scope = await Scope.CreateAsync(pg);
		await AppSqlAsync(pg, $"create table {scope.Q("a")} (id int primary key); create table {scope.Q("b")} (id int)");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, maxConnections: 2, applicationName: application));

		Task[] requests =
		[
			.. Enumerable.Range(0, 30).Select(async i =>
			{
				switch (i % 3)
				{
					case 0:
						Assert.IsNotEmpty((await session.ListSchemasAsync(Token)).Items);
						break;
					case 1:
						Assert.HasCount(2, (await session.ListRelationsAsync(scope.Name, cancellationToken: Token)).Items);
						break;
					default:
						Assert.AreEqual("a", (await session.DescribeRelationAsync(scope.Name, "a", Token))!.Relation.Name);
						break;
				}
			}),
		];
		await Task.WhenAll(requests);

		Assert.IsLessThanOrEqualTo(2, await ServerActivity.CountBackendsAsync(pg, application), "thirty requests did not open more connections than the session allows");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Names_that_are_not_names_are_refused_before_anything_is_sent()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		string application = PgTest.UniqueName("refused");
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, applicationName: application));

		// The exact type and the name of the parameter: a refusal by the driver would be another exception, and would come after a connection was made.
		await AssertRefusedAsync(() => session.ListRelationsAsync(string.Empty, cancellationToken: Token), "schema");
		await AssertRefusedAsync(() => session.ListRelationsAsync("a\0b", cancellationToken: Token), "schema");
		await AssertRefusedAsync(() => session.ListRelationsAsync("\uDE00", cancellationToken: Token), "schema");
		await AssertRefusedAsync(() => session.ListRelationsAsync("public", "a\0b", Token), "nameContains");
		await AssertRefusedAsync(() => session.ListRelationsAsync("public", "a\uD83D", Token), "nameContains");
		await AssertRefusedAsync(() => session.ListRelationsAsync("public", "\uDE00b", Token), "nameContains");
		await AssertRefusedAsync(() => session.DescribeRelationAsync(string.Empty, "t", Token), "schema");
		await AssertRefusedAsync(() => session.DescribeRelationAsync("public", string.Empty, Token), "relation");
		await AssertRefusedAsync(() => session.DescribeRelationAsync("public", "t\0", Token), "relation");
		await AssertRefusedAsync(() => session.DescribeRelationAsync("public", "t\uD83D", Token), "relation");
		_ = await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => session.ListRelationsAsync(null!, cancellationToken: Token));
		_ = await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => session.DescribeRelationAsync("public", null!, Token));

		Assert.AreEqual(0, await ServerActivity.CountBackendsAsync(pg, application), "nothing was sent: no connection was made");
	}

	private static async Task AssertRefusedAsync(Func<Task> call, string parameter)
	{
		ArgumentException refused = await Assert.ThrowsExactlyAsync<ArgumentException>(call);
		Assert.AreEqual(parameter, refused.ParamName);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_log_says_what_was_read_and_never_a_name_a_comment_or_a_definition()
	{
		string distinctive = "distinct" + Guid.NewGuid().ToString("N");

		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using Scope scope = await Scope.CreateAsync(pg, "s_" + distinctive);
		await AppSqlAsync(pg, $"create table {scope.Q("t_" + distinctive)} (c_{distinctive} int default 7); comment on table {scope.Q("t_" + distinctive)} is 'comment {distinctive}'; create view {scope.Q("v_" + distinctive)} as select c_{distinctive} from {scope.Q("t_" + distinctive)}");
		CapturingLogger logger = new();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg, logger: logger));

		_ = await session.ListSchemasAsync(Token);
		_ = await session.ListRelationsAsync(scope.Name, distinctive, Token);
		_ = await session.DescribeRelationAsync(scope.Name, "t_" + distinctive, Token);
		_ = await session.DescribeRelationAsync(scope.Name, "v_" + distinctive, Token);

		Assert.DoesNotContain(distinctive, logger.AllText, StringComparison.Ordinal);
		Assert.HasCount(1, logger.Messages.Where(static message => message.Contains("Catalog read: schemas", StringComparison.Ordinal)));
		Assert.HasCount(1, logger.Messages.Where(static message => message.Contains("Catalog read: relations", StringComparison.Ordinal)));
		Assert.HasCount(2, logger.Messages.Where(static message => message.Contains("Catalog read: relation details", StringComparison.Ordinal)));
	}

	private async Task AssertNamesAsync(PostgreSqlSession session, Scope scope, string filter, params string[] expected)
	{
		PostgreSqlCatalogPage<PostgreSqlRelationInfo> page = await session.ListRelationsAsync(scope.Name, filter, Token);
		CollectionAssert.AreEquivalent(expected, page.Items.Select(static relation => relation.Name).ToArray(), $"filter {filter}");
	}

	private static PostgreSqlRelationInfo Of(PostgreSqlCatalogPage<PostgreSqlRelationInfo> page, string name)
		=> page.Items.Single(relation => relation.Name == name);

	private static PostgreSqlColumnInfo Column(PostgreSqlRelationDetails details, string name)
		=> details.Columns.Single(column => column.Name == name);

	private static void AssertOrdinalOrder(IEnumerable<string> names)
	{
		string[] list = [.. names];
		string[] sorted = [.. list.Order(StringComparer.Ordinal)];
		CollectionAssert.AreEqual(sorted, list, "ordered by name, byte by byte");
	}

	private static async Task<int> DefinitionLengthAsync(PostgreSqlFixture pg, Scope scope, string view)
		=> int.Parse((await AdminSqlAsync(pg, $"select length(pg_get_viewdef('{scope.Q(view)}'::regclass, true))")).Trim(), System.Globalization.CultureInfo.InvariantCulture);

	private static async Task<int> CountAsync(PostgreSqlFixture pg, string fromAndWhere)
		=> int.Parse((await AdminSqlAsync(pg, "select count(*) from " + fromAndWhere)).Trim(), System.Globalization.CultureInfo.InvariantCulture);

	private static Task<string> AppSqlAsync(PostgreSqlFixture pg, string sql)
		=> pg.RunPsqlAsync(sql, user: PostgreSqlFixture.AppUser, database: PostgreSqlFixture.DatabaseName);

	private static Task<string> AdminSqlAsync(PostgreSqlFixture pg, string sql)
		=> pg.RunPsqlAsync(sql, database: PostgreSqlFixture.DatabaseName);

	/// <summary>A schema of the test's own, dropped with everything in it when the test ends.</summary>
	private sealed class Scope : IAsyncDisposable
	{
		private readonly PostgreSqlFixture _pg;

		private Scope(PostgreSqlFixture pg, string name)
		{
			_pg = pg;
			Name = name;
		}

		public string Name { get; }

		public static async Task<Scope> CreateAsync(PostgreSqlFixture pg, string? name = null)
		{
			name ??= PgTest.UniqueName("cat");
			await AppSqlAsync(pg, $"create schema {PostgreSqlIdentifier.Quote(name)}");
			return new Scope(pg, name);
		}

		/// <summary>The name of a relation of the schema, for use in SQL.</summary>
		public string Q(string relation)
			=> PostgreSqlIdentifier.Qualify(Name, relation);

		public async ValueTask DisposeAsync()
			=> _ = await AppSqlAsync(_pg, $"drop schema if exists {PostgreSqlIdentifier.Quote(Name)} cascade");
	}
}
