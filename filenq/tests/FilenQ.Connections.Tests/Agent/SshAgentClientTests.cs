// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.Agent;
using FilenQ.Connections.Keys;

namespace FilenQ.Connections.Tests.Agent;

/// <summary>What the client of an agent asks, checks and logs. The agent is a script here (<see cref="ScriptedTransport"/>), so that every answer can be one that no real agent gives.</summary>
[TestClass]
public sealed class SshAgentClientTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	// ---- Listing ----

	[TestMethod]
	public async Task Listing_sends_the_request_for_the_keys_and_gives_the_keys_back()
	{
		byte[] blob = AgentTestData.Ed25519Blob(4);
		ScriptedTransport transport = new(AgentTestData.IdentitiesAnswer([(blob, "work laptop")]));
		SshAgentClient client = new(transport);

		SshAgentIdentities identities = await client.ListIdentitiesAsync(Token);

		CollectionAssert.AreEqual(new byte[] { 11 }, transport.Requests.Single());
		Assert.HasCount(1, identities.Keys);
		Assert.AreEqual("work laptop", identities.Keys[0].Comment);
	}

	[TestMethod]
	public async Task Listing_has_the_time_of_a_list_and_signing_has_the_longer_time_of_a_signature()
	{
		SshPublicKey key = AgentTestData.Key(AgentTestData.Ed25519Blob());
		ScriptedTransport transport = new(AgentTestData.IdentitiesAnswer([]), AgentTestData.SignAnswer("ssh-ed25519", AgentTestData.Pattern(64, 1)));
		SshAgentClient client = new(transport);

		await client.ListIdentitiesAsync(Token);
		await client.SignAsync(key, new byte[] { 1, 2, 3 }, SshAgentSignatureHash.Default, Token);

		Assert.AreEqual(SshAgentClient.DefaultListTimeout, transport.Timeouts[0]);
		Assert.AreEqual(SshAgentClient.DefaultSignTimeout, transport.Timeouts[1]);
		Assert.IsGreaterThan(SshAgentClient.DefaultListTimeout, SshAgentClient.DefaultSignTimeout, "a person may be asked before the agent signs");
	}

	[TestMethod]
	public async Task The_times_can_be_chosen()
	{
		SshPublicKey key = AgentTestData.Key(AgentTestData.Ed25519Blob());
		ScriptedTransport transport = new(AgentTestData.IdentitiesAnswer([]), AgentTestData.SignAnswer("ssh-ed25519", AgentTestData.Pattern(64, 1)));
		SshAgentClient client = new(transport, listTimeout: TimeSpan.FromSeconds(3), signTimeout: TimeSpan.FromSeconds(7));

		await client.ListIdentitiesAsync(Token);
		await client.SignAsync(key, new byte[] { 1 }, SshAgentSignatureHash.Default, Token);

		CollectionAssert.AreEqual(new[] { TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(7) }, transport.Timeouts.ToArray());
	}

	[TestMethod]
	public async Task The_token_of_the_caller_reaches_the_transport()
	{
		ScriptedTransport transport = new(AgentTestData.IdentitiesAnswer([]));
		using CancellationTokenSource cancel = new();

		await new SshAgentClient(transport).ListIdentitiesAsync(cancel.Token);

		Assert.AreEqual(cancel.Token, transport.Tokens.Single());
	}

	[TestMethod]
	public async Task A_failure_of_the_agent_is_passed_on_as_it_is_and_logged_by_its_reason()
	{
		CapturingLogger logger = new();
		SshAgentException failure = new(SshAgentFailureReason.TimedOut, "slow");
		ScriptedTransport transport = new(failure);

		SshAgentException thrown = await Assert.ThrowsExactlyAsync<SshAgentException>(() => new SshAgentClient(transport, logger).ListIdentitiesAsync(Token));

		Assert.AreSame(failure, thrown);
		Assert.IsTrue(logger.Messages.Any(static m => m.Contains("TimedOut", StringComparison.Ordinal)), string.Join('\n', logger.Messages));
	}

	[TestMethod]
	public async Task A_cancellation_is_not_logged_as_a_failure_of_the_agent()
	{
		CapturingLogger logger = new();
		ScriptedTransport transport = new(new OperationCanceledException());

		await Assert.ThrowsAsync<OperationCanceledException>(() => new SshAgentClient(transport, logger).ListIdentitiesAsync(Token));

		Assert.IsEmpty(logger.Messages);
	}

	// ---- Signing ----

	[TestMethod]
	public async Task Signing_sends_the_key_the_data_and_the_hash_and_gives_the_signature_back_as_the_agent_made_it()
	{
		SshPublicKey key = AgentTestData.Key(AgentTestData.RsaBlob(3072, 2));
		byte[] data = AgentTestData.Pattern(300, 8);
		byte[] signature = AgentTestData.Pattern(384, 6);
		ScriptedTransport transport = new(AgentTestData.SignAnswer("rsa-sha2-512", signature));

		byte[] result = await new SshAgentClient(transport).SignAsync(key, data, SshAgentSignatureHash.Sha512, Token);

		CollectionAssert.AreEqual(SshAgentProtocol.SignRequest(key.AsSpan(), data, SshAgentSignatureHash.Sha512), transport.Requests.Single());
		CollectionAssert.AreEqual(new SshWireWriter().WriteString("rsa-sha2-512").WriteString(signature).ToArray(), result);
	}

	[TestMethod]
	public async Task A_signature_of_the_wrong_kind_is_refused_and_so_is_a_refusal_of_the_agent()
	{
		SshPublicKey key = AgentTestData.Key(AgentTestData.RsaBlob());

		SshAgentException wrongKind = await Assert.ThrowsExactlyAsync<SshAgentException>(
			() => new SshAgentClient(new ScriptedTransport(AgentTestData.SignAnswer("ssh-rsa", AgentTestData.Pattern(256, 1)))).SignAsync(key, new byte[] { 1 }, SshAgentSignatureHash.Sha512, Token));
		SshAgentException refused = await Assert.ThrowsExactlyAsync<SshAgentException>(
			() => new SshAgentClient(new ScriptedTransport(new byte[] { 5 })).SignAsync(key, new byte[] { 1 }, SshAgentSignatureHash.Sha512, Token));

		Assert.AreEqual(SshAgentFailureReason.BadAnswer, wrongKind.Reason);
		Assert.AreEqual(SshAgentFailureReason.Refused, refused.Reason);
	}

	[TestMethod]
	public async Task A_key_in_a_security_key_data_that_is_empty_or_too_long_and_a_hash_that_does_not_fit_are_refused_without_asking_the_agent()
	{
		ScriptedTransport transport = new();
		SshAgentClient client = new(transport);
		SshPublicKey securityKey = AgentTestData.Key(AgentTestData.SecurityKeyBlob());
		SshPublicKey ed25519 = AgentTestData.Key(AgentTestData.Ed25519Blob());

		await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.SignAsync(securityKey, new byte[] { 1 }, SshAgentSignatureHash.Default, Token));
		await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.SignAsync(ed25519, ReadOnlyMemory<byte>.Empty, SshAgentSignatureHash.Default, Token));
		await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.SignAsync(ed25519, new byte[(64 * 1024) + 1], SshAgentSignatureHash.Default, Token));
		await Assert.ThrowsExactlyAsync<ArgumentException>(() => client.SignAsync(ed25519, new byte[] { 1 }, SshAgentSignatureHash.Sha256, Token));
		await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => client.SignAsync(null!, new byte[] { 1 }, SshAgentSignatureHash.Default, Token));

		Assert.IsEmpty(transport.Requests, "nothing was sent to the agent");
	}

	[TestMethod]
	public async Task The_most_that_may_be_signed_is_sent()
	{
		SshPublicKey key = AgentTestData.Key(AgentTestData.Ed25519Blob());
		ScriptedTransport transport = new(AgentTestData.SignAnswer("ssh-ed25519", AgentTestData.Pattern(64, 1)));

		await new SshAgentClient(transport).SignAsync(key, new byte[64 * 1024], SshAgentSignatureHash.Default, Token);

		Assert.HasCount(1, transport.Requests);
	}

	// ---- Logging ----

	[TestMethod]
	public async Task The_log_holds_fingerprints_and_counts_and_never_the_comment_the_data_or_the_signature()
	{
		CapturingLogger logger = new();
		byte[] blob = AgentTestData.Ed25519Blob(7);
		SshPublicKey key = AgentTestData.Key(blob);
		byte[] data = [0xDE, 0xAD, 0xBE, 0xEF, 0x12, 0x34, 0x56, 0x78];
		byte[] signature = AgentTestData.Pattern(64, 77);
		ScriptedTransport transport = new(AgentTestData.IdentitiesAnswer([(blob, "PRIVATE-NAME-OF-THE-KEY")]), AgentTestData.SignAnswer("ssh-ed25519", signature));
		SshAgentClient client = new(transport, logger);

		await client.ListIdentitiesAsync(Token);
		await client.SignAsync(key, data, SshAgentSignatureHash.Default, Token);

		string log = string.Join('\n', logger.Messages);
		Assert.Contains(key.FingerprintSha256, log, StringComparison.Ordinal);
		Assert.DoesNotContain("PRIVATE-NAME-OF-THE-KEY", log, StringComparison.Ordinal);
		Assert.DoesNotContain(Convert.ToBase64String(signature), log, StringComparison.Ordinal);
		Assert.DoesNotContain(Convert.ToHexString(signature), log, StringComparison.OrdinalIgnoreCase);
		Assert.DoesNotContain(Convert.ToBase64String(data), log, StringComparison.Ordinal);
		Assert.DoesNotContain(Convert.ToHexString(data), log, StringComparison.OrdinalIgnoreCase);
		Assert.DoesNotContain(Convert.ToBase64String(blob), log, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task Listing_logs_how_many_keys_and_other_entries_there_are_and_the_type_and_fingerprint_of_each_key()
	{
		CapturingLogger logger = new();
		byte[] ed25519 = AgentTestData.Ed25519Blob(7);
		byte[] rsa = AgentTestData.RsaBlob(3072, 3);
		SshPublicKey first = AgentTestData.Key(ed25519);
		SshPublicKey second = AgentTestData.Key(rsa);
		ScriptedTransport transport = new(AgentTestData.IdentitiesAnswer([(ed25519, "a"), (AgentTestData.CertificateBlob(), "b"), (rsa, "c")]));

		await new SshAgentClient(transport, logger).ListIdentitiesAsync(Token);

		string log = string.Join('\n', logger.Messages);
		Assert.Contains("lists 2 usable keys and 1 other entries", log, StringComparison.Ordinal);
		Assert.Contains($"holds the key ssh-ed25519 {first.FingerprintSha256}", log, StringComparison.Ordinal);
		Assert.Contains($"holds the key ssh-rsa {second.FingerprintSha256}", log, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task Signing_logs_the_key_and_the_kind_of_signature_that_is_asked_for_and_a_failure_to_sign_logs_its_reason()
	{
		CapturingLogger logger = new();
		SshPublicKey key = AgentTestData.Key(AgentTestData.RsaBlob(3072, 3));
		ScriptedTransport transport = new(AgentTestData.SignAnswer("rsa-sha2-512", AgentTestData.Pattern(384, 1)));

		await new SshAgentClient(transport, logger).SignAsync(key, new byte[] { 1, 2, 3 }, SshAgentSignatureHash.Sha512, Token);

		Assert.Contains($"Asking the SSH agent to sign with ssh-rsa {key.FingerprintSha256} (rsa-sha2-512)", string.Join('\n', logger.Messages), StringComparison.Ordinal);

		CapturingLogger failed = new();

		await Assert.ThrowsExactlyAsync<SshAgentException>(() => new SshAgentClient(new ScriptedTransport(new byte[] { 5 }), failed).SignAsync(key, new byte[] { 1 }, SshAgentSignatureHash.Sha512, Token));

		Assert.Contains("could not be used: Refused", string.Join('\n', failed.Messages), StringComparison.Ordinal);
	}

	// ---- Making a client ----

	[TestMethod]
	public void The_agent_has_ten_seconds_to_list_its_keys_and_two_minutes_to_sign_unless_told_otherwise()
	{
		Assert.AreEqual(TimeSpan.FromSeconds(10), SshAgentClient.DefaultListTimeout);
		Assert.AreEqual(TimeSpan.FromMinutes(2), SshAgentClient.DefaultSignTimeout);
	}

	[TestMethod]
	public void A_client_needs_a_transport_and_times_that_make_sense()
	{
		Assert.ThrowsExactly<ArgumentNullException>(() => _ = new SshAgentClient(null!));
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _ = new SshAgentClient(new ScriptedTransport(), listTimeout: TimeSpan.Zero));
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _ = new SshAgentClient(new ScriptedTransport(), signTimeout: TimeSpan.FromSeconds(-1)));
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _ = new SshAgentClient(new ScriptedTransport(), signTimeout: TimeSpan.FromHours(2)));

		// An hour is the longest that is taken, and a tick more is not.
		_ = new SshAgentClient(new ScriptedTransport(), listTimeout: TimeSpan.FromHours(1), signTimeout: TimeSpan.FromHours(1));
		_ = new SshAgentClient(new ScriptedTransport(), listTimeout: TimeSpan.FromTicks(1));
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _ = new SshAgentClient(new ScriptedTransport(), listTimeout: TimeSpan.FromHours(1) + TimeSpan.FromTicks(1)));
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _ = new SshAgentClient(new ScriptedTransport(), signTimeout: TimeSpan.FromHours(1) + TimeSpan.FromTicks(1)));
	}
}

/// <summary>A transport that gives the answers it was told to give, one for each request, and remembers what it was asked. An exception among the answers is thrown instead.</summary>
internal sealed class ScriptedTransport : ISshAgentTransport
{
	private readonly Queue<object> _answers;

	public ScriptedTransport(params object[] answers)
	{
		_answers = new Queue<object>(answers);
	}

	public List<byte[]> Requests { get; } = [];

	public List<TimeSpan> Timeouts { get; } = [];

	public List<CancellationToken> Tokens { get; } = [];

	public Task<byte[]> ExchangeAsync(ReadOnlyMemory<byte> request, TimeSpan timeout, CancellationToken cancellationToken)
	{
		Requests.Add(request.ToArray());
		Timeouts.Add(timeout);
		Tokens.Add(cancellationToken);

		return _answers.Dequeue() switch
		{
			Exception exception => Task.FromException<byte[]>(exception),
			byte[] answer => Task.FromResult(answer),
			_ => throw new InvalidOperationException("A scripted answer is bytes or an exception."),
		};
	}
}
