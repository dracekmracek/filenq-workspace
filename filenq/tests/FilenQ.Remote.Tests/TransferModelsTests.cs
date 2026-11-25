// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote.Transfers;
using FilenQ.RemoteFiles;

namespace FilenQ.Remote.Tests;

/// <summary>What a request for a transfer is made of and how it is named, what the numbers of a transfer say, and how the queue describes a failure in its log.</summary>
[TestClass]
public sealed class TransferModelsTests
{
	private static readonly RemoteTarget Login = ScriptedWorld.Login("files");

	private static string LocalFolder
		=> Path.Combine(Path.GetTempPath(), "filenq-request-tests");

	// ---- Downloads ----

	[TestMethod]
	public void A_download_is_named_after_the_item_on_the_server_and_goes_into_the_folder_that_was_given()
	{
		TransferRequest request = TransferRequest.DownloadInto(Login, "/home/user/report.txt", TransferItemKind.File, LocalFolder);

		Assert.AreSame(Login, request.Target);
		Assert.AreEqual(TransferDirection.Download, request.Direction);
		Assert.AreEqual(TransferItemKind.File, request.Kind);
		Assert.AreEqual("/home/user/report.txt", request.RemotePath);
		Assert.AreEqual(Path.Combine(LocalFolder, "report.txt"), request.LocalPath);
		Assert.AreEqual(RemoteExistingFilePolicy.Fail, request.ExistingFiles);
		Assert.IsTrue(request.PreserveModifiedTime);
		Assert.AreEqual("report.txt", request.Name);
	}

	[TestMethod]
	public void A_folder_is_downloaded_under_its_own_name_whatever_the_separators_of_its_path_look_like()
	{
		TransferRequest request = TransferRequest.DownloadInto(Login, "/home//user/./docs/", TransferItemKind.Folder, LocalFolder, RemoteExistingFilePolicy.Overwrite);

		Assert.AreEqual("/home/user/docs", request.RemotePath);
		Assert.AreEqual(Path.Combine(LocalFolder, "docs"), request.LocalPath);
		Assert.AreEqual(TransferItemKind.Folder, request.Kind);
		Assert.AreEqual(RemoteExistingFilePolicy.Overwrite, request.ExistingFiles);
		Assert.AreEqual("docs", request.Name);
	}

	[TestMethod]
	public void A_name_that_the_server_may_use_and_this_computer_may_not_is_made_safe_and_stays_in_the_folder()
	{
		foreach (string name in new[] { "CON", "a:b?.txt", "name.", "..\\evil", "stream:hidden", "aux.txt" })
		{
			TransferRequest request = TransferRequest.DownloadInto(Login, "/data/" + name, TransferItemKind.File, LocalFolder);
			string local = LocalFileName.Map(name).Name;

			Assert.AreEqual(Path.Combine(LocalFolder, local), request.LocalPath, name);
			Assert.AreEqual(LocalFolder, Path.GetDirectoryName(request.LocalPath), "stays in the folder: " + name);
			Assert.AreNotEqual(name, local, "it needed a change: " + name);
			Assert.AreEqual("/data/" + name, request.RemotePath, "the server is asked for the name it has");
		}
	}

	[TestMethod]
	public void A_download_that_has_no_name_to_go_by_is_refused()
	{
		_ = Assert.Throws<ArgumentException>(() => TransferRequest.DownloadInto(Login, "/", TransferItemKind.Folder, LocalFolder));
		_ = Assert.Throws<ArgumentException>(() => TransferRequest.DownloadInto(Login, "/data/..", TransferItemKind.Folder, LocalFolder));
		_ = Assert.Throws<ArgumentException>(() => TransferRequest.DownloadInto(Login, string.Empty, TransferItemKind.File, LocalFolder));
		_ = Assert.Throws<ArgumentException>(() => TransferRequest.DownloadInto(Login, "/data/file", TransferItemKind.File, "relative/folder"));
		_ = Assert.Throws<ArgumentException>(() => TransferRequest.DownloadInto(Login, "/data/file", TransferItemKind.File, "   "));
		_ = Assert.Throws<ArgumentNullException>(() => TransferRequest.DownloadInto(null!, "/data/file", TransferItemKind.File, LocalFolder));
	}

	// ---- Uploads ----

	[TestMethod]
	public void An_upload_goes_into_the_folder_of_the_server_under_the_name_it_has_here()
	{
		string local = Path.Combine(LocalFolder, "report.txt");
		TransferRequest request = TransferRequest.UploadInto(Login, local, TransferItemKind.File, "/srv/./in//", RemoteExistingFilePolicy.Skip);

		Assert.AreSame(Login, request.Target);
		Assert.AreEqual(TransferDirection.Upload, request.Direction);
		Assert.AreEqual(TransferItemKind.File, request.Kind);
		Assert.AreEqual("/srv/in/report.txt", request.RemotePath);
		Assert.AreEqual(local, request.LocalPath);
		Assert.AreEqual(RemoteExistingFilePolicy.Skip, request.ExistingFiles);
		Assert.IsTrue(request.PreserveModifiedTime);
		Assert.AreEqual("report.txt", request.Name);
	}

	[TestMethod]
	public void A_folder_that_ends_in_a_separator_is_uploaded_under_its_name_and_the_root_of_the_server_is_a_folder_too()
	{
		string folder = Path.Combine(LocalFolder, "photos") + Path.DirectorySeparatorChar;
		TransferRequest request = TransferRequest.UploadInto(Login, folder, TransferItemKind.Folder, "/");

		Assert.AreEqual("/photos", request.RemotePath);
		Assert.AreEqual(folder, request.LocalPath);
		Assert.AreEqual("photos", request.Name);
	}

	[TestMethod]
	public void An_upload_that_has_no_name_a_server_can_take_is_refused()
	{
		string local = Path.Combine(LocalFolder, "file.txt");

		_ = Assert.Throws<ArgumentException>(() => TransferRequest.UploadInto(Login, Path.DirectorySeparatorChar.ToString(), TransferItemKind.Folder, "/srv"));
		_ = Assert.Throws<ArgumentException>(() => TransferRequest.UploadInto(Login, Path.Combine(LocalFolder, new string('x', 300)), TransferItemKind.File, "/srv"));
		_ = Assert.Throws<ArgumentException>(() => TransferRequest.UploadInto(Login, "relative/file.txt", TransferItemKind.File, "/srv"));
		_ = Assert.Throws<ArgumentException>(() => TransferRequest.UploadInto(Login, "   ", TransferItemKind.File, "/srv"));
		_ = Assert.Throws<ArgumentException>(() => TransferRequest.UploadInto(Login, local, TransferItemKind.File, string.Empty));
		_ = Assert.Throws<ArgumentNullException>(() => TransferRequest.UploadInto(null!, local, TransferItemKind.File, "/srv"));
	}

	[TestMethod]
	public void The_name_of_a_transfer_with_no_name_in_its_source_is_the_name_of_the_login()
	{
		TransferRequest root = new()
		{
			Target = Login,
			Direction = TransferDirection.Download,
			Kind = TransferItemKind.Folder,
			RemotePath = "/",
			LocalPath = LocalFolder,
		};

		Assert.AreEqual(Login.DisplayName, root.Name);
	}

	[TestMethod]
	public void An_item_whose_name_is_one_character_is_named_by_that_character()
	{
		Assert.AreEqual("a", TransferRequest.DownloadInto(Login, "/data/a", TransferItemKind.File, LocalFolder).Name);
		Assert.AreEqual("x", TransferRequest.UploadInto(Login, Path.Combine(LocalFolder, "x"), TransferItemKind.File, "/srv").Name);
	}

	[TestMethod]
	public void A_request_that_says_nothing_about_files_that_are_there_fails_them_and_keeps_their_times()
	{
		TransferRequest byHand = new()
		{
			Target = Login,
			Direction = TransferDirection.Upload,
			Kind = TransferItemKind.File,
			RemotePath = "/srv/file.txt",
			LocalPath = Path.Combine(LocalFolder, "file.txt"),
		};

		Assert.AreEqual(RemoteExistingFilePolicy.Fail, byHand.ExistingFiles, "nothing is replaced or left out unless somebody said so");
		Assert.IsTrue(byHand.PreserveModifiedTime);
	}

	// ---- What a transfer says about itself ----

	[TestMethod]
	public void The_fraction_that_is_done_is_known_only_when_the_size_is_and_never_beyond_one()
	{
		Assert.IsNull(new TransferProgress(50, null, 0, 0, 0, 0, null).Fraction, "a folder has no known size");
		Assert.AreEqual(0.5, new TransferProgress(50, 100, 0, 0, 0, 0, null).Fraction);
		Assert.AreEqual(0.0, new TransferProgress(0, 100, 0, 0, 0, 0, null).Fraction);
		Assert.AreEqual(1.0, new TransferProgress(150, 100, 0, 0, 0, 0, null).Fraction, "a file that grew while it was read is not more than done");
		Assert.AreEqual(1.0, new TransferProgress(0, 0, 0, 0, 0, 0, null).Fraction, "an empty file is done");
	}

	[TestMethod]
	public void Each_state_says_whether_it_is_the_end_and_whether_it_can_be_canceled_or_started_again()
	{
		TransferRequest request = new()
		{
			Target = Login,
			Direction = TransferDirection.Download,
			Kind = TransferItemKind.File,
			RemotePath = "/data/file",
			LocalPath = Path.Combine(LocalFolder, "file"),
		};

		(TransferState State, bool Finished, bool CanRetry, bool CanCancel)[] expected =
		[
			(TransferState.Queued, false, false, true),
			(TransferState.Connecting, false, false, true),
			(TransferState.Running, false, false, true),
			(TransferState.Completed, true, false, false),
			(TransferState.CompletedWithErrors, true, true, false),
			(TransferState.Failed, true, true, false),
			(TransferState.Canceled, true, true, false),
		];

		Assert.AreEqual(Enum.GetValues<TransferState>().Length, expected.Length, "every state is described here");

		foreach ((TransferState state, bool finished, bool canRetry, bool canCancel) in expected)
		{
			TransferSnapshot snapshot = new(Guid.NewGuid(), request, state, 1, default, null, DateTimeOffset.UnixEpoch, null, null, null, null, null);

			Assert.AreEqual(finished, snapshot.IsFinished, state.ToString());
			Assert.AreEqual(canRetry, snapshot.CanRetry, state.ToString());
			Assert.AreEqual(canCancel, snapshot.CanCancel, state.ToString());
		}
	}

	// ---- How failures are described in the log ----

	[TestMethod]
	public void A_failure_is_called_by_its_reason_or_the_kind_of_its_exception_and_never_by_its_message()
	{
		Assert.AreEqual("ConnectionLost", TransferManager.Describe(new RemoteFileException(RemoteFailureReason.ConnectionLost, "Lost /data/secret.bin.", "/data/secret.bin")));
		Assert.AreEqual("PermissionDenied", TransferManager.Describe(new RemoteFileException(RemoteFailureReason.PermissionDenied, "Denied.")));
		Assert.AreEqual("HostKeyChanged", TransferManager.Describe(new RemoteConnectionException(RemoteConnectionFailure.HostKeyChanged, "The key of secret-host changed.")));
		Assert.AreEqual("IOException", TransferManager.Describe(new IOException("secret")));
		Assert.AreEqual("InvalidOperationException", TransferManager.Describe(new InvalidOperationException("secret")));
		Assert.AreEqual("OperationCanceledException", TransferManager.Describe(new OperationCanceledException()));
	}

	[TestMethod]
	public void Only_a_lost_connection_a_missing_answer_and_a_server_that_cannot_take_it_now_are_transient()
	{
		foreach (RemoteFailureReason reason in Enum.GetValues<RemoteFailureReason>())
		{
			bool expected = reason is RemoteFailureReason.ConnectionLost or RemoteFailureReason.OperationTimedOut or RemoteFailureReason.ServiceUnavailable;

			Assert.AreEqual(expected, TransferManager.IsTransient(new RemoteFileException(reason, "It failed.")), reason.ToString());
		}

		Assert.IsFalse(TransferManager.IsTransient(new RemoteConnectionException(RemoteConnectionFailure.HostKeyChanged, "The key changed.")));
		Assert.IsFalse(TransferManager.IsTransient(new IOException("The connection was reset.")), "a failure that is not the session's is not guessed at");
		Assert.IsFalse(TransferManager.IsTransient(new TimeoutException()));
		Assert.IsFalse(TransferManager.IsTransient(new OperationCanceledException()));
	}
}
