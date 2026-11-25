// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote.Transfers;
using FilenQ.RemoteFiles;

namespace FilenQ.Remote.Tests;

/// <summary>
/// What the queue asks of a session for one file and what it makes of the answer: the folder that a download needs, the rules for a file that is there already, and what an upload that meets something at its
/// destination becomes. Folders are moved by the folder transfer engine and covered by the tests with real servers.
/// </summary>
[TestClass]
public sealed class TransferRunnerTests
{
	private const int TestTimeoutMilliseconds = 60_000;

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	private static TransferManagerOptions Options()
		=> new() { MaxAutomaticRetries = 0, ProgressInterval = TimeSpan.Zero };

	private static RemoteFileException Failure(RemoteFailureReason reason)
		=> new(reason, "The server said so.", "/data/file.bin");

	private static RemoteEntry Entry(RemoteEntryKind kind)
		=> new() { Name = "file.bin", FullPath = "/data/file.bin", Kind = kind };

	/// <summary>Enqueues an upload, lets the session be asked for it, and ends it with <paramref name="failure"/> once the session knows how to answer the question about the destination.</summary>
	private async Task<(TransferSnapshot Done, TransferRequest Request, List<string> Asked)> UploadThatFailsAsync(
		RemoteExistingFilePolicy policy,
		RemoteFileException failure,
		Func<string, Task<RemoteEntry>> answer)
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options());
		TransferRequest request = world.Upload(ScriptedWorld.Login("a"), existing: policy);
		List<string> asked = [];
		Guid id = manager.Enqueue(request).Id;
		ScriptedTransfer upload = await world.WaitForTransferAsync(1, Token);

		upload.Session.OnStat = path =>
		{
			asked.Add(path);

			return answer(path);
		};

		upload.Fail(failure);
		await manager.WaitForIdleAsync(Token);

		return (manager.Get(id)!, request, asked);
	}

	// ---- An upload that meets something ----

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task An_upload_that_meets_a_file_is_left_alone_when_the_request_says_skip_and_the_file_is_what_the_server_names()
	{
		(TransferSnapshot done, TransferRequest request, List<string> asked) = await UploadThatFailsAsync(
			RemoteExistingFilePolicy.Skip,
			Failure(RemoteFailureReason.AlreadyExists),
			_ => Task.FromResult(Entry(RemoteEntryKind.File)));

		Assert.AreEqual(TransferState.Completed, done.State, done.Failure?.ToString());
		Assert.AreEqual(0, done.Outcome!.FilesTransferred);
		Assert.AreEqual(0, done.Outcome.BytesTransferred);
		Assert.AreEqual(1, done.Outcome.SkippedTotal);
		Assert.AreEqual(new RemoteSkippedEntry(request.LocalPath, RemoteSkipReason.ExistingFile), done.Outcome.Skipped.Single());
		Assert.AreEqual(1, done.Progress.FilesSkipped, "the list shows it as left out");
		CollectionAssert.AreEqual(new[] { request.RemotePath }, asked, "the server was asked what is at the destination, and nothing else");
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task An_upload_that_meets_a_folder_fails_even_when_the_request_says_skip()
	{
		(TransferSnapshot done, _, _) = await UploadThatFailsAsync(
			RemoteExistingFilePolicy.Skip,
			Failure(RemoteFailureReason.AlreadyExists),
			_ => Task.FromResult(Entry(RemoteEntryKind.Directory)));

		Assert.AreEqual(TransferState.Failed, done.State, "a folder is not the file that is there");
		Assert.AreEqual(RemoteFailureReason.AlreadyExists, Assert.IsInstanceOfType<RemoteFileException>(done.Failure).Reason);
		Assert.IsNull(done.Outcome);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task An_upload_that_meets_a_file_that_is_gone_again_fails_with_what_the_server_said_first()
	{
		(TransferSnapshot done, _, List<string> asked) = await UploadThatFailsAsync(
			RemoteExistingFilePolicy.Skip,
			Failure(RemoteFailureReason.AlreadyExists),
			_ => throw Failure(RemoteFailureReason.NotFound));

		Assert.AreEqual(TransferState.Failed, done.State);
		Assert.AreEqual(RemoteFailureReason.AlreadyExists, Assert.IsInstanceOfType<RemoteFileException>(done.Failure).Reason, "the failure of the upload, not the one of the question");
		Assert.HasCount(1, asked);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_question_about_the_destination_that_fails_for_another_reason_fails_the_transfer_with_that_reason()
	{
		(TransferSnapshot done, _, _) = await UploadThatFailsAsync(
			RemoteExistingFilePolicy.Skip,
			Failure(RemoteFailureReason.AlreadyExists),
			_ => throw Failure(RemoteFailureReason.PermissionDenied));

		Assert.AreEqual(TransferState.Failed, done.State);
		Assert.AreEqual(RemoteFailureReason.PermissionDenied, Assert.IsInstanceOfType<RemoteFileException>(done.Failure).Reason);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task An_upload_that_meets_a_file_fails_when_the_request_says_fail_and_the_server_is_not_asked_about_it()
	{
		(TransferSnapshot done, _, List<string> asked) = await UploadThatFailsAsync(
			RemoteExistingFilePolicy.Fail,
			Failure(RemoteFailureReason.AlreadyExists),
			_ => Task.FromResult(Entry(RemoteEntryKind.File)));

		Assert.AreEqual(TransferState.Failed, done.State);
		Assert.AreEqual(RemoteFailureReason.AlreadyExists, Assert.IsInstanceOfType<RemoteFileException>(done.Failure).Reason);
		Assert.IsEmpty(asked);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task An_upload_that_meets_a_file_fails_when_the_request_says_overwrite_and_the_server_is_not_asked_about_it()
	{
		(TransferSnapshot done, _, List<string> asked) = await UploadThatFailsAsync(
			RemoteExistingFilePolicy.Overwrite,
			Failure(RemoteFailureReason.AlreadyExists),
			_ => Task.FromResult(Entry(RemoteEntryKind.File)));

		Assert.AreEqual(TransferState.Failed, done.State, "a name that is a folder cannot be overwritten with a file, whatever the rule says about files");
		Assert.IsEmpty(asked);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task An_upload_with_skip_that_fails_for_another_reason_fails_and_the_server_is_not_asked_about_the_destination()
	{
		(TransferSnapshot done, _, List<string> asked) = await UploadThatFailsAsync(
			RemoteExistingFilePolicy.Skip,
			Failure(RemoteFailureReason.PermissionDenied),
			_ => Task.FromResult(Entry(RemoteEntryKind.File)));

		Assert.AreEqual(TransferState.Failed, done.State);
		Assert.AreEqual(RemoteFailureReason.PermissionDenied, Assert.IsInstanceOfType<RemoteFileException>(done.Failure).Reason);
		Assert.IsEmpty(asked);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task An_upload_counts_the_size_that_the_server_says_the_file_has_now()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options());
		Guid id = manager.Enqueue(world.Upload(ScriptedWorld.Login("a"))).Id;

		(await world.WaitForTransferAsync(1, Token)).Complete(999);
		await manager.WaitForIdleAsync(Token);

		Assert.AreEqual(999, manager.Get(id)!.Outcome!.BytesTransferred, "the local file has three bytes; the server says what it holds");
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task An_upload_to_a_server_that_does_not_say_how_big_the_file_is_counts_the_size_of_the_local_file()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options());
		Guid id = manager.Enqueue(world.Upload(ScriptedWorld.Login("a"))).Id;
		ScriptedTransfer upload = await world.WaitForTransferAsync(1, Token);

		upload.Session.ReportsSize = false;
		upload.Complete(999);
		await manager.WaitForIdleAsync(Token);

		TransferSnapshot done = manager.Get(id)!;

		Assert.AreEqual(TransferState.Completed, done.State, done.Failure?.ToString());
		Assert.AreEqual(3, done.Outcome!.BytesTransferred, "the size of what was sent is the size of the local file");
	}

	// ---- A download ----

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_download_gets_the_folder_it_goes_into_when_that_is_not_there_yet()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options());
		TransferRequest request = world.Download(ScriptedWorld.Login("a"));
		string folder = Path.GetDirectoryName(request.LocalPath)!;

		Assert.IsFalse(Directory.Exists(folder), "the test starts without it");

		_ = manager.Enqueue(request);

		ScriptedTransfer download = await world.WaitForTransferAsync(1, Token);

		Assert.IsTrue(Directory.Exists(folder), "the session finds the folder it writes into");

		download.Complete();
		await manager.WaitForIdleAsync(Token);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task A_download_with_skip_of_a_file_that_is_not_there_goes_down_and_does_not_overwrite()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options());

		_ = manager.Enqueue(world.Download(ScriptedWorld.Login("a"), existing: RemoteExistingFilePolicy.Skip));

		ScriptedTransfer download = await world.WaitForTransferAsync(1, Token);
		RemoteDownloadOptions options = Assert.IsInstanceOfType<RemoteDownloadOptions>(download.Options);

		Assert.IsFalse(options.Overwrite, "skip leaves a file that appears meanwhile alone as well");

		download.Complete();
		await manager.WaitForIdleAsync(Token);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	public async Task The_progress_of_a_file_says_the_bytes_and_the_size_and_no_files_and_no_name()
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options());
		Guid id = manager.Enqueue(world.Download(ScriptedWorld.Login("a"))).Id;
		ScriptedTransfer download = await world.WaitForTransferAsync(1, Token);

		download.Report(30, 120);

		TransferProgress progress = manager.Get(id)!.Progress;

		Assert.AreEqual(new TransferProgress(30, 120, 0, 0, 0, 0, null), progress);

		download.Complete(120);
		await manager.WaitForIdleAsync(Token);

		Assert.AreEqual(new TransferProgress(120, 120, 1, 0, 0, 0, null), manager.Get(id)!.Progress, "a file that is done counts as one file");
	}

	// ---- What the session is asked for a file ----

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	[DataRow(RemoteExistingFilePolicy.Fail, false)]
	[DataRow(RemoteExistingFilePolicy.Skip, false)]
	[DataRow(RemoteExistingFilePolicy.Overwrite, true)]
	public async Task An_upload_replaces_what_is_there_only_when_the_request_says_overwrite(RemoteExistingFilePolicy policy, bool overwrite)
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options());

		_ = manager.Enqueue(world.Upload(ScriptedWorld.Login("a"), existing: policy));

		ScriptedTransfer upload = await world.WaitForTransferAsync(1, Token);
		RemoteUploadOptions options = Assert.IsInstanceOfType<RemoteUploadOptions>(upload.Options);

		Assert.AreEqual(overwrite, options.Overwrite);

		upload.Complete();
		await manager.WaitForIdleAsync(Token);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	[DataRow(RemoteExistingFilePolicy.Fail, false)]
	[DataRow(RemoteExistingFilePolicy.Overwrite, true)]
	public async Task A_download_of_a_file_that_is_there_already_is_left_to_the_session_unless_the_request_says_skip(RemoteExistingFilePolicy policy, bool overwrite)
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options());
		TransferRequest request = world.Download(ScriptedWorld.Login("a"), existing: policy);

		_ = Directory.CreateDirectory(Path.GetDirectoryName(request.LocalPath)!);
		await File.WriteAllBytesAsync(request.LocalPath, [1, 2, 3], Token);
		_ = manager.Enqueue(request);

		ScriptedTransfer download = await world.WaitForTransferAsync(1, Token);
		RemoteDownloadOptions options = Assert.IsInstanceOfType<RemoteDownloadOptions>(download.Options);

		Assert.AreEqual(overwrite, options.Overwrite, "the session is asked, and told what the request says");

		download.Complete();
		await manager.WaitForIdleAsync(Token);
	}

	[TestMethod]
	[Timeout(TestTimeoutMilliseconds)]
	[DataRow(true)]
	[DataRow(false)]
	public async Task A_file_is_given_the_time_of_its_source_in_both_directions_only_when_the_request_wishes_it(bool preserve)
	{
		await using ScriptedWorld world = new();
		TransferManager manager = world.CreateManager(Options());
		RemoteTarget login = ScriptedWorld.Login("a");

		_ = manager.Enqueue(world.Upload(login) with { PreserveModifiedTime = preserve });
		_ = manager.Enqueue(world.Download(login) with { PreserveModifiedTime = preserve });

		_ = await world.WaitForTransferAsync(2, Token);

		RemoteUploadOptions up = Assert.IsInstanceOfType<RemoteUploadOptions>(world.Transfers.Single(static transfer => transfer.Direction is TransferDirection.Upload).Options);
		RemoteDownloadOptions down = Assert.IsInstanceOfType<RemoteDownloadOptions>(world.Transfers.Single(static transfer => transfer.Direction is TransferDirection.Download).Options);

		Assert.AreEqual(preserve, up.PreserveModifiedTime);
		Assert.AreEqual(preserve, down.PreserveModifiedTime);

		foreach (ScriptedTransfer transfer in world.Transfers)
			transfer.Complete();

		await manager.WaitForIdleAsync(Token);
	}

	[TestMethod]
	public void The_progress_of_a_folder_says_each_of_its_numbers_as_it_is_and_the_file_in_progress()
	{
		TransferProgress told = default;
		TransferRunner.FolderProgress progress = new(value => told = value);

		progress.Report(new RemoteFolderTransferProgress(FilesCompleted: 1, FilesSkipped: 2, FilesFailed: 3, FoldersCreated: 4, BytesTransferred: 5, CurrentFile: "/data/tree/a.bin"));

		Assert.AreEqual(new TransferProgress(5, null, 1, 2, 3, 4, "/data/tree/a.bin"), told, "the size of a tree is not known while it is moved");
	}
}
