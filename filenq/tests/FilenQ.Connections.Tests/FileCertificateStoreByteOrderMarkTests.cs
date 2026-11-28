// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.Connections.Certificates;
using FilenQ.Connections.HostKeys;
using FilenQ.TestSupport;

namespace FilenQ.Connections.Tests;

/// <summary>
/// A file that a person changed with an editor, or with a script of Windows PowerShell 5.1, may start with a byte order mark. That is not damage: the file is read as it is, and the next write has none. Text in
/// UTF-16 is not read, and the message says why.
/// </summary>
[TestClass]
public sealed class FileCertificateStoreByteOrderMarkTests
{
	private static readonly HostEndpoint Host = new("ftp.example.test", 21);
	private static readonly byte[] Utf8Mark = [0xEF, 0xBB, 0xBF];

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	[TestMethod]
	public async Task A_file_with_a_byte_order_mark_is_read_like_the_same_file_without_one()
	{
		using TempDirectory directory = new("certificates");
		byte[] good = await WriteGoodFileAsync(directory.Combine("plain.json"));
		string marked = directory.Combine("marked.json");
		await File.WriteAllBytesAsync(marked, [.. Utf8Mark, .. good], Token);

		IReadOnlyList<TrustedCertificate> expected = await new FileCertificateStore(directory.Combine("plain.json")).ListAsync(Token);
		IReadOnlyList<TrustedCertificate> found = await new FileCertificateStore(marked).ListAsync(Token);

		Assert.HasCount(2, found);
		CollectionAssert.AreEqual(expected.ToArray(), found.ToArray());
		Assert.AreEqual(TestCertificateData.Trusted(Host, 1).FingerprintSha256, (await new FileCertificateStore(marked).FindAsync(Host, Token))!.FingerprintSha256);
	}

	[TestMethod]
	public async Task A_change_to_a_file_with_a_byte_order_mark_keeps_what_it_held_and_writes_none()
	{
		using TempDirectory directory = new("certificates");
		string path = directory.Combine("marked.json");
		byte[] good = await WriteGoodFileAsync(path);
		await File.WriteAllBytesAsync(path, [.. Utf8Mark, .. good], Token);

		FileCertificateStore store = new(path);
		await store.AddAsync(TestCertificateData.Trusted(new HostEndpoint("third.example.test", 990), 3), Token);

		byte[] written = await File.ReadAllBytesAsync(path, Token);

		Assert.AreEqual((byte)'{', written[0], "the file that the store writes starts with the text and no mark");
		Assert.HasCount(3, await new FileCertificateStore(path).ListAsync(Token), "the two certificates of the file and the new one");
	}

	[TestMethod]
	public async Task A_file_with_a_byte_order_mark_and_a_newer_version_is_a_newer_file_and_not_a_damaged_one()
	{
		using TempDirectory directory = new("certificates");
		string path = directory.Combine("trusted.json");
		byte[] content = [.. Utf8Mark, .. Encoding.UTF8.GetBytes("""{"version": 999, "certificates": []}""")];
		await File.WriteAllBytesAsync(path, content, Token);

		CertificateStoreTooNewException newer = await Assert.ThrowsAsync<CertificateStoreTooNewException>(async () => await new FileCertificateStore(path).ListAsync(Token));

		Assert.AreEqual(999, newer.Version);
		CollectionAssert.AreEqual(content, await File.ReadAllBytesAsync(path, Token));
	}

	[TestMethod]
	public async Task A_file_with_two_byte_order_marks_is_damaged_and_stays_as_it_is()
	{
		using TempDirectory directory = new("certificates");
		string path = directory.Combine("trusted.json");
		byte[] good = await WriteGoodFileAsync(path);
		byte[] content = [.. Utf8Mark, .. Utf8Mark, .. good];
		await File.WriteAllBytesAsync(path, content, Token);

		_ = await AssertDamagedAsync(path, content);
	}

	[TestMethod]
	public async Task A_file_that_holds_nothing_but_a_byte_order_mark_is_damaged_like_an_empty_one()
	{
		using TempDirectory directory = new("certificates");
		string path = directory.Combine("trusted.json");
		await File.WriteAllBytesAsync(path, Utf8Mark, Token);

		CertificateStoreCorruptException marked = await AssertDamagedAsync(path, Utf8Mark);

		string emptyPath = directory.Combine("empty.json");
		await File.WriteAllBytesAsync(emptyPath, [], Token);

		CertificateStoreCorruptException empty = await AssertDamagedAsync(emptyPath, []);

		Assert.AreEqual(empty.Message.Replace(emptyPath, "", StringComparison.Ordinal), marked.Message.Replace(path, "", StringComparison.Ordinal));
	}

	[TestMethod]
	[DataRow(true)]
	[DataRow(false)]
	public async Task A_file_in_UTF_16_is_damaged_and_the_message_says_so(bool littleEndian)
	{
		using TempDirectory directory = new("certificates");
		string path = directory.Combine("trusted.json");
		byte[] good = await WriteGoodFileAsync(path);
		Encoding encoding = littleEndian ? Encoding.Unicode : Encoding.BigEndianUnicode;
		byte[] content = [.. encoding.GetPreamble(), .. encoding.GetBytes(Encoding.UTF8.GetString(good))];
		await File.WriteAllBytesAsync(path, content, Token);

		CertificateStoreCorruptException damaged = await AssertDamagedAsync(path, content);

		Assert.Contains("UTF-16", damaged.Message, StringComparison.Ordinal);
		Assert.Contains("UTF-8", damaged.Message, StringComparison.Ordinal);
	}

	/// <summary>Makes a file of two trusted certificates with the store, and returns what the store wrote.</summary>
	private async Task<byte[]> WriteGoodFileAsync(string path)
	{
		FileCertificateStore store = new(path);
		await store.AddAsync(TestCertificateData.Trusted(Host, 1), Token);
		await store.AddAsync(TestCertificateData.Trusted(new HostEndpoint("other.example.test", 2121), 2), Token);

		byte[] written = await File.ReadAllBytesAsync(path, Token);

		Assert.AreEqual((byte)'{', written[0]);

		return written;
	}

	/// <summary>Every call fails with the exception for a file that is damaged, and the bytes of the file are as they were.</summary>
	private async Task<CertificateStoreCorruptException> AssertDamagedAsync(string path, byte[] content)
	{
		byte[]? backupBefore = File.Exists(path + ".bak") ? await File.ReadAllBytesAsync(path + ".bak", Token) : null;
		FileCertificateStore store = new(path);
		HostEndpoint host = new("a.example", 21);

		CertificateStoreCorruptException find = await Assert.ThrowsAsync<CertificateStoreCorruptException>(async () => await store.FindAsync(host, Token));
		_ = await Assert.ThrowsAsync<CertificateStoreCorruptException>(async () => await store.ListAsync(Token));
		_ = await Assert.ThrowsAsync<CertificateStoreCorruptException>(async () => await store.AddAsync(TestCertificateData.Trusted(host, 1), Token));

		CollectionAssert.AreEqual(content, await File.ReadAllBytesAsync(path, Token), "the file must not be rewritten");
		byte[]? backupAfter = File.Exists(path + ".bak") ? await File.ReadAllBytesAsync(path + ".bak", Token) : null;

		Assert.AreEqual(backupBefore is null, backupAfter is null, "a damaged file is not made a backup");

		if (backupBefore is not null)
			CollectionAssert.AreEqual(backupBefore, backupAfter, "a damaged file is never made the backup of the good one");

		return find;
	}
}
