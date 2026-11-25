// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.RemoteFiles.Tests;

/// <summary>
/// The rules of the folder transfer engine that are decisions and not behavior of a transfer: which failure belongs to one entry and which ends the transfer, how paths are joined. Every member
/// of an enumeration is listed with its decision, so that a new one cannot get in without somebody deciding.
/// </summary>
[TestClass]
public sealed class RemoteFolderTransferRulesTests
{
	/// <summary>Whether a failure of the reason belongs to one file or folder (the rest goes on) and does not end the transfer.</summary>
	private static readonly Dictionary<RemoteFailureReason, bool> s_belongsToOneEntry = new()
	{
		[RemoteFailureReason.NotFound] = true,
		[RemoteFailureReason.PermissionDenied] = true,
		[RemoteFailureReason.AlreadyExists] = true,
		[RemoteFailureReason.NotAFile] = true,
		[RemoteFailureReason.NotADirectory] = true,
		[RemoteFailureReason.ConnectionLost] = false,
		[RemoteFailureReason.OperationTimedOut] = false,
		[RemoteFailureReason.Conflict] = true,
		[RemoteFailureReason.Unsupported] = true,
		[RemoteFailureReason.EncryptionNotAvailable] = false,
		[RemoteFailureReason.CertificateNotTrusted] = false,
		[RemoteFailureReason.LoginFailed] = false,
		[RemoteFailureReason.ServiceUnavailable] = false,
		[RemoteFailureReason.ConnectionFailed] = false,
		[RemoteFailureReason.FolderTooLarge] = true,
		[RemoteFailureReason.InsufficientStorage] = false,
		[RemoteFailureReason.Failure] = true,
	};

	[TestMethod]
	public void Every_failure_reason_is_decided_to_belong_to_one_entry_or_to_end_the_transfer()
	{
		RemoteFailureReason[] all = Enum.GetValues<RemoteFailureReason>();

		Assert.HasCount(all.Length, s_belongsToOneEntry, "A reason was added without a line in this table.");

		foreach (RemoteFailureReason reason in all)
			Assert.AreEqual(s_belongsToOneEntry[reason], RemoteFolderTransfer.IsFailureOfOneEntry(new RemoteFileException(reason, "x")), reason.ToString());
	}

	[TestMethod]
	public void Failures_of_the_local_file_system_belong_to_one_entry_except_a_full_disk()
	{
		Exception[] oneEntry =
		[
			new IOException("busy"),
			new IOException("something else", 5),
			new FileNotFoundException("gone"),
			new DirectoryNotFoundException("gone"),
			new PathTooLongException("long"),
			new UnauthorizedAccessException("refused"),
		];

		Exception[] disk =
		[
			new IOException("No space left on device", 28),
			new IOException("There is not enough space on the disk.", unchecked((int)0x80070070)),
			new IOException("The disk is full.", unchecked((int)0x80070027)),
		];

		foreach (Exception exception in oneEntry)
			Assert.IsTrue(RemoteFolderTransfer.IsFailureOfOneEntry(exception), exception.Message);

		foreach (Exception exception in disk)
			Assert.IsFalse(RemoteFolderTransfer.IsFailureOfOneEntry(exception), exception.Message);
	}

	[TestMethod]
	public void Whatever_else_is_thrown_ends_the_transfer()
	{
		Exception[] ends =
		[
			new OperationCanceledException(),
			new TaskCanceledException(),
			new ObjectDisposedException("session"),
			new InvalidOperationException("a bug"),
			new ArgumentException("a bug"),
			new NotSupportedException("a bug"),
			new TimeoutException("a bug"),
		];

		foreach (Exception exception in ends)
			Assert.IsFalse(RemoteFolderTransfer.IsFailureOfOneEntry(exception), exception.GetType().Name);
	}

	[TestMethod]
	[DataRow("/", "a", "/a")]
	[DataRow("/x", "a", "/x/a")]
	[DataRow("/x/", "a", "/x/a")]
	[DataRow("/x/y", "a b", "/x/y/a b")]
	public void A_name_is_put_behind_a_folder_with_one_separator(string folder, string name, string expected)
		=> Assert.AreEqual(expected, RemoteFolderTransfer.Combine(folder, name));

	[TestMethod]
	[DataRow("", "")]
	[DataRow("/", "/")]
	[DataRow("//", "/")]
	[DataRow("/a", "/a")]
	[DataRow("/a/", "/a")]
	[DataRow("/a//", "/a")]
	[DataRow("a/", "a")]
	[DataRow("/a/b/c/", "/a/b/c")]
	public void The_separators_at_the_end_of_a_folder_are_dropped_and_the_root_stays_the_root(string path, string expected)
		=> Assert.AreEqual(expected, RemoteFolderTransfer.TrimTrailingSeparators(path));

	[TestMethod]
	[DataRow("a", true)]
	[DataRow("with space", true)]
	[DataRow("..hidden", true)]
	[DataRow(".", false)]
	[DataRow("..", false)]
	[DataRow("", false)]
	[DataRow(null, false)]
	[DataRow("a/b", false)]
	[DataRow("a\0b", false)]
	[DataRow("/", false)]
	[DataRow("/a", false)]
	[DataRow("a/", false)]
	[DataRow("\0", false)]
	[DataRow("\0a", false)]
	[DataRow("a\0", false)]
	public void Only_what_is_a_name_can_be_mapped_to_a_local_name(string? name, bool expected)
		=> Assert.AreEqual(expected, LocalFileName.CanMap(name));

	[TestMethod]
	public void A_name_can_be_mapped_up_to_the_longest_that_a_file_system_takes()
	{
		Assert.IsTrue(LocalFileName.CanMap(new string('a', LocalFileName.MaxBytes)));
		Assert.IsFalse(LocalFileName.CanMap(new string('a', LocalFileName.MaxBytes + 1)));
		Assert.IsTrue(LocalFileName.CanMap(new string('日', LocalFileName.MaxBytes / 3)), "85 characters of three bytes are 255 bytes");
		Assert.IsFalse(LocalFileName.CanMap(new string('日', (LocalFileName.MaxBytes / 3) + 1)), "the limit counts bytes of UTF-8 and not characters");
	}
}
