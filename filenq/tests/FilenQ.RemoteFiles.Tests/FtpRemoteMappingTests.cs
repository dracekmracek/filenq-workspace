// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Ftp;

namespace FilenQ.RemoteFiles.Tests;

[TestClass]
public sealed class FtpRemoteMappingTests
{
	private static readonly DateTimeOffset s_time = new(2024, 5, 6, 7, 8, 9, TimeSpan.Zero);

	[TestMethod]
	public void Every_failure_reason_of_the_protocol_has_the_neutral_one_that_means_the_same()
	{
		Dictionary<FtpFailureReason, RemoteFailureReason> expected = new()
		{
			[FtpFailureReason.NotFound] = RemoteFailureReason.NotFound,
			[FtpFailureReason.PermissionDenied] = RemoteFailureReason.PermissionDenied,
			[FtpFailureReason.AlreadyExists] = RemoteFailureReason.AlreadyExists,
			[FtpFailureReason.NotAFile] = RemoteFailureReason.NotAFile,
			[FtpFailureReason.NotADirectory] = RemoteFailureReason.NotADirectory,
			[FtpFailureReason.ConnectionLost] = RemoteFailureReason.ConnectionLost,
			[FtpFailureReason.OperationTimedOut] = RemoteFailureReason.OperationTimedOut,
			[FtpFailureReason.Conflict] = RemoteFailureReason.Conflict,
			[FtpFailureReason.Unsupported] = RemoteFailureReason.Unsupported,
			[FtpFailureReason.EncryptionNotAvailable] = RemoteFailureReason.EncryptionNotAvailable,
			[FtpFailureReason.CertificateNotTrusted] = RemoteFailureReason.CertificateNotTrusted,
			[FtpFailureReason.LoginFailed] = RemoteFailureReason.LoginFailed,
			[FtpFailureReason.ServiceUnavailable] = RemoteFailureReason.ServiceUnavailable,
			[FtpFailureReason.ConnectionFailed] = RemoteFailureReason.ConnectionFailed,
			[FtpFailureReason.FolderTooLarge] = RemoteFailureReason.FolderTooLarge,
			[FtpFailureReason.InsufficientStorage] = RemoteFailureReason.InsufficientStorage,
			[FtpFailureReason.Failure] = RemoteFailureReason.Failure,
		};

		FtpFailureReason[] all = Enum.GetValues<FtpFailureReason>();

		Assert.HasCount(all.Length, expected, "A reason was added to the protocol without a line in this table.");

		foreach (FtpFailureReason reason in all)
			Assert.AreEqual(expected[reason], FtpRemoteMapping.ToNeutral(reason), reason.ToString());
	}

	[TestMethod]
	public void A_reason_that_the_protocol_does_not_have_is_refused()
		=> _ = Assert.Throws<ArgumentOutOfRangeException>(() => FtpRemoteMapping.ToNeutral((FtpFailureReason)999));

	[TestMethod]
	public void Every_kind_of_entry_has_the_neutral_one_that_means_the_same()
	{
		Dictionary<FtpEntryKind, RemoteEntryKind> expected = new()
		{
			[FtpEntryKind.File] = RemoteEntryKind.File,
			[FtpEntryKind.Directory] = RemoteEntryKind.Directory,
			[FtpEntryKind.SymbolicLink] = RemoteEntryKind.SymbolicLink,
		};

		FtpEntryKind[] all = Enum.GetValues<FtpEntryKind>();

		Assert.HasCount(all.Length, expected, "A kind was added to the protocol without a line in this table.");

		foreach (FtpEntryKind kind in all)
			Assert.AreEqual(expected[kind], FtpRemoteMapping.ToNeutral(kind), kind.ToString());

		_ = Assert.Throws<ArgumentOutOfRangeException>(() => FtpRemoteMapping.ToNeutral((FtpEntryKind)999));
	}

	[TestMethod]
	public void An_entry_keeps_what_the_listing_said()
	{
		FtpEntry entry = new()
		{
			Name = "run.sh",
			FullPath = "/srv/run.sh",
			Kind = FtpEntryKind.SymbolicLink,
			Size = 1234,
			Modified = s_time,
			IsModifiedExact = true,
			Mode = Convert.ToInt32("4755", 8),
			Owner = "deploy",
			Group = "staff",
			LinkTarget = "/opt/run.sh",
		};

		RemoteEntry neutral = FtpRemoteMapping.ToNeutral(entry);

		Assert.AreEqual("run.sh", neutral.Name);
		Assert.AreEqual("/srv/run.sh", neutral.FullPath);
		Assert.AreEqual(RemoteEntryKind.SymbolicLink, neutral.Kind);
		Assert.AreEqual(1234L, neutral.Size);
		Assert.AreEqual(s_time, neutral.Modified);
		Assert.IsTrue(neutral.IsModifiedExact);
		Assert.AreEqual(Convert.ToInt32("4755", 8), neutral.Mode);
		Assert.AreEqual("deploy", neutral.Owner);
		Assert.AreEqual("staff", neutral.Group);
		Assert.AreEqual("/opt/run.sh", neutral.LinkTarget);
	}

	[TestMethod]
	public void What_the_listing_did_not_say_stays_null_and_a_time_to_the_minute_stays_inexact()
	{
		FtpEntry entry = new() { Name = "a", FullPath = "/a", Kind = FtpEntryKind.File, Modified = s_time, IsModifiedExact = false };

		RemoteEntry neutral = FtpRemoteMapping.ToNeutral(entry);

		Assert.IsNull(neutral.Size);
		Assert.IsNull(neutral.Mode);
		Assert.IsNull(neutral.Owner);
		Assert.IsNull(neutral.Group);
		Assert.IsNull(neutral.LinkTarget);
		Assert.AreEqual(s_time, neutral.Modified);
		Assert.IsFalse(neutral.IsModifiedExact, "A time that the listing gave to the minute is not made exact on the way.");
	}

	[TestMethod]
	public void No_entry_is_refused()
		=> _ = Assert.Throws<ArgumentNullException>(() => FtpRemoteMapping.ToNeutral((FtpEntry)null!));

	[TestMethod]
	public void The_exception_of_the_protocol_becomes_one_of_the_interface_with_the_reply_that_caused_it()
	{
		InvalidOperationException cause = new("cause");
		FtpOperationException original = new(FtpFailureReason.PermissionDenied, "refused", "/etc/shadow", cause, 550, "Permission denied.");

		RemoteFileException neutral = FtpRemoteMapping.ToNeutral(original);

		Assert.AreEqual(RemoteFailureReason.PermissionDenied, neutral.Reason);
		Assert.AreEqual("refused", neutral.Message);
		Assert.AreEqual("/etc/shadow", neutral.Path);
		Assert.AreSame(original, neutral.InnerException, "The protocol's own exception is the inner one, with its own cause.");
		Assert.AreSame(cause, original.InnerException);
		Assert.AreEqual(550, neutral.ReplyCode);
		Assert.AreEqual("Permission denied.", neutral.ServerMessage);

		_ = Assert.Throws<ArgumentNullException>(() => FtpRemoteMapping.ToNeutral((FtpOperationException)null!));
	}

	[TestMethod]
	public void What_a_server_can_do_is_what_its_features_say_and_permissions_are_left_to_the_server_to_refuse()
	{
		Assert.AreEqual(RemoteFeatures.Permissions, FtpRemoteMapping.ToNeutral(FtpServerFeatures.None), "SITE CHMOD has no feature to ask for: the server refuses it.");
		Assert.AreEqual(RemoteFeatures.Permissions | RemoteFeatures.ExactModifiedTimes, FtpRemoteMapping.ToNeutral(FtpServerFeatures.MachineListing));
		Assert.AreEqual(RemoteFeatures.Permissions | RemoteFeatures.SetModifiedTime, FtpRemoteMapping.ToNeutral(FtpServerFeatures.SetModifiedTime));
		Assert.AreEqual(RemoteFeatures.Permissions | RemoteFeatures.ResumeDownload, FtpRemoteMapping.ToNeutral(FtpServerFeatures.Resume));

		foreach (FtpServerFeatures none in new[] { FtpServerFeatures.Size, FtpServerFeatures.ModifiedTime, FtpServerFeatures.Utf8 })
			Assert.AreEqual(RemoteFeatures.Permissions, FtpRemoteMapping.ToNeutral(none), $"{none} adds nothing that a screen could offer.");

		Assert.AreEqual(
			RemoteFeatures.Permissions | RemoteFeatures.SetModifiedTime | RemoteFeatures.ResumeDownload | RemoteFeatures.ExactModifiedTimes,
			FtpRemoteMapping.ToNeutral(FtpServerFeatures.MachineListing | FtpServerFeatures.Size | FtpServerFeatures.ModifiedTime | FtpServerFeatures.SetModifiedTime | FtpServerFeatures.Resume | FtpServerFeatures.Utf8));
	}

	[TestMethod]
	public void A_finished_download_is_told_in_the_same_numbers()
	{
		RemoteDownloadResult neutral = FtpRemoteMapping.ToNeutral(new FtpDownloadResult(1_000, 400));

		Assert.AreEqual(1_000L, neutral.Bytes);
		Assert.AreEqual(400L, neutral.ResumedFromBytes);
	}

	[TestMethod]
	public void A_version_goes_over_with_the_kind_of_its_time()
	{
		Assert.IsNull(FtpRemoteMapping.ToFtp((RemoteFileVersion?)null));
		Assert.AreEqual(new FtpFileVersion(5, s_time, true), FtpRemoteMapping.ToFtp(new RemoteFileVersion(5, s_time, true)));
		Assert.AreEqual(new FtpFileVersion(5, s_time, false), FtpRemoteMapping.ToFtp(new RemoteFileVersion(5, s_time, false)));
	}

	[TestMethod]
	public void Download_options_go_over_as_they_are()
	{
		Assert.IsNull(FtpRemoteMapping.ToFtp((RemoteDownloadOptions?)null));

		FtpDownloadOptions defaults = FtpRemoteMapping.ToFtp(new RemoteDownloadOptions())!;

		Assert.IsFalse(defaults.Overwrite);
		Assert.IsTrue(defaults.Resume);
		Assert.IsTrue(defaults.PreserveModifiedTime);

		FtpDownloadOptions changed = FtpRemoteMapping.ToFtp(new RemoteDownloadOptions { Overwrite = true, Resume = false, PreserveModifiedTime = false })!;

		Assert.IsTrue(changed.Overwrite);
		Assert.IsFalse(changed.Resume);
		Assert.IsFalse(changed.PreserveModifiedTime);
	}

	[TestMethod]
	public void Upload_options_go_over_as_they_are()
	{
		Assert.IsNull(FtpRemoteMapping.ToFtp((RemoteUploadOptions?)null));

		FtpUploadOptions defaults = FtpRemoteMapping.ToFtp(new RemoteUploadOptions())!;

		Assert.IsFalse(defaults.Overwrite);
		Assert.IsTrue(defaults.PreserveModifiedTime);
		Assert.IsNull(defaults.Permissions);
		Assert.IsFalse(defaults.WriteDirectly);
		Assert.IsNull(defaults.ExpectedRemoteVersion);

		FtpUploadOptions changed = FtpRemoteMapping.ToFtp(new RemoteUploadOptions
		{
			Overwrite = true,
			PreserveModifiedTime = false,
			Permissions = Convert.ToInt32("750", 8),
			WriteDirectly = true,
			ExpectedRemoteVersion = new RemoteFileVersion(9, s_time, false),
		})!;

		Assert.IsTrue(changed.Overwrite);
		Assert.IsFalse(changed.PreserveModifiedTime);
		Assert.AreEqual(Convert.ToInt32("750", 8), changed.Permissions);
		Assert.IsTrue(changed.WriteDirectly);
		FtpFileVersion expectedVersion = new(9, s_time, false);

		Assert.AreEqual(expectedVersion, changed.ExpectedRemoteVersion);
	}

	[TestMethod]
	public void Progress_is_passed_on_at_once_on_the_thread_that_reports_it_and_in_order()
	{
		Assert.IsNull(FtpRemoteMapping.ToFtp((IProgress<RemoteTransferProgress>?)null));

		RecordingProgress recorded = new();
		IProgress<FtpTransferProgress> relay = FtpRemoteMapping.ToFtp(recorded)!;

		relay.Report(new FtpTransferProgress(1, 10));
		relay.Report(new FtpTransferProgress(5, null));
		relay.Report(new FtpTransferProgress(10, 10));

		// A Progress<T> would post to the pool and the reports would be late: they are all there when Report has returned.
		RemoteTransferProgress[] expected = [new(1, 10), new(5, null), new(10, 10)];

		CollectionAssert.AreEqual(expected, recorded.Reports);
		Assert.IsTrue(recorded.ThreadIds.All(id => id == Environment.CurrentManagedThreadId));
	}

	private sealed class RecordingProgress : IProgress<RemoteTransferProgress>
	{
		public List<RemoteTransferProgress> Reports { get; } = [];

		public List<int> ThreadIds { get; } = [];

		public void Report(RemoteTransferProgress value)
		{
			Reports.Add(value);
			ThreadIds.Add(Environment.CurrentManagedThreadId);
		}
	}
}
