// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.Ssh;
using FilenQ.TestSupport;
using Renci.SshNet;
using static FilenQ.Connections.Tests.SshOracleTestHelpers;

namespace FilenQ.Connections.Tests;

/// <summary>
/// Several logins in a row (<see cref="CombinedAuthentication"/>): what a combination accepts and how it prepares its parts, and against the throwaway SSH server of
/// <see cref="SshOracleFixture"/>, which wants a key and then a code, or a password and then a code.
/// </summary>
[TestClass]
public sealed class CombinedAuthenticationTests
{
	private const string Secret = "combined-canary-5d1e";

	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[DataRow(0)]
	[DataRow(1)]
	public void Fewer_than_two_logins_are_refused(int count)
		=> Assert.ThrowsExactly<ArgumentException>(() => _ = new CombinedAuthentication([.. Enumerable.Range(0, count).Select(static _ => (SshAuthentication)new PasswordAuthentication(static _ => ValueTask.FromResult<string?>("x")))]));

	[TestMethod]
	public void A_missing_login_is_refused()
		=> Assert.ThrowsExactly<ArgumentException>(() => _ = new CombinedAuthentication(Password(), null!));

	[TestMethod]
	public void No_list_at_all_is_refused()
		=> Assert.ThrowsExactly<ArgumentNullException>(() => _ = new CombinedAuthentication(null!));

	[TestMethod]
	public void A_prepared_login_without_a_method_is_refused()
	{
		_ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new PreparedAuthentication(Array.Empty<AuthenticationMethod>()));
		_ = Assert.ThrowsExactly<ArgumentNullException>(() => new PreparedAuthentication((IReadOnlyList<AuthenticationMethod>)null!));
	}

	[TestMethod]
	public void The_first_method_of_a_prepared_login_is_the_one_that_is_offered_first()
	{
		PasswordAuthenticationMethod first = new("user", "one");
		PasswordAuthenticationMethod second = new("user", "two");

		using PreparedAuthentication prepared = new([first, second]);

		Assert.AreSame(first, prepared.Method);
		CollectionAssert.AreEqual(new AuthenticationMethod[] { first, second }, prepared.Methods.ToArray());
	}

	[TestMethod]
	public void A_combination_inside_a_combination_is_refused()
	{
		CombinedAuthentication inner = new(Password(), Questions());

		Assert.ThrowsExactly<ArgumentException>(() => _ = new CombinedAuthentication(inner, new PrivateKeyAuthentication("/nowhere/key")));
	}

	[TestMethod]
	public void Two_logins_with_the_same_method_are_refused()
	{
		Assert.ThrowsExactly<ArgumentException>(() => _ = new CombinedAuthentication(Password(), Password()));
		Assert.ThrowsExactly<ArgumentException>(() => _ = new CombinedAuthentication(Questions(), Questions()));
		Assert.ThrowsExactly<ArgumentException>(() => _ = new CombinedAuthentication(new PrivateKeyAuthentication("/nowhere/one"), new PrivateKeyAuthentication("/nowhere/two")));
	}

	[TestMethod]
	public async Task The_methods_are_offered_in_the_order_of_the_parts()
	{
		using PreparedAuthentication forward = await new CombinedAuthentication(Password(), Questions()).PrepareAsync("user", TestContext.CancellationToken);
		using PreparedAuthentication backward = await new CombinedAuthentication(Questions(), Password()).PrepareAsync("user", TestContext.CancellationToken);

		CollectionAssert.AreEqual(new[] { "password", "keyboard-interactive" }, forward.Methods.Select(static method => method.Name).ToArray());
		CollectionAssert.AreEqual(new[] { "keyboard-interactive", "password" }, backward.Methods.Select(static method => method.Name).ToArray());
		Assert.AreEqual("password", forward.Method.Name);
		Assert.AreEqual("password,keyboard-interactive", new CombinedAuthentication(Password(), Questions()).WireName);
	}

	[TestMethod]
	public async Task Preparing_a_combination_asks_nothing_of_the_person()
	{
		int asked = 0;
		PasswordAuthentication password = new(_ =>
		{
			asked++;

			return ValueTask.FromResult<string?>("x");
		});
		KeyboardInteractiveAuthentication questions = new((_, _) =>
		{
			asked += 100;

			return ValueTask.FromResult<IReadOnlyList<string>?>([]);
		});

		using PreparedAuthentication prepared = await new CombinedAuthentication(password, questions).PrepareAsync("user", TestContext.CancellationToken);

		// The password is asked for when the login is prepared, as when it stands alone; the questions come from the server and are not asked.
		Assert.AreEqual(1, asked);
		Assert.HasCount(2, prepared.Methods);
	}

	[TestMethod]
	public async Task What_the_parts_prepared_is_released_when_a_later_part_cannot_be_prepared()
	{
		Tracking first = new("publickey");
		Tracking second = new("keyboard-interactive");
		PasswordAuthentication refused = new(static _ => ValueTask.FromResult<string?>(null));

		CombinedAuthentication combined = new(first, second, refused);

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(async () => await combined.PrepareAsync("user", TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.AuthenticationFailed, failure.Reason);
		Assert.AreEqual(1, first.Prepared);
		Assert.AreEqual(1, first.Released);
		Assert.AreEqual(1, second.Prepared);
		Assert.AreEqual(1, second.Released);
	}

	[TestMethod]
	public async Task Releasing_a_combination_releases_every_part_once()
	{
		Tracking first = new("publickey");
		Tracking second = new("keyboard-interactive");

		PreparedAuthentication prepared = await new CombinedAuthentication(first, second).PrepareAsync("user", TestContext.CancellationToken);

		Assert.AreEqual(0, first.Released + second.Released, "nothing is released while the connection uses it");

		prepared.Dispose();

		Assert.AreEqual(1, first.Released);
		Assert.AreEqual(1, second.Released);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_key_and_then_a_code_log_in()
	{
		using TempDirectory directory = new("filenq-combined");
		AgentTestKey key = await Integration.GenerateKeyAsync(directory.Path, "client", "ed25519");

		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(KeyThenCode(key)));
		List<KeyboardInteractiveRequest> seen = [];

		using SshConnection<SshClient> connection = await ConnectAsync(Options(oracle, new CombinedAuthentication(new PrivateKeyAuthentication(key.PrivatePath), Responding(seen, "424242"))), TestContext.CancellationToken);

		Assert.AreEqual("ran:hi\n", Run(connection, "hi"));
		Assert.HasCount(1, seen);

		// The server heard the key first and the code after it.
		CollectionAssert.AreEqual(new[] { "publickey", "keyboard-interactive" }, oracle.ReadAttempts().Where(static a => a.Accepted == true).Select(static a => a.Method).ToArray());
		Assert.AreEqual(key.Public.FingerprintSha256, oracle.ReadAttempts().First(static a => a.Method == "publickey").Fingerprint);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_password_and_then_a_code_log_in()
	{
		SshOracleOptions server = new()
		{
			Steps = [["password"], ["keyboard-interactive"]],
			KeyboardInteractive = [Round(string.Empty, "Enter the code.", new SshOraclePrompt("Code: ", true, "424242"))],
		};

		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(server));
		List<KeyboardInteractiveRequest> seen = [];
		CombinedAuthentication authentication = new(new PasswordAuthentication(_ => ValueTask.FromResult<string?>(oracle.Password)), Responding(seen, "424242"));

		using SshConnection<SshClient> connection = await ConnectAsync(Options(oracle, authentication), TestContext.CancellationToken);

		Assert.IsTrue(connection.Client.IsConnected);
		Assert.AreEqual("Enter the code.", Assert.ContainsSingle(seen).Instruction);
		CollectionAssert.AreEqual(new[] { "password", "keyboard-interactive" }, oracle.ReadAttempts().Where(static a => a.Accepted == true).Select(static a => a.Method).ToArray());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_order_of_the_parts_does_not_matter_when_the_server_names_the_next_login_each_time()
	{
		using TempDirectory directory = new("filenq-combined");
		AgentTestKey key = await Integration.GenerateKeyAsync(directory.Path, "client", "ed25519");

		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(KeyThenCode(key)));
		List<KeyboardInteractiveRequest> seen = [];

		using SshConnection<SshClient> connection = await ConnectAsync(Options(oracle, new CombinedAuthentication(Responding(seen, "424242"), new PrivateKeyAuthentication(key.PrivatePath))), TestContext.CancellationToken);

		Assert.IsTrue(connection.Client.IsConnected);
		CollectionAssert.AreEqual(new[] { "publickey", "keyboard-interactive" }, oracle.ReadAttempts().Where(static a => a.Accepted == true).Select(static a => a.Method).ToArray());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_key_that_the_server_refuses_ends_the_login_before_any_question()
	{
		using TempDirectory directory = new("filenq-combined");
		AgentTestKey known = await Integration.GenerateKeyAsync(directory.Path, "known", "ed25519");
		AgentTestKey other = await Integration.GenerateKeyAsync(directory.Path, "other", "ed25519");

		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(KeyThenCode(known)));
		List<KeyboardInteractiveRequest> seen = [];

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => ConnectAsync(Options(oracle, new CombinedAuthentication(new PrivateKeyAuthentication(other.PrivatePath), Responding(seen, "424242"))), TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.AuthenticationFailed, failure.Reason);
		Assert.IsEmpty(seen, "the code is asked for only when the server wants it, and it does not want it after a key that it refused");
		Assert.DoesNotContain(static e => e.Event == "query", oracle.ReadEvents());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_right_key_and_a_wrong_code_fail_the_login()
	{
		using TempDirectory directory = new("filenq-combined");
		AgentTestKey key = await Integration.GenerateKeyAsync(directory.Path, "client", "ed25519");

		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(KeyThenCode(key)));
		CapturingLogger logger = new();

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => ConnectAsync(Options(oracle, new CombinedAuthentication(new PrivateKeyAuthentication(key.PrivatePath), Responding([], Secret)), logger), TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.AuthenticationFailed, failure.Reason);
		Assert.DoesNotContain(Secret, failure + "\n" + string.Join('\n', logger.Messages), StringComparison.Ordinal);
		Assert.AreEqual(false, Assert.ContainsSingle(oracle.ReadEvents().Where(static e => e.Event == "answer")).Accepted);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_wants_only_a_password_never_uses_the_other_parts()
	{
		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync());
		List<KeyboardInteractiveRequest> seen = [];
		CombinedAuthentication authentication = new(new PasswordAuthentication(_ => ValueTask.FromResult<string?>(oracle.Password)), Responding(seen, "unused"));

		using SshConnection<SshClient> connection = await ConnectAsync(Options(oracle, authentication), TestContext.CancellationToken);

		Assert.IsTrue(connection.Client.IsConnected);
		Assert.IsEmpty(seen);
		CollectionAssert.AreEqual(new[] { "password" }, oracle.ReadAttempts().Where(static a => a.Accepted == true).Select(static a => a.Method).ToArray());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task When_the_server_takes_either_of_two_methods_one_of_them_logs_in_without_a_refused_attempt()
	{
		SshOracleOptions server = new()
		{
			Steps = [["password", "keyboard-interactive"]],
			KeyboardInteractive = [Round(string.Empty, string.Empty, new SshOraclePrompt("Password: ", false, Secret))],
			Password = Secret,
		};

		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(server));
		CombinedAuthentication authentication = new(new PasswordAuthentication(_ => ValueTask.FromResult<string?>(Secret)), Responding([], Secret));

		using SshConnection<SshClient> connection = await ConnectAsync(Options(oracle, authentication), TestContext.CancellationToken);

		Assert.IsTrue(connection.Client.IsConnected);

		// The library asks with "none" first, as every client does, to learn what the server takes; that one is always refused.
		IReadOnlyList<SshOracleEvent> attempts = [.. oracle.ReadAttempts().Where(static a => a.Method != "none")];

		Assert.DoesNotContain(static a => a.Accepted == false, attempts, $"a method that works must not be preceded by one that is refused: {string.Join(", ", attempts.Select(static a => $"{a.Method}={a.Accepted}"))}");
		Assert.ContainsSingle(attempts);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_key_that_cannot_be_opened_fails_the_connection_before_the_server_is_contacted()
	{
		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(new SshOracleOptions { Steps = [["publickey"], ["keyboard-interactive"]] }));
		List<KeyboardInteractiveRequest> seen = [];

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => ConnectAsync(Options(oracle, new CombinedAuthentication(new PrivateKeyAuthentication("/nowhere/at/all/key"), Responding(seen, "x"))), TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.KeyLoadFailed, failure.Reason);
		Assert.IsEmpty(seen);
		await Task.Delay(300, TestContext.CancellationToken);
		Assert.IsEmpty(oracle.ReadEvents(), "no connection may be opened when a part of the login cannot be prepared");
	}

	private static SshOracleOptions KeyThenCode(AgentTestKey key)
	{
		return new SshOracleOptions
		{
			Steps = [["publickey"], ["keyboard-interactive"]],
			AuthorizedKeys = [key.PublicLine],
			KeyboardInteractive = [Round(string.Empty, string.Empty, new SshOraclePrompt("Verification code: ", true, "424242"))],
		};
	}

	private static PasswordAuthentication Password()
		=> new(static _ => ValueTask.FromResult<string?>("password"));

	private static KeyboardInteractiveAuthentication Questions()
		=> new(static (_, _) => ValueTask.FromResult<IReadOnlyList<string>?>([]));

	/// <summary>Answers the one question of the first round with the answer and records what was asked.</summary>
	private static KeyboardInteractiveAuthentication Responding(List<KeyboardInteractiveRequest> seen, string answer)
	{
		return new KeyboardInteractiveAuthentication((request, _) =>
		{
			seen.Add(request);

			return ValueTask.FromResult<IReadOnlyList<string>?>([.. request.Prompts.Select(_ => answer)]);
		});
	}

	/// <summary>A login of which a test counts how often it was prepared and released, and which uses a method of the given name.</summary>
	private sealed class Tracking(string wireName) : SshAuthentication
	{
		private int _prepared;
		private int _released;

		public int Prepared
			=> Volatile.Read(ref _prepared);

		public int Released
			=> Volatile.Read(ref _released);

		internal override string WireName
			=> wireName;

		internal override ValueTask<PreparedAuthentication> PrepareAsync(string userName, CancellationToken cancellationToken)
		{
			Interlocked.Increment(ref _prepared);

			return ValueTask.FromResult(new PreparedAuthentication(new PasswordAuthenticationMethod(userName, "unused"), new Probe(this)));
		}

		private sealed class Probe(Tracking owner) : IDisposable
		{
			public void Dispose()
				=> Interlocked.Increment(ref owner._released);
		}
	}
}
