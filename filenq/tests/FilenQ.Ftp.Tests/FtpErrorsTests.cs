// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net.Sockets;
using System.Security.Authentication;
using FluentFTP;
using FluentFTP.Exceptions;

namespace FilenQ.Ftp.Tests;

[TestClass]
public sealed class FtpErrorsTests
{
	private const string Endpoint = "ftp.test.local:21";

	[TestMethod]
	public void Control_characters_and_runs_of_white_space_are_taken_out_of_what_a_server_says()
	{
		Assert.AreEqual("No such file or directory.", FtpErrors.CleanServerMessage("  No\tsuch \r\n file   or\u0000 directory.  "));

		// Without its escape character what is left of an escape sequence is text, which a terminal that shows it does not act on.
		string escaped = FtpErrors.CleanServerMessage("a\u001b[31m b")!;

		Assert.AreEqual("a [31m b", escaped);
		Assert.DoesNotContain('\u001b', escaped);
	}

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow("   ")]
	[DataRow("\r\n\t")]
	public void Nothing_to_say_is_null(string? text)
		=> Assert.IsNull(FtpErrors.CleanServerMessage(text));

	[TestMethod]
	public void What_a_server_says_is_cut_short()
	{
		string cleaned = FtpErrors.CleanServerMessage(new string('x', 10_000))!;

		Assert.AreEqual(FtpOperationException.MaxServerMessageLength, cleaned.Length);
	}

	[TestMethod]
	[DataRow(421, FtpFailureReason.ServiceUnavailable)]
	[DataRow(530, FtpFailureReason.LoginFailed)]
	[DataRow(532, FtpFailureReason.LoginFailed)]
	[DataRow(534, FtpFailureReason.EncryptionNotAvailable)]
	[DataRow(535, FtpFailureReason.EncryptionNotAvailable)]
	[DataRow(536, FtpFailureReason.EncryptionNotAvailable)]
	[DataRow(500, FtpFailureReason.Unsupported)]
	[DataRow(502, FtpFailureReason.Unsupported)]
	[DataRow(504, FtpFailureReason.Unsupported)]
	[DataRow(550, FtpFailureReason.PermissionDenied)]
	[DataRow(553, FtpFailureReason.PermissionDenied)]
	[DataRow(450, FtpFailureReason.Failure)]
	[DataRow(451, FtpFailureReason.Failure)]
	[DataRow(501, FtpFailureReason.Failure)]
	[DataRow(552, FtpFailureReason.InsufficientStorage)]
	[DataRow(452, FtpFailureReason.InsufficientStorage)]
	[DataRow(0, FtpFailureReason.Failure)]
	public void A_reply_code_says_what_it_can(int code, FtpFailureReason expected)
		=> Assert.AreEqual(expected, FtpErrors.ReasonOf(code));

	[TestMethod]
	public void Reply_codes_are_read_as_numbers_or_not_at_all()
	{
		Assert.AreEqual(550, FtpErrors.ParseCode("550"));
		Assert.AreEqual(0, FtpErrors.ParseCode(null));
		Assert.AreEqual(0, FtpErrors.ParseCode(""));
		Assert.AreEqual(0, FtpErrors.ParseCode("5x0"));
		Assert.AreEqual(0, FtpErrors.ParseCode("-550"));
	}

	[TestMethod]
	public void A_command_failure_carries_the_code_and_the_words_of_the_server_but_the_message_has_neither_the_path_nor_the_words()
	{
		FtpCommandException failure = new("550", "Message: /home/secret/payroll.xlsx: Permission denied");

		FtpOperationException translated = FtpErrors.FromException(failure, Endpoint, "/home/secret/payroll.xlsx");

		Assert.AreEqual(FtpFailureReason.PermissionDenied, translated.Reason);
		Assert.AreEqual(550, translated.ReplyCode);
		Assert.AreEqual("/home/secret/payroll.xlsx", translated.Path);
		StringAssert.Contains(translated.ServerMessage, "Permission denied");
		Assert.DoesNotContain("payroll", translated.Message, StringComparison.Ordinal, "A message is safe to log: it names the server, never a path or what the server wrote.");
		Assert.DoesNotContain("Permission denied", translated.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void A_reply_becomes_a_failure_with_the_reason_that_the_caller_knows_better()
	{
		FtpReply reply = new() { Code = "550", Message = "No such file or directory." };

		FtpOperationException translated = FtpErrors.FromReply(reply, Endpoint, "/a", FtpFailureReason.NotFound);

		Assert.AreEqual(FtpFailureReason.NotFound, translated.Reason);
		Assert.AreEqual(550, translated.ReplyCode);
		Assert.AreEqual("No such file or directory.", translated.ServerMessage);
		Assert.AreEqual("/a", translated.Path);
	}

	[TestMethod]
	public void A_reply_without_a_better_reason_is_read_by_its_code()
	{
		FtpOperationException translated = FtpErrors.FromReply(new FtpReply { Code = "421", Message = "Too many users." }, Endpoint, null);

		Assert.AreEqual(FtpFailureReason.ServiceUnavailable, translated.Reason);
		Assert.IsNull(translated.Path);
		Assert.Contains(Endpoint, translated.Message, StringComparison.Ordinal);
		Assert.DoesNotContain("Too many users", translated.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void A_wrong_password_is_a_failed_login()
	{
		FtpAuthenticationException failure = new(new FtpReply { Code = "530", Message = "Authentication failed." });

		FtpOperationException translated = FtpErrors.FromException(failure, Endpoint, null);

		Assert.AreEqual(FtpFailureReason.LoginFailed, translated.Reason);
		Assert.AreEqual(530, translated.ReplyCode);
	}

	[TestMethod]
	public void A_server_without_the_encryption_is_not_a_connection_problem()
		=> Assert.AreEqual(FtpFailureReason.EncryptionNotAvailable, FtpErrors.FromException(new FtpSecurityNotAvailableException("AUTH TLS refused"), Endpoint, null).Reason);

	[TestMethod]
	public void Things_that_end_a_conversation_are_a_lost_connection()
	{
		foreach (Exception failure in new Exception[]
		{
			new IOException("broken pipe"),
			new SocketException((int)SocketError.ConnectionReset),
			new ObjectDisposedException("socket"),
			new InvalidOperationException("not connected"),
#pragma warning disable CA2201 // The client library lets this type out of a connection that is gone, and the translation of it is what is tested.
			new NullReferenceException(),
#pragma warning restore CA2201
			new AuthenticationException("The decryption operation failed."),
		})
			Assert.AreEqual(FtpFailureReason.ConnectionLost, FtpErrors.FromException(failure, Endpoint, null).Reason, failure.GetType().Name);
	}

	[TestMethod]
	public void A_missing_object_is_not_found_and_whatever_else_the_library_wrote_into_it_does_not_change_that()
	{
		FtpMissingObjectException alone = new("The object does not exist.", null!, "/a", FtpObjectType.File);
		FtpMissingObjectException withCause = new("The object does not exist.", new IOException("reset"), "/a", FtpObjectType.File);

		FtpOperationException translated = FtpErrors.FromException(alone, Endpoint, "/a");

		Assert.AreEqual(FtpFailureReason.NotFound, translated.Reason);
		Assert.IsNull(translated.ReplyCode);
		Assert.IsNull(translated.ServerMessage);
		Assert.AreEqual(FtpFailureReason.NotFound, FtpErrors.FromException(withCause, Endpoint, "/a").Reason);
	}

	[TestMethod]
	public void The_words_of_a_command_failure_are_what_follows_the_marker_of_the_library()
	{
		FtpOperationException translated = FtpErrors.FromException(new FtpCommandException("550", "No such file or directory."), Endpoint, "/a");

		Assert.AreEqual(550, translated.ReplyCode);
		Assert.AreEqual("No such file or directory.", translated.ServerMessage);

		// Not a message the library makes, but the way to say that the cut is at the marker and not after the first character.
		Assert.AreEqual("Permission denied", FtpErrors.FromException(new WordedCommandException("Message: Permission denied"), Endpoint, null).ServerMessage);
		Assert.AreEqual("Permission denied", FtpErrors.FromException(new WordedCommandException("Permission denied"), Endpoint, null).ServerMessage, "A message without the marker is the words as they are.");
	}

	[TestMethod]
	public void A_code_that_is_no_number_is_no_code_and_a_number_is_in_the_message_that_is_safe_to_log()
	{
		FtpOperationException unnumbered = FtpErrors.FromCode(0, "Something", Endpoint, null);

		Assert.IsNull(unnumbered.ReplyCode);
		Assert.AreEqual("Something", unnumbered.ServerMessage);
		Assert.AreEqual($"FTP server {Endpoint} reported a failure.", unnumbered.Message);
		Assert.IsNull(FtpErrors.FromReply(new FtpReply { Code = "n/a", Message = "x" }, Endpoint, null).ReplyCode);

		FtpOperationException numbered = FtpErrors.FromCode(451, "Local error.", Endpoint, null);

		Assert.AreEqual(451, numbered.ReplyCode);
		Assert.AreEqual($"FTP server {Endpoint} reported a failure (451).", numbered.Message);
	}

	private sealed class WordedCommandException(string words) : FtpCommandException("550", "unused")
	{
		public override string Message { get; } = words;
	}

	[TestMethod]
	public void A_timeout_is_a_timeout()
		=> Assert.AreEqual(FtpFailureReason.OperationTimedOut, FtpErrors.FromException(new TimeoutException(), Endpoint, null).Reason);

	[TestMethod]
	public void What_the_library_wraps_is_judged_by_its_cause()
	{
		FtpException wrapped = new("Error while downloading the file", new IOException("reset"));

		Assert.AreEqual(FtpFailureReason.ConnectionLost, FtpErrors.FromException(wrapped, Endpoint, "/a").Reason);
		Assert.AreEqual(FtpFailureReason.OperationTimedOut, FtpErrors.FromException(new FtpException("x", new TimeoutException()), Endpoint, null).Reason);
		Assert.AreEqual(FtpFailureReason.Failure, FtpErrors.FromException(new FtpException("something else"), Endpoint, null).Reason);
	}

	[TestMethod]
	public void A_failure_that_says_nothing_is_the_loss_of_the_connection_when_the_library_has_none()
	{
		// What the library throws for every request once its own keep-alive has found the server gone and disconnected: no cause, no code, a text about a reconnect that the configuration forbids.
		FtpException plain = new("A Reconnect needed but forbidden by the client config (\"SelfConnectMode\")");

		FtpOperationException lost = FtpErrors.FromException(plain, Endpoint, "/a", libraryConnected: false);

		Assert.AreEqual(FtpFailureReason.ConnectionLost, lost.Reason);
		Assert.AreSame(plain, lost.InnerException);
		Assert.AreEqual(FtpFailureReason.Failure, FtpErrors.FromException(plain, Endpoint, "/a", libraryConnected: true).Reason, "A failure of a library that has its connection is no loss of it.");
		Assert.AreEqual(FtpFailureReason.ConnectionLost, FtpErrors.FromException(new FtpException("Error while listing", new ArgumentException("x")), Endpoint, null, libraryConnected: false).Reason, "A wrapper is judged by its cause, which says nothing either.");
		Assert.AreEqual(FtpFailureReason.ConnectionLost, FtpErrors.FromException(new ArgumentException("x"), Endpoint, null, libraryConnected: false).Reason);
		Assert.AreEqual(FtpFailureReason.Failure, FtpErrors.FromException(new ArgumentException("x"), Endpoint, null, libraryConnected: true).Reason);
	}

	[TestMethod]
	public void What_the_server_or_the_library_says_clearly_does_not_depend_on_the_state_of_the_connection()
	{
		Assert.AreEqual(FtpFailureReason.PermissionDenied, FtpErrors.FromException(new FtpCommandException("550", "Denied."), Endpoint, "/a", libraryConnected: false).Reason);
		Assert.AreEqual(FtpFailureReason.NotFound, FtpErrors.FromException(new FtpMissingObjectException("x", null!, "/a", FtpObjectType.File), Endpoint, "/a", libraryConnected: false).Reason);
		Assert.AreEqual(FtpFailureReason.EncryptionNotAvailable, FtpErrors.FromException(new FtpSecurityNotAvailableException("AUTH TLS refused"), Endpoint, null, libraryConnected: false).Reason);
		Assert.AreEqual(FtpFailureReason.OperationTimedOut, FtpErrors.FromException(new TimeoutException(), Endpoint, null, libraryConnected: false).Reason);
		Assert.AreEqual(FtpFailureReason.OperationTimedOut, FtpErrors.FromException(new FtpException("x", new TimeoutException()), Endpoint, null, libraryConnected: false).Reason);
	}

	[TestMethod]
	public void Anything_else_is_a_failure_that_keeps_its_cause()
	{
		ArgumentException cause = new("x");

		FtpOperationException translated = FtpErrors.FromException(cause, Endpoint, "/a");

		Assert.AreEqual(FtpFailureReason.Failure, translated.Reason);
		Assert.AreSame(cause, translated.InnerException);
	}
}
