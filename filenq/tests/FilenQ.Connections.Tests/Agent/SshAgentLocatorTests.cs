// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.Agent;

namespace FilenQ.Connections.Tests.Agent;

/// <summary>How the agent of a session is found: by the variable that OpenSSH uses, as a Unix socket or as a named pipe. The environment is passed in, so that no test reads or changes the real one.</summary>
[TestClass]
public sealed class SshAgentLocatorTests
{
	private static readonly byte[] Answer = [12, 0, 0, 0, 0];

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	public void The_variable_is_the_one_that_OpenSSH_uses()
		=> Assert.AreEqual("SSH_AUTH_SOCK", SshAgentLocator.EnvironmentVariable);

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_path_in_the_variable_is_a_unix_socket()
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("Unix sockets are not tried on Windows.");

			return;
		}

		await using FakeAgentServer server = FakeAgentServer.StartUnix(FakeAgentServer.AnswerWith(Answer));

		ISshAgentTransport transport = SshAgentLocator.Locate(name => name == "SSH_AUTH_SOCK" ? server.Address : null);

		Assert.IsInstanceOfType<UnixSocketAgentTransport>(transport);
		CollectionAssert.AreEqual(Answer, await transport.ExchangeAsync(new byte[] { 11 }, TimeSpan.FromSeconds(20), Token));
	}

	[TestMethod]
	[DataRow(@"\\.\pipe\")]
	[DataRow("//./pipe/")]
	[DataRow(@"\\.\PIPE\")]
	[Timeout(30_000)]
	public async Task A_name_that_starts_with_the_pipe_prefix_is_a_named_pipe(string prefix)
	{
		await using FakeAgentServer server = FakeAgentServer.StartPipe(FakeAgentServer.AnswerWith(Answer));

		ISshAgentTransport transport = SshAgentLocator.Locate(_ => prefix + server.Address);

		Assert.IsInstanceOfType<NamedPipeAgentTransport>(transport);
		CollectionAssert.AreEqual(Answer, await transport.ExchangeAsync(new byte[] { 11 }, TimeSpan.FromSeconds(20), Token));
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task Blanks_around_the_name_are_not_part_of_it()
	{
		await using FakeAgentServer server = FakeAgentServer.StartPipe(FakeAgentServer.AnswerWith(Answer));

		ISshAgentTransport transport = SshAgentLocator.Locate(_ => $"  \\\\.\\pipe\\{server.Address}\t");

		CollectionAssert.AreEqual(Answer, await transport.ExchangeAsync(new byte[] { 11 }, TimeSpan.FromSeconds(20), Token));
	}

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow("   ")]
	public void Without_the_variable_there_is_an_agent_at_a_known_place_on_windows_and_no_agent_anywhere_else(string? value)
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.IsInstanceOfType<NamedPipeAgentTransport>(SshAgentLocator.Locate(_ => value));

			return;
		}

		SshAgentException failure = Assert.ThrowsExactly<SshAgentException>(() => SshAgentLocator.Locate(_ => value));

		Assert.AreEqual(SshAgentFailureReason.NotFound, failure.Reason);
		Assert.Contains("SSH_AUTH_SOCK", failure.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void A_pipe_prefix_without_a_name_is_not_an_address()
	{
		SshAgentException failure = Assert.ThrowsExactly<SshAgentException>(() => SshAgentLocator.Locate(_ => @"\\.\pipe\"));

		Assert.AreEqual(SshAgentFailureReason.Unreachable, failure.Reason);
	}

	[TestMethod]
	public void A_path_that_is_too_long_for_a_socket_is_not_an_address()
	{
		SshAgentException failure = Assert.ThrowsExactly<SshAgentException>(() => SshAgentLocator.Locate(_ => "/tmp/" + new string('a', 300)));

		Assert.AreEqual(SshAgentFailureReason.Unreachable, failure.Reason);
	}

	[TestMethod]
	public void Only_the_variable_of_the_agent_is_asked_for()
	{
		List<string> asked = [];

		try
		{
			_ = SshAgentLocator.Locate(name =>
			{
				asked.Add(name);

				return null;
			});
		}
		catch (SshAgentException)
		{
			// No agent where this is run; what was asked for is what counts.
		}

		CollectionAssert.AreEqual(new[] { "SSH_AUTH_SOCK" }, asked);
	}
}
