// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using FilenQ.Remote.Transfers;
using FilenQ.RemoteFiles;
using FilenQ.TestSupport;

namespace FilenQ.Remote.Tests;

/// <summary>
/// The transfer queue against a real server of each protocol (a real OpenSSH server with SFTP, a real FTP server over explicit TLS), through the registry of sessions and the connector as the application uses them. The
/// scheduling and the failure rules are tested with scripted sessions (<see cref="TransferManagerSchedulingTests"/>, <see cref="TransferManagerFailureTests"/>); these tests show that what the sessions do (what
/// they write, where they stop, what a cancel does to them) is what the queue relies on.
/// </summary>
[TestClass]
public abstract class TransferManagerServerTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	/// <summary>Starts a server; <paramref name="bytesPerSecond"/> limits what moves in each direction (0: no limit), so that a transfer lasts long enough for a test to cancel it.</summary>
	protected abstract Task<TransferServer> StartServerAsync(int bytesPerSecond = 0);

	private static TransferManagerOptions Quick(int perLogin = 3)
		=> new() { MaxTransfersPerLogin = perLogin, MaxAutomaticRetries = 0, ProgressInterval = TimeSpan.Zero };

	private static byte[] Bytes(int length, int seed)
	{
		byte[] bytes = new byte[length];

		new Random(seed).NextBytes(bytes);

		return bytes;
	}

	private static string Describe(TransferSnapshot transfer)
		=> $"{transfer.State}: {transfer.Failure}";

	/// <summary>The size of the largest file in a folder, which is what a transfer into it has written so far.</summary>
	private static long LargestFile(string directory)
	{
		long largest = 0;

		foreach (string path in Directory.EnumerateFiles(directory))
		{
			try
			{
				largest = Math.Max(largest, new FileInfo(path).Length);
			}
			catch (FileNotFoundException)
			{
				// A part file that was renamed since the listing.
			}
		}

		return largest;
	}

	private static void AssertTimeIs(DateTime expected, string path, string what)
		=> Assert.IsLessThanOrEqualTo(TimeSpan.FromSeconds(2), (File.GetLastWriteTimeUtc(path) - expected).Duration(), what);

	/// <param name="state">What to say about the transfers when the wait gives up, so that a failure on a loaded machine shows where the line stood.</param>
	private async Task WaitUntilAsync(Func<bool> condition, string what, Func<string>? state = null)
	{
		try
		{
			await ScriptedWorld.WaitUntilAsync(condition, what, Token);
		}
		catch (TimeoutException ex) when (state is not null)
		{
			throw new TimeoutException($"{ex.Message} ({state()})", ex);
		}
	}

	private async Task<TransferSnapshot> FinishAsync(TransferManager manager, Guid id)
	{
		await manager.WaitForIdleAsync(Token);

		return manager.Get(id)!;
	}

	// ---- Files ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_goes_down_and_up_again_through_the_queue_with_its_bytes_and_its_time()
	{
		await using TransferServer server = await Integration.RequireAsync(() => StartServerAsync());
		await using TransferManager manager = server.CreateManager(Quick());
		using TempDirectory local = new("filenq-transfer-local");
		DateTime time = new(2022, 1, 2, 3, 4, 6, DateTimeKind.Utc);
		byte[] down = Bytes(300_000, 1);
		byte[] up = Bytes(200_000, 2);

		await File.WriteAllBytesAsync(server.Local("down.bin"), down, Token);
		File.SetLastWriteTimeUtc(server.Local("down.bin"), time);

		TransferSnapshot download = manager.Enqueue(TransferRequest.DownloadInto(server.Target, server.Remote("down.bin"), TransferItemKind.File, local.Path));
		TransferSnapshot downloaded = await FinishAsync(manager, download.Id);

		Assert.AreEqual(TransferState.Completed, downloaded.State, Describe(downloaded));
		Assert.AreEqual(1, downloaded.Outcome!.FilesTransferred);
		Assert.AreEqual(300_000, downloaded.Outcome.BytesTransferred);
		Assert.AreEqual(0, downloaded.Outcome.ResumedFromBytes);
		CollectionAssert.AreEqual(down, await File.ReadAllBytesAsync(local.Combine("down.bin"), Token));
		AssertTimeIs(time, local.Combine("down.bin"), "the file got the time it has on the server");

		await File.WriteAllBytesAsync(local.Combine("up.bin"), up, Token);
		File.SetLastWriteTimeUtc(local.Combine("up.bin"), time);

		TransferSnapshot upload = manager.Enqueue(TransferRequest.UploadInto(server.Target, local.Combine("up.bin"), TransferItemKind.File, server.Remote(string.Empty)));
		TransferSnapshot uploaded = await FinishAsync(manager, upload.Id);

		Assert.AreEqual(TransferState.Completed, uploaded.State, Describe(uploaded));
		Assert.AreEqual(200_000, uploaded.Outcome!.BytesTransferred);
		CollectionAssert.AreEqual(up, await File.ReadAllBytesAsync(server.Local("up.bin"), Token));
		AssertTimeIs(time, server.Local("up.bin"), "the file got its time on the server");
		Assert.AreEqual(200_000, uploaded.Progress.BytesTransferred);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_download_of_a_file_that_is_not_there_fails_the_transfer_and_not_the_queue()
	{
		await using TransferServer server = await Integration.RequireAsync(() => StartServerAsync());
		await using TransferManager manager = server.CreateManager(Quick(perLogin: 1));
		using TempDirectory local = new("filenq-transfer-local");

		await File.WriteAllBytesAsync(server.Local("there.bin"), Bytes(1_000, 3), Token);

		Guid missing = manager.Enqueue(TransferRequest.DownloadInto(server.Target, server.Remote("missing.bin"), TransferItemKind.File, local.Path)).Id;
		Guid there = manager.Enqueue(TransferRequest.DownloadInto(server.Target, server.Remote("there.bin"), TransferItemKind.File, local.Path)).Id;

		await manager.WaitForIdleAsync(Token);

		Assert.AreEqual(TransferState.Failed, manager.Get(missing)!.State);
		Assert.AreEqual(RemoteFailureReason.NotFound, ((RemoteFileException)manager.Get(missing)!.Failure!).Reason);
		Assert.AreEqual(TransferState.Completed, manager.Get(there)!.State, Describe(manager.Get(there)!));
		Assert.IsFalse(File.Exists(local.Combine("missing.bin")), "no empty file was left behind");
		Assert.AreEqual(2, await server.LoginsAsync(), "the connection of the login for browsing, and one session for both transfers: the failure of one did not cost the session");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_download_follows_the_rule_for_a_file_that_is_there_already()
	{
		await using TransferServer server = await Integration.RequireAsync(() => StartServerAsync());
		await using TransferManager manager = server.CreateManager(Quick(perLogin: 1));
		using TempDirectory local = new("filenq-transfer-local");
		byte[] fresh = Bytes(5_000, 4);
		byte[] old = Bytes(3_000, 5);

		await File.WriteAllBytesAsync(server.Local("file.bin"), fresh, Token);
		await File.WriteAllBytesAsync(local.Combine("file.bin"), old, Token);

		TransferSnapshot failed = await FinishAsync(manager, manager.Enqueue(TransferRequest.DownloadInto(server.Target, server.Remote("file.bin"), TransferItemKind.File, local.Path)).Id);

		Assert.AreEqual(TransferState.Failed, failed.State, "the default is to ask: it fails with what it found");
		Assert.IsNotNull(failed.Failure);
		CollectionAssert.AreEqual(old, await File.ReadAllBytesAsync(local.Combine("file.bin"), Token), "and the file is as it was");

		TransferSnapshot skipped = await FinishAsync(manager, manager.Enqueue(TransferRequest.DownloadInto(server.Target, server.Remote("file.bin"), TransferItemKind.File, local.Path, RemoteExistingFilePolicy.Skip)).Id);

		Assert.AreEqual(TransferState.Completed, skipped.State, Describe(skipped));
		Assert.AreEqual(0, skipped.Outcome!.FilesTransferred);
		Assert.AreEqual(1, skipped.Outcome.SkippedTotal);
		Assert.AreEqual(RemoteSkipReason.ExistingFile, skipped.Outcome.Skipped.Single().Reason);
		CollectionAssert.AreEqual(old, await File.ReadAllBytesAsync(local.Combine("file.bin"), Token));

		TransferSnapshot overwritten = await FinishAsync(manager, manager.Enqueue(TransferRequest.DownloadInto(server.Target, server.Remote("file.bin"), TransferItemKind.File, local.Path, RemoteExistingFilePolicy.Overwrite)).Id);

		Assert.AreEqual(TransferState.Completed, overwritten.State, Describe(overwritten));
		Assert.AreEqual(5_000, overwritten.Outcome!.BytesTransferred);
		CollectionAssert.AreEqual(fresh, await File.ReadAllBytesAsync(local.Combine("file.bin"), Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_upload_follows_the_rule_for_a_file_that_is_there_already()
	{
		await using TransferServer server = await Integration.RequireAsync(() => StartServerAsync());
		await using TransferManager manager = server.CreateManager(Quick(perLogin: 1));
		using TempDirectory local = new("filenq-transfer-local");
		byte[] fresh = Bytes(5_000, 6);
		byte[] old = Bytes(3_000, 7);

		await File.WriteAllBytesAsync(local.Combine("file.bin"), fresh, Token);
		await File.WriteAllBytesAsync(server.Local("file.bin"), old, Token);

		TransferSnapshot failed = await FinishAsync(manager, manager.Enqueue(TransferRequest.UploadInto(server.Target, local.Combine("file.bin"), TransferItemKind.File, server.Remote(string.Empty))).Id);

		Assert.AreEqual(TransferState.Failed, failed.State, "the default is to ask: it fails with what it found");
		Assert.AreEqual(RemoteFailureReason.AlreadyExists, ((RemoteFileException)failed.Failure!).Reason);
		CollectionAssert.AreEqual(old, await File.ReadAllBytesAsync(server.Local("file.bin"), Token), "and the file on the server is as it was");

		TransferSnapshot skipped = await FinishAsync(manager, manager.Enqueue(TransferRequest.UploadInto(server.Target, local.Combine("file.bin"), TransferItemKind.File, server.Remote(string.Empty), RemoteExistingFilePolicy.Skip)).Id);

		Assert.AreEqual(TransferState.Completed, skipped.State, Describe(skipped));
		Assert.AreEqual(1, skipped.Outcome!.SkippedTotal);
		Assert.AreEqual(0, skipped.Outcome.FilesTransferred);
		CollectionAssert.AreEqual(old, await File.ReadAllBytesAsync(server.Local("file.bin"), Token));

		TransferSnapshot overwritten = await FinishAsync(manager, manager.Enqueue(TransferRequest.UploadInto(server.Target, local.Combine("file.bin"), TransferItemKind.File, server.Remote(string.Empty), RemoteExistingFilePolicy.Overwrite)).Id);

		Assert.AreEqual(TransferState.Completed, overwritten.State, Describe(overwritten));
		CollectionAssert.AreEqual(fresh, await File.ReadAllBytesAsync(server.Local("file.bin"), Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_upload_of_a_file_that_is_not_there_fails_before_the_server_is_asked()
	{
		await using TransferServer server = await Integration.RequireAsync(() => StartServerAsync());
		await using TransferManager manager = server.CreateManager(Quick());
		using TempDirectory local = new("filenq-transfer-local");

		TransferSnapshot failed = await FinishAsync(manager, manager.Enqueue(TransferRequest.UploadInto(server.Target, local.Combine("gone.bin"), TransferItemKind.File, server.Remote(string.Empty))).Id);

		Assert.AreEqual(TransferState.Failed, failed.State);
		Assert.IsInstanceOfType<FileNotFoundException>(failed.Failure);
		Assert.IsFalse(File.Exists(server.Local("gone.bin")));
	}

	// ---- Folders ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_goes_down_and_up_again_with_its_tree_and_its_numbers()
	{
		await using TransferServer server = await Integration.RequireAsync(() => StartServerAsync());
		await using TransferManager manager = server.CreateManager(Quick());
		ChangeRecorder recorder = new(manager);
		using TempDirectory local = new("filenq-transfer-local");
		(string Path, byte[] Content)[] files = [("a.txt", Bytes(10, 8)), ("sub/b.bin", Bytes(100_000, 9)), ("sub/deeper/c.bin", Bytes(1_000, 10)), ("sub/d.txt", Bytes(5, 11)), ("e.txt", Bytes(7, 12))];

		foreach ((string path, byte[] content) in files)
		{
			string full = server.Local("tree/" + path);

			_ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
			await File.WriteAllBytesAsync(full, content, Token);
		}

		_ = Directory.CreateDirectory(server.Local("tree/empty"));

		TransferSnapshot download = manager.Enqueue(TransferRequest.DownloadInto(server.Target, server.Remote("tree"), TransferItemKind.Folder, local.Path));
		TransferSnapshot downloaded = await FinishAsync(manager, download.Id);

		Assert.AreEqual(TransferState.Completed, downloaded.State, Describe(downloaded));
		Assert.AreEqual(5, downloaded.Outcome!.FilesTransferred);
		Assert.AreEqual(4, downloaded.Outcome.FoldersCreated, "the folder itself, sub, deeper and empty");
		Assert.AreEqual(101_022, downloaded.Outcome.BytesTransferred);
		Assert.AreEqual(0, downloaded.Outcome.FailuresTotal);
		Assert.AreEqual(0, downloaded.Outcome.SkippedTotal);
		Assert.AreEqual(new TransferProgress(101_022, 101_022, 5, 0, 0, 4, null), downloaded.Progress, "when it ended, the numbers of the list are the numbers of the outcome and the size is what was moved");
		Assert.IsTrue(recorder.ChangesOf(download.Id).Where(static change => change.Change is TransferChange.Progress).All(static change => change.Transfer.Progress.TotalBytes is null), "the tree is planned while it is moved: its size is not known while it runs");

		foreach ((string path, byte[] content) in files)
			CollectionAssert.AreEqual(content, await File.ReadAllBytesAsync(local.Combine("tree/" + path), Token), path);

		Assert.IsTrue(Directory.Exists(local.Combine("tree/empty")), "an empty folder arrives too");

		_ = Directory.CreateDirectory(server.Local("copy"));

		TransferSnapshot upload = manager.Enqueue(TransferRequest.UploadInto(server.Target, local.Combine("tree"), TransferItemKind.Folder, server.Remote("copy")));
		TransferSnapshot uploaded = await FinishAsync(manager, upload.Id);

		Assert.AreEqual(TransferState.Completed, uploaded.State, Describe(uploaded));
		Assert.AreEqual(5, uploaded.Outcome!.FilesTransferred);
		Assert.AreEqual(4, uploaded.Outcome.FoldersCreated, "the folder itself, sub, deeper and empty");

		foreach ((string path, byte[] content) in files)
			CollectionAssert.AreEqual(content, await File.ReadAllBytesAsync(server.Local("copy/tree/" + path), Token), path);

		Assert.IsTrue(Directory.Exists(server.Local("copy/tree/empty")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	[DataRow(false)]
	[DataRow(true)]
	public async Task A_retried_folder_leaves_what_arrived_alone_and_moves_only_what_is_left(bool retryAllThatFailed)
	{
		await using TransferServer server = await Integration.RequireAsync(() => StartServerAsync());
		await using TransferManager manager = server.CreateManager(Quick());
		ChangeRecorder recorder = new(manager);
		using TempDirectory local = new("filenq-transfer-local");

		foreach (string name in new[] { "one.bin", "two.bin", "three.bin" })
		{
			_ = Directory.CreateDirectory(server.Local("tree"));
			await File.WriteAllBytesAsync(server.Local("tree/" + name), Bytes(2_000, name.Length), Token);
		}

		// Two of the three files are there already, so the first attempt, which asks, ends with those two as failures.
		_ = Directory.CreateDirectory(local.Combine("tree"));
		await File.WriteAllBytesAsync(local.Combine("tree/one.bin"), [1], Token);
		await File.WriteAllBytesAsync(local.Combine("tree/two.bin"), [2], Token);

		TransferSnapshot first = await FinishAsync(manager, manager.Enqueue(TransferRequest.DownloadInto(server.Target, server.Remote("tree"), TransferItemKind.Folder, local.Path)).Id);

		Assert.AreEqual(TransferState.CompletedWithErrors, first.State, Describe(first));
		Assert.AreEqual(1, first.Outcome!.FilesTransferred);
		Assert.AreEqual(2, first.Outcome.FailuresTotal);
		Assert.HasCount(2, first.Outcome.Failures, "the failures say which files");
		Assert.AreEqual(0, first.Outcome.SkippedTotal);
		Assert.IsTrue(first.CanRetry);
		Assert.AreEqual(new TransferProgress(2_000, 2_000, 1, 0, 2, 0, null), first.Progress);

		TransferProgress[] firstProgress = [.. recorder.ChangesOf(first.Id).Where(static change => change.Change is TransferChange.Progress).Select(static change => change.Transfer.Progress)];

		Assert.AreEqual(2, firstProgress.Max(static progress => progress.FilesFailed), "while it ran, the failures were counted as failures");
		Assert.AreEqual(0, firstProgress.Max(static progress => progress.FilesSkipped));

		if (retryAllThatFailed)
			Assert.AreEqual(1, manager.RetryFailed());
		else
			Assert.IsTrue(manager.Retry(first.Id));

		TransferSnapshot second = await FinishAsync(manager, first.Id);

		Assert.AreEqual(TransferState.Completed, second.State, Describe(second));
		Assert.AreEqual(0, second.Outcome!.FailuresTotal);
		Assert.AreEqual(3, second.Outcome.SkippedTotal, "the retry leaves what is there alone: the two that were there and the one that arrived the first time");
		Assert.HasCount(3, second.Outcome.Skipped);
		Assert.IsTrue(second.Outcome.Skipped.All(static skipped => skipped.Reason is RemoteSkipReason.ExistingFile));
		Assert.AreEqual(0, second.Outcome.FilesTransferred, "so nothing is sent again");
		CollectionAssert.AreEqual(new byte[] { 1 }, await File.ReadAllBytesAsync(local.Combine("tree/one.bin"), Token));
		Assert.AreEqual(2, second.Attempt);

		TransferProgress[] secondProgress = [.. recorder.ChangesOf(first.Id).Where(static change => change.Change is TransferChange.Progress && change.Transfer.Attempt == 2).Select(static change => change.Transfer.Progress)];

		Assert.AreEqual(3, secondProgress.Max(static progress => progress.FilesSkipped), "while it ran, what was left alone was counted as left alone");
		Assert.AreEqual(0, secondProgress.Max(static progress => progress.FilesFailed));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_follows_the_rule_for_files_that_are_there_already_and_the_wish_for_their_times()
	{
		await using TransferServer server = await Integration.RequireAsync(() => StartServerAsync());
		await using TransferManager manager = server.CreateManager(Quick(perLogin: 1));
		using TempDirectory local = new("filenq-transfer-local");
		DateTime time = new(2022, 1, 2, 3, 4, 6, DateTimeKind.Utc);
		byte[] fresh = Bytes(4_000, 40);
		byte[] old = Bytes(1_000, 41);

		_ = Directory.CreateDirectory(server.Local("tree"));
		await File.WriteAllBytesAsync(server.Local("tree/a.bin"), fresh, Token);
		File.SetLastWriteTimeUtc(server.Local("tree/a.bin"), time);
		_ = Directory.CreateDirectory(local.Combine("tree"));
		await File.WriteAllBytesAsync(local.Combine("tree/a.bin"), old, Token);

		TransferRequest request = TransferRequest.DownloadInto(server.Target, server.Remote("tree"), TransferItemKind.Folder, local.Path);
		TransferSnapshot skipped = await FinishAsync(manager, manager.Enqueue(request with { ExistingFiles = RemoteExistingFilePolicy.Skip }).Id);

		Assert.AreEqual(TransferState.Completed, skipped.State, Describe(skipped));
		Assert.AreEqual(1, skipped.Outcome!.SkippedTotal);
		Assert.AreEqual(RemoteSkipReason.ExistingFile, skipped.Outcome.Skipped.Single().Reason);
		CollectionAssert.AreEqual(old, await File.ReadAllBytesAsync(local.Combine("tree/a.bin"), Token), "skip leaves the file that is there");

		TransferSnapshot withoutTime = await FinishAsync(manager, manager.Enqueue(request with { ExistingFiles = RemoteExistingFilePolicy.Overwrite, PreserveModifiedTime = false }).Id);

		Assert.AreEqual(TransferState.Completed, withoutTime.State, Describe(withoutTime));
		Assert.AreEqual(1, withoutTime.Outcome!.FilesTransferred);
		CollectionAssert.AreEqual(fresh, await File.ReadAllBytesAsync(local.Combine("tree/a.bin"), Token), "overwrite replaces it");
		Assert.IsLessThan(TimeSpan.FromMinutes(10), (DateTime.UtcNow - File.GetLastWriteTimeUtc(local.Combine("tree/a.bin"))).Duration(), "without the wish, the file has the time of the download and not the time that it has on the server");

		TransferSnapshot withTime = await FinishAsync(manager, manager.Enqueue(request with { ExistingFiles = RemoteExistingFilePolicy.Overwrite }).Id);

		Assert.AreEqual(TransferState.Completed, withTime.State, Describe(withTime));
		AssertTimeIs(time, local.Combine("tree/a.bin"), "the file got the time it has on the server");
	}

	// ---- Places ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Many_files_of_one_login_share_the_places_of_the_login_and_arrive_whole()
	{
		await using TransferServer server = await Integration.RequireAsync(() => StartServerAsync());
		await using TransferManager manager = server.CreateManager(Quick(perLogin: 2));
		using TempDirectory local = new("filenq-transfer-local");
		List<(string Name, byte[] Content, Guid Id)> files = [];

		for (int number = 1; number <= 8; number++)
		{
			string name = $"file{number}.bin";
			byte[] content = Bytes(150_000 + number, 20 + number);

			await File.WriteAllBytesAsync(server.Local(name), content, Token);
			files.Add((name, content, manager.Enqueue(TransferRequest.DownloadInto(server.Target, server.Remote(name), TransferItemKind.File, local.Path)).Id));
		}

		await manager.WaitForIdleAsync(Token);

		foreach ((string name, byte[] content, Guid id) in files)
		{
			Assert.AreEqual(TransferState.Completed, manager.Get(id)!.State, name + ": " + Describe(manager.Get(id)!));
			CollectionAssert.AreEqual(content, await File.ReadAllBytesAsync(local.Combine(name), Token), name);
		}

		Assert.AreEqual(3, await server.LoginsAsync(), "eight files cost the two connections the login may have for transfers, and the one it has for browsing");
	}

	// ---- Cancel and resume ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_download_that_is_canceled_leaves_no_file_under_its_name_and_a_retry_continues_where_it_stopped()
	{
		await using TransferServer server = await Integration.RequireAsync(() => StartServerAsync(bytesPerSecond: 1_500_000));
		await using TransferManager manager = server.CreateManager(Quick(perLogin: 1));
		using TempDirectory local = new("filenq-transfer-local");
		byte[] big = Bytes(6_000_000, 30);
		byte[] small = Bytes(50_000, 31);

		await File.WriteAllBytesAsync(server.Local("big.bin"), big, Token);
		await File.WriteAllBytesAsync(server.Local("small.bin"), small, Token);

		Guid bigId = manager.Enqueue(TransferRequest.DownloadInto(server.Target, server.Remote("big.bin"), TransferItemKind.File, local.Path)).Id;
		Guid smallId = manager.Enqueue(TransferRequest.DownloadInto(server.Target, server.Remote("small.bin"), TransferItemKind.File, local.Path)).Id;

		// What has arrived is read from the folder, not from the progress: the FTP library hands on at most one report in 100 ms, and a server that sends in bursts (two seconds' worth at once, then two
		// seconds of silence) is done with its first burst before a report is due, so the report that says a good part has arrived comes with the second burst, when the file is nearly over.
		await WaitUntilAsync(() => LargestFile(local.Path) >= 800_000, "a good part of the big file has arrived");
		bool accepted = manager.Cancel(bigId);

		Assert.IsTrue(accepted, "The big transfer was not running any more when it was canceled: " + Describe(manager.Get(bigId)!) + ", " + manager.Get(bigId)!.Progress.BytesTransferred + " bytes");
		await WaitUntilAsync(
			() => manager.Get(smallId)!.State is TransferState.Completed,
			"the next transfer of the login ran after the cancel",
			() => $"big: {manager.Get(bigId)!.State} {manager.Get(bigId)!.Progress.BytesTransferred} bytes, small: {manager.Get(smallId)!.State} attempt {manager.Get(smallId)!.Attempt} {manager.Get(smallId)!.Failure}");

		TransferSnapshot canceled = manager.Get(bigId)!;

		Assert.AreEqual(TransferState.Canceled, canceled.State, Describe(canceled));
		Assert.IsFalse(File.Exists(local.Combine("big.bin")), "a file that is not whole is not there under its name");
		Assert.IsTrue(Directory.GetFiles(local.Path).Length > 1, "but what arrived is kept for the retry: " + string.Join(", ", Directory.GetFiles(local.Path).Select(Path.GetFileName)));
		CollectionAssert.AreEqual(small, await File.ReadAllBytesAsync(local.Combine("small.bin"), Token));

		Assert.IsTrue(manager.Retry(bigId));

		TransferSnapshot done = await FinishAsync(manager, bigId);

		Assert.AreEqual(TransferState.Completed, done.State, Describe(done));
		Assert.IsGreaterThan(0, done.Outcome!.ResumedFromBytes, "the retry did not start again from the beginning");
		CollectionAssert.AreEqual(big, await File.ReadAllBytesAsync(local.Combine("big.bin"), Token));
		Assert.AreEqual(4, await server.LoginsAsync(), "the connection for browsing, the session of the first lane, a new one for the next transfer after the cancel (an FTP session ends itself, and an SFTP one is not trusted), and the session of the retry");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_upload_that_is_canceled_leaves_no_file_under_its_name_and_a_retry_sends_it_whole()
	{
		await using TransferServer server = await Integration.RequireAsync(() => StartServerAsync(bytesPerSecond: 1_500_000));
		await using TransferManager manager = server.CreateManager(Quick(perLogin: 1));
		using TempDirectory local = new("filenq-transfer-local");
		byte[] big = Bytes(5_000_000, 32);

		await File.WriteAllBytesAsync(local.Combine("big.bin"), big, Token);

		Guid id = manager.Enqueue(TransferRequest.UploadInto(server.Target, local.Combine("big.bin"), TransferItemKind.File, server.Remote(string.Empty))).Id;

		// What has arrived is read from the folder of the server, for the reason that is given in the download above.
		await WaitUntilAsync(() => LargestFile(server.LocalRoot) >= 500_000, "a good part of the file was sent");
		bool accepted = manager.Cancel(id);

		Assert.IsTrue(accepted, "The upload was not running any more when it was canceled: " + Describe(manager.Get(id)!) + ", " + manager.Get(id)!.Progress.BytesTransferred + " bytes");
		await manager.WaitForIdleAsync(Token);

		Assert.AreEqual(TransferState.Canceled, manager.Get(id)!.State);
		Assert.IsFalse(File.Exists(server.Local("big.bin")), "a file that is not whole is not on the server under its name");

		Assert.IsTrue(manager.Retry(id));

		TransferSnapshot done = await FinishAsync(manager, id);

		Assert.AreEqual(TransferState.Completed, done.State, Describe(done));
		CollectionAssert.AreEqual(big, await File.ReadAllBytesAsync(server.Local("big.bin"), Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_progress_of_a_download_says_how_much_of_how_much_and_how_fast()
	{
		await using TransferServer server = await Integration.RequireAsync(() => StartServerAsync(bytesPerSecond: 1_000_000));
		await using TransferManager manager = server.CreateManager(new TransferManagerOptions { MaxAutomaticRetries = 0, ProgressInterval = TimeSpan.FromMilliseconds(100) });
		ChangeRecorder recorder = new(manager);
		using TempDirectory local = new("filenq-transfer-local");

		await File.WriteAllBytesAsync(server.Local("file.bin"), Bytes(2_500_000, 33), Token);

		long started = Stopwatch.GetTimestamp();
		Guid id = manager.Enqueue(TransferRequest.DownloadInto(server.Target, server.Remote("file.bin"), TransferItemKind.File, local.Path)).Id;
		TransferSnapshot done = await FinishAsync(manager, id);
		TimeSpan took = Stopwatch.GetElapsedTime(started);

		Assert.AreEqual(TransferState.Completed, done.State, Describe(done));

		TransferSnapshot[] progress = [.. recorder.ChangesOf(id).Where(static change => change.Change is TransferChange.Progress).Select(static change => change.Transfer)];

		Assert.IsGreaterThanOrEqualTo(1, progress.Length, "a transfer of a few seconds reports");
		Assert.IsTrue(progress.All(static transfer => transfer.Progress.TotalBytes == 2_500_000), "the size of a file is known from the start");
		CollectionAssert.AreEqual(progress.Select(static transfer => transfer.Progress.BytesTransferred).Order().ToArray(), progress.Select(static transfer => transfer.Progress.BytesTransferred).ToArray(), "it only goes forward");
		Assert.AreEqual(2_500_000, done.Progress.BytesTransferred);

		if (!server.SendsSteadily)
			return;

		Assert.IsGreaterThanOrEqualTo(3, progress.Length, $"a transfer of a few seconds reports a few times: {string.Join(", ", progress.Select(static transfer => transfer.Progress.BytesTransferred))}");

		double? speed = progress.Where(static transfer => transfer.BytesPerSecond is not null).Select(static transfer => transfer.BytesPerSecond).LastOrDefault();

		// The link is paced at 1 MB/s. A machine that is busy with other work moves the data more slowly (110 kB/s was seen under load), so what the transfer says is held against what it
		// really did on the test's own clock, and not against the pace of the link; on a machine that has time, the bound is the 200 kB/s that it always was.
		double average = 2_500_000 / took.TotalSeconds;

		Assert.IsNotNull(speed, "a speed is shown once a second of data has moved");
		Assert.IsGreaterThan(Math.Min(200_000, average * 0.2), speed.Value, $"about the speed of the transfer (it moved {average:F0} bytes per second on average), far from zero");
		Assert.IsLessThan(10_000_000.0, speed.Value, "and far from the speed of loopback");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Closing_the_queue_stops_transfers_that_run_and_the_server_loses_every_connection_it_had_from_it()
	{
		await using TransferServer server = await Integration.RequireAsync(() => StartServerAsync(bytesPerSecond: 500_000));
		TransferManager manager = server.CreateManager(Quick(perLogin: 3));
		using TempDirectory local = new("filenq-transfer-local");
		List<Guid> ids = [];

		for (int number = 1; number <= 4; number++)
		{
			await File.WriteAllBytesAsync(server.Local($"f{number}.bin"), Bytes(3_000_000, 40 + number), Token);
			ids.Add(manager.Enqueue(TransferRequest.DownloadInto(server.Target, server.Remote($"f{number}.bin"), TransferItemKind.File, local.Path)).Id);
		}

		await WaitUntilAsync(() => ids.Take(3).All(id => manager.Get(id)!.Progress.BytesTransferred > 0), "three transfers are moving data");

		await manager.DisposeAsync();

		foreach (Guid id in ids)
			Assert.AreEqual(TransferState.Canceled, manager.Get(id)!.State, "all four ended, the three that ran and the one that waited");

		Assert.AreEqual(0, manager.UnfinishedCount);
		Assert.IsFalse(File.Exists(local.Combine("f1.bin")) || File.Exists(local.Combine("f2.bin")) || File.Exists(local.Combine("f3.bin")), "no half file under its name");
		Assert.IsFalse(File.Exists(local.Combine("f4.bin")), "what waited never started");
	}
}

[TestClass]
public sealed class SftpTransferManagerServerTests : TransferManagerServerTests
{
	protected override async Task<TransferServer> StartServerAsync(int bytesPerSecond = 0)
		=> await SftpTransferServer.StartAsync(bytesPerSecond);

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_connection_that_is_cut_is_tried_again_by_itself_and_the_download_continues_in_its_part_file()
	{
		await using SftpTransferServer server = await SftpTransferServer.StartAsync(bytesPerSecond: 2_000_000);
		await using TransferManager manager = server.CreateManager(new TransferManagerOptions
		{
			MaxTransfersPerLogin = 1,
			MaxAutomaticRetries = 3,
			RetryDelay = TimeSpan.FromMilliseconds(200),
			MaxRetryDelay = TimeSpan.FromSeconds(1),
			ProgressInterval = TimeSpan.Zero,
		});
		using TempDirectory local = new("filenq-transfer-local");
		byte[] big = new byte[8_000_000];

		new Random(50).NextBytes(big);
		await File.WriteAllBytesAsync(server.Local("big.bin"), big, TestContext.CancellationToken);

		Guid id = manager.Enqueue(TransferRequest.DownloadInto(server.Target, server.Remote("big.bin"), TransferItemKind.File, local.Path)).Id;

		await ScriptedWorld.WaitUntilAsync(() => manager.Get(id)!.Progress.BytesTransferred >= 1_500_000, "a good part of the file has arrived", TestContext.CancellationToken);
		server.CutConnections();
		await manager.WaitForIdleAsync(TestContext.CancellationToken);

		TransferSnapshot done = manager.Get(id)!;

		Assert.AreEqual(TransferState.Completed, done.State, $"{done.State}: {done.Failure}");
		Assert.AreEqual(2, done.Attempt, "the first attempt lost its connection, the second finished");
		Assert.IsGreaterThan(0, done.Outcome!.ResumedFromBytes, "the second attempt went on in the part file");
		CollectionAssert.AreEqual(big, await File.ReadAllBytesAsync(local.Combine("big.bin"), TestContext.CancellationToken));
		Assert.AreEqual(4, await server.LoginsAsync(), "the connection for browsing and the session of the first attempt, and both anew after the cut: the second attempt did not find the connection for browsing alive either");
	}
}

[TestClass]
public sealed class FtpTransferManagerServerTests : TransferManagerServerTests
{
	protected override async Task<TransferServer> StartServerAsync(int bytesPerSecond = 0)
		=> await FtpTransferServer.StartAsync(bytesPerSecond);
}
