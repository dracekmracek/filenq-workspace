// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.Connections.HostKeys;
using FilenQ.TestSupport;

namespace FilenQ.Connections.Tests;

/// <summary>
/// A file that a person changed with an editor, or with a script of Windows PowerShell 5.1, may start with a byte order mark. That is not damage: the file is read as it is, and the next write has none. Text in
/// UTF-16 is not read, and the message says why.
/// </summary>
[TestClass]
public sealed class FileHostKeyStoreByteOrderMarkTests
{
	private static readonly HostEndpoint Host = new("example.com", 22);
	private static readonly byte[] Utf8Mark = [0xEF, 0xBB, 0xBF];

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	[TestMethod]
	public async Task A_file_with_a_byte_order_mark_is_read_like_the_same_file_without_one()
	{
		using TempDirectory directory = new("hostkeys");
		byte[] good = await WriteGoodFileAsync(directory.Combine("plain.json"));
		string marked = directory.Combine("marked.json");
		await File.WriteAllBytesAsync(marked, [.. Utf8Mark, .. good], Token);

		IReadOnlyList<TrustedHostKey> expected = await new FileHostKeyStore(directory.Combine("plain.json")).ListAsync(Token);
		IReadOnlyList<TrustedHostKey> found = await new FileHostKeyStore(marked).ListAsync(Token);

		Assert.HasCount(2, found);
		Assert.HasCount(expected.Count, found);

		for (int i = 0; i < expected.Count; i++)
		{
			Assert.AreEqual(expected[i].Host, found[i].Host);
			Assert.AreEqual(expected[i].Key.FingerprintSha256, found[i].Key.FingerprintSha256);
			Assert.AreEqual(expected[i].Key.KeyType, found[i].Key.KeyType);
			Assert.AreEqual(expected[i].AddedAtUtc.UtcTicks, found[i].AddedAtUtc.UtcTicks);
		}

		Assert.HasCount(2, await new FileHostKeyStore(marked).GetKeysAsync(Host, Token));
	}

	[TestMethod]
	public async Task A_change_to_a_file_with_a_byte_order_mark_keeps_what_it_held_and_writes_none()
	{
		using TempDirectory directory = new("hostkeys");
		string path = directory.Combine("marked.json");
		byte[] good = await WriteGoodFileAsync(path);
		await File.WriteAllBytesAsync(path, [.. Utf8Mark, .. good], Token);

		FileHostKeyStore store = new(path);
		await store.AddAsync(new TrustedHostKey(new HostEndpoint("other.example.com", 22), TestKeys.Key(3), DateTimeOffset.UtcNow), Token);

		byte[] written = await File.ReadAllBytesAsync(path, Token);

		Assert.AreEqual((byte)'{', written[0], "the file that the store writes starts with the text and no mark");
		Assert.HasCount(3, await new FileHostKeyStore(path).ListAsync(Token), "the two keys of the file and the new one");
	}

	[TestMethod]
	public async Task A_file_with_a_byte_order_mark_and_a_newer_version_is_a_newer_file_and_not_a_damaged_one()
	{
		using TempDirectory directory = new("hostkeys");
		string path = directory.Combine("known.json");
		byte[] content = [.. Utf8Mark, .. Encoding.UTF8.GetBytes("""{"version": 999, "hosts": []}""")];
		await File.WriteAllBytesAsync(path, content, Token);

		HostKeyStoreTooNewException newer = await Assert.ThrowsAsync<HostKeyStoreTooNewException>(async () => await new FileHostKeyStore(path).ListAsync(Token));

		Assert.AreEqual(999, newer.Version);
		CollectionAssert.AreEqual(content, await File.ReadAllBytesAsync(path, Token));
	}

	[TestMethod]
	public async Task A_file_with_two_byte_order_marks_is_damaged_and_stays_as_it_is()
	{
		using TempDirectory directory = new("hostkeys");
		string path = directory.Combine("known.json");
		byte[] good = await WriteGoodFileAsync(path);
		byte[] content = [.. Utf8Mark, .. Utf8Mark, .. good];
		await File.WriteAllBytesAsync(path, content, Token);

		await AssertDamagedAsync(path, content);
	}

	[TestMethod]
	public async Task A_file_that_holds_nothing_but_a_byte_order_mark_is_damaged_like_an_empty_one()
	{
		using TempDirectory directory = new("hostkeys");
		string path = directory.Combine("known.json");
		await File.WriteAllBytesAsync(path, Utf8Mark, Token);

		HostKeyStoreCorruptException marked = await AssertDamagedAsync(path, Utf8Mark);

		string emptyPath = directory.Combine("empty.json");
		await File.WriteAllBytesAsync(emptyPath, [], Token);

		HostKeyStoreCorruptException empty = await AssertDamagedAsync(emptyPath, []);

		Assert.AreEqual(empty.Message.Replace(emptyPath, "", StringComparison.Ordinal), marked.Message.Replace(path, "", StringComparison.Ordinal));
	}

	[TestMethod]
	[DataRow(true)]
	[DataRow(false)]
	public async Task A_file_in_UTF_16_is_damaged_and_the_message_says_so(bool littleEndian)
	{
		using TempDirectory directory = new("hostkeys");
		string path = directory.Combine("known.json");
		byte[] good = await WriteGoodFileAsync(path);
		Encoding encoding = littleEndian ? Encoding.Unicode : Encoding.BigEndianUnicode;
		byte[] content = [.. encoding.GetPreamble(), .. encoding.GetBytes(Encoding.UTF8.GetString(good))];
		await File.WriteAllBytesAsync(path, content, Token);

		HostKeyStoreCorruptException damaged = await AssertDamagedAsync(path, content);

		Assert.Contains("UTF-16", damaged.Message, StringComparison.Ordinal);
		Assert.Contains("UTF-8", damaged.Message, StringComparison.Ordinal);
	}

	/// <summary>Makes a file of two trusted keys (of one host) with the store, and returns what the store wrote.</summary>
	private async Task<byte[]> WriteGoodFileAsync(string path)
	{
		FileHostKeyStore store = new(path);
		await store.AddAsync(new TrustedHostKey(Host, TestKeys.Key(1), new DateTimeOffset(2026, 11, 20, 10, 0, 0, TimeSpan.Zero)), Token);
		await store.AddAsync(new TrustedHostKey(Host, TestKeys.Key(2, "ssh-rsa"), new DateTimeOffset(2026, 11, 21, 11, 0, 0, TimeSpan.Zero)), Token);

		byte[] written = await File.ReadAllBytesAsync(path, Token);

		Assert.AreEqual((byte)'{', written[0]);

		return written;
	}

	/// <summary>Every call fails with the exception for a file that is damaged, and the bytes of the file are as they were.</summary>
	private async Task<HostKeyStoreCorruptException> AssertDamagedAsync(string path, byte[] content)
	{
		byte[]? backupBefore = File.Exists(path + ".bak") ? await File.ReadAllBytesAsync(path + ".bak", Token) : null;
		FileHostKeyStore store = new(path);
		HostEndpoint host = new("a.example", 22);

		HostKeyStoreCorruptException get = await Assert.ThrowsAsync<HostKeyStoreCorruptException>(async () => await store.GetKeysAsync(host, Token));
		_ = await Assert.ThrowsAsync<HostKeyStoreCorruptException>(async () => await store.ListAsync(Token));
		_ = await Assert.ThrowsAsync<HostKeyStoreCorruptException>(async () => await store.AddAsync(new TrustedHostKey(host, TestKeys.Key(1), DateTimeOffset.UtcNow), Token));

		CollectionAssert.AreEqual(content, await File.ReadAllBytesAsync(path, Token), "the file must not be rewritten");
		byte[]? backupAfter = File.Exists(path + ".bak") ? await File.ReadAllBytesAsync(path + ".bak", Token) : null;

		Assert.AreEqual(backupBefore is null, backupAfter is null, "a damaged file is not made a backup");

		if (backupBefore is not null)
			CollectionAssert.AreEqual(backupBefore, backupAfter, "a damaged file is never made the backup of the good one");

		return get;
	}
}
