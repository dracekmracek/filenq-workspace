// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.Remote;
using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases.Tests;

/// <summary>What a person is told about a database that cannot be connected, and about a statement that failed.</summary>
[TestClass]
public sealed class DatabaseFailureDescriptionTests
{
	private const string ServerEndedIt = "The server closed the connection: terminating connection due to administrator command";

	private static readonly HostEndpoint Jump = new("jump.example.test", 22);

	[TestMethod]
	public void Every_way_to_fail_to_connect_has_a_title_of_its_own_and_says_what_the_failure_says()
	{
		string[] titles = [];

		foreach (DatabaseFailureReason reason in Enum.GetValues<DatabaseFailureReason>().Where(static reason => reason is not DatabaseFailureReason.TunnelFailed))
		{
			DatabaseFailureDescription description = DatabaseFailureDescription.Describe(new DatabaseConnectionException(reason, "The details of this failure."));

			Assert.IsFalse(string.IsNullOrWhiteSpace(description.Title), reason.ToString());
			Assert.AreEqual("The details of this failure.", description.Message, reason.ToString());
			Assert.IsNull(description.Tunnel, reason.ToString());

			titles = [.. titles, description.Title];
		}

		CollectionAssert.AllItemsAreUnique(titles, "two different problems must not be given the same title");
	}

	[TestMethod]
	public void A_failure_of_the_ssh_connection_is_told_in_the_words_of_every_connection_through_a_server_and_keeps_the_keys()
	{
		HostPublicKey key = new(Convert.FromBase64String("AAAAC3NzaC1lZDI1NTE5AAAAIAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8g"));
		HostKeyVerdict verdict = new(HostKeyTrust.KeyChanged, key, []);
		RemoteConnectionException inner = new(RemoteConnectionFailure.HostKeyChanged, "The key of the server has changed.", Jump, verdict);
		DatabaseConnectionException failure = new(DatabaseFailureReason.TunnelFailed, inner.Message, innerException: inner);

		DatabaseFailureDescription description = DatabaseFailureDescription.Describe(failure);
		RemoteFailureDescription expected = RemoteFailureDescription.DescribeTunnel(inner);

		Assert.AreEqual(expected.Title, description.Title);
		Assert.AreEqual(expected.Message, description.Message);
		Assert.AreEqual(expected, description.Tunnel);
		Assert.AreEqual("The key of the server has changed", description.Title);
		Assert.AreEqual(Jump, description.Tunnel?.Endpoint);
	}

	[TestMethod]
	public void A_server_that_was_not_trusted_is_asked_about_again_by_connecting_again()
	{
		RemoteConnectionException inner = new(RemoteConnectionFailure.HostKeyDeclined, "The key was not trusted.", Jump);
		DatabaseConnectionException failure = new(DatabaseFailureReason.TunnelFailed, inner.Message, innerException: inner);

		DatabaseFailureDescription description = DatabaseFailureDescription.Describe(failure);

		Assert.Contains("Connect again to be asked once more", description.Message, StringComparison.Ordinal);
		Assert.DoesNotContain("folder", description.Message, StringComparison.OrdinalIgnoreCase);
	}

	[TestMethod]
	public void A_tunnel_failure_that_has_lost_its_cause_is_still_a_failure_with_a_title_and_a_message()
	{
		DatabaseFailureDescription description = DatabaseFailureDescription.Describe(new DatabaseConnectionException(DatabaseFailureReason.TunnelFailed, "Through the server."));

		Assert.AreEqual("The connection through the server could not be set up", description.Title);
		Assert.AreEqual("Through the server.", description.Message);
		Assert.IsNull(description.Tunnel);
	}

	[TestMethod]
	public void A_failure_that_is_not_the_databases_own_is_not_explained_with_its_own_words()
	{
		DatabaseFailureDescription description = DatabaseFailureDescription.Describe(new InvalidOperationException("secret internal state /home/user/.pgpass hunter2"));

		Assert.DoesNotContain("secret", description.Message, StringComparison.Ordinal);
		Assert.DoesNotContain("hunter2", description.Message, StringComparison.Ordinal);
		Assert.AreEqual("The database cannot be connected", description.Title);
		Assert.Throws<ArgumentNullException>(() => DatabaseFailureDescription.Describe(null!));
	}

	[TestMethod]
	public void A_statement_that_the_server_rejected_is_the_servers_own_text_with_its_state()
	{
		PostgreSqlException failure = new(PostgreSqlFailureReason.ServerError, "syntax error at or near \"selct\"", "42601");

		DatabaseFailureDescription description = DatabaseFailureDescription.DescribeStatement(failure);

		Assert.AreEqual("The database rejected the statement", description.Title);
		Assert.AreEqual("syntax error at or near \"selct\" (SQLSTATE 42601)", description.Message);
	}

	[TestMethod]
	public void A_rejection_without_a_state_is_the_servers_text_alone()
	{
		DatabaseFailureDescription description = DatabaseFailureDescription.DescribeStatement(new PostgreSqlException(PostgreSqlFailureReason.ServerError, "something was wrong"));

		Assert.AreEqual("something was wrong", description.Message);
	}

	[TestMethod]
	public void A_statement_that_took_too_long_says_it_was_stopped_and_not_what_the_server_answered()
	{
		DatabaseFailureDescription description = DatabaseFailureDescription.DescribeStatement(new PostgreSqlException(PostgreSqlFailureReason.Timeout, "Timeout during reading attempt of /home/user/.pgpass"));

		Assert.AreEqual("The statement took too long", description.Title);
		Assert.Contains("was stopped", description.Message, StringComparison.Ordinal);
		Assert.DoesNotContain(".pgpass", description.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void A_connection_that_was_lost_says_that_a_statement_may_or_may_not_have_been_carried_out()
	{
		DatabaseFailureDescription description = DatabaseFailureDescription.DescribeStatement(new PostgreSqlException(PostgreSqlFailureReason.ConnectionFailed, "Exception while reading from stream: password=hunter2"));

		Assert.AreEqual("The connection to the database was lost", description.Title);
		Assert.Contains("may or may not have been carried out", description.Message, StringComparison.Ordinal);
		Assert.DoesNotContain("hunter2", description.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void A_login_or_a_certificate_that_the_server_refuses_when_a_connection_is_opened_again_is_told_as_that_and_asks_to_connect_again()
	{
		DatabaseFailureDescription login = DatabaseFailureDescription.DescribeStatement(new PostgreSqlException(PostgreSqlFailureReason.AuthenticationFailed, "password authentication failed for user app"));
		DatabaseFailureDescription certificate = DatabaseFailureDescription.DescribeStatement(new PostgreSqlException(PostgreSqlFailureReason.TlsVerificationFailed, "the remote certificate is invalid"));

		Assert.AreEqual("The server refused the login", login.Title);
		Assert.Contains("Connect again", login.Message, StringComparison.Ordinal);
		Assert.AreEqual("The server could not prove who it is", certificate.Title);
		Assert.Contains("Nothing was sent", certificate.Message, StringComparison.Ordinal);
		Assert.Contains("Connect again", certificate.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void Every_failure_of_the_postgresql_library_has_words_for_a_statement_and_none_repeats_the_libraries_message_but_the_servers_own()
	{
		// A lost connection carries what the server said when it ended it, as a server error does; that description is tested on its own in SqlWorkbenchTransactionTests.
		foreach (PostgreSqlFailureReason reason in Enum.GetValues<PostgreSqlFailureReason>().Where(static reason => reason is not (PostgreSqlFailureReason.ServerError or PostgreSqlFailureReason.ConnectionLost)))
		{
			DatabaseFailureDescription description = DatabaseFailureDescription.DescribeStatement(new PostgreSqlException(reason, "WORDS-OF-THE-LIBRARY"));

			Assert.IsFalse(string.IsNullOrWhiteSpace(description.Title), reason.ToString());
			Assert.DoesNotContain("WORDS-OF-THE-LIBRARY", description.Message, StringComparison.Ordinal, reason.ToString());
		}
	}

	[TestMethod]
	public void A_statement_failure_that_is_not_the_librarys_own_is_not_explained_with_its_own_words()
	{
		DatabaseFailureDescription description = DatabaseFailureDescription.DescribeStatement(new InvalidOperationException("secret internal state"));

		Assert.DoesNotContain("secret", description.Message, StringComparison.Ordinal);
		Assert.AreEqual("The statement could not be run", description.Title);
		Assert.Throws<ArgumentNullException>(() => DatabaseFailureDescription.DescribeStatement(null!));
	}

	[TestMethod]
	public void A_connection_that_was_lost_says_what_the_connection_said_and_that_connecting_again_is_the_way_on()
	{
		DatabaseFailureDescription description = DatabaseFailureDescription.DescribeLost("The SSH connection to jump.example.test was lost.");

		Assert.AreEqual("The connection was lost", description.Title);
		Assert.AreEqual("The SSH connection to jump.example.test was lost. Connect again to go on.", description.Message);
		Assert.IsNull(description.Tunnel);
	}

	[TestMethod]
	public void A_connection_that_was_lost_while_a_statement_ran_says_in_addition_that_the_statement_may_or_may_not_have_been_carried_out_and_what_to_do_about_it()
	{
		DatabaseFailureDescription description = DatabaseFailureDescription.DescribeLostDuringStatement("The SSH connection to jump.example.test was lost.");

		Assert.AreEqual("The connection was lost", description.Title);
		Assert.AreEqual(
			"The SSH connection to jump.example.test was lost. The statement may or may not have been carried out. Before it is run again, look at the data if it changes any. Connect again to go on.",
			description.Message);
		Assert.IsNull(description.Tunnel);
	}

	[TestMethod]
	public void The_descriptions_of_a_loss_tell_of_a_transaction_only_when_one_was_open()
	{
		Assert.DoesNotContain("transaction", DatabaseFailureDescription.DescribeLost("Gone.").Message, StringComparison.OrdinalIgnoreCase);
		Assert.Contains("transaction that was open is gone", DatabaseFailureDescription.DescribeLost("Gone.", transactionWasOpen: true).Message, StringComparison.Ordinal);
		Assert.DoesNotContain("transaction", DatabaseFailureDescription.DescribeLostDuringStatement("Gone.").Message, StringComparison.OrdinalIgnoreCase);
		Assert.Contains("transaction that was open is gone", DatabaseFailureDescription.DescribeLostDuringStatement("Gone.", transactionWasOpen: true).Message, StringComparison.Ordinal);
		Assert.EndsWith("Connect again to go on.", DatabaseFailureDescription.DescribeLost("Gone.", transactionWasOpen: true).Message, StringComparison.Ordinal);
		Assert.EndsWith("Connect again to go on.", DatabaseFailureDescription.DescribeLostDuringStatement("Gone.", transactionWasOpen: true).Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void A_lost_session_is_described_as_a_lost_connection_during_a_statement_with_what_the_server_said()
	{
		DatabaseFailureDescription described = DatabaseFailureDescription.DescribeStatement(new PostgreSqlException(PostgreSqlFailureReason.ConnectionLost, ServerEndedIt, "57P01"));

		Assert.AreEqual(DatabaseFailureDescription.DescribeLostDuringStatement(ServerEndedIt), described);
		Assert.Contains("administrator command", described.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void The_descriptions_of_a_lost_connection_need_what_the_connection_said()
	{
		Assert.Throws<ArgumentNullException>(() => DatabaseFailureDescription.DescribeLost(null!));
		Assert.Throws<ArgumentNullException>(() => DatabaseFailureDescription.DescribeLostDuringStatement(null!));
	}

	[TestMethod]
	public void A_connection_failure_gives_the_state_the_server_reported_and_the_reason()
	{
		DatabaseConnectionException failure = new(DatabaseFailureReason.ServerError, "database \"x\" does not exist", "3D000");

		Assert.AreEqual(DatabaseFailureReason.ServerError, failure.Reason);
		Assert.AreEqual("3D000", failure.SqlState);
		Assert.IsNull(failure.TunnelFailure);
		Assert.AreEqual("The database server reported an error", DatabaseFailureDescription.Describe(failure).Title);
	}

	[TestMethod]
	public void A_catalog_request_that_the_server_rejected_is_the_servers_own_text_with_its_state()
	{
		DatabaseFailureDescription withState = DatabaseFailureDescription.DescribeCatalog(new PostgreSqlException(PostgreSqlFailureReason.ServerError, "permission denied for schema sales", "42501"));
		DatabaseFailureDescription withoutState = DatabaseFailureDescription.DescribeCatalog(new PostgreSqlException(PostgreSqlFailureReason.ServerError, "something was wrong"));
		DatabaseFailureDescription emptyState = DatabaseFailureDescription.DescribeCatalog(new PostgreSqlException(PostgreSqlFailureReason.ServerError, "something else was wrong", string.Empty));

		Assert.AreEqual("The database rejected the request", withState.Title);
		Assert.AreEqual("permission denied for schema sales (SQLSTATE 42501)", withState.Message);
		Assert.AreEqual("The database rejected the request", withoutState.Title);
		Assert.AreEqual("something was wrong", withoutState.Message);
		Assert.AreEqual("something else was wrong", emptyState.Message, "an empty state is no state");
		Assert.IsNull(withState.Tunnel);
	}

	[TestMethod]
	public void A_catalog_request_that_took_too_long_says_it_was_stopped_and_not_what_the_server_answered()
	{
		DatabaseFailureDescription description = DatabaseFailureDescription.DescribeCatalog(new PostgreSqlException(PostgreSqlFailureReason.Timeout, "Timeout during reading attempt of /home/user/.pgpass"));

		Assert.AreEqual("The server did not answer in time", description.Title);
		Assert.AreEqual("The server did not finish within the time limit, and the request was stopped. Try again when the server is less busy.", description.Message);
		Assert.DoesNotContain(".pgpass", description.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void A_login_or_a_certificate_that_the_server_refuses_for_a_catalog_request_is_told_as_that_and_asks_to_connect_again()
	{
		DatabaseFailureDescription login = DatabaseFailureDescription.DescribeCatalog(new PostgreSqlException(PostgreSqlFailureReason.AuthenticationFailed, "password authentication failed for user app"));
		DatabaseFailureDescription certificate = DatabaseFailureDescription.DescribeCatalog(new PostgreSqlException(PostgreSqlFailureReason.TlsVerificationFailed, "the remote certificate is invalid"));

		Assert.AreEqual("The server refused the login", login.Title);
		Assert.Contains("Connect again", login.Message, StringComparison.Ordinal);
		Assert.DoesNotContain("user app", login.Message, StringComparison.Ordinal);
		Assert.AreEqual("The server could not prove who it is", certificate.Title);
		Assert.Contains("Nothing was sent", certificate.Message, StringComparison.Ordinal);
		Assert.Contains("Connect again", certificate.Message, StringComparison.Ordinal);
		Assert.DoesNotContain("remote certificate", certificate.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void A_catalog_request_that_could_not_reach_the_server_is_told_in_the_words_of_this_layer()
	{
		DatabaseFailureDescription description = DatabaseFailureDescription.DescribeCatalog(new PostgreSqlException(PostgreSqlFailureReason.ConnectionFailed, "Exception while reading from stream: password=hunter2"));

		Assert.AreEqual("The database cannot be reached", description.Title);
		Assert.AreEqual("The connection to the database failed or was closed by the other side. Try again; if it keeps happening, the administrator of the server can tell why.", description.Message);
		Assert.DoesNotContain("hunter2", description.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void Every_failure_of_the_postgresql_library_has_words_for_a_catalog_request_and_none_repeats_the_libraries_message_but_the_servers_own()
	{
		foreach (PostgreSqlFailureReason reason in Enum.GetValues<PostgreSqlFailureReason>().Where(static reason => reason is not PostgreSqlFailureReason.ServerError))
		{
			DatabaseFailureDescription description = DatabaseFailureDescription.DescribeCatalog(new PostgreSqlException(reason, "WORDS-OF-THE-LIBRARY"));

			Assert.IsFalse(string.IsNullOrWhiteSpace(description.Title), reason.ToString());
			Assert.IsFalse(string.IsNullOrWhiteSpace(description.Message), reason.ToString());
			Assert.DoesNotContain("WORDS-OF-THE-LIBRARY", description.Message, StringComparison.Ordinal, reason.ToString());
			Assert.DoesNotContain("carried out", description.Message, StringComparison.Ordinal, "a request that only reads never changed anything, so it never says that something may have been done");
		}
	}

	[TestMethod]
	public void A_catalog_failure_that_is_not_the_libraries_is_told_in_general_terms()
	{
		DatabaseFailureDescription description = DatabaseFailureDescription.DescribeCatalog(new InvalidOperationException("internal state: password=hunter2"));

		Assert.AreEqual("The objects could not be read", description.Title);
		Assert.AreEqual("Something went wrong while the objects of the database were read. Try again; if it happens again, the log tells what it was.", description.Message);
		Assert.DoesNotContain("hunter2", description.Message, StringComparison.Ordinal);
		Assert.DoesNotContain("internal state", description.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void The_description_of_a_catalog_failure_needs_the_failure()
		=> Assert.ThrowsExactly<ArgumentNullException>(() => DatabaseFailureDescription.DescribeCatalog(null!));

	[TestMethod]
	public void A_page_that_the_server_rejected_is_the_servers_own_text_with_its_state()
	{
		DatabaseFailureDescription description = DatabaseFailureDescription.DescribeTablePage(new PostgreSqlException(PostgreSqlFailureReason.ServerError, "permission denied for table orders", "42501"));

		Assert.AreEqual("The database rejected the request", description.Title);
		Assert.AreEqual("permission denied for table orders (SQLSTATE 42501)", description.Message);
	}

	[TestMethod]
	public void A_state_of_any_length_is_shown_with_a_page_that_the_server_rejected_and_no_state_is_not_shown()
	{
		Assert.AreEqual("refused (SQLSTATE X)", DatabaseFailureDescription.DescribeTablePage(new PostgreSqlException(PostgreSqlFailureReason.ServerError, "refused", "X")).Message);
		Assert.AreEqual("refused", DatabaseFailureDescription.DescribeTablePage(new PostgreSqlException(PostgreSqlFailureReason.ServerError, "refused", string.Empty)).Message, "an empty state is no state");
		Assert.AreEqual("refused", DatabaseFailureDescription.DescribeTablePage(new PostgreSqlException(PostgreSqlFailureReason.ServerError, "refused")).Message);
	}

	[TestMethod]
	public void Every_failure_of_the_postgresql_library_has_its_words_for_a_page_and_none_repeats_the_libraries_message_but_the_servers_own()
	{
		(PostgreSqlFailureReason Reason, string Title)[] expected =
		[
			(PostgreSqlFailureReason.ServerError, "The database rejected the request"),
			(PostgreSqlFailureReason.Timeout, "The server did not answer in time"),
			(PostgreSqlFailureReason.AuthenticationFailed, "The server refused the login"),
			(PostgreSqlFailureReason.TlsVerificationFailed, "The server could not prove who it is"),
			(PostgreSqlFailureReason.ConnectionFailed, "The database cannot be reached"),
			(PostgreSqlFailureReason.ConnectionLost, "The rows could not be read"),
		];

		Assert.HasCount(Enum.GetValues<PostgreSqlFailureReason>().Length, expected, "a reason that was added needs its words here");

		foreach ((PostgreSqlFailureReason reason, string title) in expected)
		{
			DatabaseFailureDescription description = DatabaseFailureDescription.DescribeTablePage(new PostgreSqlException(reason, "WORDS-OF-THE-LIBRARY"));

			Assert.AreEqual(title, description.Title, reason.ToString());
			Assert.IsFalse(string.IsNullOrWhiteSpace(description.Message), reason.ToString());
			Assert.AreEqual(reason is PostgreSqlFailureReason.ServerError, description.Message.Contains("WORDS-OF-THE-LIBRARY", StringComparison.Ordinal), reason.ToString());
			Assert.DoesNotContain("carried out", description.Message, StringComparison.Ordinal, "a request that only reads never changed anything, so it never says that something may have been done");
		}
	}

	[TestMethod]
	public void A_page_failure_that_is_not_the_libraries_is_told_in_general_terms()
	{
		DatabaseFailureDescription description = DatabaseFailureDescription.DescribeTablePage(new InvalidOperationException("internal state: password=hunter2"));

		Assert.AreEqual("The rows could not be read", description.Title);
		Assert.AreEqual("Something went wrong while the rows of the table were read. Try again; if it happens again, the log tells what it was.", description.Message);
		Assert.DoesNotContain("hunter2", description.Message, StringComparison.Ordinal);
		Assert.DoesNotContain("internal state", description.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void The_description_of_a_page_failure_needs_the_failure()
		=> Assert.ThrowsExactly<ArgumentNullException>(() => DatabaseFailureDescription.DescribeTablePage(null!));
}
