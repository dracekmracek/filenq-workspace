// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.Agent;
using FilenQ.Connections.Keys;
using FilenQ.Connections.Ssh;
using Renci.SshNet.Security;

namespace FilenQ.Connections.Tests.Agent;

/// <summary>How a key of an agent presents itself to SSH.NET: the algorithms it is offered with, in which order, and what each one asks the agent to do.</summary>
[TestClass]
public sealed class AgentKeySourceTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	public void An_rsa_key_is_offered_with_sha512_first_then_with_sha256_and_never_with_sha1()
	{
		AgentKeySource source = new(Client(), AgentTestData.Key(AgentTestData.RsaBlob(3072, 1)), Token);

		CollectionAssert.AreEqual(new[] { "rsa-sha2-512", "rsa-sha2-256" }, source.HostKeyAlgorithms.Select(static a => a.Name).ToArray());
		Assert.DoesNotContain("ssh-rsa", source.HostKeyAlgorithms.Select(static a => a.Name).ToArray());
	}

	[TestMethod]
	public void Every_other_key_is_offered_with_its_own_algorithm_alone()
	{
		(byte[] Blob, string Name)[] cases =
		[
			(AgentTestData.Ed25519Blob(), "ssh-ed25519"),
			(AgentTestData.EcdsaBlob("nistp256"), "ecdsa-sha2-nistp256"),
			(AgentTestData.EcdsaBlob("nistp384"), "ecdsa-sha2-nistp384"),
			(AgentTestData.EcdsaBlob("nistp521"), "ecdsa-sha2-nistp521"),
		];

		foreach ((byte[] blob, string name) in cases)
		{
			AgentKeySource source = new(Client(), AgentTestData.Key(blob), Token);

			CollectionAssert.AreEqual(new[] { name }, source.HostKeyAlgorithms.Select(static a => a.Name).ToArray(), name);
		}
	}

	[TestMethod]
	public void The_server_is_given_the_public_key_as_it_is()
	{
		byte[] blob = AgentTestData.RsaBlob(3072, 4);
		AgentKeySource source = new(Client(), AgentTestData.Key(blob), Token);

		foreach (HostAlgorithm algorithm in source.HostKeyAlgorithms)
			CollectionAssert.AreEqual(blob, algorithm.Data, algorithm.Name);
	}

	[TestMethod]
	public void Each_algorithm_asks_the_agent_for_the_hash_it_is_named_for_and_gives_the_signature_as_the_agent_made_it()
	{
		SshPublicKey key = AgentTestData.Key(AgentTestData.RsaBlob(3072, 4));
		byte[] sha512 = AgentTestData.Pattern(384, 1);
		byte[] sha256 = AgentTestData.Pattern(384, 2);
		ScriptedTransport transport = new(AgentTestData.SignAnswer("rsa-sha2-512", sha512), AgentTestData.SignAnswer("rsa-sha2-256", sha256));
		AgentKeySource source = new(Client(transport), key, Token);
		byte[] data = AgentTestData.Pattern(120, 9);
		HostAlgorithm[] algorithms = [.. source.HostKeyAlgorithms];

		byte[] first = algorithms[0].Sign(data);
		byte[] second = algorithms[1].Sign(data);

		CollectionAssert.AreEqual(SshAgentProtocol.SignRequest(key.AsSpan(), data, SshAgentSignatureHash.Sha512), transport.Requests[0]);
		CollectionAssert.AreEqual(SshAgentProtocol.SignRequest(key.AsSpan(), data, SshAgentSignatureHash.Sha256), transport.Requests[1]);
		CollectionAssert.AreEqual(new SshWireWriter().WriteString("rsa-sha2-512").WriteString(sha512).ToArray(), first);
		CollectionAssert.AreEqual(new SshWireWriter().WriteString("rsa-sha2-256").WriteString(sha256).ToArray(), second);
	}

	[TestMethod]
	public void A_signature_that_is_not_made_is_the_failure_of_the_agent_and_reaches_ssh_net_as_it_is()
	{
		ScriptedTransport transport = new(new byte[] { 5 });
		AgentKeySource source = new(Client(transport), AgentTestData.Key(AgentTestData.Ed25519Blob()), Token);

		SshAgentException failure = Assert.ThrowsExactly<SshAgentException>(() => source.HostKeyAlgorithms.Single().Sign(AgentTestData.Pattern(10, 1)));

		Assert.AreEqual(SshAgentFailureReason.Refused, failure.Reason);
	}

	[TestMethod]
	public void The_token_of_the_connection_is_the_one_that_ends_the_wait_for_a_signature()
	{
		using CancellationTokenSource connection = new();
		ScriptedTransport transport = new(AgentTestData.SignAnswer("ssh-ed25519", AgentTestData.Pattern(64, 1)));
		AgentKeySource source = new(Client(transport), AgentTestData.Key(AgentTestData.Ed25519Blob()), connection.Token);

		source.HostKeyAlgorithms.Single().Sign(AgentTestData.Pattern(10, 1));

		Assert.AreEqual(connection.Token, transport.Tokens.Single());
	}

	[TestMethod]
	public void A_key_that_is_released_does_not_sign_any_more_and_asks_nobody()
	{
		ScriptedTransport transport = new();
		AgentKeySource source = new(Client(transport), AgentTestData.Key(AgentTestData.Ed25519Blob()), Token);
		HostAlgorithm algorithm = source.HostKeyAlgorithms.Single();
		Assert.IsFalse(source.IsDisposed);

		source.Dispose();

		Assert.IsTrue(source.IsDisposed);
		Assert.ThrowsExactly<ObjectDisposedException>(() => algorithm.Sign(AgentTestData.Pattern(10, 1)));
		Assert.IsEmpty(transport.Requests);
	}

	[TestMethod]
	public void An_agent_signs_and_does_not_verify_and_data_to_sign_is_required()
	{
		AgentKeySource source = new(Client(), AgentTestData.Key(AgentTestData.Ed25519Blob()), Token);
		HostAlgorithm algorithm = source.HostKeyAlgorithms.Single();

		Assert.ThrowsExactly<NotSupportedException>(() => algorithm.VerifySignature([1], [2]));
		Assert.ThrowsExactly<ArgumentNullException>(() => algorithm.Sign(null!));
	}

	[TestMethod]
	public void A_key_source_needs_an_agent_and_a_key()
	{
		SshPublicKey key = AgentTestData.Key(AgentTestData.Ed25519Blob());

		Assert.ThrowsExactly<ArgumentNullException>(() => _ = new AgentKeySource(null!, key, Token));
		Assert.ThrowsExactly<ArgumentNullException>(() => _ = new AgentKeySource(Client(), null!, Token));
	}

	private static SshAgentClient Client(ISshAgentTransport? transport = null)
		=> new(transport ?? new ScriptedTransport());
}
