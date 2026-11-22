// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.Agent;
using FilenQ.Connections.Keys;
using FilenQ.TestSupport;

namespace FilenQ.Connections.Tests.Agent;

/// <summary>
/// The client against a real OpenSSH <c>ssh-agent</c> that each test starts on a socket of its own (<see cref="SshAgentFixture"/>), with keys that <c>ssh-keygen</c> made for the test. What the agent
/// lists is compared with what <c>ssh-add</c>, an independent client, says it holds. Never the agent of the person who runs the tests.
/// </summary>
[TestClass]
public sealed class SshAgentRealAgentTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_new_agent_lists_no_keys()
	{
		await using SshAgentFixture agent = await Integration.RequireAsync(() => SshAgentFixture.StartAsync());

		SshAgentIdentities identities = await Client(agent).ListIdentitiesAsync(Token);

		Assert.IsEmpty(identities.Keys);
		Assert.AreEqual(0, identities.Skipped);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_keys_are_the_ones_ssh_add_says_the_agent_holds_with_the_same_fingerprints_and_comments_in_the_same_order()
	{
		await using SshAgentFixture agent = await Integration.RequireAsync(() => SshAgentFixture.StartAsync());
		AgentTestKey ed = await AgentKeys.GenerateAsync(agent.Folder, "ed-key", "ed25519");
		AgentTestKey ecdsa = await AgentKeys.GenerateAsync(agent.Folder, "ecdsa-key", "ecdsa", 384);
		AgentTestKey rsa = await AgentKeys.GenerateAsync(agent.Folder, "rsa-key", "rsa", 3072);
		await agent.AddAsync(ed.PrivatePath);
		await agent.AddAsync(ecdsa.PrivatePath);
		await agent.AddAsync(rsa.PrivatePath);

		SshAgentIdentities identities = await Client(agent).ListIdentitiesAsync(Token);

		IReadOnlyList<string> fromSshAdd = await agent.ListFingerprintsAsync();
		CollectionAssert.AreEqual(fromSshAdd.ToArray(), identities.Keys.Select(static k => k.FingerprintSha256).ToArray());
		CollectionAssert.AreEquivalent(
			new[] { ed.Public.FingerprintSha256, ecdsa.Public.FingerprintSha256, rsa.Public.FingerprintSha256 },
			identities.Keys.Select(static k => k.FingerprintSha256).ToArray());
		Assert.AreEqual(0, identities.Skipped);

		SshPublicKey listedRsa = identities.Keys.Single(static k => k.Algorithm == "ssh-rsa");
		Assert.AreEqual(3072, listedRsa.Bits);
		Assert.AreEqual("rsa-key", listedRsa.Comment);
		Assert.AreEqual(rsa.Public, listedRsa);
		Assert.AreEqual("ecdsa-sha2-nistp384", identities.Keys.Single(static k => k.Algorithm.StartsWith("ecdsa", StringComparison.Ordinal)).Algorithm);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_signature_is_made_over_the_data_that_was_sent_and_the_same_every_time_for_a_key_that_signs_without_a_random_number()
	{
		await using SshAgentFixture agent = await Integration.RequireAsync(() => SshAgentFixture.StartAsync());
		AgentTestKey ed = await AgentKeys.GenerateAsync(agent.Folder, "ed-key", "ed25519");
		await agent.AddAsync(ed.PrivatePath);
		SshAgentClient client = Client(agent);
		byte[] data = AgentTestData.Pattern(200, 1);

		byte[] first = await client.SignAsync(ed.Public, data, SshAgentSignatureHash.Default, Token);
		byte[] again = await client.SignAsync(ed.Public, data, SshAgentSignatureHash.Default, Token);
		byte[] other = await client.SignAsync(ed.Public, AgentTestData.Pattern(200, 2), SshAgentSignatureHash.Default, Token);

		byte[] expectedStart = new SshWireWriter().WriteString("ssh-ed25519").WriteUInt32(64).ToArray();
		CollectionAssert.AreEqual(expectedStart, first[..expectedStart.Length], "the name of the algorithm and the length of an Ed25519 signature");
		Assert.HasCount(expectedStart.Length + 64, first);
		CollectionAssert.AreEqual(first, again, "Ed25519 signs without a random number, so the same data gives the same signature");
		CollectionAssert.AreNotEqual(first, other, "the signature depends on the data that was sent");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	[DataRow("ecdsa", 256, "ecdsa-sha2-nistp256")]
	[DataRow("ecdsa", 384, "ecdsa-sha2-nistp384")]
	[DataRow("ecdsa", 521, "ecdsa-sha2-nistp521")]
	public async Task An_ecdsa_key_signs_with_its_own_curve(string type, int bits, string expectedName)
	{
		await using SshAgentFixture agent = await Integration.RequireAsync(() => SshAgentFixture.StartAsync());
		AgentTestKey key = await AgentKeys.GenerateAsync(agent.Folder, "ecdsa-key", type, bits);
		await agent.AddAsync(key.PrivatePath);

		byte[] signature = await Client(agent).SignAsync(key.Public, AgentTestData.Pattern(100, 4), SshAgentSignatureHash.Default, Token);

		SshBlobReader reader = new(signature);
		Assert.IsTrue(reader.TryReadString(out ReadOnlySpan<byte> name));
		Assert.AreEqual(expectedName, System.Text.Encoding.ASCII.GetString(name));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	[DataRow(SshAgentSignatureHash.Sha512, "rsa-sha2-512")]
	[DataRow(SshAgentSignatureHash.Sha256, "rsa-sha2-256")]
	[DataRow(SshAgentSignatureHash.Default, "ssh-rsa")]
	public async Task An_rsa_key_signs_with_the_hash_that_is_asked_for_and_with_nothing_else(SshAgentSignatureHash hash, string expectedName)
	{
		await using SshAgentFixture agent = await Integration.RequireAsync(() => SshAgentFixture.StartAsync());
		AgentTestKey key = await AgentKeys.GenerateAsync(agent.Folder, "rsa-key", "rsa", 3072);
		await agent.AddAsync(key.PrivatePath);

		byte[] signature = await Client(agent).SignAsync(key.Public, AgentTestData.Pattern(100, 4), hash, Token);

		SshBlobReader reader = new(signature);
		Assert.IsTrue(reader.TryReadString(out ReadOnlySpan<byte> name));
		Assert.IsTrue(reader.TryReadString(out ReadOnlySpan<byte> value));
		Assert.AreEqual(expectedName, System.Text.Encoding.ASCII.GetString(name));
		Assert.HasCount(384, value.ToArray(), "a signature of an RSA key of 3072 bits is as long as the key");
		Assert.IsTrue(reader.AtEnd);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_key_that_the_agent_does_not_hold_is_refused()
	{
		await using SshAgentFixture agent = await Integration.RequireAsync(() => SshAgentFixture.StartAsync());
		AgentTestKey held = await AgentKeys.GenerateAsync(agent.Folder, "held", "ed25519");
		AgentTestKey stranger = await AgentKeys.GenerateAsync(agent.Folder, "stranger", "ed25519");
		await agent.AddAsync(held.PrivatePath);

		SshAgentException failure = await Assert.ThrowsExactlyAsync<SshAgentException>(
			() => Client(agent).SignAsync(stranger.Public, AgentTestData.Pattern(50, 1), SshAgentSignatureHash.Default, Token));

		Assert.AreEqual(SshAgentFailureReason.Refused, failure.Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_locked_agent_lists_nothing_and_signs_nothing_until_it_is_unlocked()
	{
		await using SshAgentFixture agent = await Integration.RequireAsync(() => SshAgentFixture.StartAsync());
		AgentTestKey key = await AgentKeys.GenerateAsync(agent.Folder, "ed-key", "ed25519");
		await agent.AddAsync(key.PrivatePath);
		SshAgentClient client = Client(agent);
		await agent.LockAsync("lock-password-for-a-test");

		SshAgentIdentities locked = await client.ListIdentitiesAsync(Token);
		SshAgentException refused = await Assert.ThrowsExactlyAsync<SshAgentException>(() => client.SignAsync(key.Public, AgentTestData.Pattern(50, 1), SshAgentSignatureHash.Default, Token));

		Assert.IsEmpty(locked.Keys);
		Assert.AreEqual(SshAgentFailureReason.Refused, refused.Reason);

		await agent.UnlockAsync("lock-password-for-a-test");

		Assert.HasCount(1, (await client.ListIdentitiesAsync(Token)).Keys);
		Assert.IsNotEmpty(await client.SignAsync(key.Public, AgentTestData.Pattern(50, 1), SshAgentSignatureHash.Default, Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_key_added_with_a_confirmation_is_signed_with_when_the_person_agrees_and_refused_when_the_person_declines()
	{
		// The agent asks by running a program, and the program says yes while a file is there: the test is the person who agrees, or declines.
		using TempDirectory scripts = TempDirectory.CreateShort("fqs");
		string approval = scripts.Combine("yes");
		string askPass = scripts.Combine("ask.sh");

		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The agent fixture is not available on Windows.");

			return;
		}

		await File.WriteAllTextAsync(askPass, $"#!/bin/sh\n[ -f '{approval}' ]\n", Token);
		File.SetUnixFileMode(askPass, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

		await using SshAgentFixture agent = await Integration.RequireAsync(() => SshAgentFixture.StartAsync(askPass));
		AgentTestKey key = await AgentKeys.GenerateAsync(agent.Folder, "confirm-key", "ed25519");
		await agent.AddAsync(key.PrivatePath, confirmEachUse: true);
		SshAgentClient client = Client(agent);
		byte[] data = AgentTestData.Pattern(50, 1);

		SshAgentException declined = await Assert.ThrowsExactlyAsync<SshAgentException>(() => client.SignAsync(key.Public, data, SshAgentSignatureHash.Default, Token));
		Assert.AreEqual(SshAgentFailureReason.Refused, declined.Reason);

		await File.WriteAllTextAsync(approval, "yes", Token);

		Assert.IsNotEmpty(await client.SignAsync(key.Public, data, SshAgentSignatureHash.Default, Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_agent_that_has_crashed_leaves_its_socket_behind_and_is_unreachable()
	{
		await using SshAgentFixture agent = await Integration.RequireAsync(() => SshAgentFixture.StartAsync());
		SshAgentClient client = Client(agent);
		Assert.IsEmpty((await client.ListIdentitiesAsync(Token)).Keys);

		await agent.CrashAsync();

		Assert.IsTrue(File.Exists(agent.SocketPath), "a crash leaves the file of the socket");
		SshAgentException failure = await Assert.ThrowsExactlyAsync<SshAgentException>(() => client.ListIdentitiesAsync(Token));
		Assert.AreEqual(SshAgentFailureReason.Unreachable, failure.Reason);
	}

	private static SshAgentClient Client(SshAgentFixture agent)
		=> new(agent.Transport());
}
