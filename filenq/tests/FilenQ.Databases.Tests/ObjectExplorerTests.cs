// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Text.RegularExpressions;
using FilenQ.Sql.PostgreSql;
using Microsoft.Extensions.Logging;

namespace FilenQ.Databases.Tests;

/// <summary>
/// The logic of the object list and the details pane, with catalogs that answer at once, late, never and wrongly. A held request is answered by the test, so that the order in which
/// answers arrive is the test's and not the clock's.
/// </summary>
[TestClass]
public sealed class ObjectExplorerTests
{
	public TestContext TestContext { get; set; } = null!;

	/// <summary>A database with two user schemas and two system ones; <c>sales</c> holds one relation of every kind.</summary>
	private static ExplorerHarness Sample()
	{
		ExplorerHarness h = new();

		h.Catalog.Schemas.AddRange([Cat.Schema("public"), Cat.Schema("sales"), Cat.Schema("pg_catalog", system: true), Cat.Schema("information_schema", system: true)]);
		h.Catalog.Relations["public"] = [];
		h.Catalog.Relations["sales"] =
		[
			Cat.Rel("sales", "customers", rows: 120),
			Cat.Rel("sales", "customers_id_seq", PostgreSqlRelationKind.Sequence),
			Cat.Rel("sales", "order_items", partition: true),
			Cat.Rel("sales", "orders", PostgreSqlRelationKind.PartitionedTable),
			Cat.Rel("sales", "orders_by_day", PostgreSqlRelationKind.MaterializedView),
			Cat.Rel("sales", "orders_view", PostgreSqlRelationKind.View),
			Cat.Rel("sales", "remote_prices", PostgreSqlRelationKind.ForeignTable),
		];
		h.Catalog.Relations["pg_catalog"] = [Cat.Rel("pg_catalog", "pg_class")];

		return h;
	}

	private static async Task<ExplorerHarness> AttachedAsync()
	{
		ExplorerHarness h = Sample();

		await h.Explorer.AttachAsync(h.Catalog);

		return h;
	}

	private static readonly string[] SalesOpen =
	[
		"[+] public",
		"[-] sales",
		"  [-] Tables (3)",
		"    customers",
		"    order_items (partition)",
		"    orders (partitioned)",
		"  [-] Views (1)",
		"    orders_view (View)",
		"  [-] MaterializedViews (1)",
		"    orders_by_day (MaterializedView)",
		"  [-] ForeignTables (1)",
		"    remote_prices (ForeignTable)",
		"  [+] Sequences (1)",
	];

	[TestMethod]
	public void A_new_explorer_is_not_connected_and_shows_nothing()
	{
		using ExplorerHarness h = new();
		ObjectExplorerSnapshot snapshot = h.Snapshot;

		Assert.AreEqual(ObjectExplorerState.NotConnected, snapshot.State);
		Assert.IsGreaterThan(0, snapshot.Revision, "a window that has seen nothing has seen revision 0, and this one is news to it");
		Assert.IsEmpty(snapshot.Rows);
		Assert.IsNull(snapshot.Failure);
		Assert.IsNull(snapshot.Selection);
		Assert.AreEqual(string.Empty, snapshot.Filter);
		Assert.IsFalse(snapshot.ShowSystemSchemas);
		Assert.IsFalse(snapshot.IsBusy);
		Assert.AreEqual(ObjectDetailsState.None, snapshot.Details.State);
		Assert.IsEmpty(h.Events, "nothing changed, so nothing was announced");
	}

	[TestMethod]
	public async Task Attaching_a_catalog_reads_the_schemas_and_lists_the_user_ones_and_leaves_the_relations_unread()
	{
		using ExplorerHarness h = Sample();
		Task attached = h.Explorer.AttachAsync(h.Catalog);

		await attached;

		Assert.AreEqual(ObjectExplorerState.Ready, h.Snapshot.State);
		CollectionAssert.AreEqual(new[] { "[+] public", "[+] sales" }, h.Rows.ToArray(), "the system schemas are hidden until the person asks");
		Assert.IsFalse(h.Snapshot.IsBusy);
		Assert.HasCount(1, h.Catalog.Calls, "one request for the schemas and none for the relations: they are read when a schema is opened");
		Assert.AreEqual(CatalogCallKind.Schemas, h.Catalog.Calls[0].Kind);
		Assert.IsFalse(h.Catalog.Calls[0].IsCanceled);
		Assert.IsTrue(h.Catalog.Calls[0].Token.CanBeCanceled, "the explorer can stop it");

		IReadOnlyList<ObjectExplorerSnapshot> events = h.Events;

		Assert.HasCount(2, events, "loading, then ready");
		Assert.AreEqual(ObjectExplorerState.Loading, events[0].State);
		Assert.IsTrue(events[0].IsBusy);
		Assert.IsEmpty(events[0].Rows);
		Assert.AreEqual(ObjectExplorerState.Ready, events[1].State);
		Assert.IsGreaterThan(events[0].Revision, events[1].Revision);
	}

	[TestMethod]
	public async Task The_rows_of_a_schema_that_is_open_are_its_groups_by_kind_and_the_relations_of_the_groups_that_are_open()
	{
		using ExplorerHarness h = await AttachedAsync();

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		CollectionAssert.AreEqual(SalesOpen, h.Rows.ToArray());
		Assert.HasCount(1, h.Catalog.CallsFor("sales"));
		Assert.IsNull(h.Catalog.CallsFor("sales")[0].Argument, "no filter");

		ObjectExplorerRow[] rows = [.. h.Snapshot.Rows];

		CollectionAssert.AreEqual(new[] { 0, 0, 1, 2, 2, 2, 1, 2, 1, 2, 1, 2, 1 }, rows.Select(static row => row.Depth).ToArray());
		Assert.IsTrue(rows[0].IsExpandable);
		Assert.IsFalse(rows[0].IsExpanded);
		Assert.IsTrue(rows[1].IsExpanded);
		Assert.IsFalse(rows[3].IsExpandable, "a relation does not open");
		Assert.IsTrue(rows[2].IsExpandable, "a group does");
		Assert.IsTrue(rows.All(static row => row.IsSelectable));
		Assert.AreEqual("customers", rows[3].Relation!.Name);
		Assert.AreEqual(120, rows[3].Relation!.EstimatedRows);
		Assert.AreEqual(ObjectGroup.Tables, rows[2].Group);
		Assert.AreEqual(3, rows[2].Count);
		Assert.AreEqual(ObjectNodeKey.ForRelation("sales", "orders"), rows[5].Key);
		Assert.AreEqual(ObjectNodeKey.ForGroup("sales", ObjectGroup.Sequences), rows[12].Key);
		Assert.AreEqual(rows.Length, rows.Select(static row => row.Key).Distinct().Count(), "every row has a key of its own");

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Group("sales", ObjectGroup.Sequences), true);
		await h.Explorer.SetExpandedAsync(ExplorerHarness.Group("sales", ObjectGroup.Tables), false);

		CollectionAssert.AreEqual(
			new[]
			{
				"[+] public",
				"[-] sales",
				"  [+] Tables (3)",
				"  [-] Views (1)",
				"    orders_view (View)",
				"  [-] MaterializedViews (1)",
				"    orders_by_day (MaterializedView)",
				"  [-] ForeignTables (1)",
				"    remote_prices (ForeignTable)",
				"  [-] Sequences (1)",
				"    customers_id_seq (Sequence)",
			},
			h.Rows.ToArray());
		Assert.HasCount(1, h.Catalog.CallsFor("sales"), "opening a group asks nothing: what it shows was read");
	}

	[TestMethod]
	public void Every_kind_of_relation_is_listed_in_the_group_that_belongs_to_it_and_no_other_kind_is_known()
	{
		(PostgreSqlRelationKind Kind, ObjectGroup Group)[] expected =
		[
			(PostgreSqlRelationKind.Table, ObjectGroup.Tables),
			(PostgreSqlRelationKind.PartitionedTable, ObjectGroup.Tables),
			(PostgreSqlRelationKind.View, ObjectGroup.Views),
			(PostgreSqlRelationKind.MaterializedView, ObjectGroup.MaterializedViews),
			(PostgreSqlRelationKind.ForeignTable, ObjectGroup.ForeignTables),
			(PostgreSqlRelationKind.Sequence, ObjectGroup.Sequences),
		];

		Assert.HasCount(Enum.GetValues<PostgreSqlRelationKind>().Length, expected, "a new kind of relation needs a group, and this test needs the kind");

		foreach ((PostgreSqlRelationKind kind, ObjectGroup group) in expected)
			Assert.AreEqual(group, ObjectExplorer.GroupOf(kind), kind.ToString());

		_ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => ObjectExplorer.GroupOf((PostgreSqlRelationKind)99));
	}

	[TestMethod]
	public async Task A_schema_with_no_relations_says_so_and_a_group_that_has_none_is_not_listed()
	{
		using ExplorerHarness h = await AttachedAsync();

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("public"), true);

		CollectionAssert.AreEqual(new[] { "[-] public", "  … NoRelations", "[+] sales" }, h.Rows.ToArray());

		ObjectExplorerRow message = h.Snapshot.Rows[1];

		Assert.AreEqual(ObjectNodeKind.Message, message.Kind);
		Assert.IsFalse(message.IsSelectable);
		Assert.IsFalse(message.IsExpandable);
		Assert.AreEqual(ObjectNodeKey.ForMessage("public", ObjectMessage.NoRelations), message.Key);

		h.Catalog.Relations["public"] = [Cat.Rel("public", "only_a_view", PostgreSqlRelationKind.View)];

		await h.Explorer.RefreshAsync();

		CollectionAssert.AreEqual(new[] { "[-] public", "  [-] Views (1)", "    only_a_view (View)", "[+] sales" }, h.Rows.ToArray());
	}

	[TestMethod]
	public void No_message_can_be_selected_whatever_it_says_wherever_it_stands_and_with_or_without_a_failure_and_every_other_row_can()
	{
		DatabaseFailureDescription?[] failures = [null, new DatabaseFailureDescription("The objects could not be read", "A reason.")];

		foreach (ObjectMessage message in Enum.GetValues<ObjectMessage>())
		{
			foreach (int depth in new[] { 0, 1, 2 })
			{
				foreach (DatabaseFailureDescription? failure in failures)
				{
					ObjectExplorerRow row = new(ObjectNodeKey.ForMessage("sales", message), depth, IsExpandable: false, IsExpanded: false, IsSelected: false, Message: message, Failure: failure);

					Assert.IsFalse(row.IsSelectable, $"{message} at depth {depth}, failure: {failure is not null}");
				}
			}
		}

		Assert.IsTrue(new ObjectExplorerRow(ObjectNodeKey.ForSchema("sales"), 0, IsExpandable: true, IsExpanded: false, IsSelected: false).IsSelectable);
		Assert.IsTrue(new ObjectExplorerRow(ObjectNodeKey.ForGroup("sales", ObjectGroup.Views), 1, IsExpandable: true, IsExpanded: false, IsSelected: false).IsSelectable);
		Assert.IsTrue(new ObjectExplorerRow(ObjectNodeKey.ForRelation("sales", "orders"), 2, IsExpandable: false, IsExpanded: false, IsSelected: false).IsSelectable);
	}

	[TestMethod]
	public async Task A_list_of_relations_that_was_cut_says_so_after_the_groups_and_so_does_a_list_of_schemas()
	{
		using ExplorerHarness h = Sample();

		h.Catalog.CutLists.Add("public");
		h.Catalog.Relations["public"] = [Cat.Rel("public", "a")];
		h.Catalog.SchemasAreCut = true;

		await h.Explorer.AttachAsync(h.Catalog);
		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("public"), true);

		CollectionAssert.AreEqual(
			new[] { "[-] public", "  [-] Tables (1)", "    a", "  … RelationsCut", "[+] sales", "… SchemasCut" },
			h.Rows.ToArray());
		Assert.AreEqual(ObjectNodeKey.ForMessage(string.Empty, ObjectMessage.SchemasCut), h.Snapshot.Rows[^1].Key, "a message of the whole list belongs to no schema");
		Assert.AreEqual(ObjectNodeKey.ForMessage("public", ObjectMessage.RelationsCut), h.Snapshot.Rows[3].Key);
	}

	[TestMethod]
	public async Task Without_a_user_schema_the_list_says_there_is_none_until_the_system_schemas_are_asked_for_and_then_lists_them_after_the_user_ones()
	{
		using ExplorerHarness h = new();

		h.Catalog.Schemas.AddRange([Cat.Schema("pg_catalog", system: true), Cat.Schema("information_schema", system: true)]);
		h.Catalog.Relations["pg_catalog"] = [Cat.Rel("pg_catalog", "pg_class")];

		await h.Explorer.AttachAsync(h.Catalog);

		CollectionAssert.AreEqual(new[] { "… NoSchemas" }, h.Rows.ToArray());
		Assert.AreEqual(ObjectNodeKey.ForMessage(string.Empty, ObjectMessage.NoSchemas), h.Snapshot.Rows[0].Key);

		int events = h.Events.Count;

		await h.Explorer.SetShowSystemSchemasAsync(true);

		Assert.IsTrue(h.Snapshot.ShowSystemSchemas);
		CollectionAssert.AreEqual(new[] { "[+] pg_catalog (system)", "[+] information_schema (system)" }, h.Rows.ToArray());
		Assert.AreEqual(events + 1, h.Events.Count);

		await h.Explorer.SetShowSystemSchemasAsync(true);

		Assert.AreEqual(events + 1, h.Events.Count, "asking for what is so changes nothing");

		await h.Explorer.SetShowSystemSchemasAsync(false);

		CollectionAssert.AreEqual(new[] { "… NoSchemas" }, h.Rows.ToArray());
	}

	[TestMethod]
	public async Task A_system_schema_that_is_open_is_read_when_it_is_shown_and_not_while_it_is_hidden()
	{
		using ExplorerHarness h = await AttachedAsync();

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("pg_catalog"), true);

		Assert.IsEmpty(h.Catalog.CallsFor("pg_catalog"), "nobody sees it, so nobody asks");

		await h.Explorer.SetShowSystemSchemasAsync(true);

		CollectionAssert.AreEqual(
			new[] { "[+] public", "[+] sales", "[-] pg_catalog (system)", "  [-] Tables (1)", "    pg_class", "[+] information_schema (system)" },
			h.Rows.ToArray());
		Assert.HasCount(1, h.Catalog.CallsFor("pg_catalog"));

		await h.Explorer.SetShowSystemSchemasAsync(false);

		CollectionAssert.AreEqual(new[] { "[+] public", "[+] sales" }, h.Rows.ToArray());
		Assert.HasCount(1, h.Catalog.CallsFor("pg_catalog"), "hiding it asks nothing");
	}

	[TestMethod]
	public async Task Closing_a_schema_keeps_what_was_read_and_opening_it_again_shows_it_without_asking()
	{
		using ExplorerHarness h = await AttachedAsync();

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);
		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), false);

		CollectionAssert.AreEqual(new[] { "[+] public", "[+] sales" }, h.Rows.ToArray());

		int events = h.Events.Count;

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), false);

		Assert.AreEqual(events, h.Events.Count, "closing what is closed changes nothing");

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		CollectionAssert.AreEqual(SalesOpen, h.Rows.ToArray());
		Assert.HasCount(1, h.Catalog.CallsFor("sales"), "read once");

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		Assert.HasCount(1, h.Catalog.CallsFor("sales"), "opening what is open asks nothing");
	}

	[TestMethod]
	public async Task A_schema_whose_relations_could_not_be_read_says_so_and_opening_it_again_tries_again()
	{
		using ExplorerHarness h = await AttachedAsync();
		int failures = 1;

		h.Catalog.FailWith = call => call.Kind is CatalogCallKind.Relations && Interlocked.Decrement(ref failures) >= 0
			? new PostgreSqlException(PostgreSqlFailureReason.Timeout, "Timed out.")
			: null;

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		CollectionAssert.AreEqual(new[] { "[+] public", "[-] sales", "  … Failed: The server did not answer in time" }, h.Rows.ToArray());

		ObjectExplorerRow failed = h.Snapshot.Rows[2];

		Assert.AreEqual(ObjectMessage.Failed, failed.Message);
		Assert.IsNotNull(failed.Failure);
		Assert.Contains("time limit", failed.Failure.Message, StringComparison.Ordinal);
		Assert.IsFalse(h.Snapshot.IsBusy);

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		Assert.HasCount(1, h.Catalog.CallsFor("sales"), "it is open already: nothing is asked again by being asked to open");

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), false);
		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		Assert.HasCount(2, h.Catalog.CallsFor("sales"), "closed and opened again: it tries again");
		CollectionAssert.AreEqual(SalesOpen, h.Rows.ToArray());
	}

	[TestMethod]
	public async Task A_schema_that_is_opened_before_a_connection_is_attached_is_remembered_and_read_when_it_is_listed_and_one_that_is_never_listed_is_never_asked_for()
	{
		using ExplorerHarness h = Sample();

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);
		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("dropped_long_ago"), true);
		await h.Explorer.SetExpandedAsync(ExplorerHarness.Group("sales", ObjectGroup.Sequences), true);

		Assert.IsEmpty(h.Catalog.Calls);
		Assert.IsEmpty(h.Snapshot.Rows, "nothing is attached, so nothing is shown");
		Assert.AreEqual(ObjectExplorerState.NotConnected, h.Snapshot.State);

		await h.Explorer.AttachAsync(h.Catalog);

		CollectionAssert.AreEqual(new[] { CatalogCallKind.Schemas, CatalogCallKind.Relations }, h.Catalog.Calls.Select(static call => call.Kind).ToArray(), "the schemas first: the relations are asked for what is listed");
		Assert.AreEqual("sales", h.Catalog.Calls[1].Schema);
		Assert.Contains("    customers_id_seq (Sequence)", h.Rows, "the group that was opened before is open");
		Assert.Contains("[-] sales", h.Rows);
	}

	[TestMethod]
	public async Task What_the_person_opened_is_kept_when_the_connection_is_lost_and_the_next_one_shows_the_same_tree()
	{
		using ExplorerHarness h = await AttachedAsync();

		h.Catalog.Details[("sales", "orders")] = Cat.Detail(h.Catalog.Relations["sales"][3], "id", "total");

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);
		await h.Explorer.SetExpandedAsync(ExplorerHarness.Group("sales", ObjectGroup.Tables), false);
		await h.Explorer.SetExpandedAsync(ExplorerHarness.Group("sales", ObjectGroup.Sequences), true);
		await h.Explorer.SelectAsync(ExplorerHarness.Relation("sales", "orders_view"));
		await h.Explorer.SetFilterAsync("order");
		await h.Explorer.SetShowSystemSchemasAsync(true);

		string[] before = [.. h.Rows];

		h.Explorer.Detach();

		ObjectExplorerSnapshot detached = h.Snapshot;

		Assert.AreEqual(ObjectExplorerState.NotConnected, detached.State);
		Assert.IsEmpty(detached.Rows);
		Assert.AreEqual(ObjectDetailsState.None, detached.Details.State, "there is nothing to show the details of");
		Assert.AreEqual(ObjectNodeKey.ForRelation("sales", "orders_view"), detached.Selection, "what was selected stays selected");
		Assert.AreEqual("order", detached.Filter);
		Assert.IsTrue(detached.ShowSystemSchemas);

		FakeCatalog next = new();

		next.Schemas.AddRange(h.Catalog.Schemas);

		foreach ((string schema, List<PostgreSqlRelationInfo> relations) in h.Catalog.Relations)
			next.Relations[schema] = [.. relations];

		await h.Explorer.AttachAsync(next);

		CollectionAssert.AreEqual(before, h.Rows.ToArray(), "the same tree: what was open is open, with the filter that was set");
		Assert.IsTrue(next.Calls.All(static call => call.Kind is not CatalogCallKind.Relations || call.Argument == "order"), "the relations are read with the filter");
		Assert.AreEqual(1, next.CallsOf(CatalogCallKind.Describe).Count, "the details of the selected relation are read again");
		Assert.AreEqual(ObjectDetailsState.Missing, h.Snapshot.Details.State, "this catalog knows no such relation");
	}

	[TestMethod]
	public async Task Attaching_the_same_catalog_again_does_nothing_and_attaching_another_forgets_what_the_first_said_and_stops_what_it_was_asked()
	{
		using ExplorerHarness h = Sample();

		h.Catalog.Holds = static call => call.Kind is CatalogCallKind.Relations;

		await h.Explorer.AttachAsync(h.Catalog);

		int calls = h.Catalog.Calls.Count;
		int events = h.Events.Count;

		await h.Explorer.AttachAsync(h.Catalog);

		Assert.AreEqual(calls, h.Catalog.Calls.Count);
		Assert.AreEqual(events, h.Events.Count);

		Task opening = h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);
		CatalogCall waiting = h.Catalog.Last(CatalogCallKind.Relations);

		Assert.IsFalse(waiting.IsCanceled);

		FakeCatalog other = new();

		other.Schemas.Add(Cat.Schema("elsewhere"));

		Task attached = h.Explorer.AttachAsync(other);

		Assert.IsTrue(waiting.IsCanceled, "the request to the first catalog was asked to stop");
		Assert.AreEqual(ObjectExplorerState.Ready, h.Snapshot.State);
		CollectionAssert.AreEqual(new[] { "[+] elsewhere" }, h.Rows.ToArray(), "nothing of the first catalog is left");

		await attached;
		await opening;

		Assert.HasCount(1, other.Calls, "the schema that was open is not listed by the other catalog, so its relations are not asked for");
		Assert.HasCount(1, h.Catalog.Calls.Where(static call => call.Kind is CatalogCallKind.Schemas).ToArray());
	}

	[TestMethod]
	public async Task A_filter_goes_to_the_catalog_for_every_schema_that_is_open_and_for_those_opened_later_and_the_relations_are_read_again_without_it_when_it_is_cleared()
	{
		using ExplorerHarness h = await AttachedAsync();

		h.Catalog.Relations["public"] = [Cat.Rel("public", "Orders_archive"), Cat.Rel("public", "users")];

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("public"), true);
		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		int calls = h.Catalog.Calls.Count;

		await h.Explorer.SetFilterAsync("ORDER");

		Assert.AreEqual("ORDER", h.Snapshot.Filter);
		Assert.AreEqual(calls + 2, h.Catalog.Calls.Count, "each open schema is read again, with the filter");
		Assert.IsTrue(h.Catalog.Calls.Skip(calls).All(static call => call.Kind is CatalogCallKind.Relations && call.Argument == "ORDER"));
		CollectionAssert.AreEqual(
			new[]
			{
				"[-] public",
				"  [-] Tables (1)",
				"    Orders_archive",
				"[-] sales",
				"  [-] Tables (2)",
				"    order_items (partition)",
				"    orders (partitioned)",
				"  [-] Views (1)",
				"    orders_view (View)",
				"  [-] MaterializedViews (1)",
				"    orders_by_day (MaterializedView)",
			},
			h.Rows.ToArray());

		await h.Explorer.SetFilterAsync("users");

		CollectionAssert.AreEqual(new[] { "[-] public", "  [-] Tables (1)", "    users", "[-] sales", "  … NoMatch" }, h.Rows.ToArray());

		await h.Explorer.SetFilterAsync(null);

		Assert.AreEqual(string.Empty, h.Snapshot.Filter);
		Assert.IsNull(h.Catalog.Last(CatalogCallKind.Relations).Argument, "no filter is no filter, not an empty one");
		Assert.Contains("    customers", h.Rows);
		Assert.Contains("    users", h.Rows);
	}

	[TestMethod]
	public async Task A_filter_is_trimmed_and_the_same_filter_again_asks_nothing_and_changes_nothing()
	{
		using ExplorerHarness h = await AttachedAsync();

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);
		await h.Explorer.SetFilterAsync("  \t or  ");

		Assert.AreEqual("or", h.Snapshot.Filter);

		int calls = h.Catalog.Calls.Count;
		int events = h.Events.Count;

		await h.Explorer.SetFilterAsync("or");
		await h.Explorer.SetFilterAsync(" or ");

		Assert.AreEqual(calls, h.Catalog.Calls.Count);
		Assert.AreEqual(events, h.Events.Count);

		await h.Explorer.SetFilterAsync("   ");

		Assert.AreEqual(string.Empty, h.Snapshot.Filter, "white space is no filter");
		Assert.AreEqual(calls + 1, h.Catalog.Calls.Count);

		await h.Explorer.SetFilterAsync("");

		Assert.AreEqual(calls + 1, h.Catalog.Calls.Count, "no filter again is nothing new");
	}

	[TestMethod]
	public async Task A_filter_that_matches_nothing_says_so_while_a_schema_with_no_relations_says_something_else()
	{
		using ExplorerHarness h = await AttachedAsync();

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("public"), true);
		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		Assert.Contains("  … NoRelations", h.Rows);

		await h.Explorer.SetFilterAsync("zzz");

		CollectionAssert.AreEqual(new[] { "[-] public", "  … NoMatch", "[-] sales", "  … NoMatch" }, h.Rows.ToArray());
		Assert.AreEqual(ObjectMessage.NoMatch, h.Snapshot.Rows[1].Message);
	}

	[TestMethod]
	public async Task A_filter_that_no_name_can_contain_matches_nothing_and_the_catalog_is_not_asked()
	{
		using ExplorerHarness h = await AttachedAsync();

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		int calls = h.Catalog.Calls.Count;

		await h.Explorer.SetFilterAsync("or\0der");

		Assert.AreEqual(calls, h.Catalog.Calls.Count, "PostgreSQL cannot have a NUL in a name: nothing can match, and the library would refuse the request");
		CollectionAssert.AreEqual(new[] { "[+] public", "[-] sales", "  … NoMatch" }, h.Rows.ToArray());
		Assert.IsFalse(h.Snapshot.IsBusy);

		await h.Explorer.SetFilterAsync("or\uD800");

		Assert.AreEqual(calls, h.Catalog.Calls.Count, "half of a surrogate pair is no text either");
		CollectionAssert.AreEqual(new[] { "[+] public", "[-] sales", "  … NoMatch" }, h.Rows.ToArray());

		await h.Explorer.SetFilterAsync("or\uD83D\uDE00");

		Assert.AreEqual(calls + 1, h.Catalog.Calls.Count, "a whole pair is text, and is asked for");

		await h.Explorer.SetFilterAsync(string.Empty);

		Assert.AreEqual(calls + 2, h.Catalog.Calls.Count);
		CollectionAssert.AreEqual(SalesOpen, h.Rows.ToArray());
	}

	[TestMethod]
	public async Task A_filter_drops_what_was_read_for_a_schema_that_is_closed_so_that_opening_it_reads_it_with_the_filter()
	{
		using ExplorerHarness h = await AttachedAsync();

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);
		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), false);
		await h.Explorer.SetFilterAsync("cust");

		Assert.HasCount(1, h.Catalog.CallsFor("sales"), "a closed schema is not read for a filter");

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		Assert.HasCount(2, h.Catalog.CallsFor("sales"));
		Assert.AreEqual("cust", h.Catalog.CallsFor("sales")[1].Argument);
		CollectionAssert.AreEqual(new[] { "[+] public", "[-] sales", "  [-] Tables (1)", "    customers", "  [+] Sequences (1)" }, h.Rows.ToArray());
	}

	[TestMethod]
	public async Task When_the_filter_changes_the_relations_that_were_read_are_dropped_at_once_and_the_new_ones_replace_them_when_they_arrive()
	{
		using ExplorerHarness h = await AttachedAsync();

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		h.Catalog.Holds = static call => call.Kind is CatalogCallKind.Relations;

		Task filtering = h.Explorer.SetFilterAsync("view");

		Assert.IsTrue(h.Snapshot.IsBusy);
		CollectionAssert.AreEqual(new[] { "[+] public", "[-] sales", "  … Loading" }, h.Rows.ToArray(), "rows that do not match the filter are not shown while the answer is awaited");

		h.Catalog.Last(CatalogCallKind.Relations).Release();
		await filtering;

		Assert.IsFalse(h.Snapshot.IsBusy);
		CollectionAssert.AreEqual(new[] { "[+] public", "[-] sales", "  [-] Views (1)", "    orders_view (View)" }, h.Rows.ToArray());
	}

	[TestMethod]
	public async Task An_answer_to_an_old_filter_that_arrives_after_the_answer_to_the_new_one_is_not_used_and_the_old_request_was_asked_to_stop()
	{
		using ExplorerHarness h = await AttachedAsync();

		h.Catalog.IgnoresCancellation = true;

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		h.Catalog.Holds = static call => call.Kind is CatalogCallKind.Relations;

		Task first = h.Explorer.SetFilterAsync("customers");
		CatalogCall old = h.Catalog.Last(CatalogCallKind.Relations);
		Task second = h.Explorer.SetFilterAsync("remote");
		CatalogCall current = h.Catalog.Last(CatalogCallKind.Relations);

		Assert.AreEqual("customers", old.Argument);
		Assert.AreEqual("remote", current.Argument);
		Assert.IsTrue(old.IsCanceled, "the explorer asked the request that was made worthless to stop");
		Assert.IsFalse(current.IsCanceled);

		current.Release();
		old.Release();
		await Task.WhenAll(first, second);

		CollectionAssert.AreEqual(new[] { "[+] public", "[-] sales", "  [-] ForeignTables (1)", "    remote_prices (ForeignTable)" }, h.Rows.ToArray(), "the answer to the question that was asked last is the one that stands");
		Assert.IsFalse(h.Snapshot.IsBusy);
	}

	[TestMethod]
	public async Task An_answer_to_an_old_filter_that_arrives_before_the_answer_to_the_new_one_is_not_used_either()
	{
		using ExplorerHarness h = await AttachedAsync();

		h.Catalog.IgnoresCancellation = true;

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		h.Catalog.Holds = static call => call.Kind is CatalogCallKind.Relations;

		Task first = h.Explorer.SetFilterAsync("customers");
		CatalogCall old = h.Catalog.Last(CatalogCallKind.Relations);
		Task second = h.Explorer.SetFilterAsync("remote");
		CatalogCall current = h.Catalog.Last(CatalogCallKind.Relations);

		old.Release();

		CollectionAssert.AreEqual(new[] { "[+] public", "[-] sales", "  … Loading" }, h.Rows.ToArray(), "the late answer to the old question is not what the person waits for");
		Assert.IsTrue(h.Snapshot.IsBusy);

		current.Release();
		await Task.WhenAll(first, second);

		CollectionAssert.AreEqual(new[] { "[+] public", "[-] sales", "  [-] ForeignTables (1)", "    remote_prices (ForeignTable)" }, h.Rows.ToArray());
	}

	[TestMethod]
	public async Task A_request_that_a_closed_and_reopened_schema_made_worthless_does_not_leave_the_list_loading_for_good()
	{
		using ExplorerHarness h = await AttachedAsync();

		h.Catalog.Holds = static call => call.Kind is CatalogCallKind.Relations;

		Task opened = h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), false);
		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		Assert.HasCount(1, h.Catalog.CallsFor("sales"), "closing keeps the request: it is still wanted when the schema is opened again");

		h.Catalog.Last(CatalogCallKind.Relations).Release();
		await opened;

		CollectionAssert.AreEqual(SalesOpen, h.Rows.ToArray());
		Assert.IsFalse(h.Snapshot.IsBusy);
	}

	[TestMethod]
	public async Task Answers_that_arrive_after_the_connection_was_replaced_are_not_used_and_the_requests_were_asked_to_stop()
	{
		using ExplorerHarness h = Sample();

		h.Catalog.IgnoresCancellation = true;
		h.Catalog.Holds = static _ => true;

		Task first = h.Explorer.AttachAsync(h.Catalog);
		CatalogCall old = h.Catalog.Last(CatalogCallKind.Schemas);

		FakeCatalog other = new();

		other.Schemas.Add(Cat.Schema("fresh"));

		Task second = h.Explorer.AttachAsync(other);

		Assert.IsTrue(old.IsCanceled);

		old.Release();

		Assert.AreEqual(ObjectExplorerState.Ready, h.Snapshot.State);
		CollectionAssert.AreEqual(new[] { "[+] fresh" }, h.Rows.ToArray(), "what the replaced catalog said is not shown");

		await Task.WhenAll(first, second);

		Assert.HasCount(1, other.Calls);
		Assert.HasCount(1, h.Catalog.Calls, "the relations of the old catalog were never asked for, whatever its answer");
	}

	[TestMethod]
	public async Task Detaching_stops_what_is_being_read_empties_the_list_and_what_arrives_later_is_not_used()
	{
		using ExplorerHarness h = await AttachedAsync();

		h.Catalog.IgnoresCancellation = true;

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		h.Catalog.Holds = static _ => true;

		Task refreshing = h.Explorer.RefreshAsync();
		IReadOnlyList<CatalogCall> waiting = h.Catalog.Waiting;

		Assert.HasCount(2, waiting, "the schemas, and the relations of the schema that is open: what was listed before is asked for while the list is read again");

		h.Explorer.Detach();

		Assert.IsTrue(waiting.All(static call => call.IsCanceled));
		Assert.AreEqual(ObjectExplorerState.NotConnected, h.Snapshot.State);
		Assert.IsEmpty(h.Rows);
		Assert.IsFalse(h.Snapshot.IsBusy);

		int events = h.Events.Count;

		foreach (CatalogCall call in waiting)
			call.Release();

		await refreshing;

		Assert.AreEqual(events, h.Events.Count, "the answer of a connection that is gone changes nothing and is not announced");
		Assert.IsEmpty(h.Rows);
		Assert.AreEqual(ObjectExplorerState.NotConnected, h.Snapshot.State);

		h.Explorer.Detach();

		Assert.AreEqual(events, h.Events.Count, "detaching what is detached changes nothing");
	}

	[TestMethod]
	public async Task Disposing_stops_what_is_being_read_and_what_arrives_later_is_not_used_and_nothing_is_raised_again()
	{
		using ExplorerHarness h = await AttachedAsync();

		h.Catalog.IgnoresCancellation = true;
		h.Catalog.Holds = static call => call.Kind is CatalogCallKind.Relations;

		Task opening = h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);
		CatalogCall waiting = h.Catalog.Last(CatalogCallKind.Relations);

		h.Explorer.Dispose();

		Assert.IsTrue(waiting.IsCanceled);
		Assert.AreEqual(ObjectExplorerState.Disposed, h.Snapshot.State);
		Assert.IsEmpty(h.Snapshot.Rows);
		Assert.AreEqual(ObjectDetailsState.None, h.Snapshot.Details.State);

		int events = h.Events.Count;

		waiting.Release();
		await opening;

		Assert.AreEqual(ObjectExplorerState.Disposed, h.Snapshot.State);

		int calls = h.Catalog.Calls.Count;

		await h.Explorer.AttachAsync(h.Catalog);
		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("public"), true);
		await h.Explorer.SetExpandedAsync(ExplorerHarness.Group("sales", ObjectGroup.Tables), false);
		await h.Explorer.SelectAsync(ExplorerHarness.Relation("sales", "orders"));
		await h.Explorer.SetFilterAsync("x");
		await h.Explorer.SetShowSystemSchemasAsync(true);
		await h.Explorer.RefreshAsync();
		h.Explorer.Detach();
		h.Explorer.Dispose();

		Assert.AreEqual(events, h.Events.Count, "nothing is raised after disposal");
		Assert.AreEqual(calls, h.Catalog.Calls.Count, "nothing is asked after disposal");
		Assert.AreEqual(ObjectExplorerState.Disposed, h.Snapshot.State);
		Assert.AreEqual(string.Empty, h.Snapshot.Filter, "a call that does nothing changes nothing");
	}

	[TestMethod]
	public async Task Selecting_a_relation_reads_its_details_and_selecting_another_drops_the_first_ones_at_once_and_a_late_answer_for_the_first_is_not_used()
	{
		using ExplorerHarness h = await AttachedAsync();

		h.Catalog.IgnoresCancellation = true;
		h.Catalog.Details[("sales", "orders")] = Cat.Detail(h.Catalog.Relations["sales"][3], "id", "placed_at");
		h.Catalog.Details[("sales", "customers")] = Cat.Detail(h.Catalog.Relations["sales"][0], "id", "name", "email");

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);
		await h.Explorer.SelectAsync(ExplorerHarness.Relation("sales", "orders"));

		Assert.AreEqual(ObjectDetailsState.Loaded, h.Snapshot.Details.State);
		CollectionAssert.AreEqual(new[] { "id", "placed_at" }, h.Snapshot.Details.Relation!.Columns.Select(static column => column.Name).ToArray());
		Assert.AreEqual(ObjectNodeKey.ForRelation("sales", "orders"), h.Snapshot.Selection);
		Assert.Contains("    orders (partitioned) *", h.Rows, "the selected row is marked");
		Assert.AreEqual(1, h.Catalog.Calls.Count(static call => call.Kind is CatalogCallKind.Describe));
		Assert.AreEqual("orders", h.Catalog.Last(CatalogCallKind.Describe).Argument);

		h.Catalog.Holds = static call => call.Kind is CatalogCallKind.Describe;

		Task other = h.Explorer.SelectAsync(ExplorerHarness.Relation("sales", "customers"));

		Assert.AreEqual(ObjectDetailsState.Loading, h.Snapshot.Details.State, "the details of the relation that was selected before are not shown beside another name");
		Assert.IsNull(h.Snapshot.Details.Relation);
		Assert.IsTrue(h.Snapshot.IsBusy);
		Assert.DoesNotContain("    orders (partitioned) *", h.Rows);
		Assert.Contains("    customers *", h.Rows);

		Task third = h.Explorer.SelectAsync(ExplorerHarness.Relation("sales", "orders"));

		CatalogCall[] describes = [.. h.Catalog.CallsOf(CatalogCallKind.Describe)];

		Assert.HasCount(3, describes);
		Assert.IsTrue(describes[1].IsCanceled, "the request for customers was made worthless by the next selection");

		describes[1].Release();

		Assert.AreEqual(ObjectDetailsState.Loading, h.Snapshot.Details.State, "the late answer for customers is not for the relation that is selected");

		describes[2].Release();
		await Task.WhenAll(other, third);

		Assert.AreEqual(ObjectDetailsState.Loaded, h.Snapshot.Details.State);
		Assert.AreEqual("orders", h.Snapshot.Details.Relation!.Relation.Name);
	}

	[TestMethod]
	public async Task A_relation_that_is_not_there_any_more_is_reported_as_missing_and_a_refresh_finds_it_again_when_it_comes_back()
	{
		using ExplorerHarness h = await AttachedAsync();

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);
		await h.Explorer.SelectAsync(ExplorerHarness.Relation("sales", "orders"));

		Assert.AreEqual(ObjectDetailsState.Missing, h.Snapshot.Details.State);
		Assert.IsNull(h.Snapshot.Details.Relation);
		Assert.IsNull(h.Snapshot.Details.Failure);

		h.Catalog.Details[("sales", "orders")] = Cat.Detail(h.Catalog.Relations["sales"][3], "id");

		await h.Explorer.RefreshAsync();

		Assert.AreEqual(ObjectDetailsState.Loaded, h.Snapshot.Details.State);
	}

	[TestMethod]
	public async Task Selecting_a_schema_a_group_or_nothing_clears_the_details_and_stops_the_request_and_a_message_cannot_be_selected()
	{
		using ExplorerHarness h = await AttachedAsync();

		h.Catalog.Details[("sales", "orders")] = Cat.Detail(h.Catalog.Relations["sales"][3], "id");

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);
		await h.Explorer.SelectAsync(ExplorerHarness.Relation("sales", "orders"));

		Assert.AreEqual(ObjectDetailsState.Loaded, h.Snapshot.Details.State);
		Assert.HasCount(1, h.Catalog.CallsOf(CatalogCallKind.Describe));

		await h.Explorer.SelectAsync(ExplorerHarness.Schema("sales"));

		Assert.AreEqual(ObjectDetailsState.None, h.Snapshot.Details.State);
		Assert.AreEqual(ExplorerHarness.Schema("sales"), h.Snapshot.Selection);
		Assert.Contains("[-] sales *", h.Rows);

		await h.Explorer.SelectAsync(ExplorerHarness.Group("sales", ObjectGroup.Views));

		Assert.AreEqual(ObjectDetailsState.None, h.Snapshot.Details.State);
		Assert.Contains("  [-] Views (1) *", h.Rows);
		Assert.HasCount(1, h.Catalog.CallsOf(CatalogCallKind.Describe), "a schema and a group have no details: nothing was asked for them");

		int events = h.Events.Count;

		await h.Explorer.SelectAsync(ObjectNodeKey.ForMessage("public", ObjectMessage.NoRelations));

		Assert.AreEqual(ExplorerHarness.Group("sales", ObjectGroup.Views), h.Snapshot.Selection, "a message is not selected");
		Assert.AreEqual(events, h.Events.Count);

		h.Catalog.Holds = static call => call.Kind is CatalogCallKind.Describe;

		_ = h.Explorer.SelectAsync(ExplorerHarness.Relation("sales", "orders"));

		CatalogCall waiting = h.Catalog.Last(CatalogCallKind.Describe);

		await h.Explorer.SelectAsync(null);

		Assert.IsTrue(waiting.IsCanceled, "nothing is selected, so nothing needs its details");
		Assert.IsNull(h.Snapshot.Selection);
		Assert.AreEqual(ObjectDetailsState.None, h.Snapshot.Details.State);
		Assert.IsFalse(h.Snapshot.IsBusy);
		Assert.IsFalse(h.Snapshot.Rows.Any(static row => row.IsSelected));

		events = h.Events.Count;

		await h.Explorer.SelectAsync(null);

		Assert.AreEqual(events, h.Events.Count, "selecting nothing when nothing is selected changes nothing");
	}

	[TestMethod]
	public async Task Selecting_the_row_that_is_selected_asks_nothing_and_changes_nothing()
	{
		using ExplorerHarness h = await AttachedAsync();

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);
		await h.Explorer.SelectAsync(ExplorerHarness.Relation("sales", "orders"));

		int calls = h.Catalog.Calls.Count;
		int events = h.Events.Count;

		await h.Explorer.SelectAsync(ExplorerHarness.Relation("sales", "orders"));

		Assert.AreEqual(calls, h.Catalog.Calls.Count);
		Assert.AreEqual(events, h.Events.Count);
	}

	[TestMethod]
	public async Task The_selection_stays_and_so_do_its_details_while_the_filter_keeps_its_row_out_of_the_list()
	{
		using ExplorerHarness h = await AttachedAsync();

		h.Catalog.Details[("sales", "customers")] = Cat.Detail(h.Catalog.Relations["sales"][0], "id", "name");

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);
		await h.Explorer.SelectAsync(ExplorerHarness.Relation("sales", "customers"));
		await h.Explorer.SetFilterAsync("remote");

		Assert.DoesNotContain("    customers *", h.Rows);
		Assert.IsFalse(h.Snapshot.Rows.Any(static row => row.IsSelected));
		Assert.AreEqual(ObjectNodeKey.ForRelation("sales", "customers"), h.Snapshot.Selection);
		Assert.AreEqual(ObjectDetailsState.Loaded, h.Snapshot.Details.State, "the details are of the selection, not of what the list shows");

		await h.Explorer.SetFilterAsync(string.Empty);

		Assert.Contains("    customers *", h.Rows);
		Assert.AreEqual(1, h.Catalog.CallsOf(CatalogCallKind.Describe).Count, "the details were not read again");
	}

	[TestMethod]
	public async Task A_key_that_cannot_be_right_is_refused_and_a_key_of_a_schema_that_is_not_listed_is_remembered()
	{
		using ExplorerHarness h = await AttachedAsync();

		_ = Assert.ThrowsExactly<ArgumentException>(() => h.Explorer.SelectAsync(new ObjectNodeKey(ObjectNodeKind.Relation, "sales", string.Empty)));
		_ = Assert.ThrowsExactly<ArgumentException>(() => h.Explorer.SelectAsync(new ObjectNodeKey(ObjectNodeKind.Relation, "sales", "bad\0name")));
		_ = Assert.ThrowsExactly<ArgumentException>(() => h.Explorer.SelectAsync(new ObjectNodeKey(ObjectNodeKind.Schema, string.Empty, string.Empty)));
		_ = Assert.ThrowsExactly<ArgumentNullException>(() => h.Explorer.SelectAsync(default(ObjectNodeKey)));
		_ = Assert.ThrowsExactly<ArgumentException>(() => h.Explorer.SetExpandedAsync(new ObjectNodeKey(ObjectNodeKind.Schema, string.Empty, string.Empty), true));
		_ = Assert.ThrowsExactly<ArgumentException>(() => h.Explorer.SetExpandedAsync(new ObjectNodeKey(ObjectNodeKind.Group, string.Empty, string.Empty), true));
		_ = Assert.ThrowsExactly<ArgumentNullException>(() => h.Explorer.AttachAsync(null!));

		Assert.IsNull(h.Snapshot.Selection, "a key that was refused selected nothing");

		int events = h.Events.Count;

		// Closed as well as opened: a relation, a message and a group that does not exist all carry the number of the first group, which is open already.
		foreach (bool expanded in new[] { true, false })
		{
			await h.Explorer.SetExpandedAsync(ExplorerHarness.Relation("sales", "orders"), expanded);
			await h.Explorer.SetExpandedAsync(ObjectNodeKey.ForMessage("sales", ObjectMessage.Loading), expanded);
			await h.Explorer.SetExpandedAsync(new ObjectNodeKey(ObjectNodeKind.Group, "sales", string.Empty, 99), expanded);
		}

		Assert.AreEqual(events, h.Events.Count, "only a schema and a group of a known kind can be opened");
	}

	[TestMethod]
	public async Task Opening_a_group_that_is_open_or_closing_one_that_is_closed_asks_nothing_and_changes_nothing()
	{
		using ExplorerHarness h = await AttachedAsync();

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		int events = h.Events.Count;
		int calls = h.Catalog.Calls.Count;

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Group("sales", ObjectGroup.Tables), true);
		await h.Explorer.SetExpandedAsync(ExplorerHarness.Group("sales", ObjectGroup.Sequences), false);

		Assert.AreEqual(events, h.Events.Count, "the tables are open and the sequences are closed already");
		Assert.HasCount(calls, h.Catalog.Calls);
		CollectionAssert.AreEqual(SalesOpen, h.Rows.ToArray());

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Group("sales", ObjectGroup.Tables), false);
		await h.Explorer.SetExpandedAsync(ExplorerHarness.Group("sales", ObjectGroup.Tables), false);

		Assert.AreEqual(events + 1, h.Events.Count, "closing it once changes the list once");
	}

	[TestMethod]
	public async Task Every_call_after_disposal_does_nothing_and_a_second_disposal_is_nothing_either()
	{
		using ExplorerHarness h = await AttachedAsync();

		h.Explorer.Dispose();

		ObjectExplorerSnapshot disposed = h.Snapshot;
		int calls = h.Catalog.Calls.Count;

		Assert.AreEqual(ObjectExplorerState.Disposed, disposed.State);

		h.Explorer.Dispose();
		h.Explorer.Detach();

		await h.Explorer.AttachAsync(h.Catalog);
		await h.Explorer.AttachAsync(new FakeCatalog());
		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);
		await h.Explorer.SetExpandedAsync(ExplorerHarness.Group("sales", ObjectGroup.Views), false);
		await h.Explorer.SelectAsync(ExplorerHarness.Relation("sales", "orders"));
		await h.Explorer.SetFilterAsync("ord");
		await h.Explorer.SetShowSystemSchemasAsync(true);
		await h.Explorer.RefreshAsync();

		Assert.AreSame(disposed, h.Snapshot, "not one of them changed anything, so the snapshot is the very one that disposal left");
		Assert.HasCount(calls, h.Catalog.Calls, "and none of them asked a catalog");
	}

	[TestMethod]
	public async Task A_refresh_reads_the_schemas_the_open_relations_and_the_details_again_and_shows_what_was_read_until_the_new_answers_come()
	{
		using ExplorerHarness h = await AttachedAsync();

		h.Catalog.Details[("sales", "orders")] = Cat.Detail(h.Catalog.Relations["sales"][3], "id");

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);
		await h.Explorer.SelectAsync(ExplorerHarness.Relation("sales", "orders"));

		int schemaCalls = h.Catalog.CallsOf(CatalogCallKind.Schemas).Count;

		h.Catalog.Holds = static _ => true;

		Task refreshing = h.Explorer.RefreshAsync();

		Assert.IsTrue(h.Snapshot.IsBusy);
		Assert.AreEqual(ObjectExplorerState.Ready, h.Snapshot.State, "the schemas that were read stay until the new ones come");
		Assert.Contains("    customers", h.Rows);
		Assert.AreEqual(ObjectDetailsState.Loaded, h.Snapshot.Details.State, "so do the details");
		Assert.HasCount(schemaCalls + 1, h.Catalog.CallsOf(CatalogCallKind.Schemas));

		h.Catalog.Relations["sales"].Add(Cat.Rel("sales", "invoices"));
		h.Catalog.Schemas.Add(Cat.Schema("archive"));

		foreach (CatalogCall call in h.Catalog.Waiting.ToArray())
			call.Release();

		foreach (CatalogCall call in h.Catalog.Waiting.ToArray())
			call.Release();

		await refreshing;

		Assert.IsFalse(h.Snapshot.IsBusy);
		Assert.Contains("[+] archive", h.Rows);
		Assert.Contains("    invoices", h.Rows);
		Assert.HasCount(2, h.Catalog.CallsFor("sales"));
		Assert.AreEqual(2, h.Catalog.CallsOf(CatalogCallKind.Describe).Count);
	}

	[TestMethod]
	public async Task A_refresh_drops_what_was_read_for_a_closed_schema_and_does_nothing_without_a_connection()
	{
		using ExplorerHarness h = await AttachedAsync();

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);
		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), false);
		await h.Explorer.RefreshAsync();

		Assert.HasCount(1, h.Catalog.CallsFor("sales"), "a closed schema is not read again by a refresh");

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		Assert.HasCount(2, h.Catalog.CallsFor("sales"), "but it is read when it is opened, because what was read for it is gone");

		using ExplorerHarness idle = Sample();

		await idle.Explorer.RefreshAsync();

		Assert.IsEmpty(idle.Catalog.Calls);
		Assert.IsEmpty(idle.Events);
	}

	[TestMethod]
	public async Task A_schema_that_is_gone_after_a_refresh_leaves_the_list_and_what_the_person_opened_in_it_opens_again_when_it_is_back()
	{
		using ExplorerHarness h = await AttachedAsync();

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		PostgreSqlSchemaInfo sales = h.Catalog.Schemas[1];

		h.Catalog.Schemas.Remove(sales);

		await h.Explorer.RefreshAsync();

		CollectionAssert.AreEqual(new[] { "[+] public" }, h.Rows.ToArray());
		Assert.HasCount(1, h.Catalog.CallsFor("sales"), "a schema that is not listed is not asked for");

		h.Catalog.Schemas.Insert(1, sales);

		await h.Explorer.RefreshAsync();

		CollectionAssert.AreEqual(SalesOpen, h.Rows.ToArray());
		Assert.HasCount(2, h.Catalog.CallsFor("sales"), "what was read for it before it went was dropped with it");
	}

	[TestMethod]
	public async Task A_refresh_that_fails_replaces_what_was_shown_with_the_failure_and_the_next_refresh_recovers()
	{
		using ExplorerHarness h = await AttachedAsync();

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		bool down = true;

		h.Catalog.FailWith = _ => down ? new PostgreSqlException(PostgreSqlFailureReason.ConnectionFailed, "WORDS-OF-THE-LIBRARY") : null;

		await h.Explorer.RefreshAsync();

		Assert.AreEqual(ObjectExplorerState.Failed, h.Snapshot.State);
		Assert.IsEmpty(h.Snapshot.Rows);
		Assert.AreEqual("The database cannot be reached", h.Snapshot.Failure!.Title);
		Assert.Contains("failed or was closed by the other side", h.Snapshot.Failure.Message, StringComparison.Ordinal);
		Assert.DoesNotContain("WORDS-OF-THE-LIBRARY", h.Snapshot.Failure.Message, StringComparison.Ordinal, "the words of the library are not passed on");
		Assert.IsFalse(h.Snapshot.IsBusy);

		down = false;

		await h.Explorer.RefreshAsync();

		Assert.AreEqual(ObjectExplorerState.Ready, h.Snapshot.State);
		Assert.IsNull(h.Snapshot.Failure);
		CollectionAssert.AreEqual(SalesOpen, h.Rows.ToArray());
	}

	[TestMethod]
	public async Task A_refresh_that_fails_for_the_relations_of_a_schema_replaces_them_with_the_failure_and_leaves_the_other_schemas()
	{
		using ExplorerHarness h = await AttachedAsync();

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("public"), true);
		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		h.Catalog.FailWith = call => call.Schema == "sales" ? new PostgreSqlException(PostgreSqlFailureReason.ServerError, "permission denied for schema sales", "42501") : null;

		await h.Explorer.RefreshAsync();

		CollectionAssert.AreEqual(new[] { "[-] public", "  … NoRelations", "[-] sales", "  … Failed: The database rejected the request" }, h.Rows.ToArray());
		Assert.AreEqual("permission denied for schema sales (SQLSTATE 42501)", h.Snapshot.Rows[3].Failure!.Message);
	}

	[TestMethod]
	public async Task Schemas_that_cannot_be_read_put_the_explorer_in_the_failed_state_and_a_refresh_recovers()
	{
		using ExplorerHarness h = Sample();

		h.Catalog.FailWith = static _ => new PostgreSqlException(PostgreSqlFailureReason.AuthenticationFailed, "no");

		await h.Explorer.AttachAsync(h.Catalog);

		Assert.AreEqual(ObjectExplorerState.Failed, h.Snapshot.State);
		Assert.AreEqual("The server refused the login", h.Snapshot.Failure!.Title);
		Assert.IsEmpty(h.Rows);
		Assert.IsFalse(h.Snapshot.IsBusy);
		Assert.HasCount(1, h.Catalog.Calls, "a failure is not asked again by itself");

		h.Catalog.FailWith = static _ => null;

		await h.Explorer.RefreshAsync();

		Assert.AreEqual(ObjectExplorerState.Ready, h.Snapshot.State);
		Assert.IsNull(h.Snapshot.Failure);
		Assert.HasCount(2, h.Rows);
	}

	[TestMethod]
	public async Task Details_that_cannot_be_read_say_why_in_the_words_of_the_failure_and_a_refresh_tries_again()
	{
		using ExplorerHarness h = await AttachedAsync();

		h.Catalog.Details[("sales", "orders")] = Cat.Detail(h.Catalog.Relations["sales"][3], "id");
		h.Catalog.FailWith = static call => call.Kind is CatalogCallKind.Describe
			? new PostgreSqlException(PostgreSqlFailureReason.ServerError, "Another session holds a lock on this relation.", "55P03")
			: null;

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);
		await h.Explorer.SelectAsync(ExplorerHarness.Relation("sales", "orders"));

		Assert.AreEqual(ObjectDetailsState.Failed, h.Snapshot.Details.State);
		Assert.IsNull(h.Snapshot.Details.Relation);
		Assert.AreEqual("The database rejected the request", h.Snapshot.Details.Failure!.Title);
		Assert.AreEqual("Another session holds a lock on this relation. (SQLSTATE 55P03)", h.Snapshot.Details.Failure.Message);
		Assert.IsFalse(h.Snapshot.IsBusy);

		h.Catalog.FailWith = static _ => null;

		await h.Explorer.RefreshAsync();

		Assert.AreEqual(ObjectDetailsState.Loaded, h.Snapshot.Details.State);
	}

	[TestMethod]
	public async Task A_failure_that_is_not_about_the_server_is_told_in_general_words_and_logged_by_its_type_and_never_by_what_it_says()
	{
		using ExplorerHarness h = await AttachedAsync();

		h.Catalog.FailWith = static call => call.Kind is CatalogCallKind.Relations ? new InvalidOperationException("secret_schema_name has a problem") : null;

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		ObjectExplorerRow failed = h.Snapshot.Rows[2];

		Assert.AreEqual(ObjectMessage.Failed, failed.Message);
		Assert.AreEqual("The objects could not be read", failed.Failure!.Title);
		Assert.DoesNotContain("secret_schema_name", failed.Failure.Message, StringComparison.Ordinal);
		Assert.Contains("Reading relations failed with System.InvalidOperationException; the details are not logged.", h.Logger.AllText, StringComparison.Ordinal);
		Assert.DoesNotContain("secret_schema_name", h.Logger.AllText, StringComparison.Ordinal);

		(LogLevel Level, int EventId, string Text) entry = h.Logger.Entries.Single(static entry => entry.Text.StartsWith("Reading relations failed", StringComparison.Ordinal));

		Assert.AreEqual(LogLevel.Error, entry.Level, "something nobody expected is an error");
		Assert.AreEqual(518, entry.EventId);
	}

	[TestMethod]
	public async Task A_catalog_that_throws_at_once_instead_of_returning_a_task_is_reported_like_one_that_fails()
	{
		using ExplorerHarness h = Sample();
		ThrowingCatalog catalog = new(h.Catalog);

		await h.Explorer.AttachAsync(catalog);

		CollectionAssert.AreEqual(new[] { "[+] public", "[+] sales" }, h.Rows.ToArray());

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		CollectionAssert.AreEqual(new[] { "[+] public", "[-] sales", "  … Failed: The objects could not be read" }, h.Rows.ToArray());
		Assert.IsFalse(h.Snapshot.IsBusy);
		Assert.Contains("Reading relations failed with System.ArgumentException; the details are not logged.", h.Logger.AllText, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task A_request_that_ends_with_a_cancellation_that_the_explorer_did_not_ask_for_is_a_failure_and_not_silence()
	{
		using ExplorerHarness h = await AttachedAsync();

		h.Catalog.FailWith = static call => call.Kind is CatalogCallKind.Relations ? new OperationCanceledException("the connection went away") : null;

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		CollectionAssert.AreEqual(new[] { "[+] public", "[-] sales", "  … Failed: The objects could not be read" }, h.Rows.ToArray(), "the list does not stay loading for ever");
		Assert.IsFalse(h.Snapshot.IsBusy);
	}

	[TestMethod]
	public async Task Changes_are_announced_with_growing_revisions_and_a_handler_may_ask_and_change_the_explorer_from_inside()
	{
		using ExplorerHarness h = Sample();
		List<long> revisions = [];
		int reentered = 0;
		bool lockWasFree = true;

		h.Explorer.Changed += (_, e) =>
		{
			revisions.Add(e.Snapshot.Revision);

			// Another thread asks for the state while the handler waits: it can only answer if the change is not announced under the lock that it was made under.
			lockWasFree &= Task.Run(() => h.Explorer.Snapshot).Wait(TimeSpan.FromSeconds(10));

			if (e.Snapshot.State is ObjectExplorerState.Ready && Interlocked.Increment(ref reentered) is 1)
				_ = h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);
		};

		await h.Explorer.AttachAsync(h.Catalog);

		CollectionAssert.AreEqual(SalesOpen, h.Rows.ToArray(), "the handler opened a schema from inside the announcement");
		Assert.IsTrue(lockWasFree, "a change is announced after the lock is let go");
		Assert.IsGreaterThan(2, revisions.Count);
		CollectionAssert.AreEqual(revisions.Order().ToArray(), revisions.ToArray(), "the revisions came in order");
		Assert.AreEqual(revisions.Count, revisions.Distinct().Count());
	}

	[TestMethod]
	public async Task A_handler_that_throws_does_not_keep_the_others_from_being_told_and_is_logged_by_its_type()
	{
		using ExplorerHarness h = Sample();
		int told = 0;

		h.Explorer.Changed += static (_, _) => throw new NotSupportedException("a window that is gone, secret_window");
		h.Explorer.Changed += (_, _) => Interlocked.Increment(ref told);

		await h.Explorer.AttachAsync(h.Catalog);

		Assert.AreEqual(2, told, "the handler after the one that threw was told of both changes");
		Assert.AreEqual(ObjectExplorerState.Ready, h.Snapshot.State);
		Assert.Contains("A handler of the changed event failed with System.NotSupportedException; the details are not logged.", h.Logger.AllText, StringComparison.Ordinal);
		Assert.DoesNotContain("secret_window", h.Logger.AllText, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task The_log_says_what_was_read_how_it_ended_and_how_many_and_never_a_name_a_filter_a_comment_or_a_failure_text()
	{
		using ExplorerHarness h = Sample();

		h.Catalog.Schemas[1] = Cat.Schema("sales", comment: "secret_schema_comment");
		h.Catalog.Relations["sales"][0] = Cat.Rel("sales", "customers", comment: "secret_relation_comment");
		h.Catalog.Details[("sales", "customers")] = Cat.Detail(h.Catalog.Relations["sales"][0], "secret_column", "other");

		await h.Explorer.AttachAsync(h.Catalog);
		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);
		await h.Explorer.SetFilterAsync("secret_filter");
		await h.Explorer.SetFilterAsync(string.Empty);
		await h.Explorer.SelectAsync(ExplorerHarness.Relation("sales", "customers"));
		await h.Explorer.SelectAsync(ExplorerHarness.Relation("sales", "secret_missing"));

		h.Catalog.FailWith = static _ => new PostgreSqlException(PostgreSqlFailureReason.ServerError, "relation secret_failure_text is locked", "55P03");

		await h.Explorer.RefreshAsync();

		string log = h.Logger.AllText;

		Assert.IsNotEmpty(h.Logger.Entries);
		Assert.IsTrue(h.Logger.Entries.All(static entry => entry is { Level: LogLevel.Debug, EventId: 517 }), "what was read is routine: one event, at the level of detail");

		foreach (string secret in new[] { "secret_schema_comment", "secret_relation_comment", "secret_column", "secret_filter", "secret_failure_text", "secret_missing", "customers", "sales" })
			Assert.DoesNotContain(secret, log, StringComparison.Ordinal, secret);

		Assert.Contains("The explorer read schemas: Succeeded, result used: True, 4 item(s)", log, StringComparison.Ordinal);
		Assert.Contains("The explorer read relations: Succeeded, result used: True, 7 item(s)", log, StringComparison.Ordinal);
		Assert.Contains("The explorer read details: Succeeded, result used: True, 2 item(s)", log, StringComparison.Ordinal);
		Assert.Contains("The explorer read details: Succeeded, result used: True, 0 item(s)", log, StringComparison.Ordinal);
		Assert.Contains("The explorer read schemas: Failed, result used: True, 0 item(s)", log, StringComparison.Ordinal);
		Assert.Contains("The explorer read relations: Failed, result used: True, 0 item(s)", log, StringComparison.Ordinal);
		Assert.Contains("The explorer read details: Failed, result used: True, 0 item(s)", log, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task A_request_whose_answer_was_not_wanted_is_logged_as_not_used()
	{
		using ExplorerHarness h = await AttachedAsync();

		h.Catalog.IgnoresCancellation = true;

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		h.Catalog.Holds = static call => call.Kind is CatalogCallKind.Relations;

		Task first = h.Explorer.SetFilterAsync("a");
		CatalogCall old = h.Catalog.Last(CatalogCallKind.Relations);
		Task second = h.Explorer.SetFilterAsync("b");

		old.Release();
		h.Catalog.Last(CatalogCallKind.Relations).Release();
		await Task.WhenAll(first, second);

		Assert.Contains("The explorer read relations: Succeeded, result used: False", h.Logger.AllText, StringComparison.Ordinal);
		Assert.Contains("The explorer read relations: Succeeded, result used: True", h.Logger.AllText, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task A_filter_that_differs_only_in_case_is_another_filter_and_is_shown_as_it_was_typed()
	{
		using ExplorerHarness h = await AttachedAsync();

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);
		await h.Explorer.SetFilterAsync("or");

		int asked = h.Catalog.CallsFor("sales").Count;

		await h.Explorer.SetFilterAsync("OR");

		Assert.AreEqual("OR", h.Snapshot.Filter);
		Assert.HasCount(asked + 1, h.Catalog.CallsFor("sales"), "the text changed, so the list is asked for again");
		Assert.AreEqual("OR", h.Catalog.Last(CatalogCallKind.Relations).Argument);
	}

	[TestMethod]
	public async Task A_connection_that_replaces_another_shows_nothing_of_the_old_one_while_its_own_answers_are_awaited()
	{
		using ExplorerHarness h = await AttachedAsync();

		h.Catalog.Details[("sales", "orders")] = Cat.Detail(h.Catalog.Relations["sales"][3], "id");

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);
		await h.Explorer.SelectAsync(ExplorerHarness.Relation("sales", "orders"));

		Assert.AreEqual(ObjectDetailsState.Loaded, h.Snapshot.Details.State);

		FakeCatalog other = new() { Holds = static call => call.Kind is CatalogCallKind.Schemas or CatalogCallKind.Describe };

		other.Schemas.Add(Cat.Schema("sales"));

		Task attaching = h.Explorer.AttachAsync(other);

		Assert.AreEqual(ObjectExplorerState.Loading, h.Snapshot.State);
		Assert.IsEmpty(h.Rows, "nothing of the old connection is shown while the new one is read");
		Assert.IsTrue(h.Snapshot.IsBusy);
		Assert.AreEqual(ObjectDetailsState.Loading, h.Snapshot.Details.State, "and neither are the details of the relation that was selected there");
		Assert.IsNull(h.Snapshot.Details.Relation);

		foreach (CatalogCall call in other.Waiting)
			call.Release();

		await attaching;

		CollectionAssert.AreEqual(new[] { "[-] sales", "  … NoRelations" }, h.Rows.ToArray());
		Assert.AreEqual(ObjectDetailsState.Missing, h.Snapshot.Details.State, "the new connection says that the relation is not there");
	}

	[TestMethod]
	public async Task A_schema_whose_relations_could_not_be_read_is_loading_again_at_once_when_it_is_tried_again()
	{
		using ExplorerHarness h = await AttachedAsync();

		h.Catalog.FailWith = static call => call.Kind is CatalogCallKind.Relations ? new PostgreSqlException(PostgreSqlFailureReason.Timeout, "no answer") : null;

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		Assert.Contains("  … Failed: The server did not answer in time", h.Rows);

		h.Catalog.FailWith = static _ => null;
		h.Catalog.Holds = static call => call.Kind is CatalogCallKind.Relations;

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), false);

		Task retry = h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		CollectionAssert.AreEqual(new[] { "[+] public", "[-] sales", "  … Loading" }, h.Rows.ToArray(), "the failure is gone as soon as the schema is tried again");

		h.Catalog.Last(CatalogCallKind.Relations).Release();
		await retry;

		CollectionAssert.AreEqual(SalesOpen, h.Rows.ToArray());
	}

	[TestMethod]
	public async Task A_refresh_that_fails_leaves_the_rows_loading_nothing_that_it_did_not_ask_for()
	{
		using ExplorerHarness h = await AttachedAsync();

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		h.Catalog.FailWith = static call => call.Kind is CatalogCallKind.Relations ? new PostgreSqlException(PostgreSqlFailureReason.Timeout, "no answer") : null;

		await h.Explorer.RefreshAsync();

		Assert.Contains("  … Failed: The server did not answer in time", h.Rows);

		h.Catalog.FailWith = static _ => null;
		h.Catalog.Holds = static call => call.Kind is CatalogCallKind.Relations;

		Task refreshing = h.Explorer.RefreshAsync();

		Assert.DoesNotContain("  … Failed: The server did not answer in time", h.Rows, "a refresh clears the failure of the list that it reads again");

		h.Catalog.Last(CatalogCallKind.Relations).Release();
		await refreshing;

		CollectionAssert.AreEqual(SalesOpen, h.Rows.ToArray());
	}

	[TestMethod]
	public async Task A_schema_that_is_gone_when_the_list_is_read_again_stops_the_request_for_its_relations()
	{
		using ExplorerHarness h = await AttachedAsync();

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		h.Catalog.Holds = static call => call.Kind is CatalogCallKind.Schemas or CatalogCallKind.Relations;
		_ = h.Catalog.Schemas.RemoveAll(static schema => schema.Name is "sales");

		Task refreshing = h.Explorer.RefreshAsync();
		CatalogCall relations = h.Catalog.Last(CatalogCallKind.Relations);

		Assert.IsFalse(relations.IsCanceled, "the list that is shown still has the schema, so its relations are read again at once");

		h.Catalog.Last(CatalogCallKind.Schemas).Release();

		Assert.IsTrue(relations.IsCanceled, "the new list has not got it: what was asked about it is not wanted");

		await refreshing;

		CollectionAssert.AreEqual(new[] { "[+] public" }, h.Rows.ToArray());
	}

	[TestMethod]
	public async Task Attaching_completes_only_when_the_relations_that_the_schemas_led_to_have_been_read_too()
	{
		using ExplorerHarness h = Sample();

		h.Catalog.Holds = static call => call.Kind is CatalogCallKind.Relations;

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		Task attached = h.Explorer.AttachAsync(h.Catalog);

		await Until.Async(() => h.Catalog.Waiting.Count is 1, "the relations to be asked for", TestContext.CancellationToken);
		await Task.Delay(Until.Absence, TestContext.CancellationToken);

		Assert.IsFalse(attached.IsCompleted, "the schemas were read, but what they led to was not");

		h.Catalog.Waiting[0].Release();
		await attached;

		CollectionAssert.AreEqual(SalesOpen, h.Rows.ToArray());
	}

	[TestMethod]
	public async Task A_refresh_completes_only_when_everything_that_it_asked_for_has_been_read()
	{
		using ExplorerHarness h = await AttachedAsync();

		h.Catalog.Details[("sales", "orders")] = Cat.Detail(h.Catalog.Relations["sales"][3], "id");

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);
		await h.Explorer.SelectAsync(ExplorerHarness.Relation("sales", "orders"));

		h.Catalog.Holds = static _ => true;

		Task refreshing = h.Explorer.RefreshAsync();

		Assert.HasCount(3, h.Catalog.Waiting, "the schemas, the relations of the open schema and the details are asked for together");

		h.Catalog.Last(CatalogCallKind.Schemas).Release();
		await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.CancellationToken);

		Assert.IsFalse(refreshing.IsCompleted, "the relations and the details are still being read");

		h.Catalog.Last(CatalogCallKind.Relations).Release();
		await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.CancellationToken);

		Assert.IsFalse(refreshing.IsCompleted, "and the details are");

		h.Catalog.Last(CatalogCallKind.Describe).Release();
		await refreshing;

		Assert.IsFalse(h.Snapshot.IsBusy);
	}

	[TestMethod]
	public async Task A_filter_and_a_refresh_stop_what_is_being_read_for_a_schema_that_was_closed_meanwhile()
	{
		using ExplorerHarness h = await AttachedAsync();

		h.Catalog.Holds = static call => call.Kind is CatalogCallKind.Relations;

		foreach (Func<Task> change in new Func<Task>[] { () => h.Explorer.SetFilterAsync("o"), h.Explorer.RefreshAsync })
		{
			_ = h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

			CatalogCall request = h.Catalog.Last(CatalogCallKind.Relations);

			await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), false);

			Assert.IsFalse(request.IsCanceled, "closing a schema does not stop what is read for it");
			Assert.IsTrue(h.Snapshot.IsBusy);

			await change();

			Assert.IsTrue(request.IsCanceled, "what is asked for a closed schema is not wanted when what was read for it is dropped");
			Assert.IsFalse(h.Snapshot.IsBusy);
		}
	}

	[TestMethod]
	public async Task Schemas_that_differ_only_in_case_are_told_apart_when_one_of_them_is_gone_from_the_list()
	{
		using ExplorerHarness h = new();

		h.Put("Sales", Cat.Rel("Sales", "upper"));
		h.Put("sales", Cat.Rel("sales", "lower"));

		await h.Explorer.AttachAsync(h.Catalog);
		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("Sales"), true);
		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		CollectionAssert.AreEqual(new[] { "[-] Sales", "  [-] Tables (1)", "    upper", "[-] sales", "  [-] Tables (1)", "    lower" }, h.Rows.ToArray());

		h.Catalog.Holds = static call => call.Kind is CatalogCallKind.Schemas or CatalogCallKind.Relations;
		_ = h.Catalog.Schemas.RemoveAll(static schema => schema.Name is "Sales");

		Task refreshing = h.Explorer.RefreshAsync();
		CatalogCall upper = h.Catalog.CallsFor("Sales")[^1];
		CatalogCall lower = h.Catalog.CallsFor("sales")[^1];

		h.Catalog.Last(CatalogCallKind.Schemas).Release();

		Assert.IsTrue(upper.IsCanceled, "Sales is gone");
		Assert.IsFalse(lower.IsCanceled, "sales is not, and PostgreSQL tells the two apart");

		lower.Release();
		await refreshing;

		CollectionAssert.AreEqual(new[] { "[-] sales", "  [-] Tables (1)", "    lower" }, h.Rows.ToArray());
	}

	[TestMethod]
	public async Task The_log_says_how_long_a_request_took()
	{
		using ExplorerHarness h = Sample();

		h.Catalog.Latency = static _ => TimeSpan.FromMilliseconds(80);

		await h.Explorer.AttachAsync(h.Catalog);

		Match match = Regex.Match(h.Logger.AllText, @"The explorer read schemas: Succeeded, result used: True, 4 item\(s\), (\d+) ms\.");

		Assert.IsTrue(match.Success, h.Logger.AllText);
		Assert.IsGreaterThan(40, long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), "the milliseconds that the catalog took");
	}

	[TestMethod]
	public async Task Every_announcement_carries_the_state_that_it_announces_when_a_handler_changes_the_explorer_before_the_others_are_told()
	{
		using ExplorerHarness h = Sample();
		List<long> first = [];
		List<long> second = [];
		int reentered = 0;

		h.Explorer.Changed += (_, e) =>
		{
			first.Add(e.Snapshot.Revision);

			if (e.Snapshot.State is ObjectExplorerState.Loading && Interlocked.Increment(ref reentered) is 1)
				_ = h.Explorer.SetShowSystemSchemasAsync(true);
		};
		h.Explorer.Changed += (_, e) => second.Add(e.Snapshot.Revision);

		await h.Explorer.AttachAsync(h.Catalog);

		Assert.IsTrue(h.Snapshot.ShowSystemSchemas, "the handler changed the explorer from inside the first announcement");
		Assert.IsGreaterThan(2, first.Count);
		CollectionAssert.AreEquivalent(first, second, "the second handler was told of every change once, with the state of that change, whatever the order");
		Assert.AreEqual(second.Count, second.Distinct().Count());
	}

	[TestMethod]
	public void Keys_tell_every_row_apart_and_the_same_row_has_the_same_key()
	{
		ObjectNodeKey[] keys =
		[
			ObjectNodeKey.ForSchema("sales"),
			ObjectNodeKey.ForSchema("public"),
			ObjectNodeKey.ForGroup("sales", ObjectGroup.Tables),
			ObjectNodeKey.ForGroup("sales", ObjectGroup.Views),
			ObjectNodeKey.ForGroup("public", ObjectGroup.Tables),
			ObjectNodeKey.ForRelation("sales", "orders"),
			ObjectNodeKey.ForRelation("public", "orders"),
			ObjectNodeKey.ForRelation("sales", "customers"),
			ObjectNodeKey.ForMessage(string.Empty, ObjectMessage.NoSchemas),
			ObjectNodeKey.ForMessage(string.Empty, ObjectMessage.SchemasCut),
			ObjectNodeKey.ForMessage("sales", ObjectMessage.Loading),
			ObjectNodeKey.ForMessage("sales", ObjectMessage.Failed),
			ObjectNodeKey.ForMessage("public", ObjectMessage.Loading),
		];

		Assert.HasCount(keys.Length, keys.Distinct().ToArray());
		Assert.AreEqual(ObjectNodeKey.ForRelation("sales", "orders"), ObjectNodeKey.ForRelation("sales", "orders"));
		Assert.AreEqual(ObjectNodeKey.ForMessage("sales", ObjectMessage.Failed), ObjectNodeKey.ForMessage("sales", ObjectMessage.Failed));

		(ObjectNodeKind Kind, string Schema, string Name)[] parts =
		[
			(ObjectNodeKind.Schema, "sales", string.Empty),
			(ObjectNodeKind.Group, "sales", string.Empty),
			(ObjectNodeKind.Relation, "sales", "orders"),
			(ObjectNodeKind.Message, "sales", string.Empty),
		];

		ObjectNodeKey[] built = [ObjectNodeKey.ForSchema("sales"), ObjectNodeKey.ForGroup("sales", ObjectGroup.Views), ObjectNodeKey.ForRelation("sales", "orders"), ObjectNodeKey.ForMessage("sales", ObjectMessage.Failed)];

		for (int i = 0; i < parts.Length; i++)
		{
			Assert.AreEqual(parts[i].Kind, built[i].Kind);
			Assert.AreEqual(parts[i].Schema, built[i].Schema);
			Assert.AreEqual(parts[i].Name, built[i].Name);
		}

		Assert.AreEqual((int)ObjectGroup.Views, built[1].Detail);
		Assert.AreEqual((int)ObjectMessage.Failed, built[3].Detail);
		Assert.AreEqual(0, built[0].Detail);
		Assert.AreEqual(0, built[2].Detail);
	}

	[TestMethod]
	public async Task The_explorer_does_not_wait_for_the_context_of_the_thread_that_called_it_to_go_on()
	{
		// A window thread whose context is busy, or never runs what is posted to it, must not be able to hold the explorer up: it goes on where the answer comes.
		foreach (bool schemasHeld in new[] { true, false })
		{
			using ExplorerHarness h = Sample();

			h.Catalog.Holds = schemasHeld ? static call => call.Kind is CatalogCallKind.Schemas : static call => call.Kind is CatalogCallKind.Relations;

			await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

			NeverRunsContext context = new();
			SynchronizationContext? previous = SynchronizationContext.Current;
			Task attaching;

			SynchronizationContext.SetSynchronizationContext(context);

			try
			{
				attaching = h.Explorer.AttachAsync(h.Catalog);
			}
			finally
			{
				SynchronizationContext.SetSynchronizationContext(previous);
			}

			Assert.IsFalse(attaching.IsCompleted, "a request is held");

			h.Catalog.Waiting.Single().Release();

			await attaching.WaitAsync(TimeSpan.FromSeconds(30), TestContext.CancellationToken);

			CollectionAssert.AreEqual(SalesOpen, h.Rows.ToArray(), schemasHeld ? "the schemas were held" : "the relations were held");
			Assert.AreEqual(0, context.Posts, "nothing was posted to the context of the caller");
		}
	}

	[TestMethod]
	public async Task A_request_gives_back_its_token_source_when_it_has_ended_whether_or_not_its_answer_was_used()
	{
		using ExplorerHarness h = await AttachedAsync();

		Assert.Throws<ObjectDisposedException>(() => _ = h.Catalog.Last(CatalogCallKind.Schemas).Token.WaitHandle, "a request that ended with its answer used has given its source back");

		h.Catalog.Holds = static call => call.Kind is CatalogCallKind.Relations;
		h.Catalog.IgnoresCancellation = true;

		Task opening = h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);
		CatalogCall dropped = h.Catalog.Last(CatalogCallKind.Relations);
		Task filtering = h.Explorer.SetFilterAsync("o");

		Assert.IsTrue(dropped.IsCanceled);
		Assert.IsFalse(dropped.IsEnded, "the catalog goes on");
		_ = dropped.Token.WaitHandle;

		dropped.Release();
		h.Catalog.Waiting.Single().Release();
		await Task.WhenAll(opening, filtering);

		Assert.Throws<ObjectDisposedException>(() => _ = dropped.Token.WaitHandle, "a request whose answer was not wanted has given its source back too");
	}

	[TestMethod]
	public async Task An_announcement_carries_the_state_that_it_announces_even_when_another_change_was_made_before_it_was_raised()
	{
		using ExplorerHarness h = Sample();
		CallbackCatalog catalog = new(h.Catalog);
		List<ObjectExplorerSnapshot> seen = [];

		await h.Explorer.AttachAsync(catalog);

		_ = h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);
		h.Explorer.Changed += (_, e) => seen.Add(e.Snapshot);

		// The request that the filter drops is asked to stop after the filter was set and before the change is announced, and its registration changes the explorer again.
		catalog.WhenStopped = stopped => _ = h.Explorer.SetShowSystemSchemasAsync(true);

		_ = h.Explorer.SetFilterAsync("x");

		Assert.HasCount(2, seen);
		Assert.AreEqual(seen.Select(static snapshot => snapshot.Revision).Distinct().Count(), seen.Count, "no revision was announced twice");

		ObjectExplorerSnapshot older = seen.OrderBy(static snapshot => snapshot.Revision).First();
		ObjectExplorerSnapshot newer = seen.OrderBy(static snapshot => snapshot.Revision).Last();

		Assert.AreEqual("x", older.Filter);
		Assert.IsFalse(older.ShowSystemSchemas, "the announcement of the filter says what the explorer was when the filter was set");
		Assert.IsTrue(newer.ShowSystemSchemas);
	}

	[TestMethod]
	public async Task A_registration_of_the_catalog_that_throws_when_its_request_is_stopped_does_not_take_down_the_call_that_stopped_it()
	{
		using ExplorerHarness h = Sample();
		CallbackCatalog catalog = new(h.Catalog);

		await h.Explorer.AttachAsync(catalog);

		_ = h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		catalog.WhenStopped = static _ => throw new InvalidOperationException("secret_registration_failure");

		Task filtering = h.Explorer.SetFilterAsync("o");

		Assert.AreEqual("o", h.Snapshot.Filter, "the call went through");
		Assert.IsFalse(filtering.IsFaulted);

		(LogLevel Level, int EventId, string Text) entry = h.Logger.Entries.Single(static entry => entry.Text.StartsWith("Stopping a request", StringComparison.Ordinal));

		Assert.AreEqual("Stopping a request failed with System.AggregateException; the details are not logged.", entry.Text);
		Assert.AreEqual(LogLevel.Error, entry.Level);
		Assert.AreEqual(518, entry.EventId);
		Assert.DoesNotContain("secret_registration_failure", h.Logger.AllText, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task A_request_that_ends_while_another_is_being_stopped_is_not_a_failure_of_stopping_it()
	{
		using ExplorerHarness h = new();

		h.Put("a", Cat.Rel("a", "t1"));
		h.Put("b", Cat.Rel("b", "t2"));

		CallbackCatalog catalog = new(h.Catalog);

		await h.Explorer.AttachAsync(catalog);

		_ = h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("a"), true);
		_ = h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("b"), true);

		// Stopping the request for a lets the request for b end, and it gives its source back before the explorer comes to stop it.
		catalog.WhenStopped = schema => catalog.Answer("b", Cat.Rel("b", "t2"));

		_ = h.Explorer.SetFilterAsync("t");

		Assert.DoesNotContain("Stopping a request", h.Logger.AllText, StringComparison.Ordinal, "a request that has ended and given back its source cannot be stopped, and that is nothing to report");
		Assert.AreEqual("t", h.Snapshot.Filter);
	}

	[TestMethod]
	public async Task A_request_that_ends_in_an_exception_of_disposal_because_it_was_stopped_is_stopped_and_not_a_failure()
	{
		using ExplorerHarness h = Sample();
		DisposingCatalog catalog = new(h.Catalog);

		await h.Explorer.AttachAsync(catalog);

		Task opening = h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);
		Task filtering = h.Explorer.SetFilterAsync("or");

		await opening;

		Assert.DoesNotContain("failed with", h.Logger.AllText, StringComparison.Ordinal, "a request that was stopped is not an error, whatever the library throws when it stops");
		Assert.Contains("The explorer read relations: Canceled, result used: False", h.Logger.AllText, StringComparison.Ordinal);
		CollectionAssert.AreEqual(new[] { "[+] public", "[-] sales", "  … Loading" }, h.Rows.ToArray());

		catalog.AnswerLast();
		await filtering;

		CollectionAssert.AreEqual(new[] { "[+] public", "[-] sales", "  [-] Tables (2)", "    order_items (partition)", "    orders (partitioned)", "  [-] Views (1)", "    orders_view (View)", "  [-] MaterializedViews (1)", "    orders_by_day (MaterializedView)" }, h.Rows.ToArray());
	}

	[TestMethod]
	public async Task An_explorer_that_is_disposed_by_what_the_cancellation_of_a_request_runs_announces_nothing_afterwards()
	{
		using ExplorerHarness h = await AttachedAsync();

		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("sales"), true);

		h.Catalog.Holds = static call => call.Kind is CatalogCallKind.Relations;

		Task first = h.Explorer.SetFilterAsync("or");
		CatalogCall waiting = h.Catalog.Last(CatalogCallKind.Relations);
		int announced = h.Events.Count;

		using CancellationTokenRegistration registration = waiting.Token.Register(h.Explorer.Dispose);

		Task second = h.Explorer.SetFilterAsync("order");

		Assert.AreEqual(ObjectExplorerState.Disposed, h.Snapshot.State);
		Assert.HasCount(announced, h.Events, "the change that the call made was not announced: the explorer ended before it could be");

		await Task.WhenAll(first, second);
	}

	[TestMethod]
	public async Task A_request_that_ends_while_another_is_being_stopped_does_not_make_the_call_that_stops_them_fail()
	{
		using ExplorerHarness h = Sample();

		h.Catalog.IgnoresCancellation = true;
		h.Catalog.Holds = static call => call.Kind is CatalogCallKind.Schemas or CatalogCallKind.Describe;

		Task attaching = h.Explorer.AttachAsync(h.Catalog);
		Task selecting = h.Explorer.SelectAsync(ExplorerHarness.Relation("sales", "orders"));
		CatalogCall schemas = h.Catalog.Last(CatalogCallKind.Schemas);
		CatalogCall details = h.Catalog.Last(CatalogCallKind.Describe);

		// The schemas are stopped first; what that runs answers the details, which ends that request and lets go of what it was stopped with, before it is stopped itself.
		using CancellationTokenRegistration registration = schemas.Token.Register(details.Release);

		h.Explorer.Detach();

		Assert.IsTrue(details.IsEnded);
		Assert.AreEqual(ObjectExplorerState.NotConnected, h.Snapshot.State);

		schemas.Release();
		await Task.WhenAll(attaching, selecting);
	}

	/// <summary>A catalog that throws when it is asked for relations, before it returns a task, as a library does for an argument that it refuses.</summary>
	private sealed class ThrowingCatalog(IDatabaseCatalog inner) : IDatabaseCatalog
	{
		public Task<PostgreSqlCatalogPage<PostgreSqlSchemaInfo>> ListSchemasAsync(CancellationToken cancellationToken = default)
			=> inner.ListSchemasAsync(cancellationToken);

		public Task<PostgreSqlCatalogPage<PostgreSqlRelationInfo>> ListRelationsAsync(string schema, string? nameContains = null, CancellationToken cancellationToken = default)
			=> throw new ArgumentException("refused before a request was made");

		public Task<PostgreSqlRelationDetails?> DescribeRelationAsync(string schema, string relation, CancellationToken cancellationToken = default)
			=> inner.DescribeRelationAsync(schema, relation, cancellationToken);
	}

	/// <summary>A catalog whose requests for relations wait for the test, and end in an <see cref="ObjectDisposedException"/> when they are stopped, as a request does that runs on a connection that was closed under it.</summary>
	private sealed class DisposingCatalog(FakeCatalog inner) : IDatabaseCatalog
	{
		private readonly List<TaskCompletionSource<PostgreSqlCatalogPage<PostgreSqlRelationInfo>>> _requests = [];

		public Task<PostgreSqlCatalogPage<PostgreSqlSchemaInfo>> ListSchemasAsync(CancellationToken cancellationToken = default)
			=> inner.ListSchemasAsync(cancellationToken);

		public Task<PostgreSqlCatalogPage<PostgreSqlRelationInfo>> ListRelationsAsync(string schema, string? nameContains = null, CancellationToken cancellationToken = default)
		{
			TaskCompletionSource<PostgreSqlCatalogPage<PostgreSqlRelationInfo>> source = new();

			_requests.Add(source);

			_ = cancellationToken.Register(() => source.TrySetException(new ObjectDisposedException("the connection")));

			return source.Task;
		}

		public Task<PostgreSqlRelationDetails?> DescribeRelationAsync(string schema, string relation, CancellationToken cancellationToken = default)
			=> inner.DescribeRelationAsync(schema, relation, cancellationToken);

		/// <summary>Answers the last request with the relations of the inner catalog.</summary>
		public void AnswerLast()
			=> _requests[^1].SetResult(new PostgreSqlCatalogPage<PostgreSqlRelationInfo>(inner.Relations["sales"].Where(static relation => relation.Name.Contains("or", StringComparison.Ordinal)).ToArray(), false));
	}

	/// <summary>
	/// A catalog whose requests for relations wait for the test and that runs what the test says at the moment a request is asked to stop: inside the call of the explorer that stops it,
	/// before the request ends, as a registration of a real catalog does.
	/// </summary>
	private sealed class CallbackCatalog(FakeCatalog inner) : IDatabaseCatalog
	{
		private readonly object _gate = new();
		private readonly Dictionary<string, TaskCompletionSource<PostgreSqlCatalogPage<PostgreSqlRelationInfo>>> _requests = new(StringComparer.Ordinal);
		private Action<string>? _whenStopped;

		/// <summary>Runs when a request for the relations of a schema is asked to stop, with the schema; once only.</summary>
		public Action<string>? WhenStopped
		{
			get
			{
				lock (_gate)
					return _whenStopped;
			}

			set
			{
				lock (_gate)
					_whenStopped = value;
			}
		}

		public Task<PostgreSqlCatalogPage<PostgreSqlSchemaInfo>> ListSchemasAsync(CancellationToken cancellationToken = default)
			=> inner.ListSchemasAsync(cancellationToken);

		public Task<PostgreSqlCatalogPage<PostgreSqlRelationInfo>> ListRelationsAsync(string schema, string? nameContains = null, CancellationToken cancellationToken = default)
		{
			TaskCompletionSource<PostgreSqlCatalogPage<PostgreSqlRelationInfo>> source = new();

			lock (_gate)
				_requests[schema] = source;

			_ = cancellationToken.Register(() =>
			{
				Action<string>? hook;

				lock (_gate)
				{
					hook = _whenStopped;
					_whenStopped = null;
				}

				try
				{
					hook?.Invoke(schema);
				}
				finally
				{
					_ = source.TrySetCanceled(cancellationToken);
				}
			});

			return source.Task;
		}

		public Task<PostgreSqlRelationDetails?> DescribeRelationAsync(string schema, string relation, CancellationToken cancellationToken = default)
			=> inner.DescribeRelationAsync(schema, relation, cancellationToken);

		/// <summary>Answers the latest request for the relations of a schema.</summary>
		public void Answer(string schema, params PostgreSqlRelationInfo[] relations)
		{
			TaskCompletionSource<PostgreSqlCatalogPage<PostgreSqlRelationInfo>> source;

			lock (_gate)
				source = _requests[schema];

			_ = source.TrySetResult(new PostgreSqlCatalogPage<PostgreSqlRelationInfo>(relations, false));
		}
	}

	/// <summary>A context that never runs what is posted to it, as that of a thread that is busy or blocked does not, and counts what was posted.</summary>
	private sealed class NeverRunsContext : SynchronizationContext
	{
		private int _posts;

		public int Posts
			=> Volatile.Read(ref _posts);

		public override void Post(SendOrPostCallback d, object? state)
			=> _ = Interlocked.Increment(ref _posts);

		public override void Send(SendOrPostCallback d, object? state)
			=> _ = Interlocked.Increment(ref _posts);
	}
}
