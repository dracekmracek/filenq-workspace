// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.Profiles.Storage;

namespace FilenQ.Profiles.Tests;

/// <summary>
/// A file that a person changed with an editor, or with a script of Windows PowerShell 5.1, may start with a byte order mark. That is not damage: the file is read as it is, and the next write has none. Text in
/// UTF-16 is not read, and the message says why; a file that is not read is protected as before.
/// </summary>
[TestClass]
public sealed class ProfileStoreByteOrderMarkTests
{
	private static readonly byte[] Utf8Mark = [0xEF, 0xBB, 0xBF];

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	[TestMethod]
	public async Task A_file_with_a_byte_order_mark_is_read_like_the_same_file_without_one()
	{
		using StoreFixture fx = new();
		ProfileStoreSnapshot expected = await WriteTwoProfilesAsync(fx);
		byte[] good = fx.ReadBytes();
		File.WriteAllBytes(fx.FilePath, [.. Utf8Mark, .. good]);

		ProfileStoreSnapshot found = await fx.Create().LoadAsync(Token);

		Assert.AreEqual(ProfileStoreStatus.Ok, found.Status);
		Assert.IsTrue(found.CanWrite);
		Assert.AreEqual(expected.Revision, found.Revision);
		CollectionAssert.AreEqual(expected.Profiles.Select(profile => profile.Id).ToArray(), found.Profiles.Select(profile => profile.Id).ToArray());
		CollectionAssert.AreEqual(expected.Profiles.Select(profile => profile.Name).ToArray(), found.Profiles.Select(profile => profile.Name).ToArray());
	}

	[TestMethod]
	public async Task A_change_to_a_file_with_a_byte_order_mark_keeps_the_profiles_and_writes_none()
	{
		using StoreFixture fx = new();
		_ = await WriteTwoProfilesAsync(fx);
		File.WriteAllBytes(fx.FilePath, [.. Utf8Mark, .. fx.ReadBytes()]);

		_ = await fx.Create().AddAsync(Samples.Profile(3), Token);

		byte[] written = fx.ReadBytes();

		Assert.AreEqual((byte)'{', written[0], "the file that the store writes starts with the text and no mark");
		Assert.HasCount(3, (await fx.Create().LoadAsync(Token)).Profiles);
	}

	[TestMethod]
	public async Task A_backup_with_a_byte_order_mark_can_be_restored()
	{
		using StoreFixture fx = new();
		_ = await WriteTwoProfilesAsync(fx);
		File.WriteAllBytes(fx.FilePath, [.. Utf8Mark, .. fx.ReadBytes()]);
		_ = await fx.Create().AddAsync(Samples.Profile(3), Token);

		Assert.IsTrue(File.ReadAllBytes(fx.BackupPath).AsSpan().StartsWith(Utf8Mark), "the backup is the file as it was before the change, mark included");

		ProfileStoreSnapshot restored = await fx.Create().RestoreBackupAsync(Token);

		Assert.AreEqual(ProfileStoreStatus.Ok, restored.Status);
		Assert.HasCount(2, restored.Profiles);
		Assert.AreEqual((byte)'{', fx.ReadBytes()[0]);
	}

	[TestMethod]
	public async Task A_file_with_a_byte_order_mark_and_a_newer_version_is_a_newer_file_and_not_a_damaged_one()
	{
		using StoreFixture fx = new();
		byte[] content = [.. Utf8Mark, .. Encoding.UTF8.GetBytes("""{ "schemaVersion": 99, "profiles": [] }""")];
		Directory.CreateDirectory(fx.FolderPath);
		File.WriteAllBytes(fx.FilePath, content);

		ProfileStoreSnapshot snapshot = await fx.Store.LoadAsync(Token);

		Assert.AreEqual(ProfileStoreStatus.NewerVersion, snapshot.Status);
		Assert.Contains("99", snapshot.Problem!, StringComparison.Ordinal);
		CollectionAssert.AreEqual(content, fx.ReadBytes());
	}

	[TestMethod]
	public async Task A_file_with_two_byte_order_marks_is_unreadable_and_stays_as_it_is()
	{
		using StoreFixture fx = new();
		_ = await WriteTwoProfilesAsync(fx);
		byte[] content = [.. Utf8Mark, .. Utf8Mark, .. fx.ReadBytes()];
		File.WriteAllBytes(fx.FilePath, content);

		ProfileStoreSnapshot snapshot = await fx.Create().LoadAsync(Token);

		Assert.AreEqual(ProfileStoreStatus.Unreadable, snapshot.Status);
		Assert.IsFalse(snapshot.CanWrite);
		CollectionAssert.AreEqual(content, fx.ReadBytes());
	}

	[TestMethod]
	public async Task A_file_that_holds_nothing_but_a_byte_order_mark_is_unreadable_like_an_empty_one()
	{
		using StoreFixture empty = new();
		Directory.CreateDirectory(empty.FolderPath);
		File.WriteAllBytes(empty.FilePath, []);
		ProfileStoreSnapshot expected = await empty.Store.LoadAsync(Token);

		using StoreFixture marked = new();
		Directory.CreateDirectory(marked.FolderPath);
		File.WriteAllBytes(marked.FilePath, Utf8Mark);
		ProfileStoreSnapshot found = await marked.Store.LoadAsync(Token);

		Assert.AreEqual(ProfileStoreStatus.Unreadable, expected.Status);
		Assert.AreEqual(expected.Status, found.Status);
		Assert.AreEqual(expected.Problem, found.Problem);
		CollectionAssert.AreEqual(Utf8Mark, marked.ReadBytes());
	}

	[TestMethod]
	[DataRow(true)]
	[DataRow(false)]
	public async Task A_file_in_UTF_16_is_unreadable_and_the_message_says_so_without_the_content(bool littleEndian)
	{
		using StoreFixture fx = new();
		Encoding encoding = littleEndian ? Encoding.Unicode : Encoding.BigEndianUnicode;
		byte[] content = [.. encoding.GetPreamble(), .. encoding.GetBytes("""{ "schemaVersion": 1, "TOPSECRET": 1, "profiles": [] }""")];
		Directory.CreateDirectory(fx.FolderPath);
		File.WriteAllBytes(fx.FilePath, content);

		ProfileStoreSnapshot snapshot = await fx.Store.LoadAsync(Token);

		Assert.AreEqual(ProfileStoreStatus.Unreadable, snapshot.Status);
		Assert.IsFalse(snapshot.CanWrite);
		Assert.Contains("UTF-16", snapshot.Problem!, StringComparison.Ordinal);
		Assert.Contains("UTF-8", snapshot.Problem!, StringComparison.Ordinal);
		Assert.DoesNotContain("TOPSECRET", snapshot.Problem!, StringComparison.Ordinal);
		CollectionAssert.AreEqual(content, fx.ReadBytes());
	}

	/// <summary>Makes a file of two profiles with the store, as the store writes it.</summary>
	private async Task<ProfileStoreSnapshot> WriteTwoProfilesAsync(StoreFixture fx)
	{
		_ = await fx.Store.AddAsync(Samples.Profile(1), Token);
		_ = await fx.Store.AddAsync(Samples.Profile(2), Token);

		ProfileStoreSnapshot snapshot = await fx.Create().LoadAsync(Token);

		Assert.AreEqual(ProfileStoreStatus.Ok, snapshot.Status);
		Assert.HasCount(2, snapshot.Profiles);
		Assert.AreEqual((byte)'{', fx.ReadBytes()[0]);

		return snapshot;
	}
}
