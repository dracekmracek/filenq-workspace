// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Databases.Export;
using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases.Tests;

/// <summary>What a person is told when an export does not give a file, and how a failure of the file system is told apart from the others.</summary>
[TestClass]
public sealed class ExportFailuresTests
{
	[TestMethod]
	[DataRow(unchecked((int)0x80070070), ExportFailureKind.DiskFull, DisplayName = "ERROR_DISK_FULL")]
	[DataRow(unchecked((int)0x80070027), ExportFailureKind.DiskFull, DisplayName = "ERROR_HANDLE_DISK_FULL")]
	[DataRow(28, ExportFailureKind.DiskFull, DisplayName = "ENOSPC")]
	[DataRow(122, ExportFailureKind.DiskFull, DisplayName = "EDQUOT on Linux")]
	[DataRow(69, ExportFailureKind.DiskFull, DisplayName = "EDQUOT on macOS")]
	[DataRow(unchecked((int)0x80070020), ExportFailureKind.FileLocked, DisplayName = "ERROR_SHARING_VIOLATION")]
	[DataRow(unchecked((int)0x80070021), ExportFailureKind.FileLocked, DisplayName = "ERROR_LOCK_VIOLATION")]
	[DataRow(unchecked((int)0x8007007B), ExportFailureKind.InvalidPath, DisplayName = "ERROR_INVALID_NAME")]
	[DataRow(unchecked((int)0x800700A1), ExportFailureKind.InvalidPath, DisplayName = "ERROR_BAD_PATHNAME")]
	[DataRow(unchecked((int)0x800700CE), ExportFailureKind.InvalidPath, DisplayName = "ERROR_FILENAME_EXCED_RANGE")]
	[DataRow(unchecked((int)0x8007010B), ExportFailureKind.InvalidPath, DisplayName = "ERROR_DIRECTORY")]
	[DataRow(unchecked((int)0x80131620), ExportFailureKind.FileError, DisplayName = "the default of an IOException")]
	[DataRow(0, ExportFailureKind.FileError, DisplayName = "no number")]
	[DataRow(5, ExportFailureKind.FileError, DisplayName = "EIO")]
	[DataRow(27, ExportFailureKind.FileError, DisplayName = "next to ENOSPC: EFBIG")]
	[DataRow(29, ExportFailureKind.FileError, DisplayName = "next to ENOSPC: ESPIPE")]
	[DataRow(68, ExportFailureKind.FileError, DisplayName = "next to EDQUOT on macOS: before")]
	[DataRow(70, ExportFailureKind.FileError, DisplayName = "next to EDQUOT on macOS: after")]
	[DataRow(121, ExportFailureKind.FileError, DisplayName = "next to EDQUOT on Linux: before")]
	[DataRow(123, ExportFailureKind.FileError, DisplayName = "next to EDQUOT on Linux: after")]
	[DataRow(unchecked((int)0x8007001F), ExportFailureKind.FileError, DisplayName = "next to the sharing violation: before")]
	[DataRow(unchecked((int)0x80070022), ExportFailureKind.FileError, DisplayName = "next to the lock violation: after")]
	[DataRow(unchecked((int)0x80070026), ExportFailureKind.FileError, DisplayName = "next to the full handle: before")]
	[DataRow(unchecked((int)0x80070028), ExportFailureKind.FileError, DisplayName = "next to the full handle: after")]
	[DataRow(unchecked((int)0x8007006F), ExportFailureKind.FileError, DisplayName = "next to the full disk: before")]
	[DataRow(unchecked((int)0x80070071), ExportFailureKind.FileError, DisplayName = "next to the full disk: after")]
	[DataRow(unchecked((int)0x8007007A), ExportFailureKind.FileError, DisplayName = "next to the invalid name: before")]
	[DataRow(unchecked((int)0x8007007C), ExportFailureKind.FileError, DisplayName = "next to the invalid name: after")]
	[DataRow(unchecked((int)0x800700A0), ExportFailureKind.FileError, DisplayName = "next to the bad path name: before")]
	[DataRow(unchecked((int)0x800700A2), ExportFailureKind.FileError, DisplayName = "next to the bad path name: after")]
	[DataRow(unchecked((int)0x800700CD), ExportFailureKind.FileError, DisplayName = "next to the name that is too long: before")]
	[DataRow(unchecked((int)0x800700CF), ExportFailureKind.FileError, DisplayName = "next to the name that is too long: after")]
	[DataRow(unchecked((int)0x8007010A), ExportFailureKind.FileError, DisplayName = "next to the directory: before")]
	[DataRow(unchecked((int)0x8007010C), ExportFailureKind.FileError, DisplayName = "next to the directory: after")]
	public void An_error_of_the_file_system_is_told_by_the_number_that_the_runtime_gives_it(int number, ExportFailureKind expected)
		=> Assert.AreEqual(expected, ExportFileErrors.Classify(new IOException("synthetic", number)));

	[TestMethod]
	public void The_kind_of_an_exception_comes_before_the_number_that_it_holds()
	{
		// A folder that is missing is a missing folder even when the number says something else, and the types that the runtime has for the cases come before the general one.
		Assert.AreEqual(ExportFailureKind.FolderMissing, ExportFileErrors.Classify(new DirectoryNotFoundException("synthetic") { HResult = 28 }));
		Assert.AreEqual(ExportFailureKind.AccessDenied, ExportFileErrors.Classify(new UnauthorizedAccessException("synthetic") { HResult = 28 }));
		Assert.AreEqual(ExportFailureKind.InvalidPath, ExportFileErrors.Classify(new PathTooLongException("synthetic") { HResult = 28 }));
		Assert.AreEqual(ExportFailureKind.FileError, ExportFileErrors.Classify(new FileNotFoundException("synthetic") { HResult = 28 }));
	}

	[TestMethod]
	public void A_failure_that_already_has_a_kind_keeps_it()
	{
		foreach (ExportFailureKind kind in Enum.GetValues<ExportFailureKind>())
			Assert.AreEqual(kind, ExportFileErrors.Classify(new ExportFileException(kind)));
	}

	[TestMethod]
	public void An_exception_that_is_not_a_failure_of_the_file_system_has_no_kind_and_is_left_to_the_caller()
	{
		Assert.IsNull(ExportFileErrors.Classify(new OperationCanceledException()));
		Assert.IsNull(ExportFileErrors.Classify(new InvalidOperationException("synthetic")));
		Assert.IsNull(ExportFileErrors.Classify(new ArgumentException("synthetic", "sql")));
		Assert.IsNull(ExportFileErrors.Classify(new NotSupportedException("synthetic")));
		Assert.IsNull(ExportFileErrors.Classify(new TimeoutException("synthetic")));
		Assert.IsNull(ExportFileErrors.Classify(new InvalidCastException()));
		Assert.IsNull(ExportFileErrors.Classify(new PostgreSqlException(PostgreSqlFailureReason.ConnectionFailed, "synthetic")));
		Assert.IsNull(ExportFileErrors.Classify(new AggregateException(new IOException("synthetic", 28))), "what is inside another exception is not looked at");
		_ = Assert.ThrowsExactly<ArgumentNullException>(() => ExportFileErrors.Classify(null!));
	}

	[TestMethod]
	public void Every_kind_of_failure_that_is_not_the_databases_has_words_of_its_own()
	{
		HashSet<string> titles = [];
		HashSet<string> messages = [];

		foreach (ExportFailureKind kind in Enum.GetValues<ExportFailureKind>().Where(static kind => kind is not ExportFailureKind.SourceFailed))
		{
			ExportFailure failure = ExportFailures.For(kind);

			Assert.AreEqual(kind, failure.Kind);
			Assert.IsFalse(string.IsNullOrWhiteSpace(failure.Title), kind.ToString());
			Assert.IsFalse(string.IsNullOrWhiteSpace(failure.Message), kind.ToString());
			Assert.IsFalse(failure.Title.EndsWith('.'), $"{kind}: a title is not a sentence");
			Assert.IsTrue(failure.Message.EndsWith('.'), $"{kind}: a message is");
			Assert.DoesNotContain("{", failure.Message, StringComparison.Ordinal, kind.ToString());
			Assert.IsTrue(titles.Add(failure.Title), $"{kind}: the title is the title of another kind");
			Assert.IsTrue(messages.Add(failure.Message), $"{kind}: the message is the message of another kind");
		}
	}

	[TestMethod]
	[DataRow(ExportFailureKind.ConnectionEnded)]
	[DataRow(ExportFailureKind.AccessDenied)]
	[DataRow(ExportFailureKind.FileLocked)]
	[DataRow(ExportFailureKind.DiskFull)]
	[DataRow(ExportFailureKind.FileError)]
	[DataRow(ExportFailureKind.NoColumns)]
	[DataRow(ExportFailureKind.Unexpected)]
	public void A_failure_of_an_export_that_had_started_says_that_nothing_was_kept(ExportFailureKind kind)
		=> Assert.Contains("Nothing was kept.", ExportFailures.For(kind).Message, StringComparison.Ordinal);

	[TestMethod]
	[DataRow(ExportFailureKind.NotConnected)]
	[DataRow(ExportFailureKind.Busy)]
	[DataRow(ExportFailureKind.InvalidPath)]
	[DataRow(ExportFailureKind.FolderMissing)]
	[DataRow(ExportFailureKind.TargetIsFolder)]
	[DataRow(ExportFailureKind.TargetExists)]
	[DataRow(ExportFailureKind.TableMissing)]
	[DataRow(ExportFailureKind.InvalidStatement)]
	public void A_failure_of_an_export_that_never_started_does_not_talk_about_a_file_that_was_not_kept(ExportFailureKind kind)
		=> Assert.DoesNotContain("Nothing was kept", ExportFailures.For(kind).Message, StringComparison.Ordinal);

	[TestMethod]
	public void A_failure_of_the_database_has_no_words_here_and_is_told_by_the_description_of_the_database()
	{
		_ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => ExportFailures.For(ExportFailureKind.SourceFailed));
		_ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => ExportFailures.For((ExportFailureKind)999));
	}

	[TestMethod]
	public void A_failure_of_the_server_is_told_in_its_own_words_with_its_state_and_says_that_nothing_was_kept()
	{
		ExportFailure failure = ExportFailures.FromSource(new PostgreSqlException(PostgreSqlFailureReason.ServerError, "permission denied for table orders", "42501"));

		Assert.AreEqual(ExportFailureKind.SourceFailed, failure.Kind);
		Assert.AreEqual("The database rejected the request", failure.Title);
		Assert.AreEqual("permission denied for table orders (SQLSTATE 42501) Nothing was kept.", failure.Message);
	}

	[TestMethod]
	public void A_failure_that_is_not_the_librarys_is_told_in_general_terms_and_never_in_its_own_words()
	{
		ExportFailure failure = ExportFailures.FromSource(new InvalidOperationException("secret detail of the program at /home/someone"));

		Assert.AreEqual(ExportFailureKind.SourceFailed, failure.Kind);
		Assert.AreEqual("The rows could not be exported", failure.Title);
		Assert.DoesNotContain("secret", failure.Message, StringComparison.Ordinal);
		Assert.EndsWith(" Nothing was kept.", failure.Message, StringComparison.Ordinal);
		_ = Assert.ThrowsExactly<ArgumentNullException>(() => ExportFailures.FromSource(null!));
	}

	[TestMethod]
	public void The_description_of_a_failure_to_export_is_that_of_a_read_in_the_words_of_an_export()
	{
		DatabaseFailureDescription timeout = DatabaseFailureDescription.DescribeExport(new PostgreSqlException(PostgreSqlFailureReason.Timeout, "synthetic"));
		DatabaseFailureDescription lost = DatabaseFailureDescription.DescribeExport(new PostgreSqlException(PostgreSqlFailureReason.ConnectionFailed, "synthetic"));
		DatabaseFailureDescription login = DatabaseFailureDescription.DescribeExport(new PostgreSqlException(PostgreSqlFailureReason.AuthenticationFailed, "synthetic"));
		DatabaseFailureDescription tls = DatabaseFailureDescription.DescribeExport(new PostgreSqlException(PostgreSqlFailureReason.TlsVerificationFailed, "synthetic"));
		DatabaseFailureDescription other = DatabaseFailureDescription.DescribeExport(new IOException("synthetic"));

		Assert.AreEqual("The server did not answer in time", timeout.Title);
		Assert.AreEqual("The database cannot be reached", lost.Title);
		Assert.AreEqual("The server refused the login", login.Title);
		Assert.AreEqual("The server could not prove who it is", tls.Title);
		Assert.AreEqual("The rows could not be exported", other.Title);
		Assert.Contains("while the rows were read for the export", other.Message, StringComparison.Ordinal);
		Assert.DoesNotContain("synthetic", other.Message, StringComparison.Ordinal);
		_ = Assert.ThrowsExactly<ArgumentNullException>(() => DatabaseFailureDescription.DescribeExport(null!));
	}
}
