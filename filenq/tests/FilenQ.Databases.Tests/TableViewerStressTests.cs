// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Concurrent;
using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases.Tests;

/// <summary>
/// A table viewer that many threads use at once, against readers that answer late, at random, and sometimes fail: whatever the order in which the requests and their answers meet, every
/// state that anyone can observe is consistent with itself, nothing is left running, and when it is quiet what is shown is the page that the viewer says it wants.
/// </summary>
[TestClass]
public sealed class TableViewerStressTests
{
	private static readonly string[] Names = ["a", "b", "c", "gone"];

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	[DataRow(1000)]
	[DataRow(2000)]
	[DataRow(3000)]
	[DataRow(4000)]
	[Timeout(60_000)]
	public async Task Many_threads_paging_and_changing_the_table_the_size_and_the_connection_leave_a_viewer_that_shows_the_page_it_wants(int seed)
	{
		FakeTableReader[] readers = [Reader("x-"), Reader("y-")];

		using TableViewer viewer = new();

		ConcurrentBag<string> violations = [];
		int announced = 0;

		viewer.Changed += (_, e) =>
		{
			_ = Interlocked.Increment(ref announced);

			foreach (string violation in Check(e.Snapshot))
				violations.Add("announced: " + violation);
		};

		using CancellationTokenSource storm = new();
		TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
		Task<int> watcher = Task.Run(() => Watch(viewer, violations, started, storm.Token), Token);
		ConcurrentBag<Task> commands = [];

		// The watcher is looking before the first command is given, however busy the machine is.
		await started.Task.WaitAsync(Until.Patience, Token);

		Task[] workers = [.. Enumerable.Range(0, 6).Select(worker => Task.Run(() => WorkAsync(viewer, readers, new Random(seed + worker), 500, commands), Token))];

		await Task.WhenAll(workers);
		await storm.CancelAsync();

		int looks = await watcher;

		string[] seen = [.. violations.Distinct().Take(10)];

		Assert.IsEmpty(seen, "a state that was observed disagreed with itself: " + string.Join(" | ", seen));
		Assert.IsGreaterThan(200, readers.Sum(static reader => reader.Calls.Count), "the threads made the viewer ask the readers a great many times");
		Assert.IsGreaterThan(200, Volatile.Read(ref announced), "the states that were announced were checked as they came, a great many of them");
		Assert.IsGreaterThan(0, looks, "the watcher looked at the viewer, and was looking before the storm began");

		await Task.WhenAll(commands).WaitAsync(Until.Patience, Token);

		await Until.Async(() => !viewer.Snapshot.IsBusy, "the viewer to be quiet", Token);

		Assert.IsEmpty(readers.SelectMany(static reader => reader.Calls).Where(static call => !call.IsEnded && !call.IsCanceled).ToArray(), "a request that nobody wants any more is still going on");

		// When it is quiet and the readers are well, a refresh brings the page that is wanted.
		foreach (FakeTableReader reader in readers)
			reader.FailWith = static _ => null;

		await viewer.RefreshAsync();
		await Until.Async(() => !viewer.Snapshot.IsBusy, "the viewer to be quiet after the refresh", Token);

		TableViewerSnapshot final = viewer.Snapshot;

		Assert.IsEmpty(Check(final).ToArray(), "the last state agrees with itself");

		if (final.State is TableViewerState.Ready)
		{
			string[] candidates = [.. readers.Select(reader => Signature(reader.Page(new PageCall(final.Schema, final.Relation, final.Offset, final.PageSize, null, null, default))))];

			Assert.Contains(Signature(final.Page), candidates, "what is shown is the page that is wanted, of the table that is open, from one reader and not a mixture of two");
			Assert.AreEqual(final.Offset, final.Page!.Offset);
			Assert.AreEqual(final.PageSize, final.Page.PageSize);
		}
		else
		{
			Assert.IsTrue(final.State is TableViewerState.Closed or TableViewerState.NotConnected or TableViewerState.Missing, $"settled in {final.State} with {final.Failure?.Title}");
		}
	}

	[TestMethod]
	[Timeout(60_000)]
	public async Task A_viewer_that_is_disposed_in_the_middle_of_the_storm_throws_nothing_stops_every_request_and_says_nothing_afterwards()
	{
		FakeTableReader[] readers = [Reader("x-"), Reader("y-")];
		TableViewer viewer = new();
		int afterwards = 0;
		int ended = 0;
		ConcurrentBag<Task> commands = [];

		viewer.Changed += (_, _) =>
		{
			if (Volatile.Read(ref ended) is not 0)
				_ = Interlocked.Increment(ref afterwards);
		};

		Task[] workers = [.. Enumerable.Range(0, 6).Select(worker => Task.Run(() => WorkAsync(viewer, readers, new Random(77 + worker), 400, commands), Token))];

		await Task.Delay(30, Token);

		viewer.Dispose();

		// The announcements that were on their way when the viewer ended may still be handled; the ones that begin after it returned and a short while more are not.
		await Task.Delay(Until.Absence, Token);
		Volatile.Write(ref ended, 1);

		await Task.WhenAll(workers);
		await Task.WhenAll(commands).WaitAsync(Until.Patience, Token);

		Assert.AreEqual(0, afterwards, "nothing is announced after the viewer ended");
		Assert.AreEqual(TableViewerState.Disposed, viewer.Snapshot.State);
		Assert.IsFalse(viewer.Snapshot.IsBusy);
		Assert.IsNull(viewer.Snapshot.Page);

		await Until.Async(() => readers.SelectMany(static reader => reader.Calls).All(static call => call.IsEnded || call.IsCanceled), "every request to be stopped or answered", Token);
	}

	private static string Signature(PostgreSqlTablePage? page)
		=> page is null
			? "(none)"
			: $"{page.Offset}/{page.PageSize}/{page.HasMore}/" + string.Join('|', page.Result.Rows.Select(static row => string.Join(',', row.Select(static cell => cell.Text))));

	private static FakeTableReader Reader(string tag)
	{
		FakeTableReader reader = new();

		foreach ((string name, int rows, int? cut) in new (string, int, int?)[] { ("a", 23, null), ("b", 7, 3), ("c", 0, null) })
		{
			FakeTable table = reader.Put("public", name, rows);

			table.MaxRowsPerPage = cut;

			foreach (string?[] row in table.Rows)
				row[1] = tag + row[1];
		}

		reader.Latency = static _ => Random.Shared.Next(3) is 0 ? null : TimeSpan.FromMilliseconds(Random.Shared.Next(1, 4));
		reader.FailWith = static _ => Random.Shared.Next(20) is 0 ? new PostgreSqlException(PostgreSqlFailureReason.Timeout, "the server did not answer") : null;

		return reader;
	}

	/// <summary>What one thread does: a long series of the calls a person and a connection can make, each started without waiting for the one before it to be answered.</summary>
	private static async Task WorkAsync(TableViewer viewer, FakeTableReader[] readers, Random random, int steps, ConcurrentBag<Task> commands)
	{
		for (int step = 0; step < steps; step++)
		{
			commands.Add(Step(viewer, readers, random));

			if (random.Next(8) is 0)
				await Task.Yield();
		}
	}

	private static Task Step(TableViewer viewer, FakeTableReader[] readers, Random random)
	{
		switch (random.Next(20))
		{
			case 0 or 1:
				return viewer.OpenAsync("public", Names[random.Next(Names.Length)]);

			case 2 or 3 or 4 or 5 or 6 or 7:
				return viewer.NextAsync();

			case 8 or 9 or 10:
				return viewer.PreviousAsync();

			case 11:
				return viewer.FirstAsync();

			case 12 or 13:
				return viewer.SetPageSizeAsync(random.Next(1, 6));

			case 14 or 15:
				return viewer.RefreshAsync();

			case 16:
				viewer.Detach();

				return Task.CompletedTask;

			case 17:
				viewer.Close();

				return Task.CompletedTask;

			default:
				return viewer.AttachAsync(readers[random.Next(readers.Length)]);
		}
	}

	/// <summary>Looks at the state again and again while the storm goes on, and notes everything that cannot be true of one state.</summary>
	private static int Watch(TableViewer viewer, ConcurrentBag<string> violations, TaskCompletionSource started, CancellationToken stop)
	{
		long revision = -1;
		int looks = 0;

		// At least once, however late the thread gets to run.
		do
		{
			TableViewerSnapshot snapshot = viewer.Snapshot;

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

	private static IEnumerable<string> Check(TableViewerSnapshot snapshot)
	{
		if ((snapshot.State is TableViewerState.Ready) != (snapshot.Page is not null))
			yield return $"a page and a state that do not agree: {snapshot.State}, page {(snapshot.Page is null ? "absent" : "present")}";

		if ((snapshot.State is TableViewerState.Failed) != (snapshot.Failure is not null))
			yield return $"a failure and a state that do not agree: {snapshot.State}";

		if (snapshot.State is TableViewerState.Closed or TableViewerState.NotConnected or TableViewerState.Disposed && snapshot.IsBusy)
			yield return $"busy while the state is {snapshot.State}";

		if (snapshot.State is TableViewerState.Closed && (snapshot.Schema.Length is not 0 || snapshot.Relation.Length is not 0 || snapshot.Offset is not 0))
			yield return "something is open in a closed viewer";

		if (snapshot.State is TableViewerState.Loading && !snapshot.IsBusy)
			yield return "loading, and nothing is being read";

		if (snapshot.Page is { } page && page.PageSize != snapshot.PageSize)
			yield return $"a page of {page.PageSize} rows on show while pages of {snapshot.PageSize} are wanted";

		if (snapshot.CanGoForward && (snapshot.IsBusy || snapshot.Page is not { HasMore: true }))
			yield return "going on is offered where it cannot be done";

		if (snapshot.CanGoBack && snapshot.Offset is 0)
			yield return "going back is offered at the first page";

		if (snapshot.Offset < 0 || snapshot.PageSize is < 1 or > PostgreSqlTablePageLimits.MaxPageSize)
			yield return $"an offset of {snapshot.Offset} or a page size of {snapshot.PageSize}";
	}
}
