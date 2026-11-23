// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases.Tests;

/// <summary>
/// The viewer against a model of what a person wants: thousands of random commands, with answers that come at once, late, in the wrong order, never and as failures, and after every
/// command the viewer must show, ask for and have stopped exactly what the commands so far make right. Every run is made from a seed, so a failure can be replayed.
/// </summary>
[TestClass]
public sealed class TableViewerModelTests
{
	private static readonly (string Schema, string Name, int Rows, int? Cut)[] Tables =
	[
		("public", "a", 23, null),
		("public", "b", 7, 3),
		("sales", "c", 0, null),
		("sales", "d", 40, 5),
		("public", "gone", -1, null),
	];

	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	public async Task Random_commands_with_answers_that_come_in_any_order_leave_the_viewer_showing_exactly_what_is_wanted()
	{
		for (int seed = 1; seed <= 300; seed++)
			await RunAsync(seed, steps: 70);
	}

	[TestMethod]
	public async Task Long_runs_of_commands_with_answers_that_are_mostly_late_keep_the_viewer_consistent()
	{
		for (int seed = 1001; seed <= 1020; seed++)
			await RunAsync(seed, steps: 600);
	}

	private static string Signature(PostgreSqlTablePage? page)
		=> page is null
			? "(none)"
			: $"{page.Offset}/{page.PageSize}/{page.HasMore}/" + string.Join('|', page.Result.Rows.Select(static row => string.Join(',', row.Select(static cell => cell.Text))));

	private static FakeTableReader MakeReader(string tag, Random random, bool ignoresCancellation)
	{
		FakeTableReader reader = new() { IgnoresCancellation = ignoresCancellation };

		foreach ((string schema, string name, int rows, int? cut) in Tables)
		{
			if (rows < 0)
				continue;

			FakeTable table = reader.Put(schema, name, rows);

			table.MaxRowsPerPage = cut;

			foreach (string?[] row in table.Rows)
				row[1] = tag + row[1];
		}

		reader.Holds = _ => random.Next(100) < 45;
		reader.FailWith = _ => random.Next(100) < 12 ? new PostgreSqlException(PostgreSqlFailureReason.ServerError, "synthetic failure", "XX000") : null;

		return reader;
	}

	private async Task RunAsync(int seed, int steps)
	{
		Random random = new(seed);
		bool ignores = random.Next(2) is 0;
		FakeTableReader[] readers = [MakeReader("x-", random, ignores), MakeReader("y-", random, ignores)];
		List<string> trace = [$"seed {seed}, readers {(ignores ? "ignore" : "honor")} cancellation"];
		List<Task> tasks = [];
		List<TableViewerSnapshot> events = [];
		FakeTableReader? attached = null;
		bool isOpen = false;
		string schema = string.Empty;
		string relation = string.Empty;
		long offset = 0;
		int pageSize = 200;
		List<long> history = [];

		using TableViewer viewer = new();

		viewer.Changed += (_, e) => events.Add(e.Snapshot);

		for (int step = 0; step < steps; step++)
		{
			int roll = random.Next(100);
			TableViewerSnapshot before = viewer.Snapshot;

			if (roll < 10)
			{
				(string s, string r, _, _) = Tables[random.Next(Tables.Length)];

				trace.Add($"open {s}.{r}");
				tasks.Add(viewer.OpenAsync(s, r));
				isOpen = true;
				schema = s;
				relation = r;
				offset = 0;
				history.Clear();
			}
			else if (roll < 32)
			{
				trace.Add("next");
				tasks.Add(viewer.NextAsync());

				if (attached is not null && isOpen && before is { State: TableViewerState.Ready, IsBusy: false, Page.HasMore: true })
				{
					history.Add(offset);
					offset = before.Page.NextOffset;
				}
			}
			else if (roll < 44)
			{
				trace.Add("previous");
				tasks.Add(viewer.PreviousAsync());

				if (attached is not null && isOpen && offset > 0)
				{
					if (history.Count > 0)
					{
						offset = history[^1];
						history.RemoveAt(history.Count - 1);
					}
					else
					{
						offset = Math.Max(0, offset - pageSize);
					}
				}
			}
			else if (roll < 49)
			{
				trace.Add("first");
				tasks.Add(viewer.FirstAsync());

				if (attached is not null && isOpen && offset > 0)
				{
					offset = 0;
					history.Clear();
				}
			}
			else if (roll < 57)
			{
				int size = random.Next(1, 7);

				trace.Add($"page size {size}");
				tasks.Add(viewer.SetPageSizeAsync(size));

				if (size != pageSize)
				{
					pageSize = size;
					history.Clear();
				}
			}
			else if (roll < 63)
			{
				trace.Add("refresh");
				tasks.Add(viewer.RefreshAsync());
			}
			else if (roll < 67)
			{
				trace.Add("detach");
				viewer.Detach();
				attached = null;
			}
			else if (roll < 74)
			{
				FakeTableReader reader = readers[random.Next(readers.Length)];

				trace.Add($"attach {Array.IndexOf(readers, reader)}");
				tasks.Add(viewer.AttachAsync(reader));
				attached = reader;
			}
			else if (roll < 77)
			{
				trace.Add("close");
				viewer.Close();
				isOpen = false;
				schema = string.Empty;
				relation = string.Empty;
				offset = 0;
				history.Clear();
			}
			else
			{
				PageCall[] waiting = [.. readers.SelectMany(static reader => reader.Waiting)];

				if (waiting.Length is 0)
					continue;

				PageCall call = waiting[random.Next(waiting.Length)];

				trace.Add($"answer {call}{(call.IsCanceled ? " (stopped)" : string.Empty)}");

				if (random.Next(10) is 0)
					call.Fail(new PostgreSqlException(PostgreSqlFailureReason.Timeout, "synthetic timeout"));
				else
					call.Release();
			}

			Check(viewer.Snapshot, readers, attached, isOpen, schema, relation, offset, pageSize, trace);
		}

		// Everything that is still held is answered, in a random order, the stopped requests as well; then nothing may be under way and every command has ended.
		while (readers.SelectMany(static reader => reader.Waiting).ToArray() is { Length: > 0 } rest)
		{
			PageCall call = rest[random.Next(rest.Length)];

			trace.Add($"final answer {call}{(call.IsCanceled ? " (stopped)" : string.Empty)}");
			call.Release();

			Check(viewer.Snapshot, readers, attached, isOpen, schema, relation, offset, pageSize, trace);
		}

		await Task.WhenAll(tasks).WaitAsync(Until.Patience, TestContext.CancellationToken);

		foreach (FakeTableReader reader in readers)
		{
			reader.Holds = static _ => false;
			reader.FailWith = static _ => null;
		}

		TableViewerSnapshot last = viewer.Snapshot;

		Assert.IsFalse(last.IsBusy, Describe("nothing is under way once everything was answered", trace));

		await viewer.RefreshAsync();

		TableViewerSnapshot settled = viewer.Snapshot;

		Check(settled, readers, attached, isOpen, schema, relation, offset, pageSize, trace);

		if (isOpen && attached is not null)
		{
			PostgreSqlTablePage? expected = attached.Page(new PageCall(schema, relation, offset, pageSize, null, null, default));

			Assert.AreEqual(expected is null ? TableViewerState.Missing : TableViewerState.Ready, settled.State, Describe("the page that was wanted is read", trace));
			Assert.AreEqual(Signature(expected), Signature(settled.Page), Describe("and it is the page of the table that is open, of the reader that is attached", trace));
		}

		for (int index = 1; index < events.Count; index++)
			Assert.IsGreaterThan(events[index - 1].Revision, events[index].Revision, Describe($"event {index} of {events.Count}", trace));
	}

	private static void Check(TableViewerSnapshot snapshot, FakeTableReader[] readers, FakeTableReader? attached, bool isOpen, string schema, string relation, long offset, int pageSize, List<string> trace)
	{
		Assert.AreEqual(schema, snapshot.Schema, Describe("schema", trace));
		Assert.AreEqual(relation, snapshot.Relation, Describe("relation", trace));
		Assert.AreEqual(offset, snapshot.Offset, Describe("offset", trace));
		Assert.AreEqual(pageSize, snapshot.PageSize, Describe("page size", trace));

		PageCall[] live = [.. readers.SelectMany(static reader => reader.Waiting).Where(static call => !call.IsCanceled)];

		Assert.IsLessThanOrEqualTo(1, live.Length, Describe("at most one request is wanted at a time", trace));
		Assert.AreEqual(live.Length is 1, snapshot.IsBusy, Describe("the viewer is busy exactly while the request that is wanted is under way", trace));

		if (live.Length is 1)
		{
			PageCall call = live[0];

			Assert.AreEqual(schema, call.Schema, Describe("the request that is under way is for the table that is open", trace));
			Assert.AreEqual(relation, call.Relation, Describe("relation of the request", trace));
			Assert.AreEqual(offset, call.Offset, Describe("offset of the request", trace));
			Assert.AreEqual(pageSize, call.PageSize, Describe("page size of the request", trace));
			Assert.IsTrue(attached is not null && attached.Waiting.Contains(call), Describe("and it is on the reader that is attached", trace));
		}

		if (!isOpen)
		{
			Assert.AreEqual(TableViewerState.Closed, snapshot.State, Describe("nothing is open", trace));
		}
		else if (attached is null)
		{
			Assert.AreEqual(TableViewerState.NotConnected, snapshot.State, Describe("no reader is attached", trace));
		}
		else if (!snapshot.IsBusy)
		{
			Assert.IsTrue(snapshot.State is TableViewerState.Ready or TableViewerState.Missing or TableViewerState.Failed, Describe($"what is wanted was answered, and it is shown as such, not as {snapshot.State}", trace));
		}
		else
		{
			Assert.IsTrue(snapshot.State is TableViewerState.Loading or TableViewerState.Ready, Describe($"while it is read, nothing or the page that was shown is on show, not {snapshot.State}", trace));
		}

		Assert.AreEqual(snapshot.State is TableViewerState.Ready, snapshot.Page is not null, Describe("a page is shown exactly when the state is ready", trace));
		Assert.AreEqual(snapshot.State is TableViewerState.Failed, snapshot.Failure is not null, Describe("a failure is shown exactly when the state is failed", trace));

		if (snapshot.Page is { } page)
		{
			Assert.AreEqual(pageSize, page.PageSize, Describe("the page that is shown is of the page size that is wanted", trace));

			PostgreSqlTablePage? expected = attached!.Page(new PageCall(schema, relation, page.Offset, page.PageSize, null, null, default));

			Assert.AreEqual(Signature(expected), Signature(page), Describe("the page that is shown is a page of the table that is open, read from the reader that is attached", trace));

			if (!snapshot.IsBusy)
				Assert.AreEqual(offset, page.Offset, Describe("a page that is not being replaced is the page that is wanted", trace));
		}

		Assert.AreEqual(snapshot.State is TableViewerState.Ready && !snapshot.IsBusy && snapshot.Page!.HasMore, snapshot.CanGoForward, Describe("going on is possible from a settled page that has more", trace));
		Assert.IsTrue(!snapshot.CanGoBack || (offset > 0 && attached is not null && isOpen), Describe("going back is offered only where there is somewhere to go", trace));
		Assert.AreEqual(isOpen && attached is not null && offset > 0, snapshot.CanGoBack, Describe("and it is offered wherever there is", trace));
	}

	private static string Describe(string what, List<string> trace)
		=> what + Environment.NewLine + string.Join(Environment.NewLine, trace.TakeLast(14));
}
