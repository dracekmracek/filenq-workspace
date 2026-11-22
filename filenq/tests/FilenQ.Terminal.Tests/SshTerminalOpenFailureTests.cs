// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net.Sockets;
using FilenQ.Connections.HostKeys;
using Renci.SshNet.Common;

namespace FilenQ.Terminal.Tests;

/// <summary>What a failure while the terminal is being opened is called, and what the person is told about it.</summary>
[TestClass]
public sealed class SshTerminalOpenFailureTests
{
	private static readonly HostEndpoint Endpoint = new("example.org", 2222);

	[TestMethod]
	public void A_server_that_does_not_accept_the_terminal_request_is_a_refusal()
	{
		SshException cause = new("The pseudo-terminal request was not accepted by the server.");

		TerminalException result = SshTerminalSession.TranslateOpenFailure(cause, Endpoint);

		Assert.AreEqual(TerminalFailureReason.Refused, result.Reason);
		Assert.AreSame(cause, result.InnerException);
		Assert.Contains("[example.org]:2222", result.Message);
	}

	[TestMethod]
	public void A_connection_that_breaks_while_the_terminal_is_opened_is_a_lost_connection_whatever_the_library_calls_it()
	{
		foreach (Exception cause in new Exception[] { new SshConnectionException("gone"), new SocketException(), new IOException("reset") })
		{
			TerminalException result = SshTerminalSession.TranslateOpenFailure(cause, Endpoint);

			Assert.AreEqual(TerminalFailureReason.ConnectionLost, result.Reason, cause.GetType().Name);
			Assert.AreSame(cause, result.InnerException);
		}
	}

	[TestMethod]
	public void A_server_that_does_not_answer_in_time_is_a_timeout_and_not_a_refusal_although_the_library_derives_it_from_the_same_exception()
	{
		SshOperationTimeoutException cause = new("no answer");

		Assert.IsInstanceOfType<SshException>(cause);
		Assert.AreEqual(TerminalFailureReason.TimedOut, SshTerminalSession.TranslateOpenFailure(cause, Endpoint).Reason);
	}

	[TestMethod]
	public void Anything_else_is_a_failure_that_keeps_its_cause()
	{
		InvalidOperationException cause = new("something of ours");

		TerminalException result = SshTerminalSession.TranslateOpenFailure(cause, Endpoint);

		Assert.AreEqual(TerminalFailureReason.Failed, result.Reason);
		Assert.AreSame(cause, result.InnerException);
	}

	[TestMethod]
	public void The_message_for_the_person_names_the_server_and_nothing_the_server_said()
	{
		TerminalException result = SshTerminalSession.TranslateOpenFailure(new SshException("server says: secret banner text"), Endpoint);

		Assert.DoesNotContain("secret banner text", result.Message, StringComparison.Ordinal);
	}
}
