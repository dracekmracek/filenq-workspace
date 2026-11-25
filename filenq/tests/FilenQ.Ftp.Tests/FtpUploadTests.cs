// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using FilenQ.TestSupport;
using static FilenQ.Ftp.Tests.FtpTestHelpers;

namespace FilenQ.Ftp.Tests;

/// <summary>Uploading files to a real FTP server: what the server holds afterwards is compared byte for byte with what was sent, with ordinary file APIs as the witness.</summary>
[TestClass]
public sealed class FtpUploadTests
{
	private static readonly FtpServerOptions s_plain = new() { Mode = FtpServerMode.Plain };
	private static readonly FtpServerOptions s_slow = new() { Mode = FtpServerMode.Plain, BytesPerSecond = 16 * 1024 * 1024 };
	private static readonly FtpServerOptions s_withoutMachineListing = new() { Mode = FtpServerMode.Plain, DisabledCommands = ["MLSD", "MLST"] };

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_new_file_arrives_complete_through_a_temporary_file_that_is_gone()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		using TempDirectory local = new("filenq-ftp-local");
		byte[] hash = FtpTestServer.WriteRandomFile(local.Combine("big.bin"), 3 * 1024 * 1024 + 77, seed: 1);
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpEntry stored = await session.UploadFileAsync(local.Combine("big.bin"), "/big.bin", cancellationToken: Token);

		Assert.AreEqual(3L * 1024 * 1024 + 77, stored.Size);
		Assert.AreEqual("big.bin", stored.Name);
		CollectionAssert.AreEqual(hash, FtpTestServer.Sha256(server.Path("big.bin")));
		CollectionAssert.AreEqual(new[] { "big.bin" }, LocalNames(server.Root), "A temporary file was left on the server.");

		string[] stors = Received(server.Fixture, "STOR");

		Assert.HasCount(1, stors);
		Assert.Contains(".filenq-", stors[0], StringComparison.Ordinal, "The data did not go through a temporary file.");
		Assert.DoesNotContain("big.bin", stors[0], StringComparison.Ordinal);
		Assert.HasCount(1, Received(server.Fixture, "RNTO"));
		Assert.AreEqual(FtpSessionState.Connected, session.State);
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_of_any_length_down_to_none_arrives(bool machineListing)
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(machineListing ? s_plain : s_withoutMachineListing));
		using TempDirectory local = new("filenq-ftp-local");
		await using FtpSession session = await server.ConnectAsync(Token);

		foreach (int length in new[] { 0, 1, 4095, 4096, 4097, 65536, 100_000 })
		{
			byte[] hash = FtpTestServer.WriteRandomFile(local.Combine($"f{length}.bin"), length, seed: length);

			FtpEntry stored = await session.UploadFileAsync(local.Combine($"f{length}.bin"), $"/f{length}.bin", cancellationToken: Token);

			Assert.AreEqual((long)length, FtpTestServer.Length(server.Path($"f{length}.bin")), $"length {length}");
			Assert.AreEqual((long)length, stored.Size, $"length {length}");
			CollectionAssert.AreEqual(hash, FtpTestServer.Sha256(server.Path($"f{length}.bin")), $"length {length}");
		}

		Assert.AreEqual(FtpSessionState.Connected, session.State);
		Assert.HasCount(7, LocalNames(server.Root));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_modification_time_of_the_local_file_is_given_to_the_remote_file_unless_it_is_asked_not_to()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		using TempDirectory local = new("filenq-ftp-local");
		await File.WriteAllTextAsync(local.Combine("a.txt"), "x", Token);
		File.SetLastWriteTimeUtc(local.Combine("a.txt"), new DateTime(2021, 3, 4, 5, 6, 7, DateTimeKind.Utc));
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpEntry kept = await session.UploadFileAsync(local.Combine("a.txt"), "/kept.txt", cancellationToken: Token);
		_ = await session.UploadFileAsync(local.Combine("a.txt"), "/not-kept.txt", new FtpUploadOptions { PreserveModifiedTime = false }, cancellationToken: Token);

		Assert.AreEqual(new DateTime(2021, 3, 4, 5, 6, 7, DateTimeKind.Utc), File.GetLastWriteTimeUtc(server.Path("kept.txt")));
		Assert.AreEqual(new DateTimeOffset(2021, 3, 4, 5, 6, 7, TimeSpan.Zero), kept.Modified, "The entry that is returned does not show the time that the server has.");
		Assert.IsGreaterThan(new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), File.GetLastWriteTimeUtc(server.Path("not-kept.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_time_in_1970_is_given_to_the_remote_file_and_one_before_1970_is_not_because_the_protocol_has_none()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		using TempDirectory local = new("filenq-ftp-local");
		await File.WriteAllTextAsync(local.Combine("in.txt"), "x", Token);
		await File.WriteAllTextAsync(local.Combine("before.txt"), "x", Token);
		File.SetLastWriteTimeUtc(local.Combine("in.txt"), new DateTime(1970, 1, 2, 3, 4, 5, DateTimeKind.Utc));
		File.SetLastWriteTimeUtc(local.Combine("before.txt"), new DateTime(1969, 12, 30, 3, 4, 5, DateTimeKind.Utc));
		await using FtpSession session = await server.ConnectAsync(Token);

		_ = await session.UploadFileAsync(local.Combine("in.txt"), "/in.txt", cancellationToken: Token);
		_ = await session.UploadFileAsync(local.Combine("before.txt"), "/before.txt", cancellationToken: Token);

		Assert.AreEqual(new DateTime(1970, 1, 2, 3, 4, 5, DateTimeKind.Utc), File.GetLastWriteTimeUtc(server.Path("in.txt")));
		Assert.IsGreaterThan(new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), File.GetLastWriteTimeUtc(server.Path("before.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_without_mfmt_keeps_the_time_of_the_upload_and_the_upload_succeeds()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Plain, DisabledCommands = ["MFMT"] }));
		using TempDirectory local = new("filenq-ftp-local");
		await File.WriteAllTextAsync(local.Combine("a.txt"), "x", Token);
		File.SetLastWriteTimeUtc(local.Combine("a.txt"), new DateTime(2021, 3, 4, 5, 6, 7, DateTimeKind.Utc));
		await using FtpSession session = await server.ConnectAsync(Token);

		Assert.IsFalse(session.Features.HasFlag(FtpServerFeatures.SetModifiedTime));

		_ = await session.UploadFileAsync(local.Combine("a.txt"), "/a.txt", cancellationToken: Token);

		Assert.IsGreaterThan(new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), File.GetLastWriteTimeUtc(server.Path("a.txt")));
		Assert.IsEmpty(Received(server.Fixture, "MFMT"), "A command that the server does not list was sent.");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_existing_file_is_not_replaced_unless_that_is_allowed_and_nothing_is_sent_before_the_refusal()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		using TempDirectory local = new("filenq-ftp-local");
		await File.WriteAllTextAsync(local.Combine("a.txt"), "new content", Token);
		await File.WriteAllTextAsync(server.Path("a.txt"), "old content", Token);
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpOperationException refused = await Assert.ThrowsAsync<FtpOperationException>(() => session.UploadFileAsync(local.Combine("a.txt"), "/a.txt", cancellationToken: Token));

		Assert.AreEqual(FtpFailureReason.AlreadyExists, refused.Reason);
		Assert.AreEqual("old content", await File.ReadAllTextAsync(server.Path("a.txt"), Token));
		Assert.IsEmpty(Received(server.Fixture, "STOR"), "Data was sent although the file may not be replaced.");

		_ = await session.UploadFileAsync(local.Combine("a.txt"), "/a.txt", new FtpUploadOptions { Overwrite = true }, cancellationToken: Token);

		Assert.AreEqual("new content", await File.ReadAllTextAsync(server.Path("a.txt"), Token));
		CollectionAssert.AreEqual(new[] { "a.txt" }, LocalNames(server.Root));
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_permissions_of_a_replaced_file_stay_and_the_ones_that_are_asked_for_are_given(bool machineListing)
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(machineListing ? s_plain : s_withoutMachineListing));
		using TempDirectory local = new("filenq-ftp-local");
		await File.WriteAllTextAsync(local.Combine("a.txt"), "new", Token);
		await File.WriteAllTextAsync(server.Path("a.txt"), "old", Token);
		File.SetUnixFileMode(server.Path("a.txt"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
		await using FtpSession session = await server.ConnectAsync(Token);

		_ = await session.UploadFileAsync(local.Combine("a.txt"), "/a.txt", new FtpUploadOptions { Overwrite = true }, cancellationToken: Token);
		UnixFileMode replaced = File.GetUnixFileMode(server.Path("a.txt"));

		_ = await session.UploadFileAsync(local.Combine("a.txt"), "/new.txt", new FtpUploadOptions { Permissions = 0b110_000_000 }, cancellationToken: Token);
		UnixFileMode created = File.GetUnixFileMode(server.Path("new.txt"));

		Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead, replaced, "The replaced file lost its permissions.");
		Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, created);
		Assert.AreEqual("new", await File.ReadAllTextAsync(server.Path("a.txt"), Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_written_directly_goes_to_its_own_name_and_keeps_owner_and_permissions()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		using TempDirectory local = new("filenq-ftp-local");
		byte[] hash = FtpTestServer.WriteRandomFile(local.Combine("a.bin"), 200_000, seed: 8);
		await File.WriteAllTextAsync(server.Path("a.bin"), "old", Token);
		File.SetUnixFileMode(server.Path("a.bin"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
		await using FtpSession session = await server.ConnectAsync(Token);

		_ = await session.UploadFileAsync(local.Combine("a.bin"), "/a.bin", new FtpUploadOptions { Overwrite = true, WriteDirectly = true }, cancellationToken: Token);

		CollectionAssert.AreEqual(hash, FtpTestServer.Sha256(server.Path("a.bin")));
		Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead, File.GetUnixFileMode(server.Path("a.bin")));
		Assert.IsEmpty(Received(server.Fixture, "RNTO"), "A file that is written directly was renamed.");
		CollectionAssert.AreEqual(new[] { "STOR /a.bin" }, Received(server.Fixture, "STOR"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_link_is_written_through_and_stays_a_link()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_withoutMachineListing));
		using TempDirectory local = new("filenq-ftp-local");
		byte[] hash = FtpTestServer.WriteRandomFile(local.Combine("a.bin"), 100_000, seed: 12);
		await File.WriteAllTextAsync(server.Path("real.bin"), "old", Token);
		File.CreateSymbolicLink(server.Path("link.bin"), server.Path("real.bin"));
		await using FtpSession session = await server.ConnectAsync(Token);

		_ = await session.UploadFileAsync(local.Combine("a.bin"), "/link.bin", new FtpUploadOptions { Overwrite = true }, cancellationToken: Token);

		Assert.IsNotNull(new FileInfo(server.Path("link.bin")).LinkTarget, "The link was replaced by a file.");
		CollectionAssert.AreEqual(hash, FtpTestServer.Sha256(server.Path("real.bin")), "The file behind the link does not have the new content.");
		Assert.IsEmpty(Received(server.Fixture, "RNTO"));
		CollectionAssert.AreEquivalent(new[] { "link.bin", "real.bin" }, LocalNames(server.Root));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_does_not_replace_by_renaming_gets_the_old_file_removed_first_and_still_ends_with_the_new_content()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Plain, RenameRefusesExisting = true }));
		using TempDirectory local = new("filenq-ftp-local");
		byte[] hash = FtpTestServer.WriteRandomFile(local.Combine("a.bin"), 100_000, seed: 13);
		await File.WriteAllTextAsync(server.Path("a.bin"), "old", Token);
		await using FtpSession session = await server.ConnectAsync(Token);

		_ = await session.UploadFileAsync(local.Combine("a.bin"), "/a.bin", new FtpUploadOptions { Overwrite = true }, cancellationToken: Token);

		CollectionAssert.AreEqual(hash, FtpTestServer.Sha256(server.Path("a.bin")));
		CollectionAssert.AreEqual(new[] { "a.bin" }, LocalNames(server.Root));
		Assert.HasCount(1, Received(server.Fixture, "DELE"), "The old file was not removed.");
		Assert.HasCount(2, Received(server.Fixture, "RNTO"), "The refused rename and the one that followed the removal were expected.");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_path_that_cannot_hold_the_file_is_told_apart_from_a_refusal_and_the_session_survives()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		using TempDirectory local = new("filenq-ftp-local");
		await File.WriteAllTextAsync(local.Combine("a.txt"), "x", Token);
		Directory.CreateDirectory(server.Path("folder"));
		await File.WriteAllTextAsync(server.Path("file.txt"), "x", Token);
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpOperationException onFolder = await Assert.ThrowsAsync<FtpOperationException>(() => session.UploadFileAsync(local.Combine("a.txt"), "/folder", new FtpUploadOptions { Overwrite = true }, cancellationToken: Token));
		FtpOperationException missing = await Assert.ThrowsAsync<FtpOperationException>(() => session.UploadFileAsync(local.Combine("a.txt"), "/nothing/a.txt", cancellationToken: Token));
		FtpOperationException underFile = await Assert.ThrowsAsync<FtpOperationException>(() => session.UploadFileAsync(local.Combine("a.txt"), "/file.txt/a.txt", cancellationToken: Token));

		Assert.AreEqual(FtpFailureReason.AlreadyExists, onFolder.Reason);
		Assert.AreEqual(FtpFailureReason.NotFound, missing.Reason, missing.Message);
		Assert.AreEqual(FtpFailureReason.NotADirectory, underFile.Reason, underFile.Message);
		Assert.AreEqual(FtpSessionState.Connected, session.State, "A refused request must not end the session.");
		CollectionAssert.AreEquivalent(new[] { "folder", "file.txt" }, LocalNames(server.Root), "Something was left behind on the server.");
		Assert.IsTrue(await session.ExistsAsync("/folder", Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_account_that_may_not_write_gets_permission_denied_and_the_session_survives()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Plain, Permissions = "elr" }));
		using TempDirectory local = new("filenq-ftp-local");
		await File.WriteAllTextAsync(local.Combine("a.txt"), "x", Token);
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpOperationException refused = await Assert.ThrowsAsync<FtpOperationException>(() => session.UploadFileAsync(local.Combine("a.txt"), "/a.txt", cancellationToken: Token));

		Assert.AreEqual(FtpFailureReason.PermissionDenied, refused.Reason, refused.Message);
		Assert.AreEqual(FtpSessionState.Connected, session.State);
		Assert.IsEmpty(LocalNames(server.Root));
		Assert.IsTrue(await session.ExistsAsync("/", Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_local_file_that_is_not_there_is_the_callers_problem_and_the_server_is_not_asked()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		using TempDirectory local = new("filenq-ftp-local");
		await using FtpSession session = await server.ConnectAsync(Token);
		int before = server.Fixture.ReadCommands().Count;

		_ = await Assert.ThrowsAsync<FileNotFoundException>(() => session.UploadFileAsync(local.Combine("nothing.bin"), "/a.bin", cancellationToken: Token));
		_ = await Assert.ThrowsAsync<DirectoryNotFoundException>(() => session.UploadFileAsync(local.Combine("no folder/a.bin"), "/a.bin", cancellationToken: Token));

		Assert.HasCount(before, server.Fixture.ReadCommands());
		Assert.AreEqual(FtpSessionState.Connected, session.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_local_file_that_changes_while_it_is_sent_fails_the_upload_and_leaves_the_old_file_and_no_temporary_file()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_slow));
		using TempDirectory local = new("filenq-ftp-local");
		_ = FtpTestServer.WriteRandomFile(local.Combine("big.bin"), 32 * 1024 * 1024, seed: 14);
		await File.WriteAllTextAsync(server.Path("big.bin"), "old", Token);
		await using FtpSession session = await server.ConnectAsync(Token);

		Task<FtpEntry> upload = session.UploadFileAsync(local.Combine("big.bin"), "/big.bin", new FtpUploadOptions { Overwrite = true }, cancellationToken: Token);

		// The server holds a part of the data: the transfer is on its way.
		Assert.IsTrue(await TestWait.UntilAsync(() => LargestFile(server.Root, ".filenq-*.tmp") > 1024 * 1024, TimeSpan.FromSeconds(20)), "The data did not start to arrive.");

		using (FileStream append = new(local.Combine("big.bin"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
			append.WriteByte(1);

		IOException failure = await Assert.ThrowsAsync<IOException>(() => upload);

		Assert.Contains("changed", failure.Message, StringComparison.Ordinal);
		Assert.AreEqual("old", await File.ReadAllTextAsync(server.Path("big.bin"), Token), "A torn file replaced the old one.");
		Assert.AreEqual(FtpSessionState.Connected, session.State, "A problem of the local file is not a problem of the connection.");
		Assert.IsTrue(await TestWait.UntilAsync(() => LocalNames(server.Root).SequenceEqual(["big.bin"]), TimeSpan.FromSeconds(20)), "The temporary file stayed: " + string.Join(", ", LocalNames(server.Root)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Canceling_an_upload_returns_at_once_leaves_the_old_file_removes_the_temporary_one_and_the_session_lives_on()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_slow));
		using TempDirectory local = new("filenq-ftp-local");
		_ = FtpTestServer.WriteRandomFile(local.Combine("big.bin"), 64 * 1024 * 1024, seed: 15);
		await File.WriteAllTextAsync(server.Path("big.bin"), "old", Token);
		await using FtpSession session = await server.ConnectAsync(Token);
		using CancellationTokenSource cancel = new();

		Task<FtpEntry> upload = session.UploadFileAsync(local.Combine("big.bin"), "/big.bin", new FtpUploadOptions { Overwrite = true }, cancellationToken: cancel.Token);

		Assert.IsTrue(await TestWait.UntilAsync(() => LargestFile(server.Root, ".filenq-*.tmp") > 1024 * 1024, TimeSpan.FromSeconds(20)), "The data did not start to arrive.");

		long canceledAt = Stopwatch.GetTimestamp();
		cancel.Cancel();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => upload);

		Assert.IsLessThan(TimeSpan.FromSeconds(5), Stopwatch.GetElapsedTime(canceledAt), "The call did not return when it was canceled.");

		// The session does the clean-up in the background and is usable again when it is done: this request waits for its turn.
		Assert.IsTrue(await session.ExistsAsync("/big.bin", Token));
		Assert.AreEqual(FtpSessionState.Connected, session.State, "A canceled upload ends in order and must not end the session.");
		Assert.AreEqual("old", await File.ReadAllTextAsync(server.Path("big.bin"), Token), "A canceled upload changed the old file.");
		Assert.IsTrue(await TestWait.UntilAsync(() => LocalNames(server.Root).SequenceEqual(["big.bin"]), TimeSpan.FromSeconds(20)), "The temporary file stayed: " + string.Join(", ", LocalNames(server.Root)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Closing_the_session_right_after_a_canceled_upload_does_not_leave_the_temporary_file_on_the_server()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_slow));
		using TempDirectory local = new("filenq-ftp-local");
		_ = FtpTestServer.WriteRandomFile(local.Combine("big.bin"), 64 * 1024 * 1024, seed: 16);
		FtpSession session = await server.ConnectAsync(Token);
		using CancellationTokenSource cancel = new();

		Task<FtpEntry> upload = session.UploadFileAsync(local.Combine("big.bin"), "/big.bin", cancellationToken: cancel.Token);

		Assert.IsTrue(await TestWait.UntilAsync(() => LargestFile(server.Root, ".filenq-*.tmp") > 1024 * 1024, TimeSpan.FromSeconds(20)), "The data did not start to arrive.");

		cancel.Cancel();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => upload);

		// Nobody waits for the clean-up of the canceled call, and closing the session must not cut it short.
		await session.DisposeAsync();

		Assert.IsEmpty(LocalNames(server.Root), "The temporary file stayed on the server: " + string.Join(", ", LocalNames(server.Root)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_version_that_was_read_must_still_be_the_one_there_before_the_file_is_replaced()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		using TempDirectory local = new("filenq-ftp-local");
		await File.WriteAllTextAsync(local.Combine("a.txt"), "mine", Token);
		await File.WriteAllTextAsync(server.Path("a.txt"), "theirs", Token);
		File.SetLastWriteTimeUtc(server.Path("a.txt"), new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
		await using FtpSession session = await server.ConnectAsync(Token);
		FtpFileVersion read = FtpFileVersion.Of(await session.StatAsync("/a.txt", Token))!.Value;

		// Somebody else saves the file after it was read.
		await File.WriteAllTextAsync(server.Path("a.txt"), "theirs, changed", Token);
		File.SetLastWriteTimeUtc(server.Path("a.txt"), new DateTime(2020, 1, 2, 0, 0, 0, DateTimeKind.Utc));

		FtpOperationException conflict = await Assert.ThrowsAsync<FtpOperationException>(() => session.UploadFileAsync(local.Combine("a.txt"), "/a.txt", new FtpUploadOptions { ExpectedRemoteVersion = read }, cancellationToken: Token));

		Assert.AreEqual(FtpFailureReason.Conflict, conflict.Reason);
		Assert.AreEqual("theirs, changed", await File.ReadAllTextAsync(server.Path("a.txt"), Token));
		Assert.IsEmpty(Received(server.Fixture, "STOR"), "Data was sent although the file had changed.");

		FtpFileVersion current = FtpFileVersion.Of(await session.StatAsync("/a.txt", Token))!.Value;

		_ = await session.UploadFileAsync(local.Combine("a.txt"), "/a.txt", new FtpUploadOptions { ExpectedRemoteVersion = current }, cancellationToken: Token);

		Assert.AreEqual("mine", await File.ReadAllTextAsync(server.Path("a.txt"), Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_was_removed_since_it_was_read_is_a_conflict_too()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		using TempDirectory local = new("filenq-ftp-local");
		await File.WriteAllTextAsync(local.Combine("a.txt"), "mine", Token);
		await File.WriteAllTextAsync(server.Path("a.txt"), "theirs", Token);
		await using FtpSession session = await server.ConnectAsync(Token);
		FtpFileVersion read = FtpFileVersion.Of(await session.StatAsync("/a.txt", Token))!.Value;
		File.Delete(server.Path("a.txt"));

		FtpOperationException conflict = await Assert.ThrowsAsync<FtpOperationException>(() => session.UploadFileAsync(local.Combine("a.txt"), "/a.txt", new FtpUploadOptions { ExpectedRemoteVersion = read }, cancellationToken: Token));

		Assert.AreEqual(FtpFailureReason.Conflict, conflict.Reason);
		Assert.IsFalse(File.Exists(server.Path("a.txt")), "A file that was removed came back.");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_changed_by_somebody_else_during_the_upload_is_not_replaced_and_the_temporary_file_goes()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_slow));
		using TempDirectory local = new("filenq-ftp-local");
		_ = FtpTestServer.WriteRandomFile(local.Combine("big.bin"), 32 * 1024 * 1024, seed: 16);
		await File.WriteAllTextAsync(server.Path("big.bin"), "theirs", Token);
		File.SetLastWriteTimeUtc(server.Path("big.bin"), new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
		await using FtpSession session = await server.ConnectAsync(Token);
		FtpFileVersion read = FtpFileVersion.Of(await session.StatAsync("/big.bin", Token))!.Value;

		Task<FtpEntry> upload = session.UploadFileAsync(local.Combine("big.bin"), "/big.bin", new FtpUploadOptions { ExpectedRemoteVersion = read }, cancellationToken: Token);

		Assert.IsTrue(await TestWait.UntilAsync(() => LargestFile(server.Root, ".filenq-*.tmp") > 1024 * 1024, TimeSpan.FromSeconds(20)), "The data did not start to arrive.");

		// Somebody else saves the file while the new content is on its way.
		await File.WriteAllTextAsync(server.Path("big.bin"), "somebody was here", Token);
		File.SetLastWriteTimeUtc(server.Path("big.bin"), new DateTime(2020, 1, 2, 0, 0, 0, DateTimeKind.Utc));

		FtpOperationException conflict = await Assert.ThrowsAsync<FtpOperationException>(() => upload);

		Assert.AreEqual(FtpFailureReason.Conflict, conflict.Reason);
		Assert.AreEqual("somebody was here", await File.ReadAllTextAsync(server.Path("big.bin"), Token));
		Assert.IsTrue(await TestWait.UntilAsync(() => LocalNames(server.Root).SequenceEqual(["big.bin"]), TimeSpan.FromSeconds(20)), "The temporary file stayed: " + string.Join(", ", LocalNames(server.Root)));
		Assert.AreEqual(FtpSessionState.Connected, session.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Progress_never_goes_backwards_and_ends_with_the_whole_file()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		using TempDirectory local = new("filenq-ftp-local");
		_ = FtpTestServer.WriteRandomFile(local.Combine("big.bin"), 4 * 1024 * 1024, seed: 17);
		await using FtpSession session = await server.ConnectAsync(Token);
		List<FtpTransferProgress> reports = [];

		_ = await session.UploadFileAsync(local.Combine("big.bin"), "/big.bin", progress: new SynchronousProgress<FtpTransferProgress>(reports.Add), cancellationToken: Token);

		Assert.IsNotEmpty(reports);
		Assert.AreEqual(0L, reports[0].BytesTransferred);
		Assert.AreEqual(4L * 1024 * 1024, reports[^1].BytesTransferred);
		Assert.IsTrue(reports.All(static report => report.TotalBytes == 4L * 1024 * 1024));

		for (int i = 1; i < reports.Count; i++)
			Assert.IsGreaterThanOrEqualTo(reports[i - 1].BytesTransferred, reports[i].BytesTransferred);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Names_with_spaces_accents_and_the_characters_of_urls_are_sent_as_they_are()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		using TempDirectory local = new("filenq-ftp-local");
		string[] names = ["složka žluťoučký kůň #1 [a] (b) %20.txt", "100%25.txt", "%2e%2e", "a;b&c=d.txt", "'quoted' \"double\".txt", "tab\u00a0nbsp.txt", "\u202etxt.exe"];
		await File.WriteAllTextAsync(local.Combine("content"), "x", Token);
		await using FtpSession session = await server.ConnectAsync(Token);

		foreach (string name in names)
			_ = await session.UploadFileAsync(local.Combine("content"), "/" + name, cancellationToken: Token);

		CollectionAssert.AreEquivalent(names, LocalNames(server.Root));

		// A name that looks like an encoded one is the name of another file than the decoded one: nothing may have been decoded on the way.
		Assert.IsFalse(File.Exists(server.Path("100%.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_new_empty_file_is_created_and_an_existing_one_is_only_emptied_when_that_is_asked()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		await File.WriteAllTextAsync(server.Path("old.txt"), "content", Token);
		File.SetUnixFileMode(server.Path("old.txt"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
		Directory.CreateDirectory(server.Path("folder"));
		await using FtpSession session = await server.ConnectAsync(Token);

		await session.CreateFileAsync("/new.txt", cancellationToken: Token);
		FtpOperationException exists = await Assert.ThrowsAsync<FtpOperationException>(() => session.CreateFileAsync("/old.txt", cancellationToken: Token));
		FtpOperationException folder = await Assert.ThrowsAsync<FtpOperationException>(() => session.CreateFileAsync("/folder", overwrite: true, cancellationToken: Token));

		Assert.AreEqual(0L, FtpTestServer.Length(server.Path("new.txt")));
		Assert.AreEqual(FtpFailureReason.AlreadyExists, exists.Reason);
		Assert.AreEqual(FtpFailureReason.AlreadyExists, folder.Reason);
		Assert.AreEqual("content", await File.ReadAllTextAsync(server.Path("old.txt"), Token), "A file that may not be replaced was emptied.");

		await session.CreateFileAsync("/old.txt", overwrite: true, cancellationToken: Token);

		Assert.AreEqual(0L, FtpTestServer.Length(server.Path("old.txt")));
		Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead, File.GetUnixFileMode(server.Path("old.txt")), "Emptying the file changed its permissions.");
		CollectionAssert.AreEquivalent(new[] { "new.txt", "old.txt", "folder" }, LocalNames(server.Root));
	}
}
