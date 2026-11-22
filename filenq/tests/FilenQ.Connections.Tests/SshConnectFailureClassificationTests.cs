// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net.Sockets;
using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using Microsoft.Extensions.Logging.Abstractions;
using Renci.SshNet.Common;
using Renci.SshNet.Messages.Transport;

namespace FilenQ.Connections.Tests;

/// <summary>
/// What a failed connection attempt is called, decided from what SSH.NET threw and from what is known about the host key and the route. Pure logic:
/// the exceptions are built here. Over a forward a connection that ends before the server said a word is the jump host that did not connect on, and it
/// reaches the code as an orderly end or as a reset, depending on timing, so both are checked here and not left to the timing of a real server.
/// </summary>
[TestClass]
public sealed class SshConnectFailureClassificationTests
{
	private static readonly HostEndpoint Server = new("server.example.test", 22);
	private static readonly HostEndpoint Jump = new("bastion.example.test", 2222);

	private static SshConnectionFailedException Classify(Exception exception, HostKeyVerdict? verdict = null, HostEndpoint? jumpHost = null)
		=> SshConnector.ClassifyConnectFailure(exception, Server, "operator", verdict, NullLogger.Instance, jumpHost);

	private static IEnumerable<(string Name, Exception Exception)> ClosedBeforeAnyAnswer()
	{
		yield return ("closed before an identification string", new SshConnectionException("closed", DisconnectReason.ConnectionLost));
		yield return ("reset", new SocketException((int)SocketError.ConnectionReset));
		yield return ("aborted", new SocketException((int)SocketError.ConnectionAborted));
		yield return ("reset while reading", new IOException("read", new SocketException((int)SocketError.ConnectionReset)));
		yield return ("aborted while reading", new IOException("read", new SocketException((int)SocketError.ConnectionAborted)));
	}

	[TestMethod]
	public void A_connection_that_ends_before_the_server_said_anything_is_the_jump_host_failing_to_connect_on_in_every_form_it_takes()
	{
		foreach ((string name, Exception exception) in ClosedBeforeAnyAnswer())
		{
			SshConnectionFailedException result = Classify(exception, jumpHost: Jump);

			Assert.AreEqual(SshConnectionFailureReason.ForwardFailed, result.Reason, name);
			Assert.AreEqual(Server, result.Server, $"{name}: it is about the server that was to be reached");
			Assert.AreSame(exception, result.InnerException, name);
			Assert.Contains(Jump.ToString(), result.Message, $"{name}: the words name the jump host");
			Assert.Contains(Server.ToString(), result.Message, $"{name}: and the server behind it");
		}
	}

	[TestMethod]
	public void The_same_end_without_a_jump_host_is_an_ordinary_failed_connection()
	{
		foreach ((string name, Exception exception) in ClosedBeforeAnyAnswer())
		{
			SshConnectionFailedException result = Classify(exception);

			Assert.AreEqual(SshConnectionFailureReason.ConnectionFailed, result.Reason, name);
			Assert.AreEqual(Server, result.Server, name);
		}
	}

	[TestMethod]
	public void The_same_end_after_the_server_showed_a_key_is_not_the_jump_hosts_doing()
	{
		HostKeyVerdict trusted = new(HostKeyTrust.Trusted, TestKeys.Key(1), []);

		foreach ((string name, Exception exception) in ClosedBeforeAnyAnswer())
		{
			SshConnectionFailedException result = Classify(exception, trusted, Jump);

			Assert.AreEqual(SshConnectionFailureReason.ConnectionFailed, result.Reason, $"{name}: the server answered, so the forward worked");
			Assert.AreEqual(Server, result.Server, name);
		}
	}

	[TestMethod]
	public void Other_failures_over_a_route_keep_their_own_names_and_say_which_server_they_are_about()
	{
		(Exception Exception, SshConnectionFailureReason Expected)[] cases =
		[
			(new SshAuthenticationException("refused"), SshConnectionFailureReason.AuthenticationFailed),
			(new SshOperationTimeoutException("slow"), SshConnectionFailureReason.ConnectTimeout),
			(new TimeoutException("slow"), SshConnectionFailureReason.ConnectTimeout),
			(new SshConnectionException("no common algorithm", DisconnectReason.KeyExchangeFailed), SshConnectionFailureReason.NoCommonAlgorithm),
			(new SocketException((int)SocketError.TimedOut), SshConnectionFailureReason.ConnectionFailed),
			(new InvalidOperationException("other"), SshConnectionFailureReason.ConnectionFailed),
		];

		foreach ((Exception exception, SshConnectionFailureReason expected) in cases)
		{
			SshConnectionFailedException result = Classify(exception, jumpHost: Jump);

			Assert.AreEqual(expected, result.Reason, exception.GetType().Name);
			Assert.AreEqual(Server, result.Server, exception.GetType().Name);
			Assert.DoesNotContain("did not connect on", result.Message, exception.GetType().Name);
		}
	}

	[TestMethod]
	public void A_host_key_that_was_not_trusted_is_the_cause_whatever_the_connection_threw()
	{
		HostKeyVerdict unknown = new(HostKeyTrust.UnknownHost, TestKeys.Key(1), []);

		foreach ((string name, Exception exception) in ClosedBeforeAnyAnswer())
		{
			SshConnectionFailedException result = Classify(exception, unknown, Jump);

			SshHostKeyVerificationException verification = Assert.IsInstanceOfType<SshHostKeyVerificationException>(result, name);
			Assert.AreEqual(unknown, verification.Verdict, name);
			Assert.AreEqual(Server, verification.Endpoint, name);
			Assert.AreEqual(Server, verification.Server, name);
		}
	}
}
