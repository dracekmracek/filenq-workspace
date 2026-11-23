// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Text.RegularExpressions;
using FilenQ.Sql.PostgreSql;
using Microsoft.Extensions.Logging;

namespace FilenQ.Databases.Tests;

/// <summary>
/// The logic of the table viewer, with readers that answer at once, late, never and wrongly. A held request is answered by the test, so that the order in which answers arrive is the
/// test's and not the clock's.
/// </summary>
[TestClass]
public sealed class TableViewerTests
{
	public TestContext TestContext { get; set; } = null!;

	/// <summary>A viewer that reads <c>public.orders</c> of <paramref name="rows"/> rows in pages of <paramref name="pageSize"/>, open at its first page.</summary>
	private static async Task<ViewerHarness> OpenedAsync(int rows = 25, int pageSize = 10, int? maxRowsPerPage = null)
	{
		ViewerHarness h = new();

		h.Reader.Put("public", "orders", rows).MaxRowsPerPage = maxRowsPerPage;

		await h.Viewer.SetPageSizeAsync(pageSize);
		await h.Viewer.AttachAsync(h.Reader);
		await h.Viewer.OpenAsync("public", "orders");

		return h;
	}

	private static string Offsets(FakeTableReader reader)
		=> string.Join(',', reader.Calls.Select(static call => call.Offset));

	[TestMethod]
	public void A_new_viewer_has_nothing_open_and_shows_nothing()
	{
		using ViewerHarness h = new();
		TableViewerSnapshot snapshot = h.Snapshot;

		Assert.AreEqual(TableViewerState.Closed, snapshot.State);
		Assert.IsGreaterThan(0, snapshot.Revision, "a window that has seen nothing has seen revision 0, and this one is news to it");
		Assert.AreEqual(string.Empty, snapshot.Schema);
		Assert.AreEqual(string.Empty, snapshot.Relation);
		Assert.AreEqual(0, snapshot.Offset);
		Assert.AreEqual(200, snapshot.PageSize, "the default of the library");
		Assert.IsFalse(snapshot.IsBusy);
		Assert.IsNull(snapshot.Page);
		Assert.IsNull(snapshot.Failure);
		Assert.IsFalse(snapshot.CanGoBack);
		Assert.IsFalse(snapshot.CanGoForward);
		Assert.IsEmpty(h.Events, "nothing changed, so nothing was announced");
	}

	[TestMethod]
	public async Task Opening_a_table_reads_its_first_page_and_shows_it()
	{
		using ViewerHarness h = new();

		h.Reader.Put("public", "orders", 25);

		await h.Viewer.SetPageSizeAsync(10);
		await h.Viewer.AttachAsync(h.Reader);

		int before = h.Events.Count;

		await h.Viewer.OpenAsync("public", "orders");

		TableViewerSnapshot snapshot = h.Snapshot;

		Assert.AreEqual(TableViewerState.Ready, snapshot.State);
		Assert.AreEqual("public", snapshot.Schema);
		Assert.AreEqual("orders", snapshot.Relation);
		Assert.AreEqual(0, snapshot.Offset);
		Assert.AreEqual(10, snapshot.PageSize);
		Assert.IsFalse(snapshot.IsBusy);
		Assert.AreEqual("1,2,3,4,5,6,7,8,9,10", h.Shown);
		Assert.IsTrue(snapshot.Page!.HasMore);
		Assert.IsTrue(snapshot.CanGoForward);
		Assert.IsFalse(snapshot.CanGoBack);
		Assert.IsNull(snapshot.Failure);
		Assert.HasCount(1, h.Reader.Calls, "one request for one page");
		Assert.AreEqual("public", h.Reader.Last.Schema);
		Assert.AreEqual("orders", h.Reader.Last.Relation);
		Assert.AreEqual(0, h.Reader.Last.Offset);
		Assert.AreEqual(10, h.Reader.Last.PageSize);
		Assert.IsTrue(h.Reader.Last.Token.CanBeCanceled, "the viewer can stop it");
		Assert.IsFalse(h.Reader.Last.IsCanceled);

		IReadOnlyList<TableViewerSnapshot> events = [.. h.Events.Skip(before)];

		Assert.HasCount(2, events, "loading, then ready");
		Assert.AreEqual(TableViewerState.Loading, events[0].State);
		Assert.IsTrue(events[0].IsBusy);
		Assert.IsNull(events[0].Page);
		Assert.AreEqual("orders", events[0].Relation);
		Assert.AreEqual(TableViewerState.Ready, events[1].State);
		Assert.IsGreaterThan(events[0].Revision, events[1].Revision);
	}

	[TestMethod]
	public async Task A_table_that_is_opened_before_a_reader_is_attached_waits_for_one_and_is_read_when_it_comes()
	{
		using ViewerHarness h = new();

		h.Reader.Put("public", "orders", 25);

		await h.Viewer.OpenAsync("public", "orders");

		Assert.AreEqual(TableViewerState.NotConnected, h.Snapshot.State);
		Assert.AreEqual("orders", h.Snapshot.Relation, "what is open is known without a connection");
		Assert.IsNull(h.Snapshot.Page);
		Assert.IsFalse(h.Snapshot.IsBusy);
		Assert.IsEmpty(h.Reader.Calls);

		await h.Viewer.AttachAsync(h.Reader);

		Assert.AreEqual(TableViewerState.Ready, h.Snapshot.State);
		Assert.HasCount(1, h.Reader.Calls);
		Assert.AreEqual(200, h.Reader.Last.PageSize, "the default page size");
		Assert.AreEqual(25, h.Snapshot.Page!.Result.Rows.Count);
		Assert.IsFalse(h.Snapshot.Page.HasMore);
	}

	[TestMethod]
	public async Task A_reader_that_is_attached_when_no_table_is_open_is_not_asked_for_anything()
	{
		using ViewerHarness h = new();

		await h.Viewer.AttachAsync(h.Reader);

		Assert.AreEqual(TableViewerState.Closed, h.Snapshot.State);
		Assert.IsEmpty(h.Reader.Calls);
	}

	[TestMethod]
	public async Task While_the_first_page_is_read_nothing_is_shown_and_the_viewer_is_busy_and_the_command_completes_with_the_answer()
	{
		using ViewerHarness h = new();

		h.Reader.Put("public", "orders", 25);
		h.Reader.Holds = static _ => true;

		await h.Viewer.AttachAsync(h.Reader);

		Task opening = h.Viewer.OpenAsync("public", "orders");

		Assert.AreEqual(TableViewerState.Loading, h.Snapshot.State);
		Assert.IsTrue(h.Snapshot.IsBusy);
		Assert.IsNull(h.Snapshot.Page);
		Assert.IsFalse(h.Snapshot.CanGoForward);
		Assert.IsFalse(opening.IsCompleted, "it completes when what it set going has ended");
		Assert.HasCount(1, h.Reader.Waiting);

		h.Reader.Waiting[0].Release();
		await opening;

		Assert.AreEqual(TableViewerState.Ready, h.Snapshot.State);
		Assert.IsFalse(h.Snapshot.IsBusy);
		Assert.AreEqual(25, h.Snapshot.Page!.Result.Rows.Count);
		Assert.IsEmpty(h.Reader.Waiting);
	}

	[TestMethod]
	public async Task Next_reads_the_page_that_starts_where_the_page_shown_ends_and_stops_at_the_last()
	{
		using ViewerHarness h = await OpenedAsync();

		await h.Viewer.NextAsync();

		Assert.AreEqual("11,12,13,14,15,16,17,18,19,20", h.Shown);
		Assert.AreEqual(10, h.Snapshot.Offset);
		Assert.IsTrue(h.Snapshot.CanGoBack);
		Assert.IsTrue(h.Snapshot.CanGoForward);

		await h.Viewer.NextAsync();

		Assert.AreEqual("21,22,23,24,25", h.Shown);
		Assert.AreEqual(20, h.Snapshot.Offset);
		Assert.IsFalse(h.Snapshot.Page!.HasMore);
		Assert.IsFalse(h.Snapshot.CanGoForward, "there is no page after the last");
		Assert.IsTrue(h.Snapshot.CanGoBack);

		await h.Viewer.NextAsync();

		Assert.AreEqual("0,10,20", Offsets(h.Reader), "going on from the last page asks for nothing");
		Assert.AreEqual("21,22,23,24,25", h.Shown);
	}

	[TestMethod]
	public async Task A_page_that_ends_exactly_at_the_end_of_the_table_has_no_next_page()
	{
		using ViewerHarness h = await OpenedAsync(rows: 20);

		await h.Viewer.NextAsync();

		Assert.AreEqual("11,12,13,14,15,16,17,18,19,20", h.Shown);
		Assert.IsFalse(h.Snapshot.Page!.HasMore, "the library read one row more than the page to know, and there was none");
		Assert.IsFalse(h.Snapshot.CanGoForward);
	}

	[TestMethod]
	public async Task Next_goes_on_from_where_a_page_that_was_cut_short_ended()
	{
		using ViewerHarness h = await OpenedAsync(rows: 12, pageSize: 10, maxRowsPerPage: 4);

		Assert.AreEqual("1,2,3,4", h.Shown);
		Assert.IsTrue(h.Snapshot.CanGoForward);

		await h.Viewer.NextAsync();

		Assert.AreEqual(4, h.Snapshot.Offset, "after the rows that were shown, not after the rows that a page may hold");
		Assert.AreEqual("5,6,7,8", h.Shown);

		await h.Viewer.NextAsync();

		Assert.AreEqual("9,10,11,12", h.Shown);
		Assert.IsFalse(h.Snapshot.CanGoForward);
		Assert.AreEqual("0,4,8", Offsets(h.Reader));
	}

	[TestMethod]
	public async Task Next_does_nothing_while_a_page_is_read_and_when_there_is_no_page_to_go_on_from()
	{
		using ViewerHarness h = new();

		h.Reader.Put("public", "orders", 25);

		await h.Viewer.SetPageSizeAsync(10);
		await h.Viewer.NextAsync();

		Assert.IsEmpty(h.Reader.Calls, "no table is open");

		await h.Viewer.OpenAsync("public", "orders");
		await h.Viewer.NextAsync();

		Assert.AreEqual(TableViewerState.NotConnected, h.Snapshot.State);
		Assert.AreEqual(0, h.Snapshot.Offset, "there is no connection, so there is no page to go on from");

		h.Reader.Holds = static _ => true;

		Task attaching = h.Viewer.AttachAsync(h.Reader);

		Assert.AreEqual(TableViewerState.Loading, h.Snapshot.State);

		await h.Viewer.NextAsync();

		Assert.HasCount(1, h.Reader.Calls, "the first page is not here yet, and where the next starts is not known");
		Assert.AreEqual(0, h.Snapshot.Offset);

		h.Reader.Waiting[0].Release();
		await attaching;

		Assert.AreEqual(TableViewerState.Ready, h.Snapshot.State);

		Task next = h.Viewer.NextAsync();

		Assert.HasCount(2, h.Reader.Calls);
		Assert.AreEqual(10, h.Snapshot.Offset);
		Assert.IsTrue(h.Snapshot.IsBusy);
		Assert.IsFalse(h.Snapshot.CanGoForward, "going on needs a settled page");

		await h.Viewer.NextAsync();
		await h.Viewer.NextAsync();

		Assert.HasCount(2, h.Reader.Calls, "while the page is read, going on is ignored, however often it is asked");
		Assert.AreEqual(10, h.Snapshot.Offset);

		h.Reader.Waiting[0].Release();
		await next;

		Assert.AreEqual("11,12,13,14,15,16,17,18,19,20", h.Shown);
	}

	[TestMethod]
	public async Task Previous_returns_to_the_page_that_was_left_exactly()
	{
		using ViewerHarness h = await OpenedAsync(rows: 12, pageSize: 10, maxRowsPerPage: 4);

		await h.Viewer.NextAsync();
		await h.Viewer.NextAsync();

		Assert.AreEqual(8, h.Snapshot.Offset);

		await h.Viewer.PreviousAsync();

		Assert.AreEqual(4, h.Snapshot.Offset, "to the page that was left, and not by the size of a page");
		Assert.AreEqual("5,6,7,8", h.Shown);
		Assert.IsTrue(h.Snapshot.CanGoBack);
		Assert.IsTrue(h.Snapshot.CanGoForward);

		await h.Viewer.PreviousAsync();

		Assert.AreEqual(0, h.Snapshot.Offset);
		Assert.AreEqual("1,2,3,4", h.Shown);
		Assert.IsFalse(h.Snapshot.CanGoBack);

		await h.Viewer.PreviousAsync();

		Assert.AreEqual("0,4,8,4,0", Offsets(h.Reader), "there is nothing before the first page");
	}

	[TestMethod]
	public async Task Going_forward_again_after_going_back_reads_the_same_pages_again()
	{
		using ViewerHarness h = await OpenedAsync();

		await h.Viewer.NextAsync();
		await h.Viewer.NextAsync();
		await h.Viewer.PreviousAsync();
		await h.Viewer.PreviousAsync();
		await h.Viewer.NextAsync();

		Assert.AreEqual("0,10,20,10,0,10", Offsets(h.Reader));
		Assert.AreEqual("11,12,13,14,15,16,17,18,19,20", h.Shown);
	}

	[TestMethod]
	public async Task The_page_that_was_shown_stays_while_the_page_that_is_wanted_is_read()
	{
		using ViewerHarness h = await OpenedAsync();

		h.Reader.Holds = static _ => true;

		Task next = h.Viewer.NextAsync();

		TableViewerSnapshot busy = h.Snapshot;

		Assert.AreEqual(TableViewerState.Ready, busy.State, "what was shown is not taken away while the person waits for the next");
		Assert.IsTrue(busy.IsBusy);
		Assert.AreEqual("1,2,3,4,5,6,7,8,9,10", h.Shown);
		Assert.AreEqual(0, busy.Page!.Offset, "the page says where it starts");
		Assert.AreEqual(10, busy.Offset, "the snapshot says what is wanted");
		Assert.IsTrue(busy.CanGoBack);
		Assert.IsFalse(busy.CanGoForward);

		h.Reader.Waiting[0].Release();
		await next;

		Assert.IsFalse(h.Snapshot.IsBusy);
		Assert.AreEqual("11,12,13,14,15,16,17,18,19,20", h.Shown);
		Assert.AreEqual(10, h.Snapshot.Page!.Offset);

		Task previous = h.Viewer.PreviousAsync();

		Assert.AreEqual("11,12,13,14,15,16,17,18,19,20", h.Shown, "also when going back");
		Assert.IsTrue(h.Snapshot.IsBusy);
		Assert.AreEqual(0, h.Snapshot.Offset);

		h.Reader.Waiting[0].Release();
		await previous;

		Assert.AreEqual("1,2,3,4,5,6,7,8,9,10", h.Shown);

		Task again = h.Viewer.NextAsync();

		h.Reader.Waiting[0].Release();
		await again;

		Assert.AreEqual("11,12,13,14,15,16,17,18,19,20", h.Shown);

		Task first = h.Viewer.FirstAsync();

		Assert.AreEqual("11,12,13,14,15,16,17,18,19,20", h.Shown, "also when going to the first page");
		Assert.IsTrue(h.Snapshot.IsBusy);
		Assert.AreEqual(0, h.Snapshot.Offset);

		h.Reader.Waiting[0].Release();
		await first;

		Assert.AreEqual("1,2,3,4,5,6,7,8,9,10", h.Shown);
	}

	[TestMethod]
	public async Task First_goes_to_the_first_page_and_forgets_the_way_back()
	{
		using ViewerHarness h = await OpenedAsync();

		await h.Viewer.FirstAsync();

		Assert.AreEqual("0", Offsets(h.Reader), "already at the first page");

		await h.Viewer.NextAsync();
		await h.Viewer.NextAsync();
		await h.Viewer.FirstAsync();

		Assert.AreEqual(0, h.Snapshot.Offset);
		Assert.AreEqual("1,2,3,4,5,6,7,8,9,10", h.Shown);
		Assert.IsFalse(h.Snapshot.CanGoBack);

		await h.Viewer.PreviousAsync();
		await h.Viewer.NextAsync();

		Assert.AreEqual("0,10,20,0,10", Offsets(h.Reader), "nothing is left of the way that was walked: from the first page there is only forward");
		Assert.AreEqual(10, h.Snapshot.Offset);

		await h.Viewer.PreviousAsync();

		Assert.AreEqual(0, h.Snapshot.Offset, "and the way back from there is the page that was left");
	}

	[TestMethod]
	public async Task Without_a_remembered_way_back_going_back_is_by_the_page_size_and_never_before_the_first_row()
	{
		using ViewerHarness h = await OpenedAsync(rows: 20, pageSize: 5, maxRowsPerPage: 3);

		await h.Viewer.NextAsync();
		await h.Viewer.NextAsync();

		Assert.AreEqual(6, h.Snapshot.Offset);

		await h.Viewer.SetPageSizeAsync(2);

		Assert.AreEqual(6, h.Snapshot.Offset, "a page of another size starts at the same row");
		Assert.AreEqual("7,8", h.Shown);

		await h.Viewer.PreviousAsync();

		Assert.AreEqual(4, h.Snapshot.Offset, "the pages that were walked were pages of 5, so they are not the way back now");

		await h.Viewer.PreviousAsync();
		await h.Viewer.PreviousAsync();

		Assert.AreEqual(0, h.Snapshot.Offset);
		Assert.IsFalse(h.Snapshot.CanGoBack);

		await h.Viewer.SetPageSizeAsync(5);
		await h.Viewer.NextAsync();
		await h.Viewer.NextAsync();
		await h.Viewer.SetPageSizeAsync(10);

		Assert.AreEqual(6, h.Snapshot.Offset);

		await h.Viewer.PreviousAsync();

		Assert.AreEqual(0, h.Snapshot.Offset, "six rows are not a whole page of ten: back is the first row and no further");
		Assert.AreEqual("0,3,6,6,4,2,0,0,3,6,6,0", Offsets(h.Reader));
	}

	[TestMethod]
	public async Task Changing_the_page_size_drops_what_is_shown_and_reads_the_page_that_starts_at_the_same_row()
	{
		using ViewerHarness h = await OpenedAsync();

		await h.Viewer.NextAsync();

		h.Reader.Holds = static _ => true;

		Task resized = h.Viewer.SetPageSizeAsync(5);

		Assert.AreEqual(TableViewerState.Loading, h.Snapshot.State, "what is shown is not a page of the size that is wanted");
		Assert.IsNull(h.Snapshot.Page);
		Assert.IsTrue(h.Snapshot.CanGoBack, "the rows before this page are where they were");
		Assert.AreEqual(5, h.Snapshot.PageSize);
		Assert.AreEqual(10, h.Snapshot.Offset);
		Assert.AreEqual(10, h.Reader.Last.Offset);
		Assert.AreEqual(5, h.Reader.Last.PageSize);

		h.Reader.Waiting[0].Release();
		await resized;

		Assert.AreEqual("11,12,13,14,15", h.Shown);

		int calls = h.Reader.Calls.Count;
		int events = h.Events.Count;

		await h.Viewer.SetPageSizeAsync(5);

		Assert.HasCount(calls, h.Reader.Calls, "the size is the size");
		Assert.HasCount(events, h.Events);
	}

	[TestMethod]
	public async Task A_page_size_that_the_library_would_refuse_is_refused_here_and_the_limits_are_allowed()
	{
		using ViewerHarness h = await OpenedAsync();

		foreach (int size in new[] { 0, -1, 1_001, int.MaxValue, int.MinValue })
		{
			Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _ = h.Viewer.SetPageSizeAsync(size), $"size {size}");
			Assert.AreEqual(10, h.Snapshot.PageSize, "a refused size changes nothing");
		}

		Assert.HasCount(1, h.Reader.Calls);

		await h.Viewer.SetPageSizeAsync(1);

		Assert.AreEqual(1, h.Reader.Last.PageSize);
		Assert.AreEqual("1", h.Shown);

		await h.Viewer.SetPageSizeAsync(1_000);

		Assert.AreEqual(1_000, h.Reader.Last.PageSize);
		Assert.AreEqual(25, h.Snapshot.Page!.Result.Rows.Count);
	}

	[TestMethod]
	public async Task A_page_size_chosen_before_a_table_is_opened_is_used_when_it_is()
	{
		using ViewerHarness h = new();

		h.Reader.Put("public", "orders", 100);

		await h.Viewer.AttachAsync(h.Reader);
		await h.Viewer.SetPageSizeAsync(25);

		Assert.AreEqual(TableViewerState.Closed, h.Snapshot.State);
		Assert.AreEqual(25, h.Snapshot.PageSize);
		Assert.IsEmpty(h.Reader.Calls, "there is nothing to read yet");

		await h.Viewer.OpenAsync("public", "orders");

		Assert.AreEqual(25, h.Reader.Last.PageSize);
		Assert.HasCount(25, h.Snapshot.Page!.Result.Rows);
	}

	[TestMethod]
	public async Task Refreshing_reads_the_same_page_again_and_keeps_the_old_one_until_the_new_one_comes()
	{
		using ViewerHarness h = await OpenedAsync();

		await h.Viewer.NextAsync();

		h.Reader.Tables[("public", "orders")].Rows[10][1] = "changed";
		h.Reader.Holds = static _ => true;

		Task refreshing = h.Viewer.RefreshAsync();

		Assert.AreEqual("0,10,10", Offsets(h.Reader));
		Assert.AreEqual(TableViewerState.Ready, h.Snapshot.State);
		Assert.IsTrue(h.Snapshot.IsBusy);
		Assert.AreEqual("row 11", h.Snapshot.Page!.Result.Rows[0][1].Text, "the old page is on show");

		h.Reader.Waiting[0].Release();
		await refreshing;

		Assert.IsFalse(h.Snapshot.IsBusy);
		Assert.AreEqual("changed", h.Snapshot.Page!.Result.Rows[0][1].Text);
		Assert.AreEqual(10, h.Snapshot.Offset, "it is still the same page");
		Assert.IsTrue(h.Snapshot.CanGoBack, "and the way back is still there");
	}

	[TestMethod]
	public async Task Refreshing_with_no_table_open_or_no_reader_attached_does_nothing()
	{
		using ViewerHarness h = new();

		h.Reader.Put("public", "orders", 25);

		await h.Viewer.AttachAsync(h.Reader);

		int events = h.Events.Count;

		await h.Viewer.RefreshAsync();

		Assert.IsEmpty(h.Reader.Calls, "no table is open");
		Assert.HasCount(events, h.Events, "and nothing is announced");

		h.Viewer.Detach();
		await h.Viewer.OpenAsync("public", "orders");

		events = h.Events.Count;

		await h.Viewer.RefreshAsync();

		Assert.AreEqual(TableViewerState.NotConnected, h.Snapshot.State);
		Assert.IsEmpty(h.Reader.Calls, "no reader is attached");
		Assert.HasCount(events, h.Events, "and nothing is announced");
	}

	[TestMethod]
	public async Task A_failure_of_the_server_is_told_in_its_own_words_and_a_refresh_tries_again()
	{
		using ViewerHarness h = await OpenedAsync();

		h.Reader.FailWith = static _ => new PostgreSqlException(PostgreSqlFailureReason.ServerError, "permission denied for table orders", "42501");

		await h.Viewer.NextAsync();

		TableViewerSnapshot failed = h.Snapshot;

		Assert.AreEqual(TableViewerState.Failed, failed.State);
		Assert.IsNull(failed.Page, "a failure shows the failure, and not the page before it");
		Assert.IsFalse(failed.IsBusy);
		Assert.AreEqual(10, failed.Offset, "what was wanted is still wanted");
		Assert.AreEqual("The database rejected the request", failed.Failure!.Title);
		Assert.AreEqual("permission denied for table orders (SQLSTATE 42501)", failed.Failure.Message);
		Assert.IsFalse(failed.CanGoForward);
		Assert.IsTrue(failed.CanGoBack, "back is somewhere that may work");

		h.Reader.FailWith = static _ => null;

		await h.Viewer.RefreshAsync();

		Assert.AreEqual(TableViewerState.Ready, h.Snapshot.State);
		Assert.IsNull(h.Snapshot.Failure);
		Assert.AreEqual("11,12,13,14,15,16,17,18,19,20", h.Shown);
		Assert.AreEqual("0,10,10", Offsets(h.Reader));
	}

	[TestMethod]
	public async Task After_a_failure_going_back_reads_the_page_that_was_left()
	{
		using ViewerHarness h = await OpenedAsync();

		h.Reader.FailWith = static call => call.Offset is 10 ? new PostgreSqlException(PostgreSqlFailureReason.Timeout, "Timed out.") : null;

		await h.Viewer.NextAsync();

		Assert.AreEqual(TableViewerState.Failed, h.Snapshot.State);
		Assert.AreEqual("The server did not answer in time", h.Snapshot.Failure!.Title);

		await h.Viewer.PreviousAsync();

		Assert.AreEqual(TableViewerState.Ready, h.Snapshot.State);
		Assert.IsNull(h.Snapshot.Failure);
		Assert.AreEqual(0, h.Snapshot.Offset);
		Assert.AreEqual("1,2,3,4,5,6,7,8,9,10", h.Shown);
		Assert.AreEqual("0,10,0", Offsets(h.Reader));
	}

	[TestMethod]
	public async Task A_failure_that_is_not_the_servers_is_told_in_the_words_of_the_viewer_and_the_words_of_the_library_do_not_reach_the_person()
	{
		using ViewerHarness h = await OpenedAsync();

		h.Reader.FailWith = static _ => new PostgreSqlException(PostgreSqlFailureReason.ConnectionFailed, "WORDS-OF-THE-LIBRARY host=10.1.2.3");

		await h.Viewer.RefreshAsync();

		Assert.AreEqual(TableViewerState.Failed, h.Snapshot.State);
		Assert.AreEqual("The database cannot be reached", h.Snapshot.Failure!.Title);
		Assert.DoesNotContain("WORDS-OF-THE-LIBRARY", h.Snapshot.Failure.Message, StringComparison.Ordinal);
		Assert.DoesNotContain("10.1.2.3", h.Snapshot.Failure.Message, StringComparison.Ordinal);
		Assert.IsFalse(h.Logger.Entries.Any(static entry => entry.EventId is 520), "a failure of the library is not unexpected: the person was told");
	}

	[TestMethod]
	public async Task A_failure_that_nobody_expected_is_told_in_general_words_and_logged_by_its_type_and_never_by_its_text()
	{
		using ViewerHarness h = await OpenedAsync();

		h.Reader.FailWith = static _ => new InvalidOperationException("SECRET-DETAIL-4711");

		await h.Viewer.RefreshAsync();

		Assert.AreEqual(TableViewerState.Failed, h.Snapshot.State);
		Assert.AreEqual("The rows could not be read", h.Snapshot.Failure!.Title);
		Assert.DoesNotContain("SECRET-DETAIL-4711", h.Snapshot.Failure.Message, StringComparison.Ordinal);
		Assert.Contains("InvalidOperationException", h.Logger.AllText, StringComparison.Ordinal);
		Assert.DoesNotContain("SECRET-DETAIL-4711", h.Logger.AllText, StringComparison.Ordinal);

		(LogLevel Level, int EventId, string Text) entry = h.Logger.Entries.Single(static entry => entry.EventId is 520);

		Assert.AreEqual(LogLevel.Error, entry.Level);
		Assert.AreEqual("Reading a page failed with System.InvalidOperationException; the details are not logged.", entry.Text);
	}

	[TestMethod]
	public async Task A_reader_that_throws_at_once_instead_of_returning_a_task_is_a_failure_like_any_other()
	{
		using ViewerHarness h = new();

		await h.Viewer.AttachAsync(new ThrowingReader());
		await h.Viewer.OpenAsync("public", "orders");

		Assert.AreEqual(TableViewerState.Failed, h.Snapshot.State);
		Assert.AreEqual("The rows could not be read", h.Snapshot.Failure!.Title);
		Assert.IsFalse(h.Snapshot.IsBusy);
	}

	[TestMethod]
	public async Task A_table_that_is_not_there_is_missing_and_a_refresh_looks_again()
	{
		using ViewerHarness h = new();

		await h.Viewer.AttachAsync(h.Reader);
		await h.Viewer.OpenAsync("public", "gone");

		TableViewerSnapshot snapshot = h.Snapshot;

		Assert.AreEqual(TableViewerState.Missing, snapshot.State);
		Assert.IsNull(snapshot.Page);
		Assert.IsNull(snapshot.Failure, "it is not a failure: the table was dropped or renamed");
		Assert.IsFalse(snapshot.IsBusy);
		Assert.AreEqual("gone", snapshot.Relation);
		Assert.IsFalse(snapshot.CanGoForward);
		Assert.IsFalse(snapshot.CanGoBack);

		h.Reader.Put("public", "gone", 3);
		h.Reader.Holds = static _ => true;

		Task refreshing = h.Viewer.RefreshAsync();

		Assert.AreEqual(TableViewerState.Loading, h.Snapshot.State, "a table that was not there is read as if for the first time, and not shown as missing while it is looked for");
		Assert.IsTrue(h.Snapshot.IsBusy);

		h.Reader.Waiting[0].Release();
		await refreshing;

		Assert.AreEqual(TableViewerState.Ready, h.Snapshot.State);
		Assert.AreEqual("1,2,3", h.Shown);
	}

	[TestMethod]
	public async Task A_table_that_disappears_while_the_person_pages_through_it_is_missing_and_the_way_back_is_still_offered()
	{
		using ViewerHarness h = await OpenedAsync();

		_ = h.Reader.Tables.Remove(("public", "orders"));

		await h.Viewer.NextAsync();

		Assert.AreEqual(TableViewerState.Missing, h.Snapshot.State);
		Assert.AreEqual(10, h.Snapshot.Offset);
		Assert.IsTrue(h.Snapshot.CanGoBack);
		Assert.IsNull(h.Snapshot.Page);
	}

	[TestMethod]
	public async Task An_answer_to_a_page_that_is_not_wanted_any_more_is_dropped_when_it_arrives_after_the_one_that_is()
	{
		using ViewerHarness h = new();

		h.Reader.Put("public", "orders", 25);
		h.Reader.Put("sales", "invoices", 7);
		h.Reader.Holds = static _ => true;
		h.Reader.IgnoresCancellation = true;

		await h.Viewer.AttachAsync(h.Reader);

		Task first = h.Viewer.OpenAsync("public", "orders");
		PageCall stale = h.Reader.Last;
		Task second = h.Viewer.OpenAsync("sales", "invoices");
		PageCall wanted = h.Reader.Last;

		Assert.IsTrue(stale.IsCanceled, "the request that is not wanted any more is asked to stop");
		Assert.IsFalse(wanted.IsCanceled);

		wanted.Release();
		await second;

		Assert.AreEqual("1,2,3,4,5,6,7", h.Shown);

		int events = h.Events.Count;

		stale.Release();
		await first;

		Assert.AreEqual("1,2,3,4,5,6,7", h.Shown, "the answer of the table that is not open any more changes nothing");
		Assert.AreEqual("invoices", h.Snapshot.Relation);
		Assert.HasCount(events, h.Events, "and says nothing");
		Assert.Contains("result used: False", h.Logger.AllText, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task An_answer_to_a_page_that_is_not_wanted_any_more_is_dropped_when_it_arrives_before_the_one_that_is()
	{
		using ViewerHarness h = new();

		h.Reader.Put("public", "orders", 25);
		h.Reader.Put("sales", "invoices", 7);
		h.Reader.Holds = static _ => true;
		h.Reader.IgnoresCancellation = true;

		await h.Viewer.AttachAsync(h.Reader);

		Task first = h.Viewer.OpenAsync("public", "orders");
		PageCall stale = h.Reader.Last;
		Task second = h.Viewer.OpenAsync("sales", "invoices");
		PageCall wanted = h.Reader.Last;

		stale.Release();
		await first;

		Assert.AreEqual(TableViewerState.Loading, h.Snapshot.State, "the table that is open is still being read");
		Assert.IsTrue(h.Snapshot.IsBusy);
		Assert.IsNull(h.Snapshot.Page);

		wanted.Release();
		await second;

		Assert.AreEqual(TableViewerState.Ready, h.Snapshot.State);
		Assert.AreEqual("1,2,3,4,5,6,7", h.Shown);
	}

	[TestMethod]
	public async Task A_failure_of_a_request_that_is_not_wanted_any_more_is_not_shown()
	{
		using ViewerHarness h = new();

		h.Reader.Put("public", "orders", 25);
		h.Reader.Put("sales", "invoices", 7);
		h.Reader.Holds = static _ => true;
		h.Reader.IgnoresCancellation = true;

		await h.Viewer.AttachAsync(h.Reader);

		Task first = h.Viewer.OpenAsync("public", "orders");
		PageCall stale = h.Reader.Last;
		Task second = h.Viewer.OpenAsync("sales", "invoices");

		stale.Fail(new PostgreSqlException(PostgreSqlFailureReason.ServerError, "permission denied for table orders", "42501"));
		await first;

		Assert.AreEqual(TableViewerState.Loading, h.Snapshot.State);
		Assert.IsNull(h.Snapshot.Failure);

		h.Reader.Waiting.Single(static call => !call.IsCanceled).Release();
		await second;

		Assert.AreEqual(TableViewerState.Ready, h.Snapshot.State);
		Assert.AreEqual("1,2,3,4,5,6,7", h.Shown);
	}

	private static IEnumerable<(string Name, Func<ViewerHarness, Task> Act)> Takeovers
	{
		get
		{
			yield return ("previous", static h => h.Viewer.PreviousAsync());
			yield return ("first", static h => h.Viewer.FirstAsync());
			yield return ("another page size", static h => h.Viewer.SetPageSizeAsync(7));
			yield return ("refresh", static h => h.Viewer.RefreshAsync());
			yield return ("open", static h => h.Viewer.OpenAsync("public", "orders"));
			yield return ("close", static h => Run(h.Viewer.Close));
			yield return ("detach", static h => Run(h.Viewer.Detach));
			yield return ("another reader", static h => h.Viewer.AttachAsync(new FakeTableReader()));
			yield return ("dispose", static h => Run(h.Viewer.Dispose));
		}
	}

	private static Task Run(Action action)
	{
		action();

		return Task.CompletedTask;
	}

	[TestMethod]
	public async Task A_command_that_changes_what_is_wanted_stops_the_request_that_reads_what_is_not()
	{
		foreach ((string name, Func<ViewerHarness, Task> act) in Takeovers)
		{
			using ViewerHarness h = await OpenedAsync(rows: 100);

			await h.Viewer.NextAsync();

			h.Reader.Holds = static _ => true;

			Task going = h.Viewer.NextAsync();
			PageCall pending = h.Reader.Last;

			Assert.AreEqual(20, pending.Offset, name);
			Assert.IsFalse(pending.IsCanceled, name);

			Task taking = act(h);

			Assert.IsTrue(pending.IsCanceled, $"{name}: the request for the page that is not wanted any more was asked to stop");
			Assert.IsTrue(pending.IsEnded, name);
			Assert.IsLessThanOrEqualTo(1, h.Reader.Waiting.Count(static call => !call.IsCanceled), $"{name}: at most the request for what is wanted is under way");

			// What the command asked for is answered, so that nothing is left waiting.
			foreach (PageCall call in h.Reader.Waiting)
				call.Release();

			await taking;
			await going;
		}
	}

	[TestMethod]
	public async Task Detaching_forgets_the_page_and_stops_the_request_and_what_was_opened_stays()
	{
		using ViewerHarness h = await OpenedAsync();

		await h.Viewer.NextAsync();

		h.Viewer.Detach();

		TableViewerSnapshot snapshot = h.Snapshot;

		Assert.AreEqual(TableViewerState.NotConnected, snapshot.State);
		Assert.IsNull(snapshot.Page, "what was read belongs to the connection");
		Assert.AreEqual("orders", snapshot.Relation);
		Assert.AreEqual(10, snapshot.Offset);
		Assert.AreEqual(10, snapshot.PageSize);
		Assert.IsFalse(snapshot.IsBusy);
		Assert.IsFalse(snapshot.CanGoBack, "there is nothing to go back to without a connection to read it");
		Assert.IsFalse(snapshot.CanGoForward);

		await h.Viewer.PreviousAsync();
		await h.Viewer.FirstAsync();

		Assert.AreEqual(10, h.Snapshot.Offset, "and going back does not move what is wanted while there is no connection");

		int events = h.Events.Count;

		h.Viewer.Detach();

		Assert.HasCount(events, h.Events, "nothing to detach, nothing announced");
	}

	[TestMethod]
	public async Task The_next_reader_reads_the_page_that_was_open_and_the_way_back_survives_the_connection()
	{
		using ViewerHarness h = await OpenedAsync();

		await h.Viewer.NextAsync();
		await h.Viewer.NextAsync();

		h.Viewer.Detach();

		FakeTableReader second = new();

		_ = second.Put("public", "orders", 25);

		await h.Viewer.AttachAsync(second);

		Assert.AreEqual(TableViewerState.Ready, h.Snapshot.State);
		Assert.AreEqual("21,22,23,24,25", h.Shown);
		Assert.HasCount(1, second.Calls);
		Assert.AreEqual(20, second.Last.Offset);
		Assert.AreEqual(10, second.Last.PageSize);
		Assert.HasCount(3, h.Reader.Calls, "the reader that was detached is not asked again");

		await h.Viewer.PreviousAsync();

		Assert.AreEqual(10, second.Last.Offset, "back is the page that was left, also on another connection");
	}

	[TestMethod]
	public async Task Another_reader_takes_over_from_the_one_that_is_attached_and_what_the_first_still_answers_is_dropped()
	{
		using ViewerHarness h = new();

		h.Reader.Put("public", "orders", 25);
		h.Reader.Holds = static _ => true;
		h.Reader.IgnoresCancellation = true;

		await h.Viewer.AttachAsync(h.Reader);

		Task opening = h.Viewer.OpenAsync("public", "orders");
		PageCall old = h.Reader.Last;
		FakeTableReader second = new();

		_ = second.Put("public", "orders", 3);

		await h.Viewer.AttachAsync(second);

		Assert.IsTrue(old.IsCanceled);
		Assert.AreEqual("1,2,3", h.Shown);

		old.Release();
		await opening;

		Assert.AreEqual("1,2,3", h.Shown, "the answer of the old connection is not the answer of the one that is attached");
	}

	[TestMethod]
	public async Task Attaching_the_reader_that_is_attached_does_nothing()
	{
		using ViewerHarness h = await OpenedAsync();

		int events = h.Events.Count;

		await h.Viewer.AttachAsync(h.Reader);

		Assert.HasCount(1, h.Reader.Calls);
		Assert.HasCount(events, h.Events);
	}

	[TestMethod]
	public async Task Closing_the_table_stops_the_request_and_shows_nothing()
	{
		using ViewerHarness h = new();

		h.Reader.Put("public", "orders", 25);
		h.Reader.Holds = static _ => true;
		h.Reader.IgnoresCancellation = true;

		await h.Viewer.AttachAsync(h.Reader);

		Task opening = h.Viewer.OpenAsync("public", "orders");
		PageCall pending = h.Reader.Last;

		h.Viewer.Close();

		Assert.IsTrue(pending.IsCanceled);
		Assert.AreEqual(TableViewerState.Closed, h.Snapshot.State);
		Assert.AreEqual(string.Empty, h.Snapshot.Schema);
		Assert.AreEqual(string.Empty, h.Snapshot.Relation);
		Assert.AreEqual(0, h.Snapshot.Offset);
		Assert.IsFalse(h.Snapshot.IsBusy);

		int events = h.Events.Count;

		pending.Release();
		await opening;

		Assert.AreEqual(TableViewerState.Closed, h.Snapshot.State, "the answer to a table that is closed changes nothing");
		Assert.IsNull(h.Snapshot.Page);

		h.Viewer.Close();
		await h.Viewer.NextAsync();
		await h.Viewer.PreviousAsync();
		await h.Viewer.FirstAsync();
		await h.Viewer.RefreshAsync();

		Assert.HasCount(events, h.Events, "nothing is open, so nothing is asked and nothing is announced");
		Assert.HasCount(1, h.Reader.Calls);
	}

	[TestMethod]
	public async Task A_table_that_is_opened_after_another_starts_at_its_first_page_with_a_new_way_back()
	{
		using ViewerHarness h = await OpenedAsync();

		_ = h.Reader.Put("sales", "invoices", 30);

		await h.Viewer.NextAsync();
		await h.Viewer.NextAsync();
		await h.Viewer.OpenAsync("sales", "invoices");

		Assert.AreEqual(0, h.Snapshot.Offset);
		Assert.AreEqual("invoices", h.Snapshot.Relation);
		Assert.AreEqual("sales", h.Snapshot.Schema);
		Assert.AreEqual("1,2,3,4,5,6,7,8,9,10", h.Shown);
		Assert.IsFalse(h.Snapshot.CanGoBack);

		await h.Viewer.PreviousAsync();

		Assert.AreEqual("0,10,20,0", Offsets(h.Reader), "the way that was walked in the other table does not lead anywhere here");
	}

	[TestMethod]
	public async Task Opening_the_table_that_is_open_reads_it_again_from_its_first_page()
	{
		using ViewerHarness h = await OpenedAsync();

		await h.Viewer.NextAsync();
		await h.Viewer.OpenAsync("public", "orders");

		Assert.AreEqual(0, h.Snapshot.Offset);
		Assert.AreEqual("0,10,0", Offsets(h.Reader));
		Assert.AreEqual("1,2,3,4,5,6,7,8,9,10", h.Shown);
	}

	[TestMethod]
	public async Task A_page_that_was_read_through_one_reader_is_not_shown_beside_another()
	{
		using ViewerHarness h = await OpenedAsync();

		FakeTableReader second = new();

		_ = second.Put("public", "orders", 3);
		second.Holds = static _ => true;

		Task attaching = h.Viewer.AttachAsync(second);

		Assert.AreEqual(TableViewerState.Loading, h.Snapshot.State, "what the old connection read is not what the new one will say");
		Assert.IsNull(h.Snapshot.Page);
		Assert.IsTrue(h.Snapshot.IsBusy);

		second.Waiting[0].Release();
		await attaching;

		Assert.AreEqual("1,2,3", h.Shown);
	}

	[TestMethod]
	public async Task A_table_that_is_opened_shows_nothing_of_the_table_that_was_open_while_it_is_read()
	{
		using ViewerHarness h = await OpenedAsync();

		_ = h.Reader.Put("sales", "invoices", 30);
		h.Reader.Holds = static _ => true;

		Task opening = h.Viewer.OpenAsync("sales", "invoices");

		Assert.AreEqual(TableViewerState.Loading, h.Snapshot.State);
		Assert.IsNull(h.Snapshot.Page, "rows of another table are not shown under the name of this one");
		Assert.IsTrue(h.Snapshot.IsBusy);

		h.Reader.Waiting[0].Release();
		await opening;

		Assert.AreEqual("1,2,3,4,5,6,7,8,9,10", h.Shown);
	}

	[TestMethod]
	public async Task Closing_a_table_that_was_paged_through_forgets_where_it_was()
	{
		using ViewerHarness h = await OpenedAsync();

		await h.Viewer.NextAsync();
		await h.Viewer.NextAsync();

		Assert.AreEqual(20, h.Snapshot.Offset);

		h.Viewer.Close();

		Assert.AreEqual(0, h.Snapshot.Offset, "nothing is open, so there is no page to be at");
		Assert.IsFalse(h.Snapshot.CanGoBack);
	}

	[TestMethod]
	public async Task A_page_that_is_read_again_after_a_failure_is_loading_and_not_still_failed()
	{
		using ViewerHarness h = await OpenedAsync();

		h.Reader.FailWith = static _ => new PostgreSqlException(PostgreSqlFailureReason.Timeout, "Timed out.");

		await h.Viewer.NextAsync();

		Assert.AreEqual(TableViewerState.Failed, h.Snapshot.State);

		h.Reader.FailWith = static _ => null;
		h.Reader.Holds = static _ => true;

		Task retry = h.Viewer.RefreshAsync();

		Assert.AreEqual(TableViewerState.Loading, h.Snapshot.State, "the failure is not shown beside the new attempt");
		Assert.IsNull(h.Snapshot.Failure);
		Assert.IsTrue(h.Snapshot.IsBusy);

		h.Reader.Waiting[0].Release();
		await retry;

		Assert.AreEqual(TableViewerState.Ready, h.Snapshot.State);
	}

	[TestMethod]
	public async Task The_way_back_that_is_longer_than_is_kept_goes_back_exactly_as_far_as_it_is_kept_and_by_the_page_size_after_that()
	{
		// Pages of one row though five are asked for: pages that were cut short, which is what tells an exact way back from a guess.
		using ViewerHarness h = await OpenedAsync(rows: 1_200, pageSize: 5, maxRowsPerPage: 1);

		await h.Viewer.NextAsync();

		Assert.AreEqual(1, h.Snapshot.Offset);
		Assert.IsTrue(h.Snapshot.CanGoBack, "one row is something to go back to");

		for (int step = 1; step < 1_050; step++)
			await h.Viewer.NextAsync();

		Assert.AreEqual(1_050, h.Snapshot.Offset);

		for (int step = 0; step < 1_000; step++)
			await h.Viewer.PreviousAsync();

		Assert.AreEqual(50, h.Snapshot.Offset, "a thousand pages of the way back are remembered, and the oldest fifty are not");

		await h.Viewer.PreviousAsync();

		Assert.AreEqual(45, h.Snapshot.Offset, "and from there it is by the page size, which is five");
	}

	[TestMethod]
	public async Task A_reader_that_was_closed_under_a_request_that_the_viewer_stopped_is_a_stopped_request_and_not_a_failure()
	{
		using ViewerHarness h = new();

		h.Reader.Put("public", "orders", 25);
		h.Reader.Holds = static _ => true;
		h.Reader.IgnoresCancellation = true;

		await h.Viewer.AttachAsync(h.Reader);

		Task opening = h.Viewer.OpenAsync("public", "orders");
		PageCall pending = h.Reader.Last;

		h.Viewer.Close();

		pending.Fail(new ObjectDisposedException("session"));
		await opening;

		Assert.AreEqual(TableViewerState.Closed, h.Snapshot.State);
		Assert.Contains("The table viewer read a page: Canceled, result used: False", h.Logger.AllText, StringComparison.Ordinal);
		Assert.IsFalse(h.Logger.Entries.Any(static entry => entry.EventId is 520), "the session that was closed while the request was being stopped is the cause of the end, and no failure of its own");
	}

	[TestMethod]
	public async Task A_registration_of_the_reader_that_throws_when_its_request_is_stopped_does_not_take_down_the_call_that_stopped_it()
	{
		using ViewerHarness h = new();

		h.Reader.Put("public", "orders", 25);
		h.Reader.Holds = static _ => true;
		h.Reader.IgnoresCancellation = true;

		await h.Viewer.AttachAsync(h.Reader);

		Task opening = h.Viewer.OpenAsync("public", "orders");
		PageCall pending = h.Reader.Last;

		using CancellationTokenRegistration poison = pending.Token.Register(static () => throw new InvalidOperationException("SECRET-REGISTRATION-DETAIL"));

		h.Viewer.Close();

		Assert.IsTrue(pending.IsCanceled);
		Assert.AreEqual(TableViewerState.Closed, h.Snapshot.State, "the viewer goes on");
		Assert.Contains("Stopping a request failed with System.AggregateException", h.Logger.AllText, StringComparison.Ordinal);
		Assert.DoesNotContain("SECRET-REGISTRATION-DETAIL", h.Logger.AllText, StringComparison.Ordinal);

		pending.Release();
		await opening;
	}

	[TestMethod]
	public async Task A_disposed_viewer_stops_the_request_says_nothing_and_ignores_every_call()
	{
		using ViewerHarness h = new();

		h.Reader.Put("public", "orders", 25);
		h.Reader.Holds = static _ => true;
		h.Reader.IgnoresCancellation = true;

		await h.Viewer.AttachAsync(h.Reader);

		Task opening = h.Viewer.OpenAsync("public", "orders");
		PageCall pending = h.Reader.Last;
		int events = h.Events.Count;

		h.Viewer.Dispose();
		h.Viewer.Dispose();

		Assert.IsTrue(pending.IsCanceled);
		Assert.AreEqual(TableViewerState.Disposed, h.Snapshot.State);
		Assert.IsNull(h.Snapshot.Page);
		Assert.IsFalse(h.Snapshot.IsBusy);

		TableViewerSnapshot ended = h.Snapshot;

		pending.Release();
		await opening;

		FakeTableReader late = new();

		_ = late.Put("public", "orders", 3);

		await h.Viewer.AttachAsync(late);
		await h.Viewer.OpenAsync("public", "orders");
		await h.Viewer.NextAsync();
		await h.Viewer.PreviousAsync();
		await h.Viewer.FirstAsync();
		await h.Viewer.RefreshAsync();
		await h.Viewer.SetPageSizeAsync(5);
		h.Viewer.Detach();
		h.Viewer.Close();

		Assert.AreEqual(TableViewerState.Disposed, h.Snapshot.State);
		Assert.AreEqual(200, h.Snapshot.PageSize, "even the size is not changed any more");
		Assert.HasCount(events, h.Events, "nothing is announced after the end");
		Assert.HasCount(1, h.Reader.Calls);
		Assert.IsEmpty(late.Calls, "a reader that is attached to a viewer that has ended is not asked");
		Assert.AreSame(ended, h.Snapshot, "nothing at all changes after the end");
	}

	[TestMethod]
	public void Names_that_cannot_be_names_are_refused_and_nothing_changes()
	{
		using ViewerHarness h = new();

		foreach ((string schema, string relation) in new[] { (string.Empty, "orders"), ("public", string.Empty), ("pub\0lic", "orders"), ("public", "ord\0ers"), ("public", "ord\uD800ers"), ("pub\uDC00lic", "orders") })
		{
			Assert.ThrowsExactly<ArgumentException>(() => _ = h.Viewer.OpenAsync(schema, relation), $"{schema.Length}/{relation.Length}");
		}

		Assert.ThrowsExactly<ArgumentNullException>(() => _ = h.Viewer.OpenAsync(null!, "orders"));
		Assert.ThrowsExactly<ArgumentNullException>(() => _ = h.Viewer.OpenAsync("public", null!));
		Assert.ThrowsExactly<ArgumentNullException>(() => _ = h.Viewer.AttachAsync(null!));

		Assert.AreEqual(TableViewerState.Closed, h.Snapshot.State);
		Assert.IsEmpty(h.Events);
	}

	[TestMethod]
	public async Task A_name_with_quotes_spaces_and_unicode_is_a_name_like_any_other()
	{
		using ViewerHarness h = new();

		h.Reader.Put("my \"schema\"", "tab;le --x ü😀", 2);

		await h.Viewer.AttachAsync(h.Reader);
		await h.Viewer.OpenAsync("my \"schema\"", "tab;le --x ü😀");

		Assert.AreEqual(TableViewerState.Ready, h.Snapshot.State);
		Assert.AreEqual("1,2", h.Shown);
		Assert.AreEqual("my \"schema\"", h.Reader.Last.Schema, "the names go to the reader as they are: the reader makes them safe");
	}

	[TestMethod]
	public async Task Every_change_is_announced_once_and_with_a_higher_revision_than_the_one_before()
	{
		using ViewerHarness h = await OpenedAsync();

		await h.Viewer.NextAsync();
		await h.Viewer.PreviousAsync();
		await h.Viewer.SetPageSizeAsync(5);
		await h.Viewer.RefreshAsync();
		h.Viewer.Detach();
		await h.Viewer.AttachAsync(h.Reader);
		h.Viewer.Close();

		IReadOnlyList<TableViewerSnapshot> events = h.Events;

		for (int index = 1; index < events.Count; index++)
			Assert.IsGreaterThan(events[index - 1].Revision, events[index].Revision, $"event {index}");

		Assert.AreEqual(h.Snapshot.Revision, events[^1].Revision, "the last announcement is what the viewer says now");
		Assert.AreSame(events[^1], h.Snapshot);
	}

	[TestMethod]
	public async Task A_handler_that_throws_does_not_keep_the_others_from_being_told_and_is_logged_by_its_type()
	{
		using ViewerHarness h = new();

		h.Reader.Put("public", "orders", 25);

		int told = 0;

		h.Viewer.Changed += static (_, _) => throw new InvalidOperationException("SECRET-HANDLER-DETAIL");
		h.Viewer.Changed += (_, _) => told++;

		await h.Viewer.AttachAsync(h.Reader);
		await h.Viewer.OpenAsync("public", "orders");

		Assert.AreEqual(TableViewerState.Ready, h.Snapshot.State, "the viewer goes on");
		Assert.AreEqual(3, told, "attached, loading, ready");
		Assert.Contains("InvalidOperationException", h.Logger.AllText, StringComparison.Ordinal);
		Assert.DoesNotContain("SECRET-HANDLER-DETAIL", h.Logger.AllText, StringComparison.Ordinal);

		(LogLevel Level, int EventId, string Text) entry = h.Logger.Entries.First(static entry => entry.EventId is 520);

		Assert.AreEqual("A handler of the changed event failed with System.InvalidOperationException; the details are not logged.", entry.Text);
		Assert.AreEqual(LogLevel.Error, entry.Level);
	}

	[TestMethod]
	public async Task A_handler_may_ask_the_viewer_from_another_thread_while_it_is_told_of_a_change()
	{
		using ViewerHarness h = new();

		h.Reader.Put("public", "orders", 25);

		int unanswered = 0;

		h.Viewer.Changed += (_, _) =>
		{
			if (!Task.Run(() => h.Viewer.Snapshot, CancellationToken.None).Wait(TimeSpan.FromSeconds(10)))
				_ = Interlocked.Increment(ref unanswered);
		};

		await h.Viewer.AttachAsync(h.Reader);
		await h.Viewer.OpenAsync("public", "orders");
		await h.Viewer.NextAsync();
		h.Viewer.Close();

		Assert.AreEqual(0, unanswered, "the viewer is not locked while it announces, so what it announces may ask it");
	}

	[TestMethod]
	public async Task The_viewer_logs_how_a_request_ended_and_never_what_it_read()
	{
		using ViewerHarness h = await OpenedAsync();

		Assert.Contains("The table viewer read a page: Succeeded, result used: True, 10 row(s), more: True", h.Logger.AllText, StringComparison.Ordinal);
		Assert.DoesNotContain("orders", h.Logger.AllText, StringComparison.Ordinal, "no name of a table");
		Assert.DoesNotContain("public", h.Logger.AllText, StringComparison.Ordinal, "no name of a schema");
		Assert.DoesNotContain("row 3", h.Logger.AllText, StringComparison.Ordinal, "no value");

		h.Reader.FailWith = static _ => new PostgreSqlException(PostgreSqlFailureReason.Timeout, "Timed out.");

		await h.Viewer.RefreshAsync();

		Assert.Contains("The table viewer read a page: Failed, result used: True, 0 row(s), more: False", h.Logger.AllText, StringComparison.Ordinal);

		(LogLevel Level, int EventId, string Text) entry = h.Logger.Entries.First(static entry => entry.EventId is 519);

		Assert.AreEqual(LogLevel.Debug, entry.Level);
	}

	[TestMethod]
	public async Task A_request_that_was_stopped_is_logged_as_canceled_and_its_result_as_not_used()
	{
		using ViewerHarness h = new();

		h.Reader.Put("public", "orders", 25);
		h.Reader.Holds = static _ => true;

		await h.Viewer.AttachAsync(h.Reader);

		Task opening = h.Viewer.OpenAsync("public", "orders");

		h.Viewer.Close();
		await opening;

		Assert.Contains("The table viewer read a page: Canceled, result used: False", h.Logger.AllText, StringComparison.Ordinal);
		Assert.IsFalse(h.Logger.Entries.Any(static entry => entry.EventId is 520), "stopping a request is not a failure");
	}

	[TestMethod]
	public async Task A_cancellation_that_the_viewer_did_not_ask_for_is_a_failure_and_not_a_silent_end()
	{
		using ViewerHarness h = await OpenedAsync();

		h.Reader.FailWith = static _ => new OperationCanceledException("somebody else stopped it");

		await h.Viewer.RefreshAsync();

		Assert.AreEqual(TableViewerState.Failed, h.Snapshot.State, "the person is told that the rows were not read");
		Assert.AreEqual("The rows could not be read", h.Snapshot.Failure!.Title);
	}

	[TestMethod]
	public async Task A_page_size_change_while_a_request_is_under_way_stops_it_and_asks_again_with_the_new_size()
	{
		using ViewerHarness h = new();

		h.Reader.Put("public", "orders", 25);
		h.Reader.Holds = static _ => true;

		await h.Viewer.AttachAsync(h.Reader);

		Task opening = h.Viewer.OpenAsync("public", "orders");
		PageCall first = h.Reader.Last;
		Task resizing = h.Viewer.SetPageSizeAsync(3);

		Assert.IsTrue(first.IsCanceled);
		Assert.AreEqual(3, h.Reader.Last.PageSize);

		h.Reader.Last.Release();
		await resizing;
		await opening;

		Assert.AreEqual("1,2,3", h.Shown);
	}

	[TestMethod]
	public async Task A_window_may_drive_the_viewer_with_commands_it_never_awaits()
	{
		using ViewerHarness h = new();

		h.Reader.Put("public", "orders", 25);
		h.Reader.Latency = static _ => TimeSpan.FromMilliseconds(20);

		_ = h.Viewer.SetPageSizeAsync(10);
		_ = h.Viewer.AttachAsync(h.Reader);
		_ = h.Viewer.OpenAsync("public", "orders");

		await Until.Async(() => h.Snapshot.State is TableViewerState.Ready, "the first page", TestContext.CancellationToken);

		_ = h.Viewer.NextAsync();

		await Until.Async(() => h.Snapshot is { State: TableViewerState.Ready, IsBusy: false, Offset: 10 }, "the second page", TestContext.CancellationToken);

		Assert.AreEqual("11,12,13,14,15,16,17,18,19,20", h.Shown);
	}

	[TestMethod]
	public async Task The_log_says_how_long_a_request_took()
	{
		using ViewerHarness h = new();

		h.Reader.Put("public", "orders", 25);
		h.Reader.Latency = static _ => TimeSpan.FromMilliseconds(80);

		await h.Viewer.SetPageSizeAsync(10);
		await h.Viewer.AttachAsync(h.Reader);
		await h.Viewer.OpenAsync("public", "orders");

		Match match = Regex.Match(h.Logger.AllText, @"The table viewer read a page: Succeeded, result used: True, 10 row\(s\), more: True, (\d+) ms\.");

		Assert.IsTrue(match.Success, h.Logger.AllText);
		Assert.IsGreaterThan(40, long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), "the milliseconds that the reader took");
	}

	[TestMethod]
	public async Task A_request_gives_back_its_token_source_when_it_has_ended_whether_or_not_its_answer_was_used()
	{
		using ViewerHarness h = await OpenedAsync();

		Assert.Throws<ObjectDisposedException>(() => _ = h.Reader.Last.Token.WaitHandle, "a request that ended with its answer used has given its source back");

		h.Reader.Holds = static _ => true;
		h.Reader.IgnoresCancellation = true;

		Task next = h.Viewer.NextAsync();
		PageCall dropped = h.Reader.Last;
		Task again = h.Viewer.RefreshAsync();

		Assert.IsTrue(dropped.IsCanceled);
		Assert.IsFalse(dropped.IsEnded, "the reader goes on");
		_ = dropped.Token.WaitHandle;

		dropped.Release();
		h.Reader.Waiting.Single().Release();
		await Task.WhenAll(next, again);

		Assert.Throws<ObjectDisposedException>(() => _ = dropped.Token.WaitHandle, "a request whose answer was not wanted has given its source back too");
	}

	[TestMethod]
	public async Task A_viewer_that_is_disposed_while_a_call_is_stopping_a_request_announces_nothing_of_that_call()
	{
		using ViewerHarness h = new();

		h.Reader.Put("public", "orders", 25);
		h.Reader.Put("public", "invoices", 5);
		h.Reader.Holds = static _ => true;

		await h.Viewer.AttachAsync(h.Reader);

		_ = h.Viewer.OpenAsync("public", "orders");

		PageCall pending = h.Reader.Last;

		// What the reader registers on its token runs inside the call that stops the request: after the viewer let go of its lock, and before it announced what the call changed.
		using CancellationTokenRegistration registration = pending.Token.Register(h.Viewer.Dispose);

		int announced = h.Events.Count;

		_ = h.Viewer.OpenAsync("public", "invoices");

		Assert.AreEqual(TableViewerState.Disposed, h.Snapshot.State, "the registration ended the viewer");
		Assert.HasCount(announced, h.Events, "the change that the call made was not announced: nothing is announced after the end");
		Assert.IsNull(h.Snapshot.Page);

		foreach (PageCall call in h.Reader.Waiting)
			call.Release();
	}

	/// <summary>A reader that throws when it is asked, instead of returning a task that fails.</summary>
	private sealed class ThrowingReader : IDatabaseTableReader
	{
		public Task<PostgreSqlTablePage?> ReadTablePageAsync(string schema, string relation, long offset, int pageSize, CancellationToken cancellationToken = default)
			=> throw new InvalidOperationException("thrown before any task existed");
	}
}
