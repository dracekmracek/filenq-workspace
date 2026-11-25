// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Sftp;

namespace FilenQ.RemoteFiles.Tests;

[TestClass]
public sealed class SftpRemoteMappingTests
{
	private static readonly DateTimeOffset s_time = new(2024, 5, 6, 7, 8, 9, TimeSpan.Zero);

	[TestMethod]
	public void Every_failure_reason_of_the_protocol_has_the_neutral_one_that_means_the_same()
	{
		Dictionary<SftpFailureReason, RemoteFailureReason> expected = new()
		{
			[SftpFailureReason.NotFound] = RemoteFailureReason.NotFound,
			[SftpFailureReason.PermissionDenied] = RemoteFailureReason.PermissionDenied,
			[SftpFailureReason.AlreadyExists] = RemoteFailureReason.AlreadyExists,
			[SftpFailureReason.NotAFile] = RemoteFailureReason.NotAFile,
			[SftpFailureReason.NotADirectory] = RemoteFailureReason.NotADirectory,
			[SftpFailureReason.ConnectionLost] = RemoteFailureReason.ConnectionLost,
			[SftpFailureReason.OperationTimedOut] = RemoteFailureReason.OperationTimedOut,
			[SftpFailureReason.Conflict] = RemoteFailureReason.Conflict,
			[SftpFailureReason.Unsupported] = RemoteFailureReason.Unsupported,
			[SftpFailureReason.Failure] = RemoteFailureReason.Failure,
		};

		SftpFailureReason[] all = Enum.GetValues<SftpFailureReason>();

		Assert.HasCount(all.Length, expected, "A reason was added to the protocol without a line in this table.");

		foreach (SftpFailureReason reason in all)
			Assert.AreEqual(expected[reason], SftpRemoteMapping.ToNeutral(reason), reason.ToString());
	}

	[TestMethod]
	public void A_reason_that_the_protocol_does_not_have_is_refused()
		=> _ = Assert.Throws<ArgumentOutOfRangeException>(() => SftpRemoteMapping.ToNeutral((SftpFailureReason)999));

	[TestMethod]
	public void Every_kind_of_entry_has_the_neutral_one_that_means_the_same()
	{
		Dictionary<SftpEntryKind, RemoteEntryKind> expected = new()
		{
			[SftpEntryKind.File] = RemoteEntryKind.File,
			[SftpEntryKind.Directory] = RemoteEntryKind.Directory,
			[SftpEntryKind.SymbolicLink] = RemoteEntryKind.SymbolicLink,
			[SftpEntryKind.Other] = RemoteEntryKind.Other,
		};

		SftpEntryKind[] all = Enum.GetValues<SftpEntryKind>();

		Assert.HasCount(all.Length, expected, "A kind was added to the protocol without a line in this table.");

		foreach (SftpEntryKind kind in all)
			Assert.AreEqual(expected[kind], SftpRemoteMapping.ToNeutral(kind), kind.ToString());

		_ = Assert.Throws<ArgumentOutOfRangeException>(() => SftpRemoteMapping.ToNeutral((SftpEntryKind)999));
	}

	[TestMethod]
	public void An_entry_keeps_what_the_server_said_with_the_owner_and_the_group_as_the_numbers_they_are()
	{
		SftpEntry entry = new()
		{
			Name = "run.sh",
			FullPath = "/srv/run.sh",
			Kind = SftpEntryKind.File,
			Size = 1234,
			Modified = s_time,
			Accessed = s_time.AddDays(1),
			Mode = Convert.ToInt32("4755", 8),
			OwnerId = 1000,
			GroupId = 100,
		};

		RemoteEntry neutral = SftpRemoteMapping.ToNeutral(entry);

		Assert.AreEqual("run.sh", neutral.Name);
		Assert.AreEqual("/srv/run.sh", neutral.FullPath);
		Assert.AreEqual(RemoteEntryKind.File, neutral.Kind);
		Assert.AreEqual(1234L, neutral.Size);
		Assert.AreEqual(s_time, neutral.Modified);
		Assert.IsTrue(neutral.IsModifiedExact, "The protocol has times to the second in UTC.");
		Assert.AreEqual(Convert.ToInt32("4755", 8), neutral.Mode, "Setuid is kept.");
		Assert.AreEqual("1000", neutral.Owner);
		Assert.AreEqual("100", neutral.Group);
		Assert.IsNull(neutral.LinkTarget, "The listing of the protocol does not give one.");
	}

	[TestMethod]
	public void An_entry_of_an_owner_with_a_big_number_is_kept_as_it_is()
	{
		SftpEntry entry = new() { Name = "x", FullPath = "/x", Kind = SftpEntryKind.Directory, OwnerId = int.MaxValue, GroupId = 0 };

		RemoteEntry neutral = SftpRemoteMapping.ToNeutral(entry);

		Assert.AreEqual("2147483647", neutral.Owner);
		Assert.AreEqual("0", neutral.Group);
		Assert.AreEqual(RemoteEntryKind.Directory, neutral.Kind);
	}

	[TestMethod]
	public void No_entry_is_refused()
		=> _ = Assert.Throws<ArgumentNullException>(() => SftpRemoteMapping.ToNeutral((SftpEntry)null!));

	[TestMethod]
	public void The_exception_of_the_protocol_becomes_one_of_the_interface_that_holds_it()
	{
		InvalidOperationException cause = new("cause");
		SftpOperationException original = new(SftpFailureReason.PermissionDenied, "refused", "/etc/shadow", cause);

		RemoteFileException neutral = SftpRemoteMapping.ToNeutral(original);

		Assert.AreEqual(RemoteFailureReason.PermissionDenied, neutral.Reason);
		Assert.AreEqual("refused", neutral.Message);
		Assert.AreEqual("/etc/shadow", neutral.Path);
		Assert.AreSame(original, neutral.InnerException, "The protocol's own exception is the inner one, with its own cause.");
		Assert.AreSame(cause, original.InnerException);
		Assert.IsNull(neutral.ReplyCode, "The protocol has no reply codes.");
		Assert.IsNull(neutral.ServerMessage);

		_ = Assert.Throws<ArgumentNullException>(() => SftpRemoteMapping.ToNeutral((SftpOperationException)null!));
	}

	[TestMethod]
	public void The_failures_of_the_protocol_in_a_result_of_a_change_of_permissions_are_told_in_the_neutral_words_and_the_rest_is_as_it_was()
	{
		SftpOperationException sftp = new(SftpFailureReason.PermissionDenied, "refused", "/d/a");
		InvalidOperationException other = new("not of the protocol");
		PermissionChangeResult original = new(3, 2, 1, 1, 2, [new PermissionChangeFailure("/d/a", sftp), new PermissionChangeFailure("/d/b", other)]);

		PermissionChangeResult neutral = SftpRemoteMapping.ToNeutral(original);

		Assert.AreEqual((3, 2, 1, 1, 2), (neutral.Changed, neutral.Unchanged, neutral.LinksSkipped, neutral.OthersSkipped, neutral.FailuresTotal));
		Assert.HasCount(2, neutral.Failures);
		Assert.AreEqual("/d/a", neutral.Failures[0].Path);
		RemoteFileException mapped = Assert.IsInstanceOfType<RemoteFileException>(neutral.Failures[0].Error);
		Assert.AreEqual(RemoteFailureReason.PermissionDenied, mapped.Reason);
		Assert.AreSame(sftp, mapped.InnerException);
		Assert.AreEqual("/d/b", neutral.Failures[1].Path);
		Assert.AreSame(other, neutral.Failures[1].Error, "a cause that is not one of the protocol is left as it is");
		Assert.AreSame(sftp, original.Failures[0].Error, "the result that was given is not changed");
	}

	[TestMethod]
	public void A_result_of_a_change_of_permissions_without_a_failure_of_the_protocol_is_given_back_as_it_is()
	{
		PermissionChangeResult plain = new(1, 0, 0, 0, 1, [new PermissionChangeFailure("/a", new RemoteFileException(RemoteFailureReason.NotFound, "gone", "/a"))]);
		PermissionChangeResult clean = new(2, 0, 0, 0, 0, []);

		Assert.AreSame(plain, SftpRemoteMapping.ToNeutral(plain));
		Assert.AreSame(clean, SftpRemoteMapping.ToNeutral(clean));
	}

	[TestMethod]
	public void No_result_of_a_change_of_permissions_is_refused()
		=> _ = Assert.Throws<ArgumentNullException>(() => SftpRemoteMapping.ToNeutral((PermissionChangeResult)null!));

	[TestMethod]
	public void A_finished_download_is_told_in_the_same_numbers()
	{
		RemoteDownloadResult neutral = SftpRemoteMapping.ToNeutral(new SftpDownloadResult(1_000, 400));

		Assert.AreEqual(1_000L, neutral.Bytes);
		Assert.AreEqual(400L, neutral.ResumedFromBytes);
	}

	[TestMethod]
	public void A_version_goes_over_without_a_kind_of_time_because_this_protocol_has_one_kind()
	{
		Assert.IsNull(SftpRemoteMapping.ToSftp((RemoteFileVersion?)null));
		Assert.AreEqual(new SftpFileVersion(5, s_time), SftpRemoteMapping.ToSftp(new RemoteFileVersion(5, s_time, true)));
	}

	[TestMethod]
	public void Download_options_go_over_as_they_are()
	{
		Assert.IsNull(SftpRemoteMapping.ToSftp((RemoteDownloadOptions?)null));

		SftpDownloadOptions defaults = SftpRemoteMapping.ToSftp(new RemoteDownloadOptions())!;

		Assert.IsFalse(defaults.Overwrite);
		Assert.IsTrue(defaults.Resume);
		Assert.IsTrue(defaults.PreserveModifiedTime);

		SftpDownloadOptions changed = SftpRemoteMapping.ToSftp(new RemoteDownloadOptions { Overwrite = true, Resume = false, PreserveModifiedTime = false })!;

		Assert.IsTrue(changed.Overwrite);
		Assert.IsFalse(changed.Resume);
		Assert.IsFalse(changed.PreserveModifiedTime);
	}

	[TestMethod]
	public void Upload_options_go_over_as_they_are()
	{
		Assert.IsNull(SftpRemoteMapping.ToSftp((RemoteUploadOptions?)null));

		SftpUploadOptions defaults = SftpRemoteMapping.ToSftp(new RemoteUploadOptions())!;

		Assert.IsFalse(defaults.Overwrite);
		Assert.IsTrue(defaults.PreserveModifiedTime);
		Assert.IsNull(defaults.Permissions);
		Assert.IsFalse(defaults.WriteDirectly);
		Assert.IsNull(defaults.ExpectedRemoteVersion);

		SftpUploadOptions changed = SftpRemoteMapping.ToSftp(new RemoteUploadOptions
		{
			Overwrite = true,
			PreserveModifiedTime = false,
			Permissions = Convert.ToInt32("750", 8),
			WriteDirectly = true,
			ExpectedRemoteVersion = new RemoteFileVersion(9, s_time, true),
		})!;

		Assert.IsTrue(changed.Overwrite);
		Assert.IsFalse(changed.PreserveModifiedTime);
		Assert.AreEqual(Convert.ToInt32("750", 8), changed.Permissions);
		Assert.IsTrue(changed.WriteDirectly);
		SftpFileVersion expectedVersion = new(9, s_time);

		Assert.AreEqual(expectedVersion, changed.ExpectedRemoteVersion);
	}

	[TestMethod]
	public void Progress_is_passed_on_at_once_on_the_thread_that_reports_it_and_in_order()
	{
		Assert.IsNull(SftpRemoteMapping.ToSftp((IProgress<RemoteTransferProgress>?)null));

		RecordingProgress recorded = new();
		IProgress<SftpTransferProgress> relay = SftpRemoteMapping.ToSftp(recorded)!;

		relay.Report(new SftpTransferProgress(1, 10));
		relay.Report(new SftpTransferProgress(5, null));
		relay.Report(new SftpTransferProgress(10, 10));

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
