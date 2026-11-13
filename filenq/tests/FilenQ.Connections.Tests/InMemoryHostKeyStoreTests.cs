// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;

namespace FilenQ.Connections.Tests;

[TestClass]
public sealed class InMemoryHostKeyStoreTests
{
	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	public async Task Unknown_host_has_no_keys()
	{
		InMemoryHostKeyStore store = new();

		IReadOnlyList<HostPublicKey> keys = await store.GetKeysAsync(new HostEndpoint("example.com", 22), TestContext.CancellationToken);

		Assert.IsEmpty(keys);
	}

	[TestMethod]
	public async Task Added_keys_are_returned_and_deduplicated()
	{
		InMemoryHostKeyStore store = new();
		HostEndpoint host = new("example.com", 22);

		await store.AddAsync(new TrustedHostKey(host, TestKeys.Key(1), DateTimeOffset.UtcNow), TestContext.CancellationToken);
		await store.AddAsync(new TrustedHostKey(host, TestKeys.Key(1), DateTimeOffset.UtcNow), TestContext.CancellationToken);
		await store.AddAsync(new TrustedHostKey(host, TestKeys.Key(2, "ssh-rsa"), DateTimeOffset.UtcNow), TestContext.CancellationToken);

		IReadOnlyList<HostPublicKey> keys = await store.GetKeysAsync(host, TestContext.CancellationToken);

		Assert.HasCount(2, keys);
	}

	[TestMethod]
	public async Task Host_name_is_normalized_but_port_is_part_of_the_identity()
	{
		InMemoryHostKeyStore store = new();
		await store.AddAsync(new TrustedHostKey(new HostEndpoint("Example.COM.", 22), TestKeys.Key(1), DateTimeOffset.UtcNow), TestContext.CancellationToken);

		Assert.HasCount(1, await store.GetKeysAsync(new HostEndpoint("example.com", 22), TestContext.CancellationToken));
		Assert.IsEmpty(await store.GetKeysAsync(new HostEndpoint("example.com", 2222), TestContext.CancellationToken), "another port is another server");
		Assert.IsEmpty(await store.GetKeysAsync(new HostEndpoint("other.example.com", 22), TestContext.CancellationToken));
	}

	[TestMethod]
	public async Task Returned_lists_are_snapshots()
	{
		InMemoryHostKeyStore store = new();
		HostEndpoint host = new("example.com", 22);
		await store.AddAsync(new TrustedHostKey(host, TestKeys.Key(1), DateTimeOffset.UtcNow), TestContext.CancellationToken);

		IReadOnlyList<HostPublicKey> snapshot = await store.GetKeysAsync(host, TestContext.CancellationToken);
		await store.AddAsync(new TrustedHostKey(host, TestKeys.Key(2, "ssh-rsa"), DateTimeOffset.UtcNow), TestContext.CancellationToken);

		Assert.HasCount(1, snapshot);
		Assert.HasCount(2, await store.GetKeysAsync(host, TestContext.CancellationToken));
	}

	[TestMethod]
	public async Task Forgetting_a_host_removes_all_its_keys_and_only_its_keys()
	{
		InMemoryHostKeyStore store = new();
		HostEndpoint a = new("a.example.com", 22);
		HostEndpoint b = new("b.example.com", 22);
		await store.AddAsync(new TrustedHostKey(a, TestKeys.Key(1), DateTimeOffset.UtcNow), TestContext.CancellationToken);
		await store.AddAsync(new TrustedHostKey(a, TestKeys.Key(2, "ssh-rsa"), DateTimeOffset.UtcNow), TestContext.CancellationToken);
		await store.AddAsync(new TrustedHostKey(b, TestKeys.Key(3), DateTimeOffset.UtcNow), TestContext.CancellationToken);

		Assert.AreEqual(2, await store.RemoveHostAsync(a, TestContext.CancellationToken));
		Assert.AreEqual(0, await store.RemoveHostAsync(a, TestContext.CancellationToken));

		Assert.IsEmpty(await store.GetKeysAsync(a, TestContext.CancellationToken));
		Assert.HasCount(1, await store.GetKeysAsync(b, TestContext.CancellationToken));
	}

	[TestMethod]
	public async Task Concurrent_adds_do_not_lose_or_duplicate_keys()
	{
		InMemoryHostKeyStore store = new();
		HostEndpoint host = new("example.com", 22);

		await Parallel.ForAsync(0, 200, TestContext.CancellationToken, async (i, ct) =>
		{
			// 8 distinct key types, each added many times concurrently with identical bytes.
			int type = i % 8;
			await store.AddAsync(new TrustedHostKey(host, TestKeys.Key((byte)type, $"x-test-key-{type}"), DateTimeOffset.UtcNow), ct);
		});

		Assert.HasCount(8, await store.GetKeysAsync(host, TestContext.CancellationToken));
	}

	[TestMethod]
	public async Task Replacing_a_trusted_key_of_the_same_type_requires_forgetting_the_host_first()
	{
		InMemoryHostKeyStore store = new();
		HostEndpoint host = new("example.com", 22);
		HostPublicKey original = TestKeys.Key(1);
		HostPublicKey replacement = TestKeys.Key(2);
		await store.AddAsync(new TrustedHostKey(host, original, DateTimeOffset.UtcNow), TestContext.CancellationToken);

		HostKeyConflictException conflict = await Assert.ThrowsAsync<HostKeyConflictException>(
			async () => await store.AddAsync(new TrustedHostKey(host, replacement, DateTimeOffset.UtcNow), TestContext.CancellationToken));

		Assert.AreEqual(original, conflict.Trusted);
		Assert.AreEqual(replacement, conflict.Offered);
		CollectionAssert.AreEqual(new[] { original }, (await store.GetKeysAsync(host, TestContext.CancellationToken)).ToArray(), "a rejected add must not change the store");

		await store.RemoveHostAsync(host, TestContext.CancellationToken);
		await store.AddAsync(new TrustedHostKey(host, replacement, DateTimeOffset.UtcNow), TestContext.CancellationToken);

		CollectionAssert.AreEqual(new[] { replacement }, (await store.GetKeysAsync(host, TestContext.CancellationToken)).ToArray());
	}

	[TestMethod]
	public async Task Keys_of_different_types_can_be_trusted_together()
	{
		InMemoryHostKeyStore store = new();
		HostEndpoint host = new("example.com", 22);

		await store.AddAsync(new TrustedHostKey(host, TestKeys.Key(1, "ssh-ed25519"), DateTimeOffset.UtcNow), TestContext.CancellationToken);
		await store.AddAsync(new TrustedHostKey(host, TestKeys.Key(1, "ssh-rsa"), DateTimeOffset.UtcNow), TestContext.CancellationToken);
		await store.AddAsync(new TrustedHostKey(host, TestKeys.Key(1, "ecdsa-sha2-nistp256"), DateTimeOffset.UtcNow), TestContext.CancellationToken);

		Assert.HasCount(3, await store.GetKeysAsync(host, TestContext.CancellationToken));
	}

	[TestMethod]
	public void Endpoint_validates_and_formats_like_known_hosts()
	{
		Assert.AreEqual("example.com", new HostEndpoint("Example.com", 22).ToString());
		Assert.AreEqual("[example.com]:2222", new HostEndpoint("example.com", 2222).ToString());
		Assert.AreEqual(new HostEndpoint("::1", 22), new HostEndpoint("[::1]", 22));

		Assert.Throws<ArgumentException>(() => new HostEndpoint("  ", 22));
		Assert.Throws<ArgumentOutOfRangeException>(() => new HostEndpoint("example.com", 0));
		Assert.Throws<ArgumentOutOfRangeException>(() => new HostEndpoint("example.com", 65536));
	}
}
