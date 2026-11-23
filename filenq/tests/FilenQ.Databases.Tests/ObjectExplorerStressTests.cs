// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Concurrent;
using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases.Tests;

/// <summary>
/// An object explorer that many threads use at once, against a catalog that answers late, at random, and sometimes fails: whatever the order in which the requests and their answers
/// meet, every state that anyone can observe is consistent with itself, nothing is left running, and when it is quiet the list is exactly what a new explorer shows for the same
/// settings. The settings are taken from the explorer's own list at the end, so nothing is assumed about which of the concurrent calls came last.
/// </summary>
[TestClass]
public sealed class ObjectExplorerStressTests
{
	private static readonly string[] UserSchemas = ["alpha", "beta", "gamma", "delta"];

	private static readonly string[] Filters = ["", "o", "ord", "cust", "zzz", "view", "ORDER", "a_"];

	private static readonly string[] Names =
	[
		"customers", "orders", "order_items", "orders_view", "orders_by_day", "prices", "customers_id_seq", "audit", "order_archive", "remote_orders", "a_b", "view_of_all",
	];

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	[DataRow(1000)]
	[DataRow(2000)]
	[DataRow(3000)]
	[DataRow(4000)]
	[Timeout(60_000)]
	public async Task Many_threads_changing_what_is_open_what_is_selected_and_the_connection_leave_a_list_that_agrees_with_the_catalog(int seed)
	{
		using ExplorerHarness h = new();

		Fill(h.Catalog);

		int failures = 0;

		h.Catalog.Latency = static _ => TimeSpan.FromMilliseconds(Random.Shared.Next(0, 3));
		h.Catalog.FailWith = call =>
		{
			// The list of schemas fails less often than the rest: when it does, the whole tree is gone until the next refresh.
			if (Random.Shared.Next(call.Kind is CatalogCallKind.Schemas ? 40 : 20) is not 0)
				return null;

			_ = Interlocked.Increment(ref failures);

			return new PostgreSqlException(PostgreSqlFailureReason.Timeout, "the server did not answer");
		};

		_ = h.Explorer.AttachAsync(h.Catalog);

		ConcurrentBag<string> violations = [];
		using CancellationTokenSource storm = new();
		TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
		Task<int> watcher = Task.Run(() => Watch(h.Explorer, violations, started, storm.Token), Token);

		// The watcher is looking before the first command is given, however busy the machine is.
		await started.Task.WaitAsync(Until.Patience, Token);

		Task[] workers = [.. Enumerable.Range(0, 6).Select(worker => Task.Run(() => WorkAsync(h, new Random(seed + worker), 400), Token))];

		await Task.WhenAll(workers);
		await storm.CancelAsync();

		int looks = await watcher;

		string[] seen = [.. violations.Distinct().Take(10)];

		Assert.IsEmpty(seen, "a state that was observed disagreed with itself: " + string.Join(" | ", seen));
		Assert.IsGreaterThan(0, failures, "the catalog failed now and then, as it was told to");
		Assert.IsGreaterThan(200, h.Catalog.Calls.Count, "the threads made the explorer ask the catalog a great many times");
		Assert.IsGreaterThan(0, looks, "the watcher looked at the explorer, and was looking before the storm began");

		// When it is quiet and the catalog is well, a refresh brings every row and the details of the selection up to date.
		h.Catalog.FailWith = static _ => null;

		await h.Explorer.AttachAsync(h.Catalog);
		await h.Explorer.RefreshAsync();
		await Until.Async(() => !h.Snapshot.IsBusy, "the explorer to be quiet", Token);

		ObjectExplorerSnapshot final = h.Snapshot;

		Assert.AreEqual(ObjectExplorerState.Ready, final.State);
		Assert.IsEmpty(h.Catalog.Calls.Where(static call => !call.IsEnded && !call.IsCanceled).ToArray(), "a request that nobody wants any more is still going on");

		using ExplorerHarness reference = new();

		Fill(reference.Catalog);
		await reference.Explorer.AttachAsync(reference.Catalog);
		await reference.Explorer.SetShowSystemSchemasAsync(final.ShowSystemSchemas);
		await reference.Explorer.SetFilterAsync(final.Filter);

		foreach (ObjectExplorerRow row in final.Rows.Where(static row => row.Kind is ObjectNodeKind.Schema or ObjectNodeKind.Group))
			await reference.Explorer.SetExpandedAsync(row.Key, row.IsExpanded);

		await reference.Explorer.SelectAsync(final.Selection);
		await Until.Async(() => !reference.Snapshot.IsBusy, "the reference explorer to be quiet", Token);

		CollectionAssert.AreEqual(reference.Rows.ToArray(), h.Rows.ToArray(), "what the explorer shows is what a new explorer shows for the same settings");
		Assert.AreEqual(reference.Snapshot.Selection, final.Selection);
		Assert.AreEqual(reference.Snapshot.Details.State, final.Details.State);
		Assert.AreEqual(reference.Snapshot.Details.Relation?.Relation.Name, final.Details.Relation?.Relation.Name);
		Assert.AreEqual(reference.Snapshot.Details.Relation?.Columns.Count, final.Details.Relation?.Columns.Count);
		Assert.IsFalse(h.Logger.AllText.Contains("failed with", StringComparison.Ordinal), "the failures of the catalog are the library's own and are not unexpected");
	}

	[TestMethod]
	[Timeout(60_000)]
	public async Task A_filter_that_is_typed_letter_by_letter_while_the_catalog_answers_late_ends_with_the_answer_to_the_last_letter()
	{
		using ExplorerHarness h = new();

		Fill(h.Catalog);

		// The earlier the question, the later the answer: the answers arrive in the reverse order of the questions.
		h.Catalog.Latency = call => call.Kind is CatalogCallKind.Relations ? TimeSpan.FromMilliseconds(Math.Max(1, 40 - (call.Argument?.Length ?? 0) * 8)) : null;

		await h.Explorer.AttachAsync(h.Catalog);
		await h.Explorer.SetExpandedAsync(ExplorerHarness.Schema("alpha"), true);
		await Until.Async(() => !h.Snapshot.IsBusy, "the schema to be read", Token);

		Task[] typing = [.. new[] { "o", "or", "ord", "orde", "order" }.Select(h.Explorer.SetFilterAsync)];

		await Task.WhenAll(typing);
		await Until.Async(() => !h.Snapshot.IsBusy, "the last filter to be answered", Token);
		await Task.Delay(100, Token);

		Assert.AreEqual("order", h.Snapshot.Filter);

		string[] shown = [.. h.Rows.Where(static line => line.StartsWith("    ", StringComparison.Ordinal))];

		Assert.IsNotEmpty(shown);
		Assert.IsTrue(shown.All(static line => line.Contains("order", StringComparison.OrdinalIgnoreCase)), "every relation that is listed matches the filter that stands: " + string.Join(" | ", shown));
	}

	/// <summary>What one thread does: a long series of the calls a person and a connection can make, each started without waiting for the one before it to be answered.</summary>
	private static async Task WorkAsync(ExplorerHarness h, Random random, int steps)
	{
		List<Task> started = [];

		for (int step = 0; step < steps; step++)
		{
			started.Add(Step(h, random));

			if (random.Next(8) is 0)
				await Task.Yield();
		}

		await Task.WhenAll(started);
	}

	private static Task Step(ExplorerHarness h, Random random)
	{
		ObjectExplorer explorer = h.Explorer;
		string schema = UserSchemas[random.Next(UserSchemas.Length)];

		switch (random.Next(15))
		{
			case 0 or 1 or 2:
				return explorer.SetExpandedAsync(ObjectNodeKey.ForSchema(random.Next(6) is 0 ? "pg_catalog" : schema), random.Next(3) is not 0);

			case 3 or 4:
				return explorer.SetExpandedAsync(ObjectNodeKey.ForGroup(schema, Enum.GetValues<ObjectGroup>()[random.Next(5)]), random.Next(2) is 0);

			case 5 or 6 or 7:
				return explorer.SelectAsync(
					random.Next(6) switch
					{
						0 => null,
						1 => ObjectNodeKey.ForSchema(schema),
						2 => ObjectNodeKey.ForRelation(schema, "no_such_relation"),
						_ => ObjectNodeKey.ForRelation(schema, RelationName(schema, random.Next(12))),
					});

			case 8 or 9:
				return explorer.SetFilterAsync(Filters[random.Next(Filters.Length)]);

			case 10:
				return explorer.SetShowSystemSchemasAsync(random.Next(2) is 0);

			case 11 or 12:
				return explorer.RefreshAsync();

			case 13:
				explorer.Detach();

				return Task.CompletedTask;

			default:
				return explorer.AttachAsync(h.Catalog);
		}
	}

	/// <summary>Looks at the state again and again while the storm goes on, and notes everything that cannot be true of one state.</summary>
	private static int Watch(ObjectExplorer explorer, ConcurrentBag<string> violations, TaskCompletionSource started, CancellationToken stop)
	{
		long revision = -1;
		int looks = 0;

		// At least once, however late the thread gets to run.
		do
		{
			ObjectExplorerSnapshot snapshot = explorer.Snapshot;

			looks++;

			if (snapshot.Revision < revision)
				violations.Add($"the revision went back from {revision} to {snapshot.Revision}");

			revision = snapshot.Revision;

			foreach (string violation in Check(snapshot))
				violations.Add(violation);

			_ = started.TrySetResult();

			Thread.Yield();
		}
		while (!stop.IsCancellationRequested);

		return looks;
	}

	private static IEnumerable<string> Check(ObjectExplorerSnapshot snapshot)
	{
		if (snapshot.State is not ObjectExplorerState.Ready && snapshot.Rows.Count is not 0)
			yield return $"rows while the state is {snapshot.State}";

		int previousDepth = -1;
		int selected = 0;

		foreach (ObjectExplorerRow row in snapshot.Rows)
		{
			if (row.Depth is < 0 or > 2 || row.Depth > previousDepth + 1)
				yield return $"a row of depth {row.Depth} after one of depth {previousDepth}";

			if (row.Kind is ObjectNodeKind.Schema && row.Depth is not 0)
				yield return "a schema that is not at the top";

			if (row.Kind is ObjectNodeKind.Group && row.Depth is not 1)
				yield return "a group that is not under a schema";

			if (row.Kind is ObjectNodeKind.Relation && row.Depth is not 2)
				yield return "a relation that is not under a group";

			if (row.IsSelected)
			{
				selected++;

				if (snapshot.Selection != row.Key)
					yield return "a row is marked selected and is not the selection";
			}

			previousDepth = row.Depth;
		}

		if (selected > 1)
			yield return "more than one row is selected";

		// Details are read for the relation that is selected while there is a connection to read them on; without one there are none.
		bool attached = snapshot.State is not (ObjectExplorerState.NotConnected or ObjectExplorerState.Disposed);
		bool wantsDetails = attached && snapshot.Selection is { Kind: ObjectNodeKind.Relation };

		if (wantsDetails == (snapshot.Details.State is ObjectDetailsState.None))
			yield return $"the details are {snapshot.Details.State} and the selection is {snapshot.Selection} while the state is {snapshot.State}";

		if (snapshot.Details.State is ObjectDetailsState.Loaded && snapshot.Details.Relation is null)
			yield return "loaded details that are not there";

		if (snapshot.Details.State is ObjectDetailsState.Failed && snapshot.Details.Failure is null)
			yield return "failed details with no words";

		if (snapshot.Details.State is not (ObjectDetailsState.Loaded or ObjectDetailsState.Failed) && (snapshot.Details.Relation is not null || snapshot.Details.Failure is not null))
			yield return $"details that are {snapshot.Details.State} and carry something";

		if (snapshot.State is ObjectExplorerState.Failed && snapshot.Failure is null)
			yield return "a failed state with no words";

		if (snapshot.State is not ObjectExplorerState.Failed && snapshot.Failure is not null)
			yield return "words of a failure in a state that did not fail";
	}

	private static string RelationName(string schema, int index)
		=> $"{schema}_{Names[index % Names.Length]}";

	/// <summary>The same catalog for every explorer of a test: four schemas of twelve relations of every kind, one that is empty, one whose list is cut, and the system schemas.</summary>
	private static void Fill(FakeCatalog catalog)
	{
		foreach (string schema in UserSchemas)
			catalog.Schemas.Add(Cat.Schema(schema));

		catalog.Schemas.Add(Cat.Schema("pg_catalog", system: true));
		catalog.Schemas.Add(Cat.Schema("information_schema", system: true));

		PostgreSqlRelationKind[] kinds =
		[
			PostgreSqlRelationKind.Table, PostgreSqlRelationKind.PartitionedTable, PostgreSqlRelationKind.Table, PostgreSqlRelationKind.View, PostgreSqlRelationKind.MaterializedView,
			PostgreSqlRelationKind.Table, PostgreSqlRelationKind.Sequence, PostgreSqlRelationKind.Table, PostgreSqlRelationKind.Table, PostgreSqlRelationKind.ForeignTable,
			PostgreSqlRelationKind.Table, PostgreSqlRelationKind.View,
		];

		foreach (string schema in UserSchemas.Where(static schema => schema is not "delta"))
		{
			PostgreSqlRelationInfo[] relations = [.. Enumerable.Range(0, 12).Select(index => Cat.Rel(schema, RelationName(schema, index), kinds[index], partition: index is 2))];

			catalog.Relations[schema] = [.. relations];

			// Details for most of them: the others are gone when they are asked for.
			foreach (PostgreSqlRelationInfo relation in relations.Where(static (_, index) => index % 5 is not 4))
				catalog.Details[(schema, relation.Name)] = Cat.Detail(relation, "id", "name", "created_at");
		}

		catalog.CutLists.Add("gamma");
		catalog.Relations["pg_catalog"] = [Cat.Rel("pg_catalog", "pg_class"), Cat.Rel("pg_catalog", "pg_type"), Cat.Rel("pg_catalog", "pg_views", PostgreSqlRelationKind.View)];
	}
}
