// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Databases.Tests;

/// <summary>What a window says when its connection is gone, and that it does not say the same thing twice.</summary>
[TestClass]
public sealed class SqlLostNoticeTests
{
	private const string Detail = "The server closed the connection: terminating connection due to administrator command";

	[TestMethod]
	public void A_loss_that_ended_no_statement_is_told_in_the_words_of_the_connection()
	{
		DatabaseFailureDescription connection = DatabaseFailureDescription.DescribeLost(Detail);

		Assert.AreEqual(connection.Message, SqlLostNotice.MessageFor(Lost(connection), null));
	}

	[TestMethod]
	public void A_statement_that_ended_with_the_loss_says_it_all_and_nothing_is_told_twice()
	{
		DatabaseFailureDescription connection = DatabaseFailureDescription.DescribeLost(Detail, transactionWasOpen: true);
		DatabaseFailureDescription failure = DatabaseFailureDescription.DescribeLostDuringStatement(Detail, transactionWasOpen: true);

		string message = SqlLostNotice.MessageFor(Lost(connection), Failed(failure));

		Assert.AreEqual(failure.Message, message);
		Assert.AreEqual(1, Occurrences(message, "Connect again to go on."));
		Assert.AreEqual(1, Occurrences(message, "transaction that was open is gone"));
		Assert.AreEqual(1, Occurrences(message, "terminating connection due to administrator command"));
		Assert.Contains("may or may not have been carried out", message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void A_statement_that_failed_for_another_reason_is_told_after_the_loss_on_a_line_of_its_own()
	{
		DatabaseFailureDescription connection = DatabaseFailureDescription.DescribeLost(Detail);
		DatabaseFailureDescription failure = new("The database rejected the statement", "relation \"x\" does not exist (SQLSTATE 42P01)");

		string message = SqlLostNotice.MessageFor(Lost(connection), Failed(failure));

		Assert.AreEqual(connection.Message + Environment.NewLine + failure.Message, message);
	}

	[TestMethod]
	public void A_failure_that_says_what_the_loss_says_is_told_once_whatever_it_is_called()
	{
		DatabaseFailureDescription connection = DatabaseFailureDescription.DescribeLost(Detail);
		DatabaseFailureDescription failure = new("The statement could not be run", connection.Message);

		Assert.AreEqual(connection.Message, SqlLostNotice.MessageFor(Lost(connection), Failed(failure)));
	}

	[TestMethod]
	public void A_statement_that_succeeded_or_was_stopped_adds_nothing()
	{
		DatabaseFailureDescription connection = DatabaseFailureDescription.DescribeLost(Detail);
		SqlWorkbenchSnapshot lost = Lost(connection);

		Assert.AreEqual(connection.Message, SqlLostNotice.MessageFor(lost, new SqlRun(2, SqlRunOutcome.Succeeded, null, null, null, TimeSpan.Zero)));
		Assert.AreEqual(connection.Message, SqlLostNotice.MessageFor(lost, new SqlRun(2, SqlRunOutcome.Canceled, null, null, null, TimeSpan.Zero)));
		Assert.AreEqual(connection.Message, SqlLostNotice.MessageFor(lost, new SqlRun(0, SqlRunOutcome.Rejected, null, null, SqlRejection.NotReady, TimeSpan.Zero)));
	}

	[TestMethod]
	public void A_loss_that_the_window_did_not_describe_has_the_words_of_the_statement_or_none()
	{
		DatabaseFailureDescription failure = DatabaseFailureDescription.DescribeLostDuringStatement(Detail);

		Assert.AreEqual(failure.Message, SqlLostNotice.MessageFor(Lost(null), Failed(failure)));
		Assert.AreEqual(string.Empty, SqlLostNotice.MessageFor(Lost(null), null));
	}

	[TestMethod]
	public void A_description_of_the_loss_without_words_gives_way_to_the_statement()
	{
		DatabaseFailureDescription failure = new("The database rejected the statement", "Something.");

		Assert.AreEqual("Something.", SqlLostNotice.MessageFor(Lost(new DatabaseFailureDescription("The connection was lost", string.Empty)), Failed(failure)));
	}

	[TestMethod]
	public void A_notice_needs_the_window_it_is_for()
		=> Assert.Throws<ArgumentNullException>(() => SqlLostNotice.MessageFor(null!, null));

	private static SqlWorkbenchSnapshot Lost(DatabaseFailureDescription? connection)
		=> new(7, SqlWorkbenchState.Lost, null, null, false, connection, null);

	private static SqlRun Failed(DatabaseFailureDescription failure)
		=> new(3, SqlRunOutcome.Failed, null, failure, null, TimeSpan.FromMilliseconds(5));

	private static int Occurrences(string text, string part)
		=> text.Split(part, StringSplitOptions.None).Length - 1;
}
