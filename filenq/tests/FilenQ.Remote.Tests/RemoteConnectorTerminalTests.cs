// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Sockets;
using System.Text;
using FilenQ.Connections.HostKeys;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Terminal;
using FilenQ.TestSupport;

namespace FilenQ.Remote.Tests;

/// <summary>
/// A terminal opened through the connector, against a real OpenSSH server that runs a small script for every terminal: the questions are the ones of
/// every other connection (the key of the server first, nothing sent before it is trusted), a failure is told in the words of the connection layer, and
/// a terminal that was opened works. The server cannot check a password (see docs/KNOWN_LIMITATIONS.md), so the logins here are by key.
/// </summary>
[TestClass]
public sealed class RemoteConnectorTerminalTests
{
	/// <summary>Tells the size it was opened with, does not echo, and answers each line with <c>GOT</c> and the line.</summary>
	private const string Program = """
		stty -echo -imaxbel
		printf 'READY SIZE=%s\n' "$(stty size)"
		while IFS= read -r line; do
			printf 'GOT %s\n' "$line"
		done
		""";

	private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

	private static readonly Dictionary<TerminalFailureReason, RemoteFailureReason> TerminalDecisions = new()
	{
		[TerminalFailureReason.Refused] = RemoteFailureReason.TerminalRefused,
		[TerminalFailureReason.TimedOut] = RemoteFailureReason.ConnectTimeout,
		[TerminalFailureReason.Closed] = RemoteFailureReason.ConnectionFailed,
		[TerminalFailureReason.ConnectionLost] = RemoteFailureReason.ConnectionFailed,
		[TerminalFailureReason.Failed] = RemoteFailureReason.ConnectionFailed,
	};

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_new_server_is_asked_about_once_a_yes_trusts_it_and_the_terminal_that_opens_has_the_size_that_was_asked_for_and_works()
	{
		await using ScriptedServer server = await ScriptedServer.StartAsync(Program);
		Harness harness = new();
		harness.Interaction.OnHostKey = _ => true;
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(server.Sshd);

		await using SshTerminalSession session = await harness.Connector.ConnectTerminalAsync(profile, endpoint, new TerminalSize(100, 30), cancellationToken: Token);

		Assert.HasCount(1, harness.Interaction.HostKeyPrompts);
		Assert.AreEqual(server.Sshd.HostKey, harness.Interaction.HostKeyPrompts[0].Key);
		Assert.AreEqual(1, harness.Interaction.Questions, "nothing else is asked: the key needs no password");
		Assert.AreEqual(new TerminalSize(100, 30), session.Size);
		StringAssert.Contains(session.Title, server.Sshd.UserName);

		await ReadUntilAsync(session, "READY SIZE=30 100", Token);
		await session.WriteAsync("hello\r"u8.ToArray(), Token);
		await ReadUntilAsync(session, "GOT hello", Token);

		Assert.HasCount(1, await harness.HostKeys.GetKeysAsync(TestProfiles.EndpointOf(server.Sshd), Token), "the answer was kept");

		await using SshTerminalSession second = await harness.Connector.ConnectTerminalAsync(profile, endpoint, TerminalSize.Default, cancellationToken: Token);

		Assert.AreEqual(1, harness.Interaction.Questions, "the next terminal on the same server asks nothing");
		await ReadUntilAsync(second, "READY SIZE=24 80", Token);

		Assert.AreEqual(2, harness.Logger.Messages.Count(static message => message.Contains("for a terminal", StringComparison.Ordinal)), "each terminal says what it connects for");
		Assert.IsFalse(harness.Logger.All.Contains("over SFTP", StringComparison.Ordinal), "and none says that it is files");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_no_to_the_key_question_opens_no_terminal_and_sends_nothing()
	{
		await using ScriptedServer server = await ScriptedServer.StartAsync(Program);
		Harness harness = new();
		harness.Interaction.OnHostKey = _ => false;
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(server.Sshd);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectTerminalAsync(profile, endpoint, TerminalSize.Default, cancellationToken: Token));

		Assert.AreEqual(RemoteFailureReason.HostKeyDeclined, failure.Reason);
		Assert.AreEqual(TestProfiles.EndpointOf(server.Sshd), failure.Endpoint);
		Assert.AreEqual(1, harness.Interaction.Questions);
		await ServerAssert.NothingWasSentAsync(server.Sshd);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_key_that_has_changed_is_refused_for_a_terminal_without_a_question()
	{
		await using ScriptedServer server = await ScriptedServer.StartAsync(Program);
		Harness harness = new();
		HostEndpoint host = TestProfiles.EndpointOf(server.Sshd);
		await harness.HostKeys.AddAsync(new TrustedHostKey(host, TestKeys.Key(7), Harness.Now), Token);
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(server.Sshd);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectTerminalAsync(profile, endpoint, TerminalSize.Default, cancellationToken: Token));

		Assert.AreEqual(RemoteFailureReason.HostKeyChanged, failure.Reason);
		Assert.AreEqual(0, harness.Interaction.Questions, "a changed key is never a question that a yes settles");
		await ServerAssert.NothingWasSentAsync(server.Sshd);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_gives_no_terminal_is_told_apart_from_one_that_cannot_be_reached_and_no_connection_is_left()
	{
		await using ScriptedServer server = await ScriptedServer.StartAsync(program: null);
		Harness harness = new();
		await harness.TrustAsync(server.Sshd, Token);
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(server.Sshd);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectTerminalAsync(profile, endpoint, TerminalSize.Default, cancellationToken: Token));

		Assert.AreEqual(RemoteFailureReason.TerminalRefused, failure.Reason);
		Assert.AreEqual(TestProfiles.EndpointOf(server.Sshd), failure.Endpoint);
		Assert.IsInstanceOfType<TerminalException>(failure.InnerException);
		Assert.AreEqual(0, harness.Interaction.Questions);
		Assert.IsTrue(harness.Logger.All.Contains("failed: TerminalRefused", StringComparison.Ordinal), "the failure is logged with its reason");
		await WaitUntilAsync(async () => await server.Sshd.CountConnectionsAsync() is 0, "the server has no connection left", Token);

		RemoteFailureDescription description = RemoteFailureDescription.Describe(failure);

		Assert.AreEqual("The server did not open a terminal", description.Title);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_password_that_the_server_refuses_is_asked_for_again_as_for_files_and_a_cancel_is_a_cancel()
	{
		await using ScriptedServer server = await ScriptedServer.StartAsync(Program);
		Harness harness = new();
		await harness.TrustAsync(server.Sshd, Token);
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(server.Sshd, context => context.Base with { Authentication = SshAuthMethod.Password, PrivateKeyPath = null });
		harness.Interaction.OnPassword = prompt => prompt.PreviousWasRefused ? null : "not-the-password";

		await Assert.ThrowsAsync<OperationCanceledException>(() => harness.Connector.ConnectTerminalAsync(profile, endpoint, TerminalSize.Default, cancellationToken: Token));

		Assert.HasCount(2, harness.Interaction.PasswordPrompts, "the second question says that the first answer was refused");
		Assert.IsFalse(harness.Interaction.PasswordPrompts[0].PreviousWasRefused);
		Assert.IsTrue(harness.Interaction.PasswordPrompts[1].PreviousWasRefused);
		Assert.DoesNotContain("not-the-password", harness.Logger.All, "what was typed is never logged");
	}

	[TestMethod]
	[DataRow(SshAuthMethod.Agent, false)]
	[DataRow(SshAuthMethod.KeyboardInteractive, false)]
	[DataRow(SshAuthMethod.PrivateKey, true)]
	public async Task A_login_that_this_version_cannot_do_is_refused_before_anything_is_asked_or_sent(SshAuthMethod method, bool jumpHost)
	{
		using TcpListener listener = Listen();
		Harness harness = new();
		(HostProfile profile, SshEndpoint endpoint) = Profile(((IPEndPoint)listener.LocalEndpoint).Port, e => e with { Authentication = method, JumpHost = jumpHost ? new EndpointRef(Guid.NewGuid(), Guid.NewGuid()) : null });

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectTerminalAsync(profile, endpoint, TerminalSize.Default, cancellationToken: Token));

		Assert.AreEqual(RemoteFailureReason.NotSupported, failure.Reason);
		Assert.AreEqual(0, harness.Interaction.Questions);
		await Task.Delay(100, Token);
		Assert.IsFalse(listener.Pending(), "nothing may be sent to the server");
	}

	[TestMethod]
	public async Task An_endpoint_that_does_not_belong_to_the_profile_is_refused()
	{
		using TcpListener listener = Listen();
		Harness harness = new();
		(HostProfile profile, SshEndpoint endpoint) = Profile(((IPEndPoint)listener.LocalEndpoint).Port);
		SshEndpoint stranger = endpoint with { Id = Guid.NewGuid() };

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectTerminalAsync(profile, stranger, TerminalSize.Default, cancellationToken: Token));

		Assert.AreEqual(RemoteFailureReason.InvalidProfile, failure.Reason);
		Assert.IsFalse(listener.Pending());
	}

	[TestMethod]
	public async Task A_token_that_was_canceled_before_the_call_ends_it_before_anything_happens()
	{
		using TcpListener listener = Listen();
		Harness harness = new();
		(HostProfile profile, SshEndpoint endpoint) = Profile(((IPEndPoint)listener.LocalEndpoint).Port);
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(() => harness.Connector.ConnectTerminalAsync(profile, endpoint, TerminalSize.Default, cancellationToken: canceled.Token));

		Assert.AreEqual(0, harness.Interaction.Questions);
		Assert.IsFalse(listener.Pending(), "no connection may be opened for a request that is already canceled");
	}

	[TestMethod]
	public async Task Nothing_is_asked_of_a_null_profile_or_endpoint()
	{
		Harness harness = new();
		(HostProfile profile, SshEndpoint endpoint) = Profile(22);

		await Assert.ThrowsAsync<ArgumentNullException>(() => harness.Connector.ConnectTerminalAsync(null!, endpoint, TerminalSize.Default));
		await Assert.ThrowsAsync<ArgumentNullException>(() => harness.Connector.ConnectTerminalAsync(profile, null!, TerminalSize.Default));
	}

	[TestMethod]
	public void A_failure_to_open_a_terminal_is_told_with_the_reason_that_a_person_can_act_on()
	{
		HostEndpoint server = new("files.example.test", 2222);

		foreach ((TerminalFailureReason reason, RemoteFailureReason expected) in TerminalDecisions)
		{
			TerminalException failure = new(reason, "The inner message.");

			RemoteConnectionException mapped = RemoteConnector.Map(failure, server);

			Assert.AreEqual(expected, mapped.Reason, reason.ToString());
			Assert.AreEqual(server, mapped.Endpoint, reason.ToString());
			Assert.AreSame(failure, mapped.InnerException, reason.ToString());
			StringAssert.Contains(mapped.Message, server.ToString(), reason.ToString());
			Assert.DoesNotContain("inner message", mapped.Message, $"{reason}: the message is the connection layer's own words");
		}
	}

	[TestMethod]
	public void Every_reason_of_a_terminal_failure_has_a_decision()
		=> CollectionAssert.AreEquivalent(Enum.GetValues<TerminalFailureReason>(), TerminalDecisions.Keys.ToList(), "a new reason needs a decision here and in RemoteConnector.Map");

	private static TcpListener Listen()
	{
		TcpListener listener = new(IPAddress.Loopback, 0);
		listener.Start();

		return listener;
	}

	private static (HostProfile Profile, SshEndpoint Endpoint) Profile(int port, Func<SshEndpoint, SshEndpoint>? change = null)
	{
		SshEndpoint endpoint = new()
		{
			Id = Guid.NewGuid(),
			Host = "127.0.0.1",
			Port = port,
			UserName = "u",
			Authentication = SshAuthMethod.PrivateKey,
			PrivateKeyPath = "/keys/k",
		};

		endpoint = change?.Invoke(endpoint) ?? endpoint;

		return (new HostProfile { Id = Guid.NewGuid(), Name = "n", Address = "127.0.0.1", Endpoints = [endpoint] }, endpoint);
	}

	private static async Task<string> ReadUntilAsync(SshTerminalSession session, string marker, CancellationToken cancellationToken)
	{
		StringBuilder text = new();
		byte[] buffer = new byte[4096];

		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeout.CancelAfter(Patience);

		while (!text.ToString().Contains(marker, StringComparison.Ordinal))
		{
			int read = await session.ReadAsync(buffer, timeout.Token);

			if (read is 0)
				throw new InvalidOperationException($"The output ended before '{marker}'. What was printed: {text}");

			_ = text.Append(Encoding.UTF8.GetString(buffer, 0, read));
		}

		return text.ToString();
	}

	private static async Task WaitUntilAsync(Func<Task<bool>> condition, string what, CancellationToken cancellationToken)
	{
		DateTime until = DateTime.UtcNow + Patience;

		while (!await condition())
		{
			if (DateTime.UtcNow > until)
				throw new TimeoutException($"Waited {Patience} for: {what}");

			await Task.Delay(100, cancellationToken);
		}
	}

	/// <summary>A real OpenSSH server whose terminal is a script of the test, or a server that has no terminal for anyone.</summary>
	private sealed class ScriptedServer : IAsyncDisposable
	{
		private readonly TempDirectory _directory;

		private ScriptedServer(SshdFixture sshd, TempDirectory directory)
		{
			Sshd = sshd;
			_directory = directory;
		}

		public SshdFixture Sshd { get; }

		public static async Task<ScriptedServer> StartAsync(string? program)
		{
			TempDirectory directory = new("filenq-remote-terminal");

			try
			{
				string? script = null;

				if (program is not null)
				{
					script = directory.Combine("program.sh");

					// LF, as the shell wants, whatever the checkout did to this source file.
					await File.WriteAllTextAsync(script, program.ReplaceLineEndings("\n") + "\n");
				}

				SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { TerminalScript = script }));

				return new ScriptedServer(sshd, directory);
			}
			catch
			{
				directory.Dispose();
				throw;
			}
		}

		public async ValueTask DisposeAsync()
		{
			await Sshd.DisposeAsync();
			_directory.Dispose();
		}
	}
}
