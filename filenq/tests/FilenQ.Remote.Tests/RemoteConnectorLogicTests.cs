// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Sockets;
using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Secrets;
using FilenQ.TestSupport;

namespace FilenQ.Remote.Tests;

/// <summary>What the connector decides without a server: what it refuses to try, how it reads a profile and what it makes of the paths in it.</summary>
[TestClass]
public sealed class RemoteConnectorLogicTests
{
	public TestContext TestContext { get; set; } = null!;

	// ---- Old algorithms: the profile's flags become the connection's flags, exactly ----

	[TestMethod]
	public void The_two_flag_sets_have_the_same_members()
	{
		CollectionAssert.AreEquivalent(Enum.GetNames<LegacySshAlgorithms>(), Enum.GetNames<SshLegacyAlgorithms>(), "a flag that exists on one side only could never be used, or never be saved");
	}

	[TestMethod]
	public void Every_flag_becomes_the_flag_of_the_same_name_and_nothing_else()
	{
		foreach (LegacySshAlgorithms flag in Enum.GetValues<LegacySshAlgorithms>())
		{
			SshLegacyAlgorithms mapped = RemoteConnector.MapLegacyAlgorithms(flag);

			Assert.AreEqual(flag.ToString(), mapped.ToString(), $"{flag}");
			Assert.AreEqual((int)flag, (int)mapped, $"{flag}");
		}
	}

	[TestMethod]
	public void Combined_flags_stay_combined()
	{
		int all = Enum.GetValues<LegacySshAlgorithms>().Aggregate(0, (sum, flag) => sum | (int)flag);

		for (int mask = 0; mask <= all; mask++)
			Assert.AreEqual(mask, (int)RemoteConnector.MapLegacyAlgorithms((LegacySshAlgorithms)mask), $"mask {mask}");
	}

	[TestMethod]
	public void A_flag_this_version_does_not_know_is_an_error_and_not_left_out()
	{
		int unknown = Enum.GetValues<LegacySshAlgorithms>().Aggregate(0, (sum, flag) => sum | (int)flag) + 1;
		int highBit = 1 << 20;

		foreach (LegacySshAlgorithms bad in new[] { (LegacySshAlgorithms)unknown, (LegacySshAlgorithms)highBit, LegacySshAlgorithms.CbcCiphers | (LegacySshAlgorithms)highBit })
		{
			RemoteConnectionException failure = Assert.Throws<RemoteConnectionException>(() => RemoteConnector.MapLegacyAlgorithms(bad));

			Assert.AreEqual(RemoteConnectionFailure.InvalidProfile, failure.Reason, $"{(int)bad}");
		}
	}

	// ---- What the connection layer reports becomes what the person is told ----

	[TestMethod]
	[DataRow(SshConnectionFailureReason.AuthenticationFailed, RemoteConnectionFailure.AuthenticationFailed)]
	[DataRow(SshConnectionFailureReason.KeyLoadFailed, RemoteConnectionFailure.KeyLoadFailed)]
	[DataRow(SshConnectionFailureReason.ConnectTimeout, RemoteConnectionFailure.ConnectTimeout)]
	[DataRow(SshConnectionFailureReason.NoCommonAlgorithm, RemoteConnectionFailure.NoCommonAlgorithm)]
	[DataRow(SshConnectionFailureReason.ConnectionFailed, RemoteConnectionFailure.ConnectionFailed)]
	[DataRow(SshConnectionFailureReason.HostKeyRejected, RemoteConnectionFailure.ConnectionFailed)]
	public void Every_failure_of_the_connection_is_reported_as_what_it_is(SshConnectionFailureReason reason, RemoteConnectionFailure expected)
	{
		HostEndpoint endpoint = new("example.test", 2222);
		SshConnectionFailedException cause = new(reason, "words of the layer below");

		RemoteConnectionException mapped = RemoteConnector.Map(cause, endpoint);

		Assert.AreEqual(expected, mapped.Reason);
		Assert.AreEqual(endpoint, mapped.Endpoint);
		Assert.AreSame(cause, mapped.InnerException, "the cause stays available for the log");
		Assert.DoesNotContain("words of the layer below", mapped.Message, StringComparison.Ordinal, "the message is written for the person, not copied from below");
		Assert.IsNull(mapped.HostKeyVerdict);
	}

	[TestMethod]
	[DataRow(SshConnectionFailureReason.AgentUnavailable, RemoteConnectionFailure.AgentUnavailable)]
	[DataRow(SshConnectionFailureReason.TooManyAttempts, RemoteConnectionFailure.TooManyAttempts)]
	public void The_failures_of_the_agent_and_of_the_limit_of_tries_keep_the_words_of_the_layer_below_because_the_words_say_which_it_was(SshConnectionFailureReason reason, RemoteConnectionFailure expected)
	{
		HostEndpoint endpoint = new("example.test", 2222);
		SshConnectionFailedException cause = new(reason, "words of the layer below");

		RemoteConnectionException mapped = RemoteConnector.Map(cause, endpoint);

		Assert.AreEqual(expected, mapped.Reason);
		Assert.AreEqual("words of the layer below", mapped.Message);
		Assert.AreEqual(endpoint, mapped.Endpoint);
		Assert.AreSame(cause, mapped.InnerException);
	}

	[TestMethod]
	public void Every_failure_of_the_connection_has_a_mapping_in_the_test_above()
	{
		HostEndpoint endpoint = new("example.test", 22);

		foreach (SshConnectionFailureReason reason in Enum.GetValues<SshConnectionFailureReason>())
		{
			RemoteConnectionException mapped = RemoteConnector.Map(new SshConnectionFailedException(reason, "x"), endpoint);

			Assert.IsTrue(Enum.IsDefined(mapped.Reason), $"{reason}");
			Assert.IsFalse(string.IsNullOrWhiteSpace(mapped.Message), $"{reason}");
		}
	}

	// ---- Key file paths as people write them ----

	[TestMethod]
	public void A_key_path_may_start_with_the_users_folder_and_may_use_environment_variables()
	{
		using TempDirectory home = new("home");
		const string variable = "FILENQ_REMOTE_TEST_KEYS";
		string? before = Environment.GetEnvironmentVariable(variable);

		try
		{
			Environment.SetEnvironmentVariable(variable, home.Combine("vars"));

			Assert.AreEqual(home.Path, RemoteConnector.ExpandKeyPath("~", home.Path));
			Assert.AreEqual(Path.GetFullPath(Path.Combine(home.Path, ".ssh", "id_ed25519")), Path.GetFullPath(RemoteConnector.ExpandKeyPath("~/.ssh/id_ed25519", home.Path)));

			string withBackslashes = RemoteConnector.ExpandKeyPath("~\\.ssh\\id_ed25519", home.Path);
			Assert.StartsWith(home.Path, withBackslashes, StringComparison.Ordinal, "a path in the Windows style starts in the user's folder as well");
			Assert.EndsWith("id_ed25519", withBackslashes, StringComparison.Ordinal);

			if (OperatingSystem.IsWindows())
				Assert.AreEqual(Path.GetFullPath(Path.Combine(home.Path, ".ssh", "id_ed25519")), Path.GetFullPath(withBackslashes));

			Assert.AreEqual(Path.GetFullPath(Path.Combine(home.Path, "vars", "key")), Path.GetFullPath(RemoteConnector.ExpandKeyPath($"%{variable}%/key", home.Path)));
			Assert.AreEqual(Path.GetFullPath(Path.Combine(home.Path, "vars", "key")), Path.GetFullPath(RemoteConnector.ExpandKeyPath($"~/../{Path.GetFileName(home.Path)}/vars/key", home.Path)));
		}
		finally
		{
			Environment.SetEnvironmentVariable(variable, before);
		}
	}

	[TestMethod]
	[DataRow("/keys/id_rsa")]
	[DataRow("relative/key")]
	[DataRow("~user/key")]
	[DataRow("a~/key")]
	[DataRow("~key")]
	[DataRow("C:\\keys\\id_rsa")]
	public void Any_other_key_path_is_used_as_it_is(string path)
	{
		Assert.AreEqual(path, RemoteConnector.ExpandKeyPath(path, "/home/someone"));
		Assert.AreEqual(path, RemoteConnector.ExpandKeyPath("  " + path + "\t", "/home/someone"), "spaces around a path are not part of it");
	}

	// ---- The folder to show first ----

	[TestMethod]
	[DataRow("/srv/www", "/home/u", "/srv/www")]
	[DataRow("/srv//www/./x/", "/home/u", "/srv/www/x")]
	[DataRow("  /srv  ", "/home/u", "/srv")]
	[DataRow("/", "/home/u", "/")]
	[DataRow("~", "/home/u", "/home/u")]
	[DataRow("~/", "/home/u", "/home/u")]
	[DataRow("~/web", "/home/u", "/home/u/web")]
	[DataRow("~/web/site/", "/home/u", "/home/u/web/site")]
	[DataRow("web/site", "/home/u", "/home/u/web/site")]
	[DataRow("web", "/", "/web")]
	[DataRow("web", "/home/u/", "/home/u/web")]
	[DataRow(".", "/home/u", "/home/u")]
	[DataRow("../x", "/home/u", "/home/u/../x")]
	[DataRow("~x", "/home/u", "/home/u/~x")]
	[DataRow("~/~", "/home/u", "/home/u/~")]
	public void The_folder_that_was_asked_for_is_resolved_against_the_folder_the_server_starts_in(string requested, string initial, string expected)
	{
		Assert.AreEqual(expected, RemoteConnector.ResolveRequestedFolder(requested, initial));
	}

	// ---- What is refused before anything is tried ----

	[TestMethod]
	public async Task Arguments_are_checked()
	{
		Harness harness = new();
		HostProfile profile = new() { Id = Guid.NewGuid(), Name = "n", Address = "127.0.0.1" };

		Assert.Throws<ArgumentNullException>(() => _ = new RemoteConnector(null!, new InMemorySecretStore(), new ScriptedInteraction()));
		Assert.Throws<ArgumentNullException>(() => _ = new RemoteConnector(new Connections.HostKeys.InMemoryHostKeyStore(), null!, new ScriptedInteraction()));
		Assert.Throws<ArgumentNullException>(() => _ = new RemoteConnector(new Connections.HostKeys.InMemoryHostKeyStore(), new InMemorySecretStore(), null!));

		await Assert.ThrowsAsync<ArgumentNullException>(() => harness.Connector.ConnectSftpAsync(null!, new SshEndpoint { Id = Guid.NewGuid() }));
		await Assert.ThrowsAsync<ArgumentNullException>(() => harness.Connector.ConnectSftpAsync(profile, null!));
		await Assert.ThrowsAsync<ArgumentNullException>(() => harness.Connector.ConnectSftpAsync((RemoteUrl)null!));
		await Assert.ThrowsAsync<ArgumentNullException>(async () => await harness.Connector.ForgetHostKeyAsync(null!));
	}

	[TestMethod]
	public async Task An_endpoint_that_is_not_the_profiles_is_refused()
	{
		Harness harness = new();
		SshEndpoint inside = new() { Id = Guid.NewGuid(), Host = "127.0.0.1", UserName = "u" };
		SshEndpoint outside = inside with { Id = Guid.NewGuid() };
		HostProfile profile = new() { Id = Guid.NewGuid(), Name = "n", Address = "127.0.0.1", Endpoints = [inside] };

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(profile, outside, cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(RemoteConnectionFailure.InvalidProfile, failure.Reason);
		Assert.AreEqual(0, harness.Interaction.Questions);
	}

	[TestMethod]
	public async Task A_canceled_token_does_nothing_at_all()
	{
		using TcpListener listener = Listen();
		int port = ((IPEndPoint)listener.LocalEndpoint).Port;
		Harness harness = new();
		(HostProfile profile, SshEndpoint endpoint) = Profile(port);
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(() => harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: canceled.Token));
		await Assert.ThrowsAsync<OperationCanceledException>(() => harness.Connector.ConnectSftpAsync(RemoteUrl.CreateSftp("127.0.0.1", port, "u"), cancellationToken: canceled.Token));

		Assert.AreEqual(0, harness.Interaction.Questions);
		Assert.IsFalse(listener.Pending(), "no connection may be opened for a request that is already canceled");
	}

	[TestMethod]
	[DataRow(SshAuthMethod.KeyboardInteractive, "keyboard")]
	public async Task What_this_version_cannot_do_is_said_before_anything_is_sent(SshAuthMethod method, string what)
	{
		using TcpListener listener = Listen();
		int port = ((IPEndPoint)listener.LocalEndpoint).Port;
		Harness harness = new();
		Guid profileId = Guid.NewGuid();
		SshEndpoint endpoint = new()
		{
			Id = Guid.NewGuid(),
			Host = "127.0.0.1",
			Port = port,
			UserName = "u",
			Authentication = method,
			PrivateKeyPath = "/keys/k",
		};
		HostProfile profile = new() { Id = profileId, Name = "n", Address = "127.0.0.1", Endpoints = [endpoint] };

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(RemoteConnectionFailure.NotSupported, failure.Reason, what);
		Assert.AreNotEqual(SshLoginLimit.None, SshLogins.LimitOf(endpoint), $"the list of logins must say what the connection refuses: {what}");
		Assert.AreEqual(0, harness.Interaction.Questions);
		Assert.IsFalse(listener.Pending(), "nothing may be sent to the server");
		await Task.Delay(100, TestContext.CancellationToken);
		Assert.IsFalse(listener.Pending(), "nothing may be sent to the server");
	}

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow("   ")]
	public async Task A_key_login_without_a_key_file_is_a_problem_of_the_profile(string? path)
	{
		Harness harness = new();
		(HostProfile profile, SshEndpoint endpoint) = Profile(22, e => e with { PrivateKeyPath = path });

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(RemoteConnectionFailure.InvalidProfile, failure.Reason);
		Assert.AreEqual(0, harness.Interaction.Questions);
	}

	[TestMethod]
	public async Task An_address_or_port_that_cannot_be_used_is_a_problem_of_the_profile()
	{
		Harness harness = new();

		foreach (Func<SshEndpoint, SshEndpoint> change in new Func<SshEndpoint, SshEndpoint>[] { e => e with { Port = 0 }, e => e with { Port = 70000 }, e => e with { Host = "" }, e => e with { Host = "a b" } })
		{
			(HostProfile profile, SshEndpoint endpoint) = Profile(22, change);

			RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: TestContext.CancellationToken));

			Assert.AreEqual(RemoteConnectionFailure.InvalidProfile, failure.Reason);
		}

		Assert.AreEqual(0, harness.Interaction.Questions);
	}

	[TestMethod]
	public async Task A_legacy_flag_that_is_not_known_is_a_problem_of_the_profile_and_nothing_is_tried()
	{
		using TcpListener listener = Listen();
		Harness harness = new();
		(HostProfile profile, SshEndpoint endpoint) = Profile(((IPEndPoint)listener.LocalEndpoint).Port, e => e with { LegacyAlgorithms = (LegacySshAlgorithms)(1 << 20) });

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(RemoteConnectionFailure.InvalidProfile, failure.Reason);
		Assert.IsFalse(listener.Pending());
	}

	[TestMethod]
	public async Task Forgetting_a_host_forgets_its_keys_and_says_how_many()
	{
		Harness harness = new();
		Connections.HostKeys.HostEndpoint host = new("example.test", 22);
		Connections.HostKeys.HostEndpoint other = new("other.test", 22);
		await harness.HostKeys.AddAsync(new Connections.HostKeys.TrustedHostKey(host, TestKeys.Key(1), Harness.Now), TestContext.CancellationToken);
		await harness.HostKeys.AddAsync(new Connections.HostKeys.TrustedHostKey(host, TestKeys.Key(2, "ssh-rsa"), Harness.Now), TestContext.CancellationToken);
		await harness.HostKeys.AddAsync(new Connections.HostKeys.TrustedHostKey(other, TestKeys.Key(3), Harness.Now), TestContext.CancellationToken);

		Assert.AreEqual(2, await harness.Connector.ForgetHostKeyAsync(host, TestContext.CancellationToken));
		Assert.AreEqual(0, await harness.Connector.ForgetHostKeyAsync(host, TestContext.CancellationToken));

		Assert.IsEmpty(await harness.HostKeys.GetKeysAsync(host, TestContext.CancellationToken));
		Assert.HasCount(1, await harness.HostKeys.GetKeysAsync(other, TestContext.CancellationToken), "only that host is forgotten");
	}

	private static TcpListener Listen()
	{
		TcpListener listener = new(IPAddress.Loopback, 0);
		listener.Start();

		return listener;
	}

	private static (HostProfile Profile, SshEndpoint Endpoint) Profile(int port, Func<SshEndpoint, SshEndpoint>? change = null)
	{
		Guid profileId = Guid.NewGuid();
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

		return (new HostProfile { Id = profileId, Name = "n", Address = "127.0.0.1", Endpoints = [endpoint] }, endpoint);
	}
}
