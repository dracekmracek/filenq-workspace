// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases.Tests;

/// <summary>
/// A window whose connection is made, lost, replaced and used from several threads at once, with an object explorer that is read late: whatever the order in which the changes
/// reach the explorer, when everything has ended it is on the connection that the window has, or on none when the window has none.
/// </summary>
[TestClass]
public sealed class SqlWorkbenchExplorerStressTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	[DataRow(11)]
	[DataRow(22)]
	[DataRow(33)]
	[Timeout(60_000)]
	public async Task Connections_made_lost_replaced_and_used_from_many_threads_leave_the_explorer_on_the_connection_that_the_window_has(int seed)
	{
		await using WorkbenchHarness h = new();

		h.Connector.OnConnect = (profile, endpoint, options, _) =>
		{
			FakeDatabaseConnection connection = h.Connector.Make(profile, endpoint, options);

			connection.Catalog.Schemas.Add(Cat.Schema("sales"));
			connection.Catalog.Relations["sales"] = [Cat.Rel("sales", "orders")];
			connection.Catalog.Latency = static _ => TimeSpan.FromMilliseconds(Random.Shared.Next(0, 3));

			return Task.FromResult<IDatabaseConnection>(connection);
		};

		ObjectExplorer explorer = h.Workbench.Explorer;

		await explorer.SetExpandedAsync(ObjectNodeKey.ForSchema("sales"), true);

		// Each round lets four things begin together, each after a few turns of its own: a connection that is made, one that is lost, a statement, and what the person does with the tree.
		Random random = new(seed);

		for (int round = 0; round < 300; round++)
		{
			TaskCompletionSource go = new(TaskCreationOptions.RunContinuationsAsynchronously);
			int[] turns = [random.Next(4), random.Next(4), random.Next(4), random.Next(4)];
			bool lose = random.Next(2) is 0;
			int open = random.Next(5);
			bool flag = random.Next(2) is 0;

			Task[] step =
			[
				Task.Run(async () => { await go.Task; await Turns(turns[0]); await ConnectAsync(h); }, Token),
				Task.Run(async () => { await go.Task; await Turns(turns[1]); if (lose) Lose(h); }, Token),
				Task.Run(async () => { await go.Task; await Turns(turns[2]); _ = await h.Workbench.RunAsync("select 1", CancellationToken.None); }, Token),
				Task.Run(async () => { await go.Task; await Turns(turns[3]); await OpenAsync(explorer, open, flag); }, Token),
			];

			go.SetResult();

			await Task.WhenAll(step);
		}

		await Until.Async(() => !explorer.Snapshot.IsBusy, "the explorer to be quiet", Token);

		Assert.IsGreaterThan(20, h.Connector.Connections.Count, "the window connected many times");
		Assert.IsGreaterThan(5, h.States.Count(static state => state is SqlWorkbenchState.Lost), "and lost its connection many times");

		// Whatever came last, the explorer is attached when the window can be used and only then, and it asked the connection that the window has.
		SqlWorkbenchState state = h.Workbench.Snapshot.State;
		bool usable = state is SqlWorkbenchState.Ready or SqlWorkbenchState.Running or SqlWorkbenchState.Canceling;

		Assert.AreEqual(usable, explorer.Snapshot.State is not ObjectExplorerState.NotConnected, $"the window is {state} and the explorer is {explorer.Snapshot.State}");

		if (usable)
		{
			FakeDatabaseConnection current = h.Connector.Connections[^1];

			Assert.IsNotEmpty(current.Catalog.CallsOf(CatalogCallKind.Schemas), "the explorer never asked the connection that the window has");
			Assert.AreEqual(ObjectExplorerState.Ready, explorer.Snapshot.State);
		}

		// And what comes next is followed: a connection that is made is read, one that is lost is let go. What the threads left open is put as it was first.
		await explorer.SetFilterAsync(string.Empty);
		await explorer.SetExpandedAsync(ObjectNodeKey.ForSchema("sales"), true);
		await explorer.SelectAsync(null);

		Assert.AreEqual(SqlConnectOutcome.Connected, await h.Workbench.ConnectAsync(cancellationToken: Token));
		await Until.Async(() => explorer.Snapshot is { State: ObjectExplorerState.Ready, IsBusy: false }, "the explorer to read the new connection", Token);

		FakeDatabaseConnection last = h.Connector.Connections[^1];

		CollectionAssert.AreEqual(new[] { "[-] sales", "  [-] Tables (1)", "    orders" }, ExplorerText.Render(explorer.Snapshot).ToArray());
		Assert.IsNotEmpty(last.Catalog.CallsOf(CatalogCallKind.Relations));

		last.RaiseLost("The SSH connection was closed.");

		Assert.AreEqual(ObjectExplorerState.NotConnected, explorer.Snapshot.State);
		Assert.IsEmpty(h.Connector.Connections.Where(static connection => connection.Catalog.Waiting.Count > 0).ToArray(), "nothing is waiting on a catalog of a connection that was let go");
	}

	private static async Task Turns(int count)
	{
		for (int i = 0; i < count; i++)
			await Task.Yield();
	}

	private static async Task ConnectAsync(WorkbenchHarness h)
	{
		try
		{
			_ = await h.Workbench.ConnectAsync();
		}
		catch (InvalidOperationException)
		{
			// A statement runs or a connection is being made: not now.
		}
	}

	private static void Lose(WorkbenchHarness h)
	{
		IReadOnlyList<FakeDatabaseConnection> connections = h.Connector.Connections;

		if (connections.Count is not 0)
			connections[^1].RaiseLost("The SSH connection was closed.");
	}

	private static Task OpenAsync(ObjectExplorer explorer, int what, bool flag)
		=> what switch
		{
			0 => explorer.SetExpandedAsync(ObjectNodeKey.ForSchema("sales"), flag),
			1 => explorer.SelectAsync(flag ? null : ObjectNodeKey.ForRelation("sales", "orders")),
			2 => explorer.SetFilterAsync(flag ? string.Empty : "ord"),
			3 => explorer.SetShowSystemSchemasAsync(flag),
			_ => explorer.RefreshAsync(),
		};
}
