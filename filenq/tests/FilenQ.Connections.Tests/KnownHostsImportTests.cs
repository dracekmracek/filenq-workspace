// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;

namespace FilenQ.Connections.Tests;

[TestClass]
public sealed class KnownHostsImportTests
{
	private static readonly HostPublicKey s_one = TestKeys.Key(1);
	private static readonly HostPublicKey s_two = TestKeys.Key(2);
	private static readonly HostPublicKey s_rsa = TestKeys.Key(3, "ssh-rsa");
	private static readonly HostEndpoint s_a = new("a.example", 22);
	private static readonly HostEndpoint s_b = new("b.example", 22);

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	private static string Line(string hosts, HostPublicKey key, string? marker = null)
		=> $"{(marker is null ? string.Empty : marker + " ")}{hosts} {key.KeyType} {Convert.ToBase64String(key.AsSpan())}\n";

	private static async Task TrustAsync(InMemoryHostKeyStore store, HostEndpoint host, HostPublicKey key, CancellationToken token)
		=> await store.AddAsync(new TrustedHostKey(host, key, DateTimeOffset.UnixEpoch), token);

	[TestMethod]
	public async Task A_key_that_the_store_does_not_have_is_to_be_added_and_applying_adds_it()
	{
		InMemoryHostKeyStore store = new();
		KnownHostsFile file = KnownHostsFile.Parse(Line("a.example", s_one));

		KnownHostsImportPlan plan = await KnownHostsImport.PlanAsync(file, [s_a], store, Token);

		KnownHostsImportItem item = Assert.ContainsSingle(plan.Items);
		Assert.AreEqual(s_a, item.Host);
		CollectionAssert.AreEqual(new[] { s_one }, item.ToAdd.ToArray());
		Assert.IsEmpty(item.AlreadyTrusted);
		Assert.IsEmpty(item.Conflicts);
		Assert.IsEmpty(item.Revoked);
		Assert.IsFalse(item.HasCertificateAuthority);
		Assert.IsEmpty(plan.NotInFile);
		Assert.AreEqual(1, plan.KeysToAdd);
		Assert.AreEqual(1, plan.HostsToAdd);
		Assert.IsEmpty(await store.GetKeysAsync(s_a, Token), "planning writes nothing");

		KnownHostsImportResult result = await KnownHostsImport.ApplyAsync(plan, store, DateTimeOffset.UnixEpoch, Token);

		Assert.AreEqual(1, result.Added);
		Assert.IsEmpty(result.Conflicts);
		CollectionAssert.AreEqual(new[] { s_one }, (await store.GetKeysAsync(s_a, Token)).ToArray());
	}

	[TestMethod]
	public async Task A_key_that_the_store_trusts_already_is_not_added_again()
	{
		InMemoryHostKeyStore store = new();
		await TrustAsync(store, s_a, s_one, Token);

		KnownHostsImportPlan plan = await KnownHostsImport.PlanAsync(KnownHostsFile.Parse(Line("a.example", s_one)), [s_a], store, Token);

		KnownHostsImportItem item = Assert.ContainsSingle(plan.Items);
		Assert.IsEmpty(item.ToAdd);
		CollectionAssert.AreEqual(new[] { s_one }, item.AlreadyTrusted.ToArray());
		Assert.IsEmpty(item.Conflicts);
		Assert.AreEqual(0, plan.KeysToAdd);
		Assert.AreEqual(0, plan.HostsToAdd);
		Assert.AreEqual(0, (await KnownHostsImport.ApplyAsync(plan, store, DateTimeOffset.UnixEpoch, Token)).Added);
	}

	[TestMethod]
	public async Task A_different_key_of_a_type_that_is_trusted_is_a_conflict_and_nothing_is_replaced()
	{
		InMemoryHostKeyStore store = new();
		await TrustAsync(store, s_a, s_one, Token);

		KnownHostsImportPlan plan = await KnownHostsImport.PlanAsync(KnownHostsFile.Parse(Line("a.example", s_two)), [s_a], store, Token);

		KnownHostsImportItem item = Assert.ContainsSingle(plan.Items);
		Assert.IsEmpty(item.ToAdd);
		Assert.IsEmpty(item.AlreadyTrusted);
		KnownHostsConflict conflict = Assert.ContainsSingle(item.Conflicts);
		Assert.AreEqual("ssh-ed25519", conflict.KeyType);
		Assert.AreEqual(s_one, conflict.Trusted);
		CollectionAssert.AreEqual(new[] { s_two }, conflict.InFile.ToArray());

		Assert.AreEqual(0, (await KnownHostsImport.ApplyAsync(plan, store, DateTimeOffset.UnixEpoch, Token)).Added);
		CollectionAssert.AreEqual(new[] { s_one }, (await store.GetKeysAsync(s_a, Token)).ToArray());
	}

	[TestMethod]
	public async Task A_key_of_another_type_is_added_next_to_the_one_that_is_trusted()
	{
		InMemoryHostKeyStore store = new();
		await TrustAsync(store, s_a, s_one, Token);

		KnownHostsImportPlan plan = await KnownHostsImport.PlanAsync(KnownHostsFile.Parse(Line("a.example", s_rsa)), [s_a], store, Token);

		Assert.AreEqual(s_rsa, Assert.ContainsSingle(Assert.ContainsSingle(plan.Items).ToAdd));

		_ = await KnownHostsImport.ApplyAsync(plan, store, DateTimeOffset.UnixEpoch, Token);

		CollectionAssert.AreEquivalent(new[] { s_one, s_rsa }, (await store.GetKeysAsync(s_a, Token)).ToArray());
	}

	[TestMethod]
	public async Task Two_different_keys_of_one_type_in_the_file_are_a_conflict_and_neither_is_chosen()
	{
		InMemoryHostKeyStore store = new();
		KnownHostsFile file = KnownHostsFile.Parse(Line("a.example", s_one) + Line("a.example", s_two) + Line("a.example", s_rsa));

		KnownHostsImportPlan plan = await KnownHostsImport.PlanAsync(file, [s_a], store, Token);

		KnownHostsImportItem item = Assert.ContainsSingle(plan.Items);
		Assert.AreEqual(s_rsa, Assert.ContainsSingle(item.ToAdd), "the key of the other type has no rival");
		KnownHostsConflict conflict = Assert.ContainsSingle(item.Conflicts);
		Assert.AreEqual("ssh-ed25519", conflict.KeyType);
		Assert.IsNull(conflict.Trusted);
		CollectionAssert.AreEqual(new[] { s_one, s_two }, conflict.InFile.ToArray());

		_ = await KnownHostsImport.ApplyAsync(plan, store, DateTimeOffset.UnixEpoch, Token);

		CollectionAssert.AreEqual(new[] { s_rsa }, (await store.GetKeysAsync(s_a, Token)).ToArray());
	}

	[TestMethod]
	public async Task When_the_store_trusts_one_of_two_keys_of_a_type_the_other_one_is_the_conflict()
	{
		InMemoryHostKeyStore store = new();
		await TrustAsync(store, s_a, s_two, Token);
		KnownHostsFile file = KnownHostsFile.Parse(Line("a.example", s_one) + Line("a.example", s_two));

		KnownHostsImportPlan plan = await KnownHostsImport.PlanAsync(file, [s_a], store, Token);

		KnownHostsImportItem item = Assert.ContainsSingle(plan.Items);
		Assert.IsEmpty(item.ToAdd);
		CollectionAssert.AreEqual(new[] { s_two }, item.AlreadyTrusted.ToArray());
		KnownHostsConflict conflict = Assert.ContainsSingle(item.Conflicts);
		Assert.AreEqual(s_two, conflict.Trusted);
		CollectionAssert.AreEqual(new[] { s_one }, conflict.InFile.ToArray());
	}

	[TestMethod]
	public async Task A_key_that_the_file_revokes_is_never_added()
	{
		InMemoryHostKeyStore store = new();
		KnownHostsFile file = KnownHostsFile.Parse(Line("a.example", s_one) + Line("a.example", s_rsa) + Line("*", s_one, "@revoked"));

		KnownHostsImportPlan plan = await KnownHostsImport.PlanAsync(file, [s_a], store, Token);

		KnownHostsImportItem item = Assert.ContainsSingle(plan.Items);
		Assert.AreEqual(s_rsa, Assert.ContainsSingle(item.ToAdd));
		Assert.AreEqual(s_one, Assert.ContainsSingle(item.Revoked));
		Assert.IsEmpty(item.Conflicts);
	}

	[TestMethod]
	public async Task A_host_that_only_has_a_revoked_key_is_still_told_about()
	{
		KnownHostsFile file = KnownHostsFile.Parse(Line("a.example", s_one) + Line("*", s_one, "@revoked"));

		KnownHostsImportPlan plan = await KnownHostsImport.PlanAsync(file, [s_a], new InMemoryHostKeyStore(), Token);

		KnownHostsImportItem item = Assert.ContainsSingle(plan.Items);
		Assert.IsEmpty(item.ToAdd);
		Assert.AreEqual(s_one, Assert.ContainsSingle(item.Revoked));
		Assert.IsEmpty(plan.NotInFile);
		Assert.AreEqual(0, plan.HostsToAdd);
	}

	[TestMethod]
	public async Task A_certificate_authority_for_the_host_is_told_and_gives_no_key()
	{
		KnownHostsFile file = KnownHostsFile.Parse(Line("*.example", s_one, "@cert-authority"));

		KnownHostsImportPlan plan = await KnownHostsImport.PlanAsync(file, [s_a], new InMemoryHostKeyStore(), Token);

		KnownHostsImportItem item = Assert.ContainsSingle(plan.Items);
		Assert.IsTrue(item.HasCertificateAuthority);
		Assert.IsEmpty(item.ToAdd);
		Assert.IsEmpty(plan.NotInFile);
	}

	[TestMethod]
	public async Task Hosts_that_the_file_does_not_name_are_listed_and_the_others_are_planned_in_the_order_asked_for()
	{
		HostEndpoint c = new("c.example", 22);
		KnownHostsFile file = KnownHostsFile.Parse(Line("a.example", s_one) + Line("c.example", s_two));

		KnownHostsImportPlan plan = await KnownHostsImport.PlanAsync(file, [c, s_b, s_a], new InMemoryHostKeyStore(), Token);

		CollectionAssert.AreEqual(new[] { c, s_a }, plan.Items.Select(static i => i.Host).ToArray());
		CollectionAssert.AreEqual(new[] { s_b }, plan.NotInFile.ToArray());
		Assert.AreEqual(2, plan.KeysToAdd);
		Assert.AreEqual(2, plan.HostsToAdd);
	}

	[TestMethod]
	public async Task A_host_that_is_named_twice_is_planned_once()
	{
		KnownHostsFile file = KnownHostsFile.Parse(Line("a.example", s_one));

		KnownHostsImportPlan plan = await KnownHostsImport.PlanAsync(file, [s_a, new HostEndpoint("A.Example", 22), s_b, s_b], new InMemoryHostKeyStore(), Token);

		Assert.ContainsSingle(plan.Items);
		Assert.ContainsSingle(plan.NotInFile);
	}

	[TestMethod]
	public async Task The_port_is_part_of_the_host()
	{
		KnownHostsFile file = KnownHostsFile.Parse(Line("[a.example]:2222", s_one));
		HostEndpoint onPort = new("a.example", 2222);

		KnownHostsImportPlan plan = await KnownHostsImport.PlanAsync(file, [s_a, onPort], new InMemoryHostKeyStore(), Token);

		Assert.AreEqual(onPort, Assert.ContainsSingle(plan.Items).Host);
		CollectionAssert.AreEqual(new[] { s_a }, plan.NotInFile.ToArray());
	}

	[TestMethod]
	public async Task A_key_that_conflicts_only_when_it_is_applied_is_reported_and_the_rest_is_added()
	{
		InMemoryHostKeyStore store = new();
		KnownHostsFile file = KnownHostsFile.Parse(Line("a.example", s_one) + Line("b.example", s_two));
		KnownHostsImportPlan plan = await KnownHostsImport.PlanAsync(file, [s_a, s_b], store, Token);
		await TrustAsync(store, s_a, TestKeys.Key(9), Token);

		KnownHostsImportResult result = await KnownHostsImport.ApplyAsync(plan, store, DateTimeOffset.UnixEpoch, Token);

		Assert.AreEqual(1, result.Added);
		KnownHostsImportConflict conflict = Assert.ContainsSingle(result.Conflicts);
		Assert.AreEqual(s_a, conflict.Host);
		Assert.AreEqual(s_one, conflict.Offered);
		Assert.AreEqual(TestKeys.Key(9), conflict.Trusted);
		CollectionAssert.AreEqual(new[] { s_two }, (await store.GetKeysAsync(s_b, Token)).ToArray());
	}

	[TestMethod]
	public async Task Applying_gives_every_key_the_time_that_was_asked_for()
	{
		RecordingStore store = new();
		DateTimeOffset at = new(2026, 11, 25, 8, 0, 0, TimeSpan.Zero);
		KnownHostsFile file = KnownHostsFile.Parse(Line("a.example", s_one) + Line("a.example", s_rsa));
		KnownHostsImportPlan plan = await KnownHostsImport.PlanAsync(file, [s_a], store, Token);

		_ = await KnownHostsImport.ApplyAsync(plan, store, at, Token);

		Assert.HasCount(2, store.Added);
		Assert.IsTrue(store.Added.All(key => key.AddedAtUtc == at && key.Host == s_a));
	}

	[TestMethod]
	public async Task A_store_that_cannot_be_read_ends_the_planning_and_one_that_cannot_be_written_ends_the_applying()
	{
		KnownHostsFile file = KnownHostsFile.Parse(Line("a.example", s_one));
		HostKeyStoreException broken = new("broken", "/path");

		HostKeyStoreException read = await Assert.ThrowsAsync<HostKeyStoreException>(async () =>
			_ = await KnownHostsImport.PlanAsync(file, [s_a], new RecordingStore { ReadFailure = broken }, Token));
		Assert.AreSame(broken, read);

		KnownHostsImportPlan plan = await KnownHostsImport.PlanAsync(file, [s_a], new InMemoryHostKeyStore(), Token);
		HostKeyStoreException write = await Assert.ThrowsAsync<HostKeyStoreException>(async () =>
			_ = await KnownHostsImport.ApplyAsync(plan, new RecordingStore { WriteFailure = broken }, DateTimeOffset.UnixEpoch, Token));
		Assert.AreSame(broken, write);
	}

	[TestMethod]
	public async Task A_cancel_ends_the_planning_and_the_applying()
	{
		KnownHostsFile file = KnownHostsFile.Parse(Line("a.example", s_one));
		using CancellationTokenSource cancelled = new();
		await cancelled.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () =>
			_ = await KnownHostsImport.PlanAsync(file, [s_a], new InMemoryHostKeyStore(), cancelled.Token));

		KnownHostsImportPlan plan = await KnownHostsImport.PlanAsync(file, [s_a], new InMemoryHostKeyStore(), Token);
		InMemoryHostKeyStore store = new();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () =>
			_ = await KnownHostsImport.ApplyAsync(plan, store, DateTimeOffset.UnixEpoch, cancelled.Token));
		Assert.IsEmpty(await store.GetKeysAsync(s_a, Token), "nothing was added after the cancel");
	}

	[TestMethod]
	public async Task The_import_itself_notices_a_cancel_and_not_only_a_store_that_looks_at_the_token()
	{
		KnownHostsFile file = KnownHostsFile.Parse(Line("a.example", s_one));
		using CancellationTokenSource cancelled = new();
		await cancelled.CancelAsync();
		RecordingStore ignoring = new();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => _ = await KnownHostsImport.PlanAsync(file, [s_a], ignoring, cancelled.Token));
		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => _ = await KnownHostsImport.PlanAsync(file, [s_b], ignoring, cancelled.Token));

		KnownHostsImportPlan plan = await KnownHostsImport.PlanAsync(file, [s_a], ignoring, Token);

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => _ = await KnownHostsImport.ApplyAsync(plan, ignoring, DateTimeOffset.UnixEpoch, cancelled.Token));
		Assert.IsEmpty(ignoring.Added, "nothing was added after the cancel");
	}

	[TestMethod]
	public async Task Key_types_are_told_apart_as_they_are_written_and_not_by_case()
	{
		HostPublicKey lower = TestKeys.Key(1, "ssh-ed25519");
		HostPublicKey upper = TestKeys.Key(2, "SSH-ED25519");
		InMemoryHostKeyStore store = new();

		KnownHostsImportPlan both = await KnownHostsImport.PlanAsync(KnownHostsFile.Parse(Line("a.example", lower) + Line("a.example", upper)), [s_a], store, Token);

		KnownHostsImportItem item = Assert.ContainsSingle(both.Items);
		CollectionAssert.AreEqual(new[] { lower, upper }, item.ToAdd.ToArray(), "two types, one key of each");
		Assert.IsEmpty(item.Conflicts);

		await TrustAsync(store, s_b, upper, Token);
		KnownHostsImportPlan other = await KnownHostsImport.PlanAsync(KnownHostsFile.Parse(Line("b.example", lower)), [s_b], store, Token);

		KnownHostsImportItem second = Assert.ContainsSingle(other.Items);
		CollectionAssert.AreEqual(new[] { lower }, second.ToAdd.ToArray(), "the key that is trusted is of another type");
		Assert.IsEmpty(second.Conflicts);
	}

	[TestMethod]
	public async Task The_plan_counts_the_keys_and_the_hosts_that_they_are_for_separately()
	{
		KnownHostsFile file = KnownHostsFile.Parse(Line("a.example", s_one) + Line("a.example", s_rsa) + Line("b.example", s_two));

		KnownHostsImportPlan plan = await KnownHostsImport.PlanAsync(file, [s_a, s_b], new InMemoryHostKeyStore(), Token);

		Assert.AreEqual(3, plan.KeysToAdd);
		Assert.AreEqual(2, plan.HostsToAdd);
	}

	[TestMethod]
	public async Task An_empty_file_and_no_hosts_plan_nothing()
	{
		KnownHostsImportPlan none = await KnownHostsImport.PlanAsync(KnownHostsFile.Empty, [], new InMemoryHostKeyStore(), Token);
		KnownHostsImportPlan empty = await KnownHostsImport.PlanAsync(KnownHostsFile.Empty, [s_a], new InMemoryHostKeyStore(), Token);

		Assert.IsEmpty(none.Items);
		Assert.IsEmpty(none.NotInFile);
		Assert.IsEmpty(empty.Items);
		Assert.ContainsSingle(empty.NotInFile);
	}

	[TestMethod]
	public async Task Missing_arguments_are_refused()
	{
		InMemoryHostKeyStore store = new();
		KnownHostsImportPlan plan = new([], []);

		_ = await Assert.ThrowsAsync<ArgumentNullException>(async () => _ = await KnownHostsImport.PlanAsync(null!, [], store, Token));
		ArgumentNullException noHosts = await Assert.ThrowsAsync<ArgumentNullException>(async () => _ = await KnownHostsImport.PlanAsync(KnownHostsFile.Empty, null!, store, Token));
		Assert.AreEqual("hosts", noHosts.ParamName);
		_ = await Assert.ThrowsAsync<ArgumentNullException>(async () => _ = await KnownHostsImport.PlanAsync(KnownHostsFile.Empty, [], null!, Token));
		_ = await Assert.ThrowsAsync<ArgumentNullException>(async () => _ = await KnownHostsImport.ApplyAsync(null!, store, DateTimeOffset.UnixEpoch, Token));
		_ = await Assert.ThrowsAsync<ArgumentNullException>(async () => _ = await KnownHostsImport.ApplyAsync(plan, null!, DateTimeOffset.UnixEpoch, Token));
	}

	/// <summary>A store that keeps what was added and fails on request.</summary>
	private sealed class RecordingStore : IHostKeyStore
	{
		public List<TrustedHostKey> Added { get; } = [];

		public Exception? ReadFailure { get; init; }

		public Exception? WriteFailure { get; init; }

		public ValueTask<IReadOnlyList<HostPublicKey>> GetKeysAsync(HostEndpoint host, CancellationToken cancellationToken)
			=> ReadFailure is null ? ValueTask.FromResult<IReadOnlyList<HostPublicKey>>([]) : throw ReadFailure;

		public ValueTask AddAsync(TrustedHostKey key, CancellationToken cancellationToken)
		{
			if (WriteFailure is not null)
				throw WriteFailure;

			Added.Add(key);

			return ValueTask.CompletedTask;
		}

		public ValueTask<int> RemoveHostAsync(HostEndpoint host, CancellationToken cancellationToken)
			=> throw new NotSupportedException("An import never removes a key.");
	}
}
