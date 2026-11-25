// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.RemoteFiles.Tests;

[TestClass]
public sealed class RemoteModelTests
{
	private static readonly DateTimeOffset s_time = new(2024, 5, 6, 7, 8, 9, TimeSpan.Zero);

	private static RemoteEntry Entry(RemoteEntryKind kind = RemoteEntryKind.File, long? size = 5, DateTimeOffset? modified = null, bool exact = true)
		=> new() { Name = "a.txt", FullPath = "/a.txt", Kind = kind, Size = size, Modified = modified, IsModifiedExact = exact };

	[TestMethod]
	[DataRow(RemoteEntryKind.File, true, false, false)]
	[DataRow(RemoteEntryKind.Directory, false, true, false)]
	[DataRow(RemoteEntryKind.SymbolicLink, false, false, true)]
	[DataRow(RemoteEntryKind.Other, false, false, false)]
	public void The_kind_of_an_entry_decides_what_it_is(RemoteEntryKind kind, bool isFile, bool isDirectory, bool isLink)
	{
		RemoteEntry entry = Entry(kind);

		Assert.AreEqual(isFile, entry.IsFile);
		Assert.AreEqual(isDirectory, entry.IsDirectory);
		Assert.AreEqual(isLink, entry.IsSymbolicLink);
	}

	[TestMethod]
	public void What_a_listing_does_not_say_is_null_and_not_a_guess()
	{
		RemoteEntry entry = new() { Name = "a", FullPath = "/a", Kind = RemoteEntryKind.File };

		Assert.IsNull(entry.Size);
		Assert.IsNull(entry.Modified);
		Assert.IsFalse(entry.IsModifiedExact);
		Assert.IsNull(entry.Mode);
		Assert.IsNull(entry.Owner);
		Assert.IsNull(entry.Group);
		Assert.IsNull(entry.LinkTarget);
	}

	[TestMethod]
	public void A_version_is_the_size_and_the_time_that_a_listing_shows()
	{
		RemoteFileVersion? exact = RemoteFileVersion.Of(Entry(size: 5, modified: s_time, exact: true));
		RemoteFileVersion? approximate = RemoteFileVersion.Of(Entry(size: 7, modified: s_time, exact: false));

		Assert.AreEqual(new RemoteFileVersion(5, s_time, true), exact);
		Assert.AreEqual(new RemoteFileVersion(7, s_time, false), approximate);
	}

	[TestMethod]
	public void A_listing_without_a_size_or_without_a_time_shows_no_version()
	{
		Assert.IsNull(RemoteFileVersion.Of(Entry(size: null, modified: s_time)));
		Assert.IsNull(RemoteFileVersion.Of(Entry(size: 5, modified: null)));
		Assert.IsNull(RemoteFileVersion.Of(Entry(size: null, modified: null)));
	}

	[TestMethod]
	public void A_version_of_no_entry_is_refused()
		=> _ = Assert.Throws<ArgumentNullException>(() => RemoteFileVersion.Of(null!));

	[TestMethod]
	public void Versions_match_only_when_size_time_and_kind_of_time_are_all_the_same()
	{
		RemoteFileVersion version = new(5, s_time, true);

		Assert.IsTrue(version.Matches(new RemoteFileVersion(5, s_time, true)));
		Assert.IsFalse(version.Matches(new RemoteFileVersion(6, s_time, true)), "Another size.");
		Assert.IsFalse(version.Matches(new RemoteFileVersion(5, s_time.AddSeconds(1), true)), "Another time.");
		Assert.IsFalse(version.Matches(new RemoteFileVersion(5, s_time, false)), "A time that is exact is never compared to one that is not.");
		Assert.IsFalse(new RemoteFileVersion(5, s_time, false).Matches(version), "In either direction.");
		Assert.IsTrue(new RemoteFileVersion(5, s_time, false).Matches(new RemoteFileVersion(5, s_time, false)));
	}

	[TestMethod]
	public void The_same_instant_in_another_offset_is_the_same_time()
		=> Assert.IsTrue(new RemoteFileVersion(5, s_time, true).Matches(new RemoteFileVersion(5, s_time.ToOffset(TimeSpan.FromHours(2)), true)));

	[TestMethod]
	public void Progress_says_how_much_is_done_when_it_knows_the_total()
	{
		Assert.IsNull(new RemoteTransferProgress(0, null).Fraction, "An unknown size has no fraction.");
		Assert.IsNull(new RemoteTransferProgress(100, null).Fraction);
		Assert.AreEqual(0.0, new RemoteTransferProgress(0, 10).Fraction);
		Assert.AreEqual(0.5, new RemoteTransferProgress(5, 10).Fraction);
		Assert.AreEqual(1.0, new RemoteTransferProgress(10, 10).Fraction);
		Assert.AreEqual(1.0, new RemoteTransferProgress(20, 10).Fraction, "A file that grew while it was read is not more than done.");
		Assert.AreEqual(1.0, new RemoteTransferProgress(0, 0).Fraction, "An empty file is done at once.");
		Assert.AreEqual(1.0, new RemoteTransferProgress(5, 0).Fraction);
	}

	[TestMethod]
	public void The_exception_keeps_what_it_was_given_and_is_otherwise_empty()
	{
		InvalidOperationException inner = new("inner");
		RemoteFileException full = new(RemoteFailureReason.PermissionDenied, "message", "/p", inner, 550, "words of the server");
		RemoteFileException plain = new(RemoteFailureReason.Failure, "message");

		Assert.AreEqual(RemoteFailureReason.PermissionDenied, full.Reason);
		Assert.AreEqual("message", full.Message);
		Assert.AreEqual("/p", full.Path);
		Assert.AreSame(inner, full.InnerException);
		Assert.AreEqual(550, full.ReplyCode);
		Assert.AreEqual("words of the server", full.ServerMessage);

		Assert.AreEqual(RemoteFailureReason.Failure, plain.Reason);
		Assert.IsNull(plain.Path);
		Assert.IsNull(plain.InnerException);
		Assert.IsNull(plain.ReplyCode);
		Assert.IsNull(plain.ServerMessage);
	}

	[TestMethod]
	public void A_fault_event_carries_the_exception()
	{
		RemoteFileException exception = new(RemoteFailureReason.ConnectionLost, "gone");

		Assert.AreSame(exception, new RemoteSessionFaultedEventArgs(exception).Exception);
	}

	[TestMethod]
	public void Options_start_with_the_safe_choices()
	{
		RemoteDownloadOptions download = new();
		RemoteUploadOptions upload = new();

		Assert.IsFalse(download.Overwrite, "Nothing local is replaced unasked.");
		Assert.IsTrue(download.Resume);
		Assert.IsTrue(download.PreserveModifiedTime);

		Assert.IsFalse(upload.Overwrite, "Nothing remote is replaced unasked.");
		Assert.IsTrue(upload.PreserveModifiedTime);
		Assert.IsNull(upload.Permissions);
		Assert.IsFalse(upload.WriteDirectly, "A temporary file first, so that an interrupted upload damages nothing.");
		Assert.IsNull(upload.ExpectedRemoteVersion);
	}
}
