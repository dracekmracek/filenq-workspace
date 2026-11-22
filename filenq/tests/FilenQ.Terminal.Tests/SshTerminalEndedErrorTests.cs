// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;

namespace FilenQ.Terminal.Tests;

/// <summary>What a call that needs a running terminal fails with once the session has ended: pure, so every reason is covered, including those that a test cannot cause.</summary>
[TestClass]
public sealed class SshTerminalEndedErrorTests
{
	private static readonly HostEndpoint Endpoint = new("example.org", 2222);

	[TestMethod]
	[DataRow(TerminalEndReason.Closed, TerminalFailureReason.Closed)]
	[DataRow(TerminalEndReason.Exited, TerminalFailureReason.Closed)]
	[DataRow(TerminalEndReason.ConnectionLost, TerminalFailureReason.ConnectionLost)]
	[DataRow(TerminalEndReason.Failed, TerminalFailureReason.Failed)]
	public void Each_way_of_ending_is_a_terminal_exception_with_its_own_reason(TerminalEndReason ended, TerminalFailureReason failure)
	{
		TerminalException exception = Assert.IsInstanceOfType<TerminalException>(SshTerminalSession.EndedError(new TerminalEnd(ended), Endpoint));

		Assert.AreEqual(failure, exception.Reason);
		Assert.IsFalse(string.IsNullOrWhiteSpace(exception.Message));
		Assert.IsNull(exception.InnerException);
	}

	[TestMethod]
	public void A_session_that_was_disposed_is_an_object_that_was_disposed()
	{
		ObjectDisposedException exception = Assert.IsInstanceOfType<ObjectDisposedException>(SshTerminalSession.EndedError(new TerminalEnd(TerminalEndReason.Disposed), Endpoint));

		Assert.AreEqual(nameof(SshTerminalSession), exception.ObjectName);
	}

	[TestMethod]
	public void A_lost_connection_names_the_server_and_every_reason_keeps_the_cause()
	{
		InvalidOperationException cause = new("the cause");

		TerminalException lost = Assert.IsInstanceOfType<TerminalException>(SshTerminalSession.EndedError(new TerminalEnd(TerminalEndReason.ConnectionLost), Endpoint, cause));

		Assert.Contains("[example.org]:2222", lost.Message);

		foreach (TerminalEndReason reason in new[] { TerminalEndReason.Closed, TerminalEndReason.Exited, TerminalEndReason.ConnectionLost, TerminalEndReason.Failed })
			Assert.AreSame(cause, SshTerminalSession.EndedError(new TerminalEnd(reason), Endpoint, cause).InnerException, reason.ToString());
	}
}
