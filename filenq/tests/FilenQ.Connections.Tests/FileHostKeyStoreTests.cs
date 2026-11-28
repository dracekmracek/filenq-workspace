// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.TestSupport;

namespace FilenQ.Connections.Tests;

/// <summary>
/// The file of trusted host keys: the rules of <see cref="IHostKeyStore"/> (the same as for the in-memory store), then what a file adds: it
/// survives a restart, a change never leaves half a file, several writers do not lose each other's keys, and a file that cannot be read is
/// an error and never an empty list.
/// </summary>
[TestClass]
public sealed class FileHostKeyStoreTests
{
	private static readonly HostEndpoint Host = new("example.com", 22);

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	// ---- The rules every store keeps ----

	[TestMethod]
	public async Task Unknown_host_has_no_keys_and_looking_does_not_create_a_file()
	{
		using TempDirectory directory = new("hostkeys");
		FileHostKeyStore store = new(directory.Combine("known.json"));

		Assert.IsEmpty(await store.GetKeysAsync(Host, Token));
		Assert.IsEmpty(await store.ListAsync(Token));
		Assert.IsEmpty(Directory.GetFileSystemEntries(directory.Path), "reading must not create anything");
	}

	[TestMethod]
	public async Task Added_keys_are_returned_and_deduplicated()
	{
		using TempDirectory directory = new("hostkeys");
		FileHostKeyStore store = new(directory.Combine("known.json"));

		await store.AddAsync(Trust(Host, TestKeys.Key(1)), Token);
		await store.AddAsync(Trust(Host, TestKeys.Key(1)), Token);
		await store.AddAsync(Trust(Host, TestKeys.Key(2, "ssh-rsa")), Token);

		Assert.HasCount(2, await store.GetKeysAsync(Host, Token));
	}

	[TestMethod]
	public async Task Host_name_is_normalized_but_port_is_part_of_the_identity()
	{
		using TempDirectory directory = new("hostkeys");
		FileHostKeyStore store = new(directory.Combine("known.json"));
		await store.AddAsync(Trust(new HostEndpoint("Example.COM.", 22), TestKeys.Key(1)), Token);

		Assert.HasCount(1, await store.GetKeysAsync(new HostEndpoint("example.com", 22), Token));
		Assert.IsEmpty(await store.GetKeysAsync(new HostEndpoint("example.com", 2222), Token), "another port is another server");
		Assert.IsEmpty(await store.GetKeysAsync(new HostEndpoint("other.example.com", 22), Token));
	}

	[TestMethod]
	public async Task Returned_lists_are_snapshots()
	{
		using TempDirectory directory = new("hostkeys");
		FileHostKeyStore store = new(directory.Combine("known.json"));
		await store.AddAsync(Trust(Host, TestKeys.Key(1)), Token);

		IReadOnlyList<HostPublicKey> snapshot = await store.GetKeysAsync(Host, Token);
		await store.AddAsync(Trust(Host, TestKeys.Key(2, "ssh-rsa")), Token);

		Assert.HasCount(1, snapshot);
		Assert.HasCount(2, await store.GetKeysAsync(Host, Token));
	}

	[TestMethod]
	public async Task Forgetting_a_host_removes_all_its_keys_and_only_its_keys()
	{
		using TempDirectory directory = new("hostkeys");
		FileHostKeyStore store = new(directory.Combine("known.json"));
		HostEndpoint a = new("a.example.com", 22);
		HostEndpoint b = new("b.example.com", 22);
		await store.AddAsync(Trust(a, TestKeys.Key(1)), Token);
		await store.AddAsync(Trust(a, TestKeys.Key(2, "ssh-rsa")), Token);
		await store.AddAsync(Trust(b, TestKeys.Key(3)), Token);

		Assert.AreEqual(2, await store.RemoveHostAsync(a, Token));
		Assert.AreEqual(0, await store.RemoveHostAsync(a, Token));

		Assert.IsEmpty(await store.GetKeysAsync(a, Token));
		Assert.HasCount(1, await store.GetKeysAsync(b, Token));
		Assert.HasCount(1, await new FileHostKeyStore(store.FilePath).GetKeysAsync(b, Token), "and it is gone from the file, not only from memory");
		Assert.IsEmpty(await new FileHostKeyStore(store.FilePath).GetKeysAsync(a, Token));
	}

	[TestMethod]
	public async Task Replacing_a_trusted_key_of_the_same_type_requires_forgetting_the_host_first()
	{
		using TempDirectory directory = new("hostkeys");
		FileHostKeyStore store = new(directory.Combine("known.json"));
		HostPublicKey original = TestKeys.Key(1);
		HostPublicKey replacement = TestKeys.Key(2);
		await store.AddAsync(Trust(Host, original), Token);
		byte[] before = await File.ReadAllBytesAsync(store.FilePath, Token);

		HostKeyConflictException conflict = await Assert.ThrowsAsync<HostKeyConflictException>(async () => await store.AddAsync(Trust(Host, replacement), Token));

		Assert.AreEqual(original, conflict.Trusted);
		Assert.AreEqual(replacement, conflict.Offered);
		CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(store.FilePath, Token), "a rejected add must not change the file");

		await store.RemoveHostAsync(Host, Token);
		await store.AddAsync(Trust(Host, replacement), Token);

		CollectionAssert.AreEqual(new[] { replacement }, (await store.GetKeysAsync(Host, Token)).ToArray());
	}

	[TestMethod]
	public async Task Keys_of_different_types_can_be_trusted_together()
	{
		using TempDirectory directory = new("hostkeys");
		FileHostKeyStore store = new(directory.Combine("known.json"));
		HostPublicKey ed25519 = TestKeys.Key(1);
		HostPublicKey rsa = TestKeys.Key(2, "ssh-rsa");

		await store.AddAsync(Trust(Host, ed25519), Token);
		await store.AddAsync(Trust(Host, rsa), Token);

		CollectionAssert.AreEquivalent(new[] { ed25519, rsa }, (await store.GetKeysAsync(Host, Token)).ToArray());
	}

	[TestMethod]
	public async Task Concurrent_adds_in_one_process_do_not_lose_or_duplicate_keys()
	{
		using TempDirectory directory = new("hostkeys");
		FileHostKeyStore store = new(directory.Combine("known.json"));

		await Parallel.ForAsync(0, 120, Token, async (i, ct) =>
		{
			int type = i % 8;
			await store.AddAsync(Trust(Host, TestKeys.Key((byte)type, $"x-test-key-{type}")), ct);
		});

		Assert.HasCount(8, await store.GetKeysAsync(Host, Token));
		Assert.HasCount(8, await new FileHostKeyStore(store.FilePath).GetKeysAsync(Host, Token));
	}

	[TestMethod]
	public async Task Two_stores_on_one_file_see_each_others_changes_at_once()
	{
		using TempDirectory directory = new("hostkeys");
		FileHostKeyStore first = new(directory.Combine("known.json"));
		FileHostKeyStore second = new(directory.Combine("known.json"));

		await first.AddAsync(Trust(Host, TestKeys.Key(1)), Token);
		Assert.HasCount(1, await second.GetKeysAsync(Host, Token));

		await second.AddAsync(Trust(Host, TestKeys.Key(2, "ssh-rsa")), Token);
		Assert.HasCount(2, await first.GetKeysAsync(Host, Token));

		await Task.WhenAll(
			Enumerable.Range(0, 60).Select(i => (i % 2 == 0 ? first : second).AddAsync(Trust(new HostEndpoint($"h{i}.example", 22), TestKeys.Key((byte)i)), Token).AsTask()));

		Assert.HasCount(62, await first.ListAsync(Token));
	}

	[TestMethod]
	public async Task A_canceled_call_does_nothing()
	{
		using TempDirectory directory = new("hostkeys");
		FileHostKeyStore store = new(directory.Combine("known.json"));
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await store.AddAsync(Trust(Host, TestKeys.Key(1)), canceled.Token));
		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await store.GetKeysAsync(Host, canceled.Token));
		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await store.RemoveHostAsync(Host, canceled.Token));
		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await store.ListAsync(canceled.Token));

		Assert.IsEmpty(Directory.GetFileSystemEntries(directory.Path));
	}

	[TestMethod]
	public async Task Arguments_are_checked()
	{
		using TempDirectory directory = new("hostkeys");
		FileHostKeyStore store = new(directory.Combine("known.json"));

		_ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await store.GetKeysAsync(null!, Token));
		_ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await store.AddAsync(null!, Token));
		_ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await store.RemoveHostAsync(null!, Token));
		_ = Assert.Throws<ArgumentException>(() => new FileHostKeyStore(null!));
		_ = Assert.Throws<ArgumentException>(() => new FileHostKeyStore(" "));
		_ = Assert.Throws<ArgumentException>(() => new FileHostKeyStore(directory.Path + Path.DirectorySeparatorChar));
	}

	[TestMethod]
	public void A_relative_path_is_made_full_when_the_store_is_made()
	{
		FileHostKeyStore store = new(Path.Combine("some", "known.json"));

		Assert.IsTrue(Path.IsPathFullyQualified(store.FilePath));
		Assert.AreEqual(Path.GetFullPath(Path.Combine("some", "known.json")), store.FilePath);
	}

	// ---- What a file adds: it survives, and it is the format that is written ----

	[TestMethod]
	public async Task Trusted_keys_survive_a_new_store_and_keep_their_time_in_utc()
	{
		using TempDirectory directory = new("hostkeys");
		HostEndpoint other = new("[2001:db8::1]", 2222);
		DateTimeOffset local = new DateTimeOffset(2026, 11, 20, 23, 30, 0, TimeSpan.FromHours(2)).AddTicks(1234567);
		HostPublicKey key = TestKeys.Key(7);

		await new FileHostKeyStore(directory.Combine("known.json")).AddAsync(new TrustedHostKey(other, key, local), Token);

		string json = await File.ReadAllTextAsync(directory.Combine("known.json"), Token);
		Assert.Contains("21:30:00.1234567+00:00", json, StringComparison.Ordinal, "the file holds UTC, whatever offset the caller had");
		Assert.DoesNotContain("+02:00", json, StringComparison.Ordinal);

		IReadOnlyList<TrustedHostKey> listed = await new FileHostKeyStore(directory.Combine("known.json")).ListAsync(Token);

		Assert.HasCount(1, listed);
		Assert.AreEqual(other, listed[0].Host);
		Assert.AreEqual(key, listed[0].Key);
		Assert.AreEqual(local, listed[0].AddedAtUtc, "the same moment");
		Assert.AreEqual(TimeSpan.Zero, listed[0].AddedAtUtc.Offset, "stored in UTC");
		Assert.AreEqual(local.UtcTicks, listed[0].AddedAtUtc.UtcTicks, "to the tick");
	}

	[TestMethod]
	public async Task The_file_is_json_of_version_one_that_a_person_can_read()
	{
		using TempDirectory directory = new("hostkeys");
		FileHostKeyStore store = new(directory.Combine("known.json"));
		HostPublicKey key = TestKeys.Key(3);
		await store.AddAsync(new TrustedHostKey(new HostEndpoint("Example.com", 2222), key, new DateTimeOffset(2026, 11, 20, 10, 11, 12, TimeSpan.Zero)), Token);

		string json = await File.ReadAllTextAsync(store.FilePath, Token);

		Assert.AreEqual(
			$$"""
			{
			  "version": 1,
			  "hosts": [
			    {
			      "host": "example.com",
			      "port": 2222,
			      "keys": [
			        {
			          "type": "ssh-ed25519",
			          "key": "{{Convert.ToBase64String(key.AsSpan())}}",
			          "fingerprint": "{{key.FingerprintSha256}}",
			          "addedUtc": "2026-11-20T10:11:12+00:00"
			        }
			      ]
			    }
			  ]
			}
			""".ReplaceLineEndings("\n"),
			json.ReplaceLineEndings("\n"));
	}

	[TestMethod]
	public async Task A_file_in_the_documented_format_is_read_whoever_wrote_it()
	{
		using TempDirectory directory = new("hostkeys");
		HostPublicKey key = TestKeys.Key(9, "ssh-rsa");
		string path = directory.Combine("known.json");
		await File.WriteAllTextAsync(
			path,
			$$"""
			{"version":1,"hosts":[
			  {"host":"b.example","port":22,"keys":[]},
			  {"host":"a.example","port":22,"keys":[{"type":"ssh-rsa","key":"{{Convert.ToBase64String(key.AsSpan())}}","fingerprint":"{{key.FingerprintSha256}}","addedUtc":"2026-01-02T03:04:05.5+01:00"}]}
			]}
			""",
			Token);
		FileHostKeyStore store = new(path);

		IReadOnlyList<TrustedHostKey> listed = await store.ListAsync(Token);

		Assert.HasCount(1, listed, "a host without keys is a host that is not known");
		Assert.AreEqual(new HostEndpoint("a.example", 22), listed[0].Host);
		Assert.AreEqual(key, listed[0].Key);
		Assert.AreEqual(new DateTimeOffset(2026, 1, 2, 2, 4, 5, 500, TimeSpan.Zero), listed[0].AddedAtUtc);
		Assert.AreEqual(TimeSpan.Zero, listed[0].AddedAtUtc.Offset, "a time written with another offset is read as UTC");
		Assert.IsEmpty(await store.GetKeysAsync(new HostEndpoint("b.example", 22), Token));

		byte[] before = await File.ReadAllBytesAsync(path, Token);
		Assert.AreEqual(0, await store.RemoveHostAsync(new HostEndpoint("b.example", 22), Token), "nothing to forget for a host without keys");
		CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(path, Token), "and the file is left as it is");
	}

	[TestMethod]
	public async Task The_list_is_in_order_of_host_port_and_type_whatever_order_the_file_has()
	{
		using TempDirectory directory = new("hostkeys");
		HostPublicKey rsa = TestKeys.Key(1, "ssh-rsa");
		HostPublicKey ed25519 = TestKeys.Key(2);
		string path = directory.Combine("known.json");
		await File.WriteAllTextAsync(
			path,
			$$"""
			{"version":1,"hosts":[
			  {"host":"b.example","port":22,"keys":[{{Entry(rsa)}}]},
			  {"host":"a.example","port":2222,"keys":[{{Entry(ed25519)}}]},
			  {"host":"a.example","port":22,"keys":[{{Entry(rsa)}},{{Entry(ed25519)}}]}
			]}
			""",
			Token);

		IReadOnlyList<TrustedHostKey> listed = await new FileHostKeyStore(path).ListAsync(Token);

		CollectionAssert.AreEqual(
			new[] { "a.example:22 ssh-ed25519", "a.example:22 ssh-rsa", "a.example:2222 ssh-ed25519", "b.example:22 ssh-rsa" },
			listed.Select(trusted => $"{trusted.Host.Host}:{trusted.Host.Port} {trusted.Key.KeyType}").ToArray());

		static string Entry(HostPublicKey key)
			=> $$"""{"type":"{{key.KeyType}}","key":"{{Convert.ToBase64String(key.AsSpan())}}","fingerprint":"{{key.FingerprintSha256}}","addedUtc":"2026-01-02T03:04:05+00:00"}""";
	}

	[TestMethod]
	public async Task The_first_change_creates_the_folders_the_file_and_its_lock_and_nothing_else()
	{
		using TempDirectory directory = new("hostkeys");
		string path = Path.Combine(directory.Path, "a", "b", "known.json");

		await new FileHostKeyStore(path).AddAsync(Trust(Host, TestKeys.Key(1)), Token);

		CollectionAssert.AreEquivalent(
			new[] { "known.json", "known.json.lock" },
			Directory.GetFileSystemEntries(Path.GetDirectoryName(path)!).Select(Path.GetFileName).ToArray(),
			"no temporary file and no backup of nothing");
	}

	[TestMethod]
	public async Task The_list_before_the_last_change_is_kept_as_a_backup()
	{
		using TempDirectory directory = new("hostkeys");
		FileHostKeyStore store = new(directory.Combine("known.json"));
		await store.AddAsync(Trust(Host, TestKeys.Key(1)), Token);
		byte[] afterFirst = await File.ReadAllBytesAsync(store.FilePath, Token);

		await store.AddAsync(Trust(new HostEndpoint("other.example", 22), TestKeys.Key(2)), Token);
		byte[] afterSecond = await File.ReadAllBytesAsync(store.FilePath, Token);

		CollectionAssert.AreEqual(afterFirst, await File.ReadAllBytesAsync(store.FilePath + ".bak", Token));
		CollectionAssert.AreNotEqual(afterFirst, afterSecond);
		Assert.HasCount(1, await new FileHostKeyStore(store.FilePath + ".bak").ListAsync(Token), "the backup is a file that reads like the original");
	}

	[TestMethod]
	public async Task A_change_that_changes_nothing_does_not_touch_the_file()
	{
		using TempDirectory directory = new("hostkeys");
		FileHostKeyStore store = new(directory.Combine("known.json"));
		await store.AddAsync(Trust(Host, TestKeys.Key(1)), Token);
		byte[] before = await File.ReadAllBytesAsync(store.FilePath, Token);
		DateTime modified = File.GetLastWriteTimeUtc(store.FilePath);
		await Task.Delay(50, Token);

		await store.AddAsync(Trust(Host, TestKeys.Key(1)), Token);
		Assert.AreEqual(0, await store.RemoveHostAsync(new HostEndpoint("unknown.example", 22), Token));

		CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(store.FilePath, Token));
		Assert.AreEqual(modified, File.GetLastWriteTimeUtc(store.FilePath));
		Assert.IsFalse(File.Exists(store.FilePath + ".bak"), "no change, no backup");
	}

	[TestMethod]
	public async Task Reading_never_writes()
	{
		using TempDirectory directory = new("hostkeys");
		FileHostKeyStore store = new(directory.Combine("known.json"));
		await store.AddAsync(Trust(Host, TestKeys.Key(1)), Token);
		byte[] before = await File.ReadAllBytesAsync(store.FilePath, Token);
		DateTime modified = File.GetLastWriteTimeUtc(store.FilePath);
		await Task.Delay(50, Token);

		_ = await store.GetKeysAsync(Host, Token);
		_ = await store.ListAsync(Token);

		CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(store.FilePath, Token));
		Assert.AreEqual(modified, File.GetLastWriteTimeUtc(store.FilePath));
	}

	[TestMethod]
	public async Task The_file_is_the_same_whatever_order_the_keys_came_in()
	{
		using TempDirectory directory = new("hostkeys");
		(HostEndpoint Host, HostPublicKey Key)[] keys =
		[
			(new HostEndpoint("b.example", 22), TestKeys.Key(1)),
			(new HostEndpoint("a.example", 2222), TestKeys.Key(2)),
			(new HostEndpoint("a.example", 22), TestKeys.Key(3)),
			(new HostEndpoint("a.example", 22), TestKeys.Key(4, "ssh-rsa")),
		];
		DateTimeOffset when = new(2026, 11, 20, 0, 0, 0, TimeSpan.Zero);
		FileHostKeyStore forward = new(directory.Combine("forward.json"));
		FileHostKeyStore backward = new(directory.Combine("backward.json"));

		foreach ((HostEndpoint host, HostPublicKey key) in keys)
			await forward.AddAsync(new TrustedHostKey(host, key, when), Token);

		foreach ((HostEndpoint host, HostPublicKey key) in keys.Reverse())
			await backward.AddAsync(new TrustedHostKey(host, key, when), Token);

		Assert.AreEqual(await File.ReadAllTextAsync(forward.FilePath, Token), await File.ReadAllTextAsync(backward.FilePath, Token));
		CollectionAssert.AreEqual(
			new[] { "a.example:22:ssh-ed25519", "a.example:22:ssh-rsa", "a.example:2222:ssh-ed25519", "b.example:22:ssh-ed25519" },
			(await forward.ListAsync(Token)).Select(trusted => $"{trusted.Host.Host}:{trusted.Host.Port}:{trusted.Key.KeyType}").ToArray(),
			"listed by host, then port, then key type");
	}

	[TestMethod]
	public async Task Many_changes_leave_no_temporary_files()
	{
		using TempDirectory directory = new("hostkeys");
		FileHostKeyStore store = new(directory.Combine("known.json"));

		for (int i = 0; i < 40; i++)
			await store.AddAsync(Trust(new HostEndpoint($"h{i}.example", 22), TestKeys.Key((byte)i)), Token);

		CollectionAssert.AreEquivalent(
			new[] { "known.json", "known.json.bak", "known.json.lock" },
			Directory.GetFileSystemEntries(directory.Path).Select(Path.GetFileName).ToArray());
	}

	// ---- A failed change leaves the file as it was ----

	[TestMethod]
	public async Task A_crash_before_the_replacement_leaves_the_file_as_it_was_and_no_temporary_file_behind()
	{
		using TempDirectory directory = new("hostkeys");
		FileHostKeyStore store = new(directory.Combine("known.json"));
		await store.AddAsync(Trust(Host, TestKeys.Key(1)), Token);
		byte[] before = await File.ReadAllBytesAsync(store.FilePath, Token);
		store.BeforeReplace = () => throw new IOException("the power went out");

		IOException failure = await Assert.ThrowsAsync<IOException>(async () => await store.AddAsync(Trust(new HostEndpoint("other.example", 22), TestKeys.Key(2)), Token));

		Assert.AreEqual("the power went out", failure.Message);
		CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(store.FilePath, Token));
		CollectionAssert.AreEquivalent(
			new[] { "known.json", "known.json.lock" },
			Directory.GetFileSystemEntries(directory.Path).Select(Path.GetFileName).ToArray());
		Assert.IsEmpty(await store.GetKeysAsync(new HostEndpoint("other.example", 22), Token));

		store.BeforeReplace = null;
		await store.AddAsync(Trust(new HostEndpoint("other.example", 22), TestKeys.Key(2)), Token);
		Assert.HasCount(1, await store.GetKeysAsync(new HostEndpoint("other.example", 22), Token), "and the next change works");
	}

	[TestMethod]
	public async Task A_failed_first_change_leaves_no_file_at_all()
	{
		using TempDirectory directory = new("hostkeys");
		FileHostKeyStore store = new(directory.Combine("known.json")) { BeforeReplace = () => throw new IOException("the disk is full") };

		_ = await Assert.ThrowsAsync<IOException>(async () => await store.AddAsync(Trust(Host, TestKeys.Key(1)), Token));

		Assert.IsFalse(File.Exists(store.FilePath));
		Assert.IsEmpty(await store.GetKeysAsync(Host, Token));
	}

	[TestMethod]
	public async Task A_place_that_is_a_folder_is_an_error_and_not_an_empty_list()
	{
		using TempDirectory directory = new("hostkeys");
		string path = directory.Combine("known.json");
		_ = Directory.CreateDirectory(path);
		FileHostKeyStore store = new(path);

		_ = await Assert.ThrowsAsync<UnauthorizedAccessException>(async () => await store.GetKeysAsync(Host, Token));
		_ = await Assert.ThrowsAsync<UnauthorizedAccessException>(async () => await store.AddAsync(Trust(Host, TestKeys.Key(1)), Token));

		Assert.IsEmpty(Directory.GetFileSystemEntries(path));
		CollectionAssert.AreEquivalent(
			new[] { "known.json", "known.json.lock" },
			Directory.GetFileSystemEntries(directory.Path).Select(Path.GetFileName).ToArray());
	}

	// ---- A file that cannot be read is an error, never an empty list ----

	[TestMethod]
	[DataRow("not json at all")]
	[DataRow("")]
	[DataRow("   \n")]
	[DataRow("[]")]
	[DataRow("null")]
	[DataRow("{}")]
	[DataRow("{\"version\": 1}")]
	[DataRow("{\"version\": 1, \"hosts\": {}}")]
	[DataRow("{\"version\": 1, \"hosts\": null}")]
	[DataRow("{\"version\": 1, \"hosts\": [], \"extra\": true}")]
	[DataRow("{\"version\": 1, \"hosts\": [], \"\\ud800\": true}")]
	[DataRow("{\"\\udc00\": 1, \"version\": 1, \"hosts\": []}")]
	[DataRow("{\"version\": 1, \"hosts\": [{\"\\ud83d\": 1, \"host\": \"a.example\", \"port\": 22, \"keys\": []}]}")]
	[DataRow("{\"version\": 1, \"hosts\": [{\"host\": \"\\ud800\", \"port\": 22, \"keys\": []}]}")]
	[DataRow("{\"version\": 1, \"hosts\": [],}")]
	[DataRow("{\"version\": 1, /* comment */ \"hosts\": []}")]
	[DataRow("{\"version\": 0, \"hosts\": []}")]
	[DataRow("{\"version\": -3, \"hosts\": []}")]
	[DataRow("{\"version\": \"1\", \"hosts\": []}")]
	[DataRow("{\"version\": 1.5, \"hosts\": []}")]
	[DataRow("{\"version\": 1, \"hosts\": [{\"host\": \"a.example\", \"port\": 22}]}")]
	[DataRow("{\"version\": 1, \"hosts\": [{\"host\": \"a.example\", \"port\": 22, \"keys\": null}]}")]
	[DataRow("{\"version\": 1, \"hosts\": [{\"host\": null, \"port\": 22, \"keys\": []}]}")]
	[DataRow("{\"version\": 1, \"hosts\": [{\"host\": \"\", \"port\": 22, \"keys\": []}]}")]
	[DataRow("{\"version\": 1, \"hosts\": [{\"host\": \"a.example\", \"port\": 0, \"keys\": []}]}")]
	[DataRow("{\"version\": 1, \"hosts\": [{\"host\": \"a.example\", \"port\": 65536, \"keys\": []}]}")]
	[DataRow("{\"version\": 1, \"hosts\": [{\"host\": \"a.example\", \"port\": \"22\", \"keys\": []}]}")]
	[DataRow("{\"version\": 1, \"hosts\": [{\"host\": \"a.example\", \"port\": 22, \"keys\": []}, {\"host\": \"A.Example.\", \"port\": 22, \"keys\": []}]}")]
	public async Task A_file_that_is_not_a_list_of_host_keys_is_an_error_for_every_call_and_stays_as_it_is(string content)
	{
		using TempDirectory directory = new("hostkeys");
		string path = directory.Combine("known.json");
		await File.WriteAllTextAsync(path, content, Token);

		await AssertUnusableAsync(path, content);
	}

	[TestMethod]
	public async Task A_file_with_a_damaged_key_is_an_error_for_every_call_and_stays_as_it_is()
	{
		using TempDirectory directory = new("hostkeys");
		FileHostKeyStore source = new(directory.Combine("source.json"));
		HostPublicKey key = TestKeys.Key(5);
		HostPublicKey other = TestKeys.Key(6, "ssh-rsa");
		await source.AddAsync(Trust(Host, key), Token);
		string good = await File.ReadAllTextAsync(source.FilePath, Token);
		string keyText = Convert.ToBase64String(key.AsSpan());

		(string Name, string Content)[] damaged =
		[
			("truncated", good[..(good.Length / 2)]),
			("a key that is not base64", good.Replace(keyText, "!!!not base64!!!", StringComparison.Ordinal)),
			("a key that is not a key", good.Replace(keyText, "AAAA", StringComparison.Ordinal)),
			("a type that is not the key's", good.Replace("\"ssh-ed25519\"", "\"ssh-rsa\"", StringComparison.Ordinal)),
			("another key's fingerprint", good.Replace(key.FingerprintSha256, other.FingerprintSha256, StringComparison.Ordinal)),
			("a fingerprint changed by a letter", good.Replace(key.FingerprintSha256, key.FingerprintSha256[..^1] + (key.FingerprintSha256[^1] == 'A' ? 'B' : 'A'), StringComparison.Ordinal)),
			("a missing fingerprint", good.Replace("\"fingerprint\"", "\"fingerprinted\"", StringComparison.Ordinal)),
			("a time that is not a time", good.Replace("+00:00", "+00:00x", StringComparison.Ordinal)),
		];

		foreach ((string name, string content) in damaged)
		{
			Assert.AreNotEqual(good, content, $"the damage '{name}' must change something");

			string path = directory.Combine("damaged.json");
			await File.WriteAllTextAsync(path, content, Token);

			await AssertUnusableAsync(path, content, name);
		}
	}

	[TestMethod]
	public async Task A_host_listed_twice_or_with_two_keys_of_one_type_is_an_error()
	{
		using TempDirectory directory = new("hostkeys");
		HostPublicKey first = TestKeys.Key(1);
		HostPublicKey second = TestKeys.Key(2);
		string KeyJson(HostPublicKey key) => $$"""{"type":"{{key.KeyType}}","key":"{{Convert.ToBase64String(key.AsSpan())}}","fingerprint":"{{key.FingerprintSha256}}","addedUtc":"2026-01-01T00:00:00+00:00"}""";

		string[] contents =
		[
			$$"""{"version":1,"hosts":[{"host":"a.example","port":22,"keys":[{{KeyJson(first)}}]},{"host":"a.example","port":22,"keys":[{{KeyJson(second)}}]}]}""",
			$$"""{"version":1,"hosts":[{"host":"a.example","port":22,"keys":[{{KeyJson(first)}},{{KeyJson(second)}}]}]}""",
			$$"""{"version":1,"hosts":[{"host":"a.example","port":22,"keys":[{{KeyJson(first)}},{{KeyJson(first)}}]}]}""",
		];

		for (int i = 0; i < contents.Length; i++)
		{
			string path = directory.Combine($"duplicates-{i}.json");
			await File.WriteAllTextAsync(path, contents[i], Token);

			await AssertUnusableAsync(path, contents[i], $"case {i}");
		}
	}

	[TestMethod]
	public async Task A_host_may_hold_many_keys_of_different_types_but_not_thousands()
	{
		using TempDirectory directory = new("hostkeys");
		string KeyJson(int i)
		{
			HostPublicKey key = TestKeys.Key((byte)i, $"x-test-key-{i}");
			return $$"""{"type":"{{key.KeyType}}","key":"{{Convert.ToBase64String(key.AsSpan())}}","fingerprint":"{{key.FingerprintSha256}}","addedUtc":"2026-01-01T00:00:00+00:00"}""";
		}

		string few = $$"""{"version":1,"hosts":[{"host":"a.example","port":22,"keys":[{{string.Join(',', Enumerable.Range(0, 32).Select(KeyJson))}}]}]}""";
		string many = $$"""{"version":1,"hosts":[{"host":"a.example","port":22,"keys":[{{string.Join(',', Enumerable.Range(0, 33).Select(KeyJson))}}]}]}""";

		string path = directory.Combine("known.json");
		await File.WriteAllTextAsync(path, few, Token);
		Assert.HasCount(32, await new FileHostKeyStore(path).GetKeysAsync(new HostEndpoint("a.example", 22), Token));

		await File.WriteAllTextAsync(path, many, Token);
		await AssertUnusableAsync(path, many);
	}

	[TestMethod]
	public async Task A_file_of_more_than_sixteen_mebibytes_is_not_read()
	{
		using TempDirectory directory = new("hostkeys");
		string path = directory.Combine("known.json");
		await using (FileStream stream = new(path, FileMode.Create, FileAccess.Write))
			stream.SetLength((16 * 1024 * 1024) + 1);

		FileHostKeyStore store = new(path);

		HostKeyStoreCorruptException corrupt = await Assert.ThrowsAsync<HostKeyStoreCorruptException>(async () => await store.GetKeysAsync(Host, Token));
		Assert.Contains("larger than 16 MiB", corrupt.Message, StringComparison.Ordinal);
		Assert.AreEqual((16L * 1024 * 1024) + 1, new FileInfo(path).Length);

		await using (FileStream stream = new(path, FileMode.Open, FileAccess.Write))
			stream.SetLength(16 * 1024 * 1024);

		corrupt = await Assert.ThrowsAsync<HostKeyStoreCorruptException>(async () => await store.GetKeysAsync(Host, Token));
		Assert.DoesNotContain("larger than", corrupt.Message, StringComparison.Ordinal, "16 MiB itself is read (and is no JSON)");
	}

	[TestMethod]
	public async Task A_file_of_a_newer_version_is_refused_and_left_alone()
	{
		using TempDirectory directory = new("hostkeys");
		string path = directory.Combine("known.json");
		string content = "{\"version\": 2, \"servers\": {\"a.example\": [\"anything the next version writes\"]}}";
		await File.WriteAllTextAsync(path, content, Token);
		FileHostKeyStore store = new(path);

		HostKeyStoreTooNewException tooNew = await Assert.ThrowsAsync<HostKeyStoreTooNewException>(async () => await store.GetKeysAsync(Host, Token));

		Assert.AreEqual(2, tooNew.Version);
		Assert.AreEqual(FileHostKeyStore.FormatVersion, tooNew.SupportedVersion);
		Assert.AreEqual(path, tooNew.FilePath);

		_ = await Assert.ThrowsAsync<HostKeyStoreTooNewException>(async () => await store.AddAsync(Trust(Host, TestKeys.Key(1)), Token));
		_ = await Assert.ThrowsAsync<HostKeyStoreTooNewException>(async () => await store.RemoveHostAsync(Host, Token));
		_ = await Assert.ThrowsAsync<HostKeyStoreTooNewException>(async () => await store.ListAsync(Token));

		Assert.AreEqual(content, await File.ReadAllTextAsync(path, Token));
		Assert.IsFalse(File.Exists(path + ".bak"));
	}

	[TestMethod]
	public async Task What_is_wrong_with_the_file_is_said_without_the_names_in_it()
	{
		using TempDirectory directory = new("hostkeys");
		FileHostKeyStore source = new(directory.Combine("source.json"));
		HostEndpoint secret = new("secret-database.internal.example", 22);
		HostPublicKey key = TestKeys.Key(1);
		await source.AddAsync(Trust(secret, key), Token);
		string good = await File.ReadAllTextAsync(source.FilePath, Token);
		string path = directory.Combine("known.json");
		await File.WriteAllTextAsync(path, good.Replace(key.FingerprintSha256, TestKeys.Key(2).FingerprintSha256, StringComparison.Ordinal), Token);
		CapturingLogger logger = new();

		HostKeyStoreCorruptException corrupt = await Assert.ThrowsAsync<HostKeyStoreCorruptException>(async () => await new FileHostKeyStore(path, logger).GetKeysAsync(secret, Token));

		Assert.Contains("fingerprint", corrupt.Message, StringComparison.Ordinal);
		Assert.AreEqual(path, corrupt.FilePath);
		Assert.DoesNotContain("secret-database", corrupt.Message, StringComparison.Ordinal);
		Assert.IsFalse(logger.Messages.Any(message => message.Contains("secret-database", StringComparison.Ordinal) || message.Contains(path, StringComparison.Ordinal)), "the log names neither hosts nor the file");
	}

	// ---- Several writers ----

	[TestMethod]
	public async Task A_change_waits_for_the_lock_and_goes_through_when_it_is_let_go()
	{
		using TempDirectory directory = new("hostkeys");
		FileHostKeyStore store = new(directory.Combine("known.json")) { LockTimeout = TimeSpan.FromSeconds(30) };
		await store.AddAsync(Trust(Host, TestKeys.Key(1)), Token);

		FileStream held = HoldLock(store);
		Task pending;

		try
		{
			pending = store.AddAsync(Trust(new HostEndpoint("other.example", 22), TestKeys.Key(2)), Token).AsTask();
			await Task.Delay(400, Token);

			Assert.IsFalse(pending.IsCompleted, "the other holder has the lock");
			Assert.HasCount(1, await store.ListAsync(Token), "and nothing was written meanwhile");
		}
		finally
		{
			await held.DisposeAsync();
		}

		await pending.WaitAsync(TimeSpan.FromSeconds(20), Token);
		Assert.HasCount(2, await store.ListAsync(Token));
	}

	[TestMethod]
	public async Task A_change_gives_up_when_the_lock_is_held_too_long_and_changes_nothing()
	{
		using TempDirectory directory = new("hostkeys");
		FileHostKeyStore store = new(directory.Combine("known.json")) { LockTimeout = TimeSpan.FromMilliseconds(250) };
		await store.AddAsync(Trust(Host, TestKeys.Key(1)), Token);
		byte[] before = await File.ReadAllBytesAsync(store.FilePath, Token);

		await using (FileStream held = HoldLock(store))
		{
			long started = System.Diagnostics.Stopwatch.GetTimestamp();

			HostKeyStoreLockedException locked = await Assert.ThrowsAsync<HostKeyStoreLockedException>(
				async () => await store.AddAsync(Trust(new HostEndpoint("other.example", 22), TestKeys.Key(2)), Token));

			Assert.AreEqual(store.FilePath, locked.FilePath);
			Assert.IsInstanceOfType<IOException>(locked.InnerException);
			Assert.IsGreaterThanOrEqualTo(200, (int)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, "it waited");
			_ = await Assert.ThrowsAsync<HostKeyStoreLockedException>(async () => await store.RemoveHostAsync(Host, Token));
		}

		CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(store.FilePath, Token));
		await store.RemoveHostAsync(Host, Token);
		Assert.IsEmpty(await store.ListAsync(Token), "and it works again when the lock is let go");
	}

	[TestMethod]
	public async Task A_change_that_waits_for_the_lock_can_be_canceled()
	{
		using TempDirectory directory = new("hostkeys");
		FileHostKeyStore store = new(directory.Combine("known.json")) { LockTimeout = TimeSpan.FromSeconds(60) };
		await store.AddAsync(Trust(Host, TestKeys.Key(1)), Token);

		await using FileStream held = HoldLock(store);
		using CancellationTokenSource cancel = new();
		Task pending = store.AddAsync(Trust(new HostEndpoint("other.example", 22), TestKeys.Key(2)), cancel.Token).AsTask();
		await Task.Delay(200, Token);
		await cancel.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await pending.WaitAsync(TimeSpan.FromSeconds(20), Token));
	}

	[TestMethod]
	public async Task Reading_does_not_wait_for_the_lock()
	{
		using TempDirectory directory = new("hostkeys");
		FileHostKeyStore store = new(directory.Combine("known.json")) { LockTimeout = TimeSpan.FromSeconds(60) };
		await store.AddAsync(Trust(Host, TestKeys.Key(1)), Token);

		await using FileStream held = HoldLock(store);

		Assert.HasCount(1, await store.GetKeysAsync(Host, Token).AsTask().WaitAsync(TimeSpan.FromSeconds(10), Token));
		Assert.HasCount(1, await store.ListAsync(Token).AsTask().WaitAsync(TimeSpan.FromSeconds(10), Token));
	}

	[TestMethod]
	public async Task Readers_see_the_old_list_or_the_new_one_never_a_half_written_file_while_writers_work()
	{
		using TempDirectory directory = new("hostkeys");
		FileHostKeyStore writer = new(directory.Combine("known.json"));
		await writer.AddAsync(Trust(Host, TestKeys.Key(0)), Token);
		using CancellationTokenSource stop = new();
		int reads = 0;

		Task[] readers = [.. Enumerable.Range(0, 3).Select(_ => Task.Run(
			async () =>
			{
				FileHostKeyStore reader = new(directory.Combine("known.json"));
				int previous = 0;

				while (!stop.IsCancellationRequested)
				{
					int count = (await reader.ListAsync(Token)).Count;

					Assert.IsGreaterThanOrEqualTo(previous, count, "a key that was seen does not go away");
					Assert.IsGreaterThanOrEqualTo(1, count);
					previous = count;
					_ = Interlocked.Increment(ref reads);
				}
			},
			Token))];

		for (int i = 1; i <= 60; i++)
			await writer.AddAsync(Trust(new HostEndpoint($"h{i}.example", 22), TestKeys.Key((byte)i)), Token);

		await stop.CancelAsync();
		await Task.WhenAll(readers);

		Assert.IsGreaterThan(10, reads, "the readers did run while the writer worked");
		Assert.HasCount(61, await writer.ListAsync(Token));
	}

	// ---- Who may read the file ----

	[TestMethod]
	public async Task On_unix_the_file_its_backup_its_lock_and_the_folders_it_made_belong_to_the_user_alone()
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("Unix file modes do not exist on Windows; the file there inherits the permissions of the folder it is kept in.");

			return;
		}

		using TempDirectory directory = new("hostkeys");
		string path = Path.Combine(directory.Path, "made", "known.json");
		FileHostKeyStore store = new(path);

		await store.AddAsync(Trust(Host, TestKeys.Key(1)), Token);
		await store.AddAsync(Trust(new HostEndpoint("other.example", 22), TestKeys.Key(2)), Token);

		const UnixFileMode privateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
		Assert.AreEqual(privateFile, File.GetUnixFileMode(path));
		Assert.AreEqual(privateFile, File.GetUnixFileMode(path + ".bak"));
		Assert.AreEqual(privateFile, File.GetUnixFileMode(path + ".lock"));
		Assert.AreEqual(privateFile | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.GetDirectoryName(path)!));
	}

	[TestMethod]
	public async Task An_existing_folder_keeps_its_permissions()
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("Unix file modes do not exist on Windows.");

			return;
		}

		using TempDirectory directory = new("hostkeys");
		const UnixFileMode shared = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute;
		File.SetUnixFileMode(directory.Path, shared);

		await new FileHostKeyStore(directory.Combine("known.json")).AddAsync(Trust(Host, TestKeys.Key(1)), Token);

		Assert.AreEqual(shared, File.GetUnixFileMode(directory.Path), "only a folder the store makes is private");
	}

	// ---- Helpers ----

	private static TrustedHostKey Trust(HostEndpoint host, HostPublicKey key)
		=> new(host, key, DateTimeOffset.UtcNow);

	/// <summary>Holds the lock file as another process would.</summary>
	private static FileStream HoldLock(FileHostKeyStore store)
	{
		_ = Directory.CreateDirectory(Path.GetDirectoryName(store.FilePath)!);

		return new FileStream(store.FilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
	}

	/// <summary>Every call fails with the exception for a file that is damaged, and the file is as it was: not rewritten, not backed up, not removed.</summary>
	private async Task AssertUnusableAsync(string path, string content, string? what = null)
	{
		FileHostKeyStore store = new(path);
		HostEndpoint host = new("a.example", 22);
		string context = what is null ? content : $"{what}: {content}";

		HostKeyStoreCorruptException get = await Assert.ThrowsAsync<HostKeyStoreCorruptException>(async () => await store.GetKeysAsync(host, Token), context);
		_ = await Assert.ThrowsAsync<HostKeyStoreCorruptException>(async () => await store.ListAsync(Token), context);
		_ = await Assert.ThrowsAsync<HostKeyStoreCorruptException>(async () => await store.AddAsync(Trust(host, TestKeys.Key(1)), Token), context);
		_ = await Assert.ThrowsAsync<HostKeyStoreCorruptException>(async () => await store.RemoveHostAsync(host, Token), context);

		Assert.AreEqual(path, get.FilePath);
		Assert.AreEqual(content, await File.ReadAllTextAsync(path, Token), $"the file must not be rewritten ({context})");
		Assert.IsFalse(File.Exists(path + ".bak"), "a damaged file is never made the backup of the good one");
		Assert.IsFalse(Directory.GetFileSystemEntries(Path.GetDirectoryName(path)!).Any(entry => entry.EndsWith(".tmp", StringComparison.Ordinal)));
	}
}
