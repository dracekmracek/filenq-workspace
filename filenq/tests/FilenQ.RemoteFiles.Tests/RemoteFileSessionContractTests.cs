// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using FilenQ.TestSupport;

namespace FilenQ.RemoteFiles.Tests;

/// <summary>
/// What every protocol must do the same way behind <see cref="IRemoteFileSession"/>. The tests run once against a real OpenSSH server and once against a real FTP server over explicit TLS, both
/// as the current user on the local file system, and check what the operations did with ordinary file APIs. A test that passes for one protocol and fails for the other found a difference
/// that a screen on top of the interface would have to know about.
/// </summary>
[TestClass]
public abstract class RemoteFileSessionContractTests
{
	private static readonly DateTimeOffset s_fixedTime = new(2024, 5, 6, 7, 8, 9, TimeSpan.Zero);

	public TestContext TestContext { get; set; } = null!;

	protected abstract RemoteProtocol ExpectedProtocol { get; }

	/// <summary>
	/// Whether what the server says of an entry includes its permission bits. SFTP always does. The machine-readable listing of an FTP server often has no such fact (the one used here has not), and then
	/// <see cref="RemoteEntry.Mode"/> is <see langword="null"/>: what is reported has to be right, and nothing has to be reported.
	/// </summary>
	protected abstract bool ListingsCarryPermissions { get; }

	/// <summary>
	/// Whether a canceled download ends the session. FTP stops a transfer by closing its data connection, and the library takes the control connection down with it; SFTP stops reading and the
	/// connection goes on. A screen that must go on after a cancellation gives each transfer a session of its own.
	/// </summary>
	protected abstract bool CancelingADownloadEndsTheSession { get; }

	private CancellationToken Token => TestContext.CancellationToken;

	private void AssertMode(string octal, int? reported)
	{
		if (ListingsCarryPermissions)
			Assert.AreEqual(Convert.ToInt32(octal, 8), reported);
		else if (reported is not null)
			Assert.AreEqual(Convert.ToInt32(octal, 8), reported, "A server that reports permission bits must report the right ones.");
	}

	protected abstract Task<ContractServer> StartServerAsync();

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_says_what_it_is_and_what_it_can_do()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		Assert.AreEqual(ExpectedProtocol, session.Protocol);
		Assert.AreEqual(server.ExpectedEndpoint, session.Endpoint);
		Assert.AreEqual(RemoteSessionState.Connected, session.State);
		Assert.IsTrue(session.InitialDirectory.StartsWith('/'), session.InitialDirectory);
		Assert.AreEqual(
			RemoteFeatures.Permissions | RemoteFeatures.SetModifiedTime | RemoteFeatures.ResumeDownload | RemoteFeatures.ExactModifiedTimes,
			session.Features,
			"Both servers announce everything that the interface can name.");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Names_that_every_protocol_can_carry_are_valid_and_names_that_none_can_are_not()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		foreach (string valid in new[] { "a.txt", "with space.txt", ".hidden", "Ünïcödé ✓.txt", "x" })
			Assert.IsTrue(session.IsValidName(valid), valid);

		foreach (string? invalid in new[] { null, string.Empty, ".", "..", "a/b", "a\0b", "/" })
			Assert.IsFalse(session.IsValidName(invalid), invalid ?? "(null)");

		Assert.IsFalse(session.IsValidName(new string('x', 256)), "A name of more than 255 bytes.");
		Assert.IsTrue(session.IsValidName(new string('x', 255)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_is_listed_with_what_the_server_knows_of_each_entry()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		File.WriteAllText(server.Local("a.txt"), "hello");
		File.SetUnixFileMode(server.Local("a.txt"), (UnixFileMode)Convert.ToInt32("640", 8));
		File.SetLastWriteTimeUtc(server.Local("a.txt"), s_fixedTime.UtcDateTime);
		_ = Directory.CreateDirectory(server.Local("sub"));
		File.SetUnixFileMode(server.Local("sub"), (UnixFileMode)Convert.ToInt32("750", 8));
		File.WriteAllBytes(server.Local("b.bin"), new byte[100]);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		Dictionary<string, RemoteEntry> entries = [];

		await foreach (RemoteEntry entry in session.ListAsync(server.RemoteRoot, Token))
			entries.Add(entry.Name, entry);

		CollectionAssert.AreEquivalent(new[] { "a.txt", "b.bin", "sub" }, entries.Keys.ToArray());

		RemoteEntry file = entries["a.txt"];

		Assert.AreEqual(RemoteEntryKind.File, file.Kind);
		Assert.IsTrue(file.IsFile);
		Assert.AreEqual(server.Remote("a.txt"), file.FullPath);
		Assert.AreEqual(5L, file.Size);
		Assert.AreEqual(s_fixedTime, file.Modified);
		Assert.IsTrue(file.IsModifiedExact);
		AssertMode("640", file.Mode);

		Assert.AreEqual(RemoteEntryKind.Directory, entries["sub"].Kind);
		Assert.IsTrue(entries["sub"].IsDirectory);
		AssertMode("750", entries["sub"].Mode);
		Assert.AreEqual(100L, entries["b.bin"].Size);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Stat_and_exists_tell_a_file_from_a_folder_from_nothing()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		File.WriteAllText(server.Local("a.txt"), "hello");
		_ = Directory.CreateDirectory(server.Local("sub"));
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		RemoteEntry file = await session.StatAsync(server.Remote("a.txt"), Token);
		RemoteEntry folder = await session.StatAsync(server.Remote("sub"), Token);

		Assert.AreEqual("a.txt", file.Name);
		Assert.AreEqual(RemoteEntryKind.File, file.Kind);
		Assert.AreEqual(5L, file.Size);
		Assert.AreEqual("sub", folder.Name);
		Assert.AreEqual(RemoteEntryKind.Directory, folder.Kind);
		Assert.IsTrue(await session.ExistsAsync(server.Remote("a.txt"), Token));
		Assert.IsTrue(await session.ExistsAsync(server.Remote("sub"), Token));
		Assert.IsFalse(await session.ExistsAsync(server.Remote("nothing"), Token));

		RemoteFileException missing = await Assert.ThrowsAsync<RemoteFileException>(() => session.StatAsync(server.Remote("nothing"), Token));

		Assert.AreEqual(RemoteFailureReason.NotFound, missing.Reason);
		Assert.AreEqual(RemoteSessionState.Connected, session.State, "A missing file is no reason to give up the connection.");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Every_operation_on_a_missing_path_fails_as_not_found_and_the_session_goes_on()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory local = new("filenq-contract-local");
		File.WriteAllText(local.Combine("x.txt"), "x");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		string missing = server.Remote("missing/inside");

		(string Name, Func<Task> Call)[] calls =
		[
			("ListAsync", async () => { await foreach (RemoteEntry _ in session.ListAsync(server.Remote("missing"), Token)) { } }),
			("StatAsync", () => session.StatAsync(missing, Token)),
			("DeleteAsync", () => session.DeleteAsync(missing, cancellationToken: Token)),
			("RenameAsync", () => session.RenameAsync(missing, server.Remote("elsewhere"), cancellationToken: Token)),
			("SetPermissionsAsync", () => session.SetPermissionsAsync(missing, Convert.ToInt32("644", 8), Token)),
			("SetModifiedTimeAsync", () => session.SetModifiedTimeAsync(missing, s_fixedTime, Token)),
			("DownloadFileAsync", () => session.DownloadFileAsync(missing, local.Combine("down.bin"), cancellationToken: Token)),
			("UploadFileAsync", () => session.UploadFileAsync(local.Combine("x.txt"), missing, cancellationToken: Token)),
		];

		foreach ((string name, Func<Task> call) in calls)
		{
			RemoteFileException failure = await Assert.ThrowsAsync<RemoteFileException>(call, name);

			Assert.AreEqual(RemoteFailureReason.NotFound, failure.Reason, $"{name}: {failure}");
		}

		Assert.AreEqual(RemoteSessionState.Connected, session.State);
		Assert.IsTrue(await session.ExistsAsync(server.RemoteRoot, Token), "The session must still work after each of them.");
		Assert.IsFalse(File.Exists(local.Combine("down.bin")), "A failed download left a file.");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Listing_a_file_is_not_a_directory()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		File.WriteAllText(server.Local("a.txt"), "hello");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		RemoteFileException failure = await Assert.ThrowsAsync<RemoteFileException>(async () =>
		{
			await foreach (RemoteEntry _ in session.ListAsync(server.Remote("a.txt"), Token))
			{
			}
		});

		Assert.AreEqual(RemoteFailureReason.NotADirectory, failure.Reason, failure.ToString());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_is_made_with_its_parents_and_an_existing_one_is_refused_without_them()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		await session.CreateDirectoryAsync(server.Remote("one"), cancellationToken: Token);
		await session.CreateDirectoryAsync(server.Remote("a/b/c"), createParents: true, cancellationToken: Token);

		Assert.IsTrue(Directory.Exists(server.Local("one")));
		Assert.IsTrue(Directory.Exists(server.Local("a/b/c")));

		RemoteFileException exists = await Assert.ThrowsAsync<RemoteFileException>(() => session.CreateDirectoryAsync(server.Remote("one"), cancellationToken: Token));

		Assert.AreEqual(RemoteFailureReason.AlreadyExists, exists.Reason, exists.ToString());

		await session.CreateDirectoryAsync(server.Remote("a/b/c"), createParents: true, cancellationToken: Token);

		File.WriteAllText(server.Local("file"), "x");

		RemoteFileException fileInTheWay = await Assert.ThrowsAsync<RemoteFileException>(() => session.CreateDirectoryAsync(server.Remote("file/inside"), createParents: true, cancellationToken: Token));

		Assert.AreEqual(RemoteFailureReason.AlreadyExists, fileInTheWay.Reason, fileInTheWay.ToString());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_empty_file_is_made_and_one_that_is_there_is_refused_unless_it_may_be_emptied()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		await session.CreateFileAsync(server.Remote("new.txt"), cancellationToken: Token);

		Assert.AreEqual(0L, new FileInfo(server.Local("new.txt")).Length);

		File.WriteAllText(server.Local("full.txt"), "content");

		RemoteFileException exists = await Assert.ThrowsAsync<RemoteFileException>(() => session.CreateFileAsync(server.Remote("full.txt"), cancellationToken: Token));

		Assert.AreEqual(RemoteFailureReason.AlreadyExists, exists.Reason, exists.ToString());
		Assert.AreEqual("content", File.ReadAllText(server.Local("full.txt")), "A file that was there must stay as it was.");

		await session.CreateFileAsync(server.Remote("full.txt"), overwrite: true, cancellationToken: Token);

		Assert.AreEqual(0L, new FileInfo(server.Local("full.txt")).Length);

		_ = Directory.CreateDirectory(server.Local("folder"));

		RemoteFileException folder = await Assert.ThrowsAsync<RemoteFileException>(() => session.CreateFileAsync(server.Remote("folder"), overwrite: true, cancellationToken: Token));

		Assert.AreEqual(RemoteFailureReason.AlreadyExists, folder.Reason, folder.ToString());
		Assert.IsTrue(Directory.Exists(server.Local("folder")), "A folder is never replaced.");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_is_deleted_and_a_folder_with_something_in_it_only_when_asked()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		File.WriteAllText(server.Local("a.txt"), "x");
		_ = Directory.CreateDirectory(server.Local("tree/deeper"));
		File.WriteAllText(server.Local("tree/deeper/f.txt"), "x");
		File.WriteAllText(server.Local("tree/g.txt"), "x");
		_ = Directory.CreateDirectory(server.Local("empty"));
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		await session.DeleteAsync(server.Remote("a.txt"), cancellationToken: Token);
		await session.DeleteAsync(server.Remote("empty"), cancellationToken: Token);

		Assert.IsFalse(File.Exists(server.Local("a.txt")));
		Assert.IsFalse(Directory.Exists(server.Local("empty")));

		_ = await Assert.ThrowsAsync<RemoteFileException>(() => session.DeleteAsync(server.Remote("tree"), cancellationToken: Token));

		Assert.IsTrue(File.Exists(server.Local("tree/deeper/f.txt")), "Nothing in a folder is deleted unless the delete of the tree was asked for.");
		Assert.AreEqual(RemoteSessionState.Connected, session.State);

		await session.DeleteAsync(server.Remote("tree"), recursive: true, cancellationToken: Token);

		Assert.IsFalse(Directory.Exists(server.Local("tree")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_rename_refuses_a_target_that_is_there_unless_asked_to_replace_it()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		File.WriteAllText(server.Local("old.txt"), "old");
		File.WriteAllText(server.Local("taken.txt"), "taken");
		_ = Directory.CreateDirectory(server.Local("folder"));
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		await session.RenameAsync(server.Remote("old.txt"), server.Remote("renamed.txt"), cancellationToken: Token);
		await session.RenameAsync(server.Remote("renamed.txt"), server.Remote("folder/moved.txt"), cancellationToken: Token);

		Assert.IsFalse(File.Exists(server.Local("old.txt")));
		Assert.AreEqual("old", File.ReadAllText(server.Local("folder/moved.txt")));

		File.WriteAllText(server.Local("again.txt"), "again");

		RemoteFileException exists = await Assert.ThrowsAsync<RemoteFileException>(() => session.RenameAsync(server.Remote("again.txt"), server.Remote("taken.txt"), cancellationToken: Token));

		Assert.AreEqual(RemoteFailureReason.AlreadyExists, exists.Reason, exists.ToString());
		Assert.AreEqual("taken", File.ReadAllText(server.Local("taken.txt")));
		Assert.AreEqual("again", File.ReadAllText(server.Local("again.txt")));

		await session.RenameAsync(server.Remote("again.txt"), server.Remote("taken.txt"), overwrite: true, cancellationToken: Token);

		Assert.AreEqual("again", File.ReadAllText(server.Local("taken.txt")));
		Assert.IsFalse(File.Exists(server.Local("again.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Permission_bits_and_the_modification_time_are_set_and_read_back()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		File.WriteAllText(server.Local("a.txt"), "x");
		File.SetUnixFileMode(server.Local("a.txt"), (UnixFileMode)Convert.ToInt32("600", 8));
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		await session.SetPermissionsAsync(server.Remote("a.txt"), Convert.ToInt32("754", 8), Token);
		await session.SetModifiedTimeAsync(server.Remote("a.txt"), s_fixedTime, Token);

		Assert.AreEqual(Convert.ToInt32("754", 8), (int)File.GetUnixFileMode(server.Local("a.txt")));
		Assert.AreEqual(s_fixedTime, new DateTimeOffset(File.GetLastWriteTimeUtc(server.Local("a.txt"))));

		RemoteEntry entry = await session.StatAsync(server.Remote("a.txt"), Token);

		AssertMode("754", entry.Mode);
		Assert.AreEqual(s_fixedTime, entry.Modified);
		Assert.IsTrue(entry.IsModifiedExact);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_download_arrives_complete_reports_its_progress_and_does_not_replace_a_local_file_unasked()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory local = new("filenq-contract-local");
		byte[] hash = WriteRandomFile(server.Local("big.bin"), 3 * 1024 * 1024 + 77, seed: 1);
		File.SetLastWriteTimeUtc(server.Local("big.bin"), s_fixedTime.UtcDateTime);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		RecordingProgress progress = new();

		RemoteDownloadResult result = await session.DownloadFileAsync(server.Remote("big.bin"), local.Combine("big.bin"), progress: progress, cancellationToken: Token);

		Assert.AreEqual(3L * 1024 * 1024 + 77, result.Bytes);
		Assert.AreEqual(0L, result.ResumedFromBytes);
		CollectionAssert.AreEqual(hash, SHA256.HashData(File.ReadAllBytes(local.Combine("big.bin"))));
		Assert.AreEqual(s_fixedTime, new DateTimeOffset(File.GetLastWriteTimeUtc(local.Combine("big.bin"))), "The local file gets the time of the remote one.");
		Assert.IsNotEmpty(progress.Reports);
		Assert.AreEqual(result.Bytes, progress.Reports[^1].BytesTransferred, "The last report is the whole file.");

		for (int i = 1; i < progress.Reports.Count; i++)
			Assert.IsGreaterThanOrEqualTo(progress.Reports[i - 1].BytesTransferred, progress.Reports[i].BytesTransferred, "Progress went backwards.");

		string[] before = [.. Directory.EnumerateFiles(local.Path).Select(Path.GetFileName).OfType<string>()];

		CollectionAssert.AreEqual(new[] { "big.bin" }, before, "A part file was left behind.");

		File.WriteAllText(local.Combine("mine.txt"), "mine");
		File.WriteAllText(server.Local("mine.txt"), "theirs");

		_ = await Assert.ThrowsAsync<IOException>(() => session.DownloadFileAsync(server.Remote("mine.txt"), local.Combine("mine.txt"), cancellationToken: Token));

		Assert.AreEqual("mine", File.ReadAllText(local.Combine("mine.txt")), "A local file that must not be replaced was replaced.");

		_ = await session.DownloadFileAsync(server.Remote("mine.txt"), local.Combine("mine.txt"), new RemoteDownloadOptions { Overwrite = true }, cancellationToken: Token);

		Assert.AreEqual("theirs", File.ReadAllText(local.Combine("mine.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_upload_arrives_complete_returns_its_entry_and_leaves_nothing_behind()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory local = new("filenq-contract-local");
		byte[] hash = WriteRandomFile(local.Combine("big.bin"), 3 * 1024 * 1024 + 77, seed: 2);
		File.SetLastWriteTimeUtc(local.Combine("big.bin"), s_fixedTime.UtcDateTime);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		RecordingProgress progress = new();

		RemoteEntry stored = await session.UploadFileAsync(local.Combine("big.bin"), server.Remote("big.bin"), progress: progress, cancellationToken: Token);

		Assert.AreEqual("big.bin", stored.Name);
		Assert.AreEqual(RemoteEntryKind.File, stored.Kind);
		Assert.AreEqual(3L * 1024 * 1024 + 77, stored.Size);
		Assert.AreEqual(server.Remote("big.bin"), stored.FullPath);
		CollectionAssert.AreEqual(hash, SHA256.HashData(File.ReadAllBytes(server.Local("big.bin"))));
		Assert.AreEqual(s_fixedTime, new DateTimeOffset(File.GetLastWriteTimeUtc(server.Local("big.bin"))), "The remote file gets the time of the local one.");
		CollectionAssert.AreEqual(new[] { "big.bin" }, Directory.EnumerateFileSystemEntries(server.LocalRoot).Select(Path.GetFileName).ToArray(), "A temporary file was left on the server.");
		Assert.IsNotEmpty(progress.Reports);
		Assert.AreEqual(stored.Size, progress.Reports[^1].BytesTransferred, "The last report is the whole file.");

		for (int i = 1; i < progress.Reports.Count; i++)
			Assert.IsGreaterThanOrEqualTo(progress.Reports[i - 1].BytesTransferred, progress.Reports[i].BytesTransferred, "Progress went backwards.");

		RemoteFileException exists = await Assert.ThrowsAsync<RemoteFileException>(() => session.UploadFileAsync(local.Combine("big.bin"), server.Remote("big.bin"), cancellationToken: Token));

		Assert.AreEqual(RemoteFailureReason.AlreadyExists, exists.Reason, exists.ToString());

		File.WriteAllText(local.Combine("small.txt"), "second");

		RemoteEntry replaced = await session.UploadFileAsync(local.Combine("small.txt"), server.Remote("big.bin"), new RemoteUploadOptions { Overwrite = true }, cancellationToken: Token);

		Assert.AreEqual(6L, replaced.Size);
		Assert.AreEqual("second", File.ReadAllText(server.Local("big.bin")));
		CollectionAssert.AreEqual(new[] { "big.bin" }, Directory.EnumerateFileSystemEntries(server.LocalRoot).Select(Path.GetFileName).ToArray());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_upload_replaces_only_the_version_that_the_caller_read()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory local = new("filenq-contract-local");
		File.WriteAllText(server.Local("doc.txt"), "version one");
		File.SetLastWriteTimeUtc(server.Local("doc.txt"), s_fixedTime.UtcDateTime);
		File.WriteAllText(local.Combine("edited.txt"), "my edit");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		RemoteEntry read = await session.StatAsync(server.Remote("doc.txt"), Token);
		RemoteFileVersion version = RemoteFileVersion.Of(read) ?? throw new AssertFailedException("The entry has no version.");

		Assert.IsTrue(version.IsExact);

		// Somebody else changes the file after it was read.
		File.WriteAllText(server.Local("doc.txt"), "version two, longer");
		File.SetLastWriteTimeUtc(server.Local("doc.txt"), s_fixedTime.UtcDateTime.AddMinutes(5));

		RemoteFileException conflict = await Assert.ThrowsAsync<RemoteFileException>(() => session.UploadFileAsync(local.Combine("edited.txt"), server.Remote("doc.txt"), new RemoteUploadOptions { ExpectedRemoteVersion = version }, cancellationToken: Token));

		Assert.AreEqual(RemoteFailureReason.Conflict, conflict.Reason, conflict.ToString());
		Assert.AreEqual("version two, longer", File.ReadAllText(server.Local("doc.txt")), "The change of the other person was overwritten.");
		CollectionAssert.AreEqual(new[] { "doc.txt" }, Directory.EnumerateFileSystemEntries(server.LocalRoot).Select(Path.GetFileName).ToArray(), "A temporary file was left on the server.");

		RemoteFileVersion current = RemoteFileVersion.Of(await session.StatAsync(server.Remote("doc.txt"), Token)) ?? throw new AssertFailedException("The entry has no version.");

		_ = await session.UploadFileAsync(local.Combine("edited.txt"), server.Remote("doc.txt"), new RemoteUploadOptions { ExpectedRemoteVersion = current }, cancellationToken: Token);

		Assert.AreEqual("my edit", File.ReadAllText(server.Local("doc.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_download_that_is_canceled_midway_keeps_what_arrived_and_the_next_one_continues_from_it()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory local = new("filenq-contract-local");
		long length = 160L * 1024 * 1024 + 5;
		byte[] hash = WritePatternFile(server.Local("big.bin"), length);
		File.SetLastWriteTimeUtc(server.Local("big.bin"), s_fixedTime.UtcDateTime);
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
		long stoppedAt = -1;

		await using (IRemoteFileSession first = await server.ConnectAsync(Token))
		{
			CancelingProgress progress = new(cancel);

			_ = await Assert.ThrowsAsync<OperationCanceledException>(() => first.DownloadFileAsync(server.Remote("big.bin"), local.Combine("big.bin"), progress: progress, cancellationToken: cancel.Token));

			stoppedAt = progress.BytesAtCancel;

			// The call returned at once. Whether the connection is still any good is the protocol's: FTP has to close the data connection to stop a transfer, and the control connection with it.
			if (CancelingADownloadEndsTheSession)
			{
				Assert.IsTrue(await TestWait.UntilAsync(() => first.State is RemoteSessionState.Faulted, TimeSpan.FromSeconds(20)), "The session of a canceled transfer is not usable and should say so: " + first.State);
			}
			else
			{
				Assert.AreEqual(RemoteSessionState.Connected, first.State);
				Assert.IsTrue(await first.ExistsAsync(server.Remote("big.bin"), Token), "The session was left unusable.");
			}
		}

		Assert.IsFalse(File.Exists(local.Combine("big.bin")), "A canceled download must not leave a file under the final name.");

		string[] left = [.. Directory.EnumerateFiles(local.Path)];

		Assert.HasCount(1, left, "What arrived is kept in one part file: " + string.Join(", ", left));
		Assert.IsGreaterThan(0L, new FileInfo(left[0]).Length, "The part file is empty.");
		Assert.IsLessThan(length, new FileInfo(left[0]).Length);
		Assert.IsGreaterThan(0L, stoppedAt);

		await using IRemoteFileSession second = await server.ConnectAsync(Token);
		RemoteDownloadResult result = await second.DownloadFileAsync(server.Remote("big.bin"), local.Combine("big.bin"), cancellationToken: Token);

		Assert.AreEqual(length, result.Bytes);
		Assert.IsGreaterThan(0L, result.ResumedFromBytes, "The download started over instead of going on.");
		CollectionAssert.AreEqual(hash, SHA256.HashData(File.ReadAllBytes(local.Combine("big.bin"))));
		CollectionAssert.AreEqual(new[] { "big.bin" }, Directory.EnumerateFiles(local.Path).Select(Path.GetFileName).ToArray(), "The part file was not removed when the download was complete.");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_upload_that_is_canceled_midway_leaves_the_old_file_and_no_temporary_one_and_the_session_goes_on()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory local = new("filenq-contract-local");
		File.WriteAllText(server.Local("target.bin"), "the old content");
		_ = WritePatternFile(local.Combine("big.bin"), 160L * 1024 * 1024 + 5);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
		CancelingProgress progress = new(cancel);

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => session.UploadFileAsync(local.Combine("big.bin"), server.Remote("target.bin"), new RemoteUploadOptions { Overwrite = true }, progress, cancel.Token));

		Assert.IsGreaterThan(0L, progress.BytesAtCancel);

		// The temporary file is removed on the way out; a server that is slow to let go of it gets a moment.
		Assert.IsTrue(
			await TestWait.UntilAsync(() => Directory.EnumerateFileSystemEntries(server.LocalRoot).Count() == 1, TimeSpan.FromSeconds(10)),
			"A temporary file was left on the server: " + string.Join(", ", Directory.EnumerateFileSystemEntries(server.LocalRoot).Select(Path.GetFileName)));
		Assert.AreEqual("the old content", File.ReadAllText(server.Local("target.bin")), "A canceled upload must not touch the file that it was to replace.");
		Assert.AreEqual(RemoteSessionState.Connected, session.State);
		Assert.IsTrue(await session.ExistsAsync(server.Remote("target.bin"), Token), "The session was left unusable.");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_call_that_is_canceled_before_it_starts_throws_a_cancellation_and_leaves_the_session_usable()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		File.WriteAllText(server.Local("a.txt"), "x");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => session.StatAsync(server.Remote("a.txt"), canceled.Token));
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => session.DeleteAsync(server.Remote("a.txt"), cancellationToken: canceled.Token));
		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () =>
		{
			await foreach (RemoteEntry _ in session.ListAsync(server.RemoteRoot, canceled.Token))
			{
			}
		});

		Assert.IsTrue(File.Exists(server.Local("a.txt")), "A canceled delete deleted.");
		Assert.AreEqual(RemoteSessionState.Connected, session.State);
		Assert.IsTrue(await session.ExistsAsync(server.Remote("a.txt"), Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_path_that_no_server_can_use_is_an_argument_error_and_not_a_failure_of_the_server()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		_ = await Assert.ThrowsAsync<ArgumentException>(() => session.StatAsync(server.Remote("a\0b"), Token));
		_ = await Assert.ThrowsAsync<ArgumentException>(() => session.DeleteAsync(server.Remote("a\0b"), cancellationToken: Token));
		_ = await Assert.ThrowsAsync<ArgumentException>(() => session.CreateDirectoryAsync(server.Remote("a\0b"), cancellationToken: Token));
		_ = await Assert.ThrowsAsync<ArgumentException>(async () =>
		{
			await foreach (RemoteEntry _ in session.ListAsync(server.Remote("a\0b"), Token))
			{
			}
		});

		Assert.AreEqual(RemoteSessionState.Connected, session.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_that_loses_its_server_is_faulted_once_and_every_subscriber_hears_of_it()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		File.WriteAllText(server.Local("a.txt"), "x");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		List<RemoteSessionFaultedEventArgs> first = [];
		List<RemoteSessionFaultedEventArgs> second = [];
		List<RemoteSessionFaultedEventArgs> removed = [];
		EventHandler<RemoteSessionFaultedEventArgs> firstHandler = (_, e) => { lock (first) first.Add(e); };
		EventHandler<RemoteSessionFaultedEventArgs> secondHandler = (_, e) => { lock (second) second.Add(e); };
		EventHandler<RemoteSessionFaultedEventArgs> removedHandler = (_, e) => { lock (removed) removed.Add(e); };
		session.Faulted += firstHandler;
		session.Faulted += firstHandler;
		session.Faulted += secondHandler;
		session.Faulted += removedHandler;
		session.Faulted -= removedHandler;
		session.Faulted -= null!;

		Assert.IsTrue(await session.ExistsAsync(server.Remote("a.txt"), Token));

		await server.StopAsync();

		RemoteFileException failure = await Assert.ThrowsAsync<RemoteFileException>(() => session.StatAsync(server.Remote("a.txt"), Token));

		// A connection that the other end closed is told by the reset when the request goes out, or, when the protocol can only tell by silence (FTP: the library waits for a reply that never comes), by the
		// time limit of the session.
		Assert.IsTrue(failure.Reason is RemoteFailureReason.ConnectionLost or RemoteFailureReason.OperationTimedOut, failure.ToString());
		Assert.IsTrue(await TestWait.UntilAsync(() => session.State is RemoteSessionState.Faulted, TimeSpan.FromSeconds(30)), "The session did not say that it was faulted.");
		Assert.IsTrue(await TestWait.UntilAsync(() => { lock (first) return first.Count >= 2; }, TimeSpan.FromSeconds(30)), "The handler that was added twice must be called twice.");

		Stopwatch watch = Stopwatch.StartNew();
		RemoteFileException again = await Assert.ThrowsAsync<RemoteFileException>(() => session.ExistsAsync(server.Remote("a.txt"), Token));

		Assert.AreEqual(failure.Reason, again.Reason, again.ToString());
		Assert.IsLessThan(2_000L, watch.ElapsedMilliseconds, "A faulted session tried the connection again.");

		lock (first)
		{
			Assert.HasCount(2, first, "Once for each time that the handler was added.");
			Assert.AreEqual(failure.Reason, first[0].Exception.Reason);
			Assert.IsNotNull(first[0].Exception.InnerException, "The exception of the protocol is the inner one.");
		}

		lock (second)
			Assert.HasCount(1, second);

		lock (removed)
			Assert.IsEmpty(removed, "A handler that was removed was called.");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Disposing_a_session_closes_it()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		IRemoteFileSession session = await server.ConnectAsync(Token);

		await session.DisposeAsync();

		Assert.AreEqual(RemoteSessionState.Closed, session.State);

		await session.DisposeAsync();

		Assert.AreEqual(RemoteSessionState.Closed, session.State, "Disposing twice is harmless.");
	}

	/// <summary>Writes a file of pseudo-random bytes (the same bytes for the same seed) and returns its SHA-256, the witness of what a transfer must preserve.</summary>
	/// <summary>A file whose every 8 bytes say where they are, so that data that arrives from a wrong offset is noticed. Quick to make, unlike random data.</summary>
	private static byte[] WritePatternFile(string path, long length)
	{
		byte[] block = new byte[64 * 1024];

		using FileStream stream = new(path, FileMode.Create, FileAccess.Write, FileShare.None);
		using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

		for (long written = 0; written < length;)
		{
			int count = (int)Math.Min(block.Length, length - written);
			int whole = count & ~7;

			for (int i = 0; i < whole; i += 8)
				BinaryPrimitives.WriteInt64LittleEndian(block.AsSpan(i, 8), written + i);

			block.AsSpan(whole, count - whole).Fill(0xA5);
			stream.Write(block, 0, count);
			hash.AppendData(block, 0, count);
			written += count;
		}

		return hash.GetHashAndReset();
	}

	private static byte[] WriteRandomFile(string path, long length, int seed)
	{
		Random random = new(seed);
		byte[] block = new byte[64 * 1024];

		using FileStream stream = new(path, FileMode.Create, FileAccess.Write, FileShare.None);
		using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

		for (long written = 0; written < length;)
		{
			int count = (int)Math.Min(block.Length, length - written);
			random.NextBytes(block.AsSpan(0, count));
			stream.Write(block, 0, count);
			hash.AppendData(block, 0, count);
			written += count;
		}

		return hash.GetHashAndReset();
	}

	/// <summary>Records the reports on the thread that makes them: <see cref="Progress{T}"/> posts them, and a test would see them late and out of order.</summary>
	/// <summary>Cancels at the first report that says that something has moved, when most of the file has not.</summary>
	private sealed class CancelingProgress(CancellationTokenSource source) : IProgress<RemoteTransferProgress>
	{
		private long _bytesAtCancel;

		public long BytesAtCancel => Interlocked.Read(ref _bytesAtCancel);

		public void Report(RemoteTransferProgress value)
		{
			if (value.BytesTransferred > 0 && Interlocked.CompareExchange(ref _bytesAtCancel, value.BytesTransferred, 0) == 0)
				source.Cancel();
		}
	}

	private sealed class RecordingProgress : IProgress<RemoteTransferProgress>
	{
		private readonly List<RemoteTransferProgress> _reports = [];

		public IReadOnlyList<RemoteTransferProgress> Reports
		{
			get
			{
				lock (_reports)
					return [.. _reports];
			}
		}

		public void Report(RemoteTransferProgress value)
		{
			lock (_reports)
				_reports.Add(value);
		}
	}
}

[TestClass]
public sealed class SftpRemoteFileSessionContractTests : RemoteFileSessionContractTests
{
	protected override RemoteProtocol ExpectedProtocol => RemoteProtocol.Sftp;

	protected override bool ListingsCarryPermissions => true;

	protected override bool CancelingADownloadEndsTheSession => false;

	protected override async Task<ContractServer> StartServerAsync()
		=> await SftpContractServer.StartAsync();
}

[TestClass]
public sealed class FtpRemoteFileSessionContractTests : RemoteFileSessionContractTests
{
	protected override RemoteProtocol ExpectedProtocol => RemoteProtocol.Ftp;

	protected override bool ListingsCarryPermissions => false;

	protected override bool CancelingADownloadEndsTheSession => true;

	protected override async Task<ContractServer> StartServerAsync()
		=> await FtpContractServer.StartAsync();
}
