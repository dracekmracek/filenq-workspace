// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using FilenQ.TestSupport;
using static FilenQ.Ftp.Tests.FtpTestHelpers;

namespace FilenQ.Ftp.Tests;

/// <summary>Downloading files from a real FTP server: what arrives is compared byte for byte with what the server holds.</summary>
[TestClass]
public sealed class FtpDownloadTests
{
	private static readonly FtpServerOptions s_plain = new() { Mode = FtpServerMode.Plain };
	private static readonly FtpServerOptions s_slow = new() { Mode = FtpServerMode.Plain, BytesPerSecond = 16 * 1024 * 1024 };
	private static readonly FtpServerOptions s_withoutMachineListing = new() { Mode = FtpServerMode.Plain, DisabledCommands = ["MLSD", "MLST"] };

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	/// <summary>The part file that a download of <paramref name="target"/> would continue, named by the library itself: what a test needs to know is that this file is used, not how it is called.</summary>
	private static string PartFileOf(string target, FtpEntry remote)
		=> FtpPartFile.PathFor(target, FtpFileVersion.Of(remote) ?? throw new InvalidOperationException("The entry has no version."));

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_arrives_complete_and_the_part_file_is_gone()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		using TempDirectory local = new("filenq-ftp-local");
		byte[] hash = FtpTestServer.WriteRandomFile(server.Path("big.bin"), 3 * 1024 * 1024 + 123, seed: 7);
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpDownloadResult result = await session.DownloadFileAsync("/big.bin", local.Combine("big.bin"), cancellationToken: Token);

		Assert.AreEqual(3L * 1024 * 1024 + 123, result.Bytes);
		Assert.AreEqual(0L, result.ResumedFromBytes);
		CollectionAssert.AreEqual(hash, FtpTestServer.Sha256(local.Combine("big.bin")));
		CollectionAssert.AreEqual(new[] { "big.bin" }, LocalNames(local.Path), "A part file was left behind.");
		Assert.AreEqual(FtpSessionState.Connected, session.State);
		Assert.IsEmpty(Received(server.Fixture, "REST"), "A fresh download asked to continue.");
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
			byte[] hash = FtpTestServer.WriteRandomFile(server.Path($"f{length}.bin"), length, seed: length);

			FtpDownloadResult result = await session.DownloadFileAsync($"/f{length}.bin", local.Combine($"f{length}.bin"), cancellationToken: Token);

			Assert.AreEqual((long)length, result.Bytes);
			CollectionAssert.AreEqual(hash, FtpTestServer.Sha256(local.Combine($"f{length}.bin")), $"length {length}");
		}

		Assert.AreEqual(FtpSessionState.Connected, session.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_modification_time_of_the_remote_file_is_kept_when_it_is_exact_and_not_when_it_is_asked_not_to()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		using TempDirectory local = new("filenq-ftp-local");
		await File.WriteAllTextAsync(server.Path("a.txt"), "x", Token);
		File.SetLastWriteTimeUtc(server.Path("a.txt"), new DateTime(2020, 5, 6, 7, 8, 9, DateTimeKind.Utc));
		await using FtpSession session = await server.ConnectAsync(Token);

		_ = await session.DownloadFileAsync("/a.txt", local.Combine("kept.txt"), cancellationToken: Token);
		_ = await session.DownloadFileAsync("/a.txt", local.Combine("not kept.txt"), new FtpDownloadOptions { PreserveModifiedTime = false }, cancellationToken: Token);

		Assert.AreEqual(new DateTime(2020, 5, 6, 7, 8, 9, DateTimeKind.Utc), File.GetLastWriteTimeUtc(local.Combine("kept.txt")));
		Assert.IsGreaterThan(new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), File.GetLastWriteTimeUtc(local.Combine("not kept.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_time_that_is_only_to_the_minute_is_not_given_to_the_local_file()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Plain, DisabledCommands = ["MLSD", "MLST", "MDTM"] }));
		using TempDirectory local = new("filenq-ftp-local");
		await File.WriteAllTextAsync(server.Path("a.txt"), "x", Token);
		File.SetLastWriteTimeUtc(server.Path("a.txt"), new DateTime(2020, 5, 6, 7, 8, 9, DateTimeKind.Utc));
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpEntry entry = await session.StatAsync("/a.txt", Token);

		Assert.IsFalse(entry.IsModifiedExact, "The server was expected to give no exact time without MLST and MDTM.");

		_ = await session.DownloadFileAsync("/a.txt", local.Combine("a.txt"), cancellationToken: Token);

		Assert.IsGreaterThan(new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), File.GetLastWriteTimeUtc(local.Combine("a.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_target_that_exists_is_refused_before_anything_is_asked_of_the_server_unless_it_may_be_replaced()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		using TempDirectory local = new("filenq-ftp-local");
		await File.WriteAllTextAsync(server.Path("a.txt"), "new", Token);
		await File.WriteAllTextAsync(local.Combine("a.txt"), "old", Token);
		Directory.CreateDirectory(local.Combine("folder"));
		await using FtpSession session = await server.ConnectAsync(Token);
		string[] before = [.. server.Fixture.ReadCommands()];

		_ = await Assert.ThrowsAsync<IOException>(() => session.DownloadFileAsync("/a.txt", local.Combine("a.txt"), cancellationToken: Token));
		_ = await Assert.ThrowsAsync<IOException>(() => session.DownloadFileAsync("/a.txt", local.Combine("folder"), new FtpDownloadOptions { Overwrite = true }, cancellationToken: Token));

		Assert.AreEqual("old", await File.ReadAllTextAsync(local.Combine("a.txt"), Token));
		CollectionAssert.AreEqual(before, server.Fixture.ReadCommands().ToArray(), "The server was asked although the target was refused.");

		_ = await session.DownloadFileAsync("/a.txt", local.Combine("a.txt"), new FtpDownloadOptions { Overwrite = true }, cancellationToken: Token);

		Assert.AreEqual("new", await File.ReadAllTextAsync(local.Combine("a.txt"), Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_is_not_there_a_folder_and_a_file_with_no_permission_are_told_apart_and_the_session_survives()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Plain, Permissions = "elr" }));
		using TempDirectory local = new("filenq-ftp-local");
		Directory.CreateDirectory(server.Path("folder"));
		await File.WriteAllTextAsync(server.Path("secret.txt"), "x", Token);
		File.SetUnixFileMode(server.Path("secret.txt"), UnixFileMode.None);
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpOperationException missing = await Assert.ThrowsAsync<FtpOperationException>(() => session.DownloadFileAsync("/nothing.txt", local.Combine("a"), cancellationToken: Token));
		FtpOperationException folder = await Assert.ThrowsAsync<FtpOperationException>(() => session.DownloadFileAsync("/folder", local.Combine("b"), cancellationToken: Token));
		FtpOperationException secret = await Assert.ThrowsAsync<FtpOperationException>(() => session.DownloadFileAsync("/secret.txt", local.Combine("c"), cancellationToken: Token));

		Assert.AreEqual(FtpFailureReason.NotFound, missing.Reason);
		Assert.AreEqual(FtpFailureReason.NotAFile, folder.Reason);
		Assert.AreEqual(FtpFailureReason.PermissionDenied, secret.Reason, secret.Message);
		Assert.IsEmpty(LocalNames(local.Path), "Something was left behind in the target folder.");
		Assert.AreEqual(FtpSessionState.Connected, session.State, "A refused request must not end the session.");
		Assert.IsTrue(await session.ExistsAsync("/folder", Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_link_to_a_file_is_downloaded_as_the_file_and_a_link_to_a_folder_is_not_a_file()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_withoutMachineListing));
		using TempDirectory local = new("filenq-ftp-local");
		byte[] hash = FtpTestServer.WriteRandomFile(server.Path("real.bin"), 50_000, seed: 3);
		Directory.CreateDirectory(server.Path("folder"));
		File.CreateSymbolicLink(server.Path("link.bin"), server.Path("real.bin"));
		File.CreateSymbolicLink(server.Path("folderlink"), server.Path("folder"));
		File.CreateSymbolicLink(server.Path("dangling"), server.Path("nowhere"));
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpDownloadResult result = await session.DownloadFileAsync("/link.bin", local.Combine("link.bin"), cancellationToken: Token);
		FtpOperationException toFolder = await Assert.ThrowsAsync<FtpOperationException>(() => session.DownloadFileAsync("/folderlink", local.Combine("x"), cancellationToken: Token));
		FtpOperationException dangling = await Assert.ThrowsAsync<FtpOperationException>(() => session.DownloadFileAsync("/dangling", local.Combine("y"), cancellationToken: Token));

		Assert.AreEqual(50_000L, result.Bytes);
		CollectionAssert.AreEqual(hash, FtpTestServer.Sha256(local.Combine("link.bin")));
		Assert.AreEqual(FtpFailureReason.NotAFile, toFolder.Reason);
		Assert.IsTrue(dangling.Reason is FtpFailureReason.NotAFile or FtpFailureReason.NotFound, dangling.Reason.ToString());
		CollectionAssert.AreEqual(new[] { "link.bin" }, LocalNames(local.Path));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Progress_never_goes_backwards_and_ends_with_the_whole_file()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		using TempDirectory local = new("filenq-ftp-local");
		_ = FtpTestServer.WriteRandomFile(server.Path("big.bin"), 2 * 1024 * 1024, seed: 5);
		await using FtpSession session = await server.ConnectAsync(Token);
		List<FtpTransferProgress> reports = [];

		_ = await session.DownloadFileAsync("/big.bin", local.Combine("big.bin"), progress: new SynchronousProgress<FtpTransferProgress>(reports.Add), cancellationToken: Token);

		Assert.IsNotEmpty(reports);
		Assert.AreEqual(0L, reports[0].BytesTransferred);
		Assert.AreEqual(2L * 1024 * 1024, reports[^1].BytesTransferred);
		Assert.IsTrue(reports.All(static report => report.TotalBytes == 2L * 1024 * 1024));

		for (int i = 1; i < reports.Count; i++)
			Assert.IsGreaterThanOrEqualTo(reports[i - 1].BytesTransferred, reports[i].BytesTransferred);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_local_folder_that_is_not_there_is_a_local_problem_and_the_session_survives()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		using TempDirectory local = new("filenq-ftp-local");
		_ = FtpTestServer.WriteRandomFile(server.Path("big.bin"), 2 * 1024 * 1024, seed: 5);
		await using FtpSession session = await server.ConnectAsync(Token);

		// A target in a folder that does not exist: the part file cannot be created, which is a problem of the local side whatever the server does.
		_ = await Assert.ThrowsAsync<DirectoryNotFoundException>(() => session.DownloadFileAsync("/big.bin", local.Combine("missing folder/big.bin"), cancellationToken: Token));

		Assert.AreEqual(FtpSessionState.Connected, session.State);
		Assert.IsEmpty(LocalNames(local.Path));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Canceling_a_download_returns_at_once_ends_the_session_and_keeps_what_arrived_for_a_continuation()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_slow));
		using TempDirectory local = new("filenq-ftp-local");
		_ = FtpTestServer.WriteRandomFile(server.Path("big.bin"), 64 * 1024 * 1024, seed: 9);
		await using FtpSession session = await server.ConnectAsync(Token);
		using CancellationTokenSource cancel = new();

		Task<FtpDownloadResult> download = session.DownloadFileAsync("/big.bin", local.Combine("big.bin"), cancellationToken: cancel.Token);

		Assert.IsTrue(await TestWait.UntilAsync(() => LargestFile(local.Path, "*.part") > 1024 * 1024, TimeSpan.FromSeconds(20)), "The data did not start to arrive.");

		long canceledAt = Stopwatch.GetTimestamp();
		cancel.Cancel();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => download);

		Assert.IsLessThan(TimeSpan.FromSeconds(5), Stopwatch.GetElapsedTime(canceledAt), "The call did not return when it was canceled.");
		Assert.IsFalse(File.Exists(local.Combine("big.bin")), "A canceled download left a target that looks like a file.");
		Assert.IsTrue(await TestWait.UntilAsync(() => session.State is FtpSessionState.Faulted, TimeSpan.FromSeconds(20)), "The session of a canceled transfer is not usable and should say so.");
		Assert.IsTrue(Directory.EnumerateFiles(local.Path, "*.part").Any(), "The part file for a continuation is gone.");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_canceled_download_is_continued_from_where_it_stopped_and_the_result_is_the_whole_file()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_slow));
		using TempDirectory local = new("filenq-ftp-local");
		byte[] hash = FtpTestServer.WriteRandomFile(server.Path("big.bin"), 48 * 1024 * 1024, seed: 11);
		long kept;

		await using (FtpSession first = await server.ConnectAsync(Token))
		{
			using CancellationTokenSource cancel = new();

			Task<FtpDownloadResult> download = first.DownloadFileAsync("/big.bin", local.Combine("big.bin"), cancellationToken: cancel.Token);

			Assert.IsTrue(await TestWait.UntilAsync(() => LargestFile(local.Path, "*.part") > 4 * 1024 * 1024, TimeSpan.FromSeconds(20)), "The data did not start to arrive.");

			cancel.Cancel();

			_ = await Assert.ThrowsAsync<OperationCanceledException>(() => download);
			Assert.IsTrue(await TestWait.UntilAsync(() => first.State is FtpSessionState.Faulted, TimeSpan.FromSeconds(20)));
		}

		string part = Directory.EnumerateFiles(local.Path, "*.part").Single();
		kept = new FileInfo(part).Length;

		Assert.IsGreaterThan(0L, kept);
		Assert.IsLessThan(48L * 1024 * 1024, kept);

		await using FtpSession second = await server.ConnectAsync(Token);

		FtpDownloadResult result = await second.DownloadFileAsync("/big.bin", local.Combine("big.bin"), cancellationToken: Token);

		Assert.AreEqual(kept, result.ResumedFromBytes);
		Assert.AreEqual(48L * 1024 * 1024, result.Bytes);
		CollectionAssert.AreEqual(hash, FtpTestServer.Sha256(local.Combine("big.bin")), "The continued file is not the file.");
		Assert.IsNotEmpty(Received(server.Fixture, "REST"), "The continuation did not ask the server to continue.");
		CollectionAssert.AreEqual(new[] { "big.bin" }, LocalNames(local.Path), "The part file stayed.");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_part_file_that_already_holds_the_whole_file_needs_no_transfer_and_is_finished_by_the_checks()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		using TempDirectory local = new("filenq-ftp-local");
		byte[] hash = FtpTestServer.WriteRandomFile(server.Path("whole.bin"), 100_000, seed: 21);
		await using FtpSession session = await server.ConnectAsync(Token);
		FtpEntry remote = await session.StatAsync("/whole.bin", Token);
		string target = local.Combine("whole.bin");

		// What a crash between the end of the data and the move leaves behind: all of the data, in the part file of this version.
		File.Copy(server.Path("whole.bin"), PartFileOf(target, remote));

		FtpDownloadResult result = await session.DownloadFileAsync("/whole.bin", target, cancellationToken: Token);

		Assert.AreEqual(100_000L, result.Bytes);
		Assert.AreEqual(100_000L, result.ResumedFromBytes);
		Assert.IsEmpty(Received(server.Fixture, "RETR"), "The data was fetched again.");
		CollectionAssert.AreEqual(hash, FtpTestServer.Sha256(target));
		CollectionAssert.AreEqual(new[] { "whole.bin" }, LocalNames(local.Path));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_part_file_of_a_version_that_is_known_only_to_the_minute_is_never_continued()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Plain, DisabledCommands = ["MLSD", "MLST", "MDTM"] }));
		using TempDirectory local = new("filenq-ftp-local");
		byte[] hash = FtpTestServer.WriteRandomFile(server.Path("minute.bin"), 200_000, seed: 22);
		await using FtpSession session = await server.ConnectAsync(Token);
		FtpEntry remote = await session.StatAsync("/minute.bin", Token);
		string target = local.Combine("minute.bin");

		Assert.IsFalse(remote.IsModifiedExact, "The listing was expected to be in the style of ls -l.");

		// The first part of the same file in the part file that this listing would name: a listing to the minute cannot tell that the file is still the same.
		byte[] prefix = File.ReadAllBytes(server.Path("minute.bin"))[..50_000];
		await File.WriteAllBytesAsync(PartFileOf(target, remote), prefix, Token);

		FtpDownloadResult result = await session.DownloadFileAsync("/minute.bin", target, cancellationToken: Token);

		Assert.AreEqual(200_000L, result.Bytes);
		Assert.AreEqual(0L, result.ResumedFromBytes);
		Assert.IsEmpty(Received(server.Fixture, "REST"), "A download that cannot know the version asked the server to continue.");
		CollectionAssert.AreEqual(hash, FtpTestServer.Sha256(target));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_part_file_of_another_version_of_the_file_is_never_continued()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		using TempDirectory local = new("filenq-ftp-local");
		byte[] hash = FtpTestServer.WriteRandomFile(server.Path("a.bin"), 300_000, seed: 21);
		await using FtpSession session = await server.ConnectAsync(Token);

		// What an earlier attempt would have left, of a file that has another size and another time.
		string stale = local.Combine("a.bin.filenq-123456-1500000000.part");
		await File.WriteAllBytesAsync(stale, new byte[1000], Token);

		FtpDownloadResult result = await session.DownloadFileAsync("/a.bin", local.Combine("a.bin"), cancellationToken: Token);

		Assert.AreEqual(0L, result.ResumedFromBytes);
		CollectionAssert.AreEqual(hash, FtpTestServer.Sha256(local.Combine("a.bin")));
		Assert.IsFalse(File.Exists(stale), "A part file that can never be continued stayed.");
		Assert.IsEmpty(Received(server.Fixture, "REST"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Resume_off_starts_from_the_beginning_and_removes_what_was_there()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		using TempDirectory local = new("filenq-ftp-local");
		byte[] hash = FtpTestServer.WriteRandomFile(server.Path("a.bin"), 300_000, seed: 22);
		await using FtpSession session = await server.ConnectAsync(Token);
		FtpEntry entry = await session.StatAsync("/a.bin", Token);
		string part = PartFileOf(local.Combine("a.bin"), entry);

		// The right name, wrong content: a continuation would put the garbage into the file.
		await File.WriteAllBytesAsync(part, Enumerable.Repeat((byte)0xAA, 1000).ToArray(), Token);

		FtpDownloadResult result = await session.DownloadFileAsync("/a.bin", local.Combine("a.bin"), new FtpDownloadOptions { Resume = false }, cancellationToken: Token);

		Assert.AreEqual(0L, result.ResumedFromBytes);
		CollectionAssert.AreEqual(hash, FtpTestServer.Sha256(local.Combine("a.bin")));
		Assert.IsEmpty(Received(server.Fixture, "REST"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_part_file_of_this_version_is_continued_and_one_that_is_too_long_is_not_trusted()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		using TempDirectory local = new("filenq-ftp-local");
		byte[] content = new byte[300_000];
		new Random(31).NextBytes(content);
		await File.WriteAllBytesAsync(server.Path("a.bin"), content, Token);
		await File.WriteAllBytesAsync(server.Path("b.bin"), content, Token);
		await using FtpSession session = await server.ConnectAsync(Token);
		FtpEntry a = await session.StatAsync("/a.bin", Token);
		FtpEntry b = await session.StatAsync("/b.bin", Token);

		// The first 100,000 bytes are there: the download takes the rest.
		await File.WriteAllBytesAsync(PartFileOf(local.Combine("a.bin"), a), content.AsMemory(0, 100_000).ToArray(), Token);

		// More than the file has: it cannot be a start of it.
		await File.WriteAllBytesAsync(PartFileOf(local.Combine("b.bin"), b), new byte[400_000], Token);

		FtpDownloadResult resumed = await session.DownloadFileAsync("/a.bin", local.Combine("a.bin"), cancellationToken: Token);
		FtpDownloadResult fresh = await session.DownloadFileAsync("/b.bin", local.Combine("b.bin"), cancellationToken: Token);

		Assert.AreEqual(100_000L, resumed.ResumedFromBytes);
		Assert.AreEqual(0L, fresh.ResumedFromBytes);
		CollectionAssert.AreEqual(content, await File.ReadAllBytesAsync(local.Combine("a.bin"), Token));
		CollectionAssert.AreEqual(content, await File.ReadAllBytesAsync(local.Combine("b.bin"), Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_without_rest_downloads_from_the_beginning_even_when_a_part_file_is_there()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Plain, DisabledCommands = ["REST"] }));
		using TempDirectory local = new("filenq-ftp-local");
		byte[] hash = FtpTestServer.WriteRandomFile(server.Path("a.bin"), 300_000, seed: 41);
		await using FtpSession session = await server.ConnectAsync(Token);
		FtpEntry entry = await session.StatAsync("/a.bin", Token);

		Assert.IsFalse(session.Features.HasFlag(FtpServerFeatures.Resume));

		await File.WriteAllBytesAsync(PartFileOf(local.Combine("a.bin"), entry), new byte[100_000], Token);

		FtpDownloadResult result = await session.DownloadFileAsync("/a.bin", local.Combine("a.bin"), cancellationToken: Token);

		Assert.AreEqual(0L, result.ResumedFromBytes);
		CollectionAssert.AreEqual(hash, FtpTestServer.Sha256(local.Combine("a.bin")));
		Assert.IsEmpty(Received(server.Fixture, "REST"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_name_that_is_longer_than_a_part_file_name_may_be_still_works_and_a_name_with_spaces_and_accents()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(s_plain));
		using TempDirectory local = new("filenq-ftp-local");
		string longName = new string('d', 200) + ".bin";
		string odd = "složka  žluťoučký kůň #1 [a] (b) %20.txt";
		byte[] hashLong = FtpTestServer.WriteRandomFile(server.Path(longName), 10_000, seed: 51);
		byte[] hashOdd = FtpTestServer.WriteRandomFile(server.Path(odd), 10_000, seed: 52);
		await using FtpSession session = await server.ConnectAsync(Token);

		_ = await session.DownloadFileAsync("/" + longName, local.Combine(longName), cancellationToken: Token);
		_ = await session.DownloadFileAsync("/" + odd, local.Combine(odd), cancellationToken: Token);

		CollectionAssert.AreEqual(hashLong, FtpTestServer.Sha256(local.Combine(longName)));
		CollectionAssert.AreEqual(hashOdd, FtpTestServer.Sha256(local.Combine(odd)));
	}
}

/// <summary>Reports on the thread that reports: tests that look at the order of reports must not have a context in between that reorders them.</summary>
internal sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
{
	public void Report(T value)
		=> handler(value);
}
