// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases.Tests;

/// <summary>What a window may do from one <see cref="TableViewerSnapshot"/>: the two properties that say whether it can go back and on. They are worked out from the snapshot alone.</summary>
[TestClass]
public sealed class TableViewerSnapshotTests
{
	private static readonly string?[][] Rows = [["1", "row 1"], ["2", "row 2"]];

	private static TableViewerSnapshot Make(TableViewerState state, long offset = 0, bool busy = false, PostgreSqlTablePage? page = null)
		=> new(7, state, "public", "orders", offset, 10, busy, page, Failure: null);

	[TestMethod]
	[DataRow(TableViewerState.Closed, false)]
	[DataRow(TableViewerState.NotConnected, false)]
	[DataRow(TableViewerState.Loading, true)]
	[DataRow(TableViewerState.Ready, true)]
	[DataRow(TableViewerState.Missing, true)]
	[DataRow(TableViewerState.Failed, true)]
	[DataRow(TableViewerState.Disposed, false)]
	public void Going_back_is_offered_from_a_page_that_is_not_the_first_when_a_table_is_open_and_connected(TableViewerState state, bool offered)
	{
		Assert.AreEqual(offered, Make(state, offset: 20).CanGoBack);
		Assert.AreEqual(offered, Make(state, offset: 1).CanGoBack, "one row before is a page before");
		Assert.IsFalse(Make(state, offset: 0).CanGoBack, "there is nothing before the first page");
	}

	[TestMethod]
	public void Going_back_is_offered_while_a_page_is_read_because_it_takes_over_from_the_read()
	{
		Assert.IsTrue(Make(TableViewerState.Ready, offset: 20, busy: true).CanGoBack);
	}

	[TestMethod]
	[DataRow(TableViewerState.Closed)]
	[DataRow(TableViewerState.NotConnected)]
	[DataRow(TableViewerState.Loading)]
	[DataRow(TableViewerState.Missing)]
	[DataRow(TableViewerState.Failed)]
	[DataRow(TableViewerState.Disposed)]
	public void Going_on_is_not_offered_unless_the_state_is_ready_whatever_page_the_snapshot_holds(TableViewerState state)
	{
		PostgreSqlTablePage more = Pages.Make(0, 10, Rows, hasMore: true);

		Assert.IsFalse(Make(state, page: more).CanGoForward);
	}

	[TestMethod]
	public void Going_on_is_offered_from_a_settled_page_that_has_more_and_from_none_other()
	{
		PostgreSqlTablePage more = Pages.Make(0, 10, Rows, hasMore: true);
		PostgreSqlTablePage last = Pages.Make(0, 10, Rows, hasMore: false);

		Assert.IsTrue(Make(TableViewerState.Ready, page: more).CanGoForward);
		Assert.IsFalse(Make(TableViewerState.Ready, page: last).CanGoForward, "the last page has nothing after it");
		Assert.IsFalse(Make(TableViewerState.Ready, busy: true, page: more).CanGoForward, "where the next page starts is told by the page that is settled");
		Assert.IsFalse(Make(TableViewerState.Ready, page: null).CanGoForward, "no page, no next one");
	}
}
