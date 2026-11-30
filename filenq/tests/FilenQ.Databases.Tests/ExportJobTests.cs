// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Text;
using FilenQ.Databases.Export;
using FilenQ.Sql.PostgreSql;
using Microsoft.Extensions.Logging;

namespace FilenQ.Databases.Tests;

/// <summary>
/// One export from the request to the file, against sources that fail, hang and answer late exactly when a test says so, and a real file system: what the file holds, how an export ends, and
/// that a file is there only when the export gave one. The properties of the server (that a transaction only reads, that a lock is waited for) are those of the tests against PostgreSQL.
/// </summary>
[TestClass]
public sealed class ExportJobTests
{
	private static readonly ExportSource s_table = new(ExportSourceKind.Table, "public", "orders");

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	public async Task A_table_is_exported_to_a_file_with_every_row_and_the_result_says_what_was_written()
	{
		using ExportFolder folder = new();
		FakeExporter source = new([ExportColumns.Integer("id"), ExportColumns.Text("name")], ["1", "alice"], ["2", "b,ob"], ["3", null]);
		ExportRequest request = new(folder.File("out.csv"));

		ExportResult result = await TableAsync(source, request);

		Assert.AreEqual(ExportOutcome.Completed, result.Outcome);
		Assert.AreEqual(3, result.Rows);
		Assert.AreEqual(0, result.GuardedCells);
		Assert.IsNull(result.Failure);
		Assert.IsTrue(result.HasFile);
		Assert.AreEqual("id,name\r\n1,alice\r\n2,\"b,ob\"\r\n3,\r\n", ExportedFile.Text(request.Path));
		Assert.AreEqual(new FileInfo(request.Path).Length, result.Bytes, "the bytes of the result are the size of the file");
		CollectionAssert.AreEqual(new[] { "out.csv" }, folder.Names());

		ExporterCall call = source.Calls.Single();

		Assert.AreEqual(ExportSourceKind.Table, call.Kind);
		Assert.AreEqual("public", call.Schema);
		Assert.AreEqual("orders", call.Relation);
		Assert.IsNull(call.Sql);
		Assert.IsNull(call.Options, "the library's own default timeout applies unless the request names one");
	}

	[TestMethod]
	public async Task A_statement_is_handed_to_the_source_as_it_was_typed_and_never_as_a_table()
	{
		using ExportFolder folder = new();
		FakeExporter source = new(ExportColumns.Of("n"), ["1"]);
		const string Sql = "select 1 as n;  -- as typed\n";

		ExportResult result = await StatementAsync(source, Sql, new ExportRequest(folder.File("out.csv")));

		Assert.AreEqual(ExportOutcome.Completed, result.Outcome);

		ExporterCall call = source.Calls.Single();

		Assert.AreEqual(ExportSourceKind.Statement, call.Kind);
		Assert.AreEqual(Sql, call.Sql);
		Assert.IsNull(call.Schema);
		Assert.IsNull(call.Relation);
		Assert.AreEqual("n\r\n1\r\n", ExportedFile.Text(folder.File("out.csv")));
	}

	[TestMethod]
	public async Task The_timeout_of_a_request_reaches_the_source_as_the_timeout_of_the_stream()
	{
		using ExportFolder folder = new();
		FakeExporter table = new(ExportColumns.Of("n"), ["1"]);
		FakeExporter statement = new(ExportColumns.Of("n"), ["1"]);

		_ = await TableAsync(table, new ExportRequest(folder.File("a.csv")) { CommandTimeout = TimeSpan.FromMinutes(17) });
		_ = await StatementAsync(statement, "select 1", new ExportRequest(folder.File("b.csv")) { CommandTimeout = TimeSpan.FromMinutes(23) });

		Assert.AreEqual(TimeSpan.FromMinutes(17), table.Calls.Single().Options!.CommandTimeout);
		Assert.AreEqual(TimeSpan.FromMinutes(23), statement.Calls.Single().Options!.CommandTimeout);
	}

	[TestMethod]
	public async Task A_table_without_rows_gives_a_file_with_the_names_of_the_columns_and_no_header_gives_an_empty_file()
	{
		using ExportFolder folder = new();
		FakeExporter source = new(ExportColumns.Of("a", "b"));

		ExportResult withHeader = await TableAsync(source, new ExportRequest(folder.File("header.csv")));
		ExportResult without = await TableAsync(source, new ExportRequest(folder.File("empty.csv")) { Format = new CsvFormat { IncludeHeader = false } });

		Assert.AreEqual(ExportOutcome.Completed, withHeader.Outcome);
		Assert.AreEqual(0, withHeader.Rows);
		Assert.AreEqual("a,b\r\n", ExportedFile.Text(folder.File("header.csv")));
		Assert.AreEqual(ExportOutcome.Completed, without.Outcome);
		Assert.AreEqual(0, without.Bytes);
		Assert.AreEqual(0, new FileInfo(folder.File("empty.csv")).Length, "an empty result is an empty file, and it is there");
	}

	[TestMethod]
	public async Task The_format_of_a_request_decides_the_bytes_of_the_file()
	{
		using ExportFolder folder = new();
		FakeExporter source = new(ExportColumns.Of("a", "b"), ["x;y", "z"], ["=1", null]);
		ExportRequest request = new(folder.File("out.csv")) { Format = new CsvFormat { Delimiter = CsvDelimiter.Semicolon, LineEnding = CsvLineEnding.Lf, ByteOrderMark = true } };

		ExportResult result = await TableAsync(source, request);

		Assert.AreEqual("\uFEFFa;b\n\"x;y\";z\n'=1;\n", ExportedFile.Text(request.Path));
		Assert.AreEqual(1, result.GuardedCells);
	}

	[TestMethod]
	public async Task The_guard_counts_the_values_of_text_columns_and_leaves_the_numbers_alone()
	{
		using ExportFolder folder = new();
		FakeExporter source = new([ExportColumns.Integer("n"), ExportColumns.Text("t")], ["-1", "-1"], ["-2", "=2"], ["3", "ok"]);
		ExportRequest request = new(folder.File("out.csv")) { Format = new CsvFormat { IncludeHeader = false } };

		ExportResult result = await TableAsync(source, request);

		Assert.AreEqual("-1,'-1\r\n-2,'=2\r\n3,ok\r\n", ExportedFile.Text(request.Path));
		Assert.AreEqual(2, result.GuardedCells);
	}

	[TestMethod]
	public async Task More_rows_than_the_limit_end_the_export_at_the_limit_with_a_file_that_is_whole()
	{
		using ExportFolder folder = new();
		FakeExporter source = new(ExportColumns.Of("n"), ["1"], ["2"], ["3"], ["4"], ["5"]);
		ExportRequest request = new(folder.File("out.csv")) { Limits = new ExportLimits { MaxRows = 3 } };

		ExportResult result = await TableAsync(source, request);

		Assert.AreEqual(ExportOutcome.StoppedAtRowLimit, result.Outcome);
		Assert.AreEqual(3, result.Rows);
		Assert.IsTrue(result.HasFile);
		Assert.AreEqual("n\r\n1\r\n2\r\n3\r\n", ExportedFile.Text(request.Path));
		Assert.AreEqual(4, source.LastCursor!.RowsRead, "the fourth row was found, which is how it is known that there are more, and was not written");
	}

	[TestMethod]
	public async Task Exactly_as_many_rows_as_the_limit_is_a_complete_export_and_one_more_is_not()
	{
		using ExportFolder folder = new();
		ExportLimits limits = new() { MaxRows = 3 };

		FakeExporter exact = new(ExportColumns.Of("n"), ["1"], ["2"], ["3"]);
		FakeExporter more = new(ExportColumns.Of("n"), ["1"], ["2"], ["3"], ["4"]);
		FakeExporter one = new(ExportColumns.Of("n"), ["1"]);

		ExportResult atTheLimit = await TableAsync(exact, new ExportRequest(folder.File("exact.csv")) { Limits = limits });
		ExportResult over = await TableAsync(more, new ExportRequest(folder.File("more.csv")) { Limits = limits });
		ExportResult single = await TableAsync(one, new ExportRequest(folder.File("one.csv")) { Limits = new ExportLimits { MaxRows = 1 } });
		ExportResult twoForOne = await TableAsync(new FakeExporter(ExportColumns.Of("n"), ["1"], ["2"]), new ExportRequest(folder.File("two.csv")) { Limits = new ExportLimits { MaxRows = 1 } });

		Assert.AreEqual(ExportOutcome.Completed, atTheLimit.Outcome);
		Assert.AreEqual(3, atTheLimit.Rows);
		Assert.AreEqual(ExportOutcome.StoppedAtRowLimit, over.Outcome);
		Assert.AreEqual(3, over.Rows);
		Assert.AreEqual(ExportOutcome.Completed, single.Outcome);
		Assert.AreEqual(ExportOutcome.StoppedAtRowLimit, twoForOne.Outcome);
		Assert.AreEqual("n\r\n1\r\n", ExportedFile.Text(folder.File("two.csv")));
	}

	[TestMethod]
	public async Task A_size_that_is_reached_ends_the_export_after_the_row_that_reached_it_when_more_follow()
	{
		using ExportFolder folder = new();

		// The header is 3 bytes, a row is 12.
		object?[][] rows = [["xxxxxxxxxx"], ["xxxxxxxxxx"], ["xxxxxxxxxx"]];

		(long MaxBytes, ExportOutcome Outcome, long Rows)[] cases =
		[
			(3, ExportOutcome.StoppedAtByteLimit, 0),
			(4, ExportOutcome.StoppedAtByteLimit, 1),
			(14, ExportOutcome.StoppedAtByteLimit, 1),
			(15, ExportOutcome.StoppedAtByteLimit, 1),
			(16, ExportOutcome.StoppedAtByteLimit, 2),
			(27, ExportOutcome.StoppedAtByteLimit, 2),
			(28, ExportOutcome.Completed, 3),
			(1_000_000, ExportOutcome.Completed, 3),
		];

		foreach ((long maxBytes, ExportOutcome outcome, long expectedRows) in cases)
		{
			ExportRequest request = new(folder.File($"bytes-{maxBytes}.csv")) { Limits = new ExportLimits { MaxBytes = maxBytes } };
			ExportResult result = await TableAsync(new FakeExporter(ExportColumns.Of("a"), rows), request);

			Assert.AreEqual(outcome, result.Outcome, $"at {maxBytes} bytes");
			Assert.AreEqual(expectedRows, result.Rows, $"at {maxBytes} bytes");
			Assert.AreEqual(3 + (12 * expectedRows), new FileInfo(request.Path).Length, $"at {maxBytes} bytes: the file ends with a row that is whole, and can be a row longer than the limit");
			Assert.AreEqual(new FileInfo(request.Path).Length, result.Bytes);
		}
	}

	[TestMethod]
	public async Task A_size_that_is_reached_by_the_last_row_is_a_complete_export()
	{
		using ExportFolder folder = new();
		FakeExporter source = new(ExportColumns.Of("a"), ["xxxxxxxxxx"]);
		ExportRequest request = new(folder.File("out.csv")) { Limits = new ExportLimits { MaxBytes = 15 } };

		ExportResult result = await TableAsync(source, request);

		Assert.AreEqual(ExportOutcome.Completed, result.Outcome, "nothing follows, so nothing was left out");
		Assert.AreEqual(15, result.Bytes);
	}

	[TestMethod]
	public async Task When_both_limits_are_there_the_one_that_is_reached_first_ends_the_export()
	{
		using ExportFolder folder = new();
		object?[][] rows = [["xxxxxxxxxx"], ["xxxxxxxxxx"], ["xxxxxxxxxx"], ["xxxxxxxxxx"]];

		ExportResult byRows = await TableAsync(new FakeExporter(ExportColumns.Of("a"), rows), new ExportRequest(folder.File("rows.csv")) { Limits = new ExportLimits { MaxRows = 2, MaxBytes = 1_000_000 } });
		ExportResult byBytes = await TableAsync(new FakeExporter(ExportColumns.Of("a"), rows), new ExportRequest(folder.File("bytes.csv")) { Limits = new ExportLimits { MaxRows = 3, MaxBytes = 4 } });

		Assert.AreEqual(ExportOutcome.StoppedAtRowLimit, byRows.Outcome);
		Assert.AreEqual(2, byRows.Rows);
		Assert.AreEqual(ExportOutcome.StoppedAtByteLimit, byBytes.Outcome);
		Assert.AreEqual(1, byBytes.Rows);
	}

	[TestMethod]
	public async Task A_result_without_columns_gives_no_file_and_says_so()
	{
		using ExportFolder folder = new();
		FakeExporter source = new([]);

		ExportResult result = await StatementAsync(source, "set search_path = public", new ExportRequest(folder.File("out.csv")));

		Assert.AreEqual(ExportOutcome.Failed, result.Outcome);
		Assert.AreEqual(ExportFailureKind.NoColumns, result.Failure!.Kind);
		Assert.IsFalse(result.HasFile);
		Assert.IsEmpty(folder.Names(), "no file, and no part of one");
	}

	[TestMethod]
	public async Task A_source_that_hands_out_nothing_is_the_same_as_a_result_without_columns()
	{
		using ExportFolder folder = new();
		FakeExporter source = new(ExportColumns.Of("a"), ["1"]) { CallConsumer = false };

		ExportResult result = await StatementAsync(source, "select 1", new ExportRequest(folder.File("out.csv")));

		Assert.AreEqual(ExportFailureKind.NoColumns, result.Failure!.Kind);
		Assert.IsEmpty(folder.Names());
	}

	[TestMethod]
	public async Task A_table_that_is_not_there_gives_no_file_and_says_so()
	{
		using ExportFolder folder = new();
		FakeExporter source = new(ExportColumns.Of("a"), ["1"]) { TableExists = false };

		ExportResult result = await TableAsync(source, new ExportRequest(folder.File("out.csv")));

		Assert.AreEqual(ExportOutcome.Failed, result.Outcome);
		Assert.AreEqual(ExportFailureKind.TableMissing, result.Failure!.Kind);
		Assert.IsEmpty(folder.Names());
		Assert.IsNull(source.LastCursor, "no rows were asked for");
	}

	[TestMethod]
	public async Task A_failure_of_the_server_in_the_middle_gives_no_file_says_what_the_server_said_and_counts_what_was_written()
	{
		using ExportFolder folder = new();
		FakeExporter source = new(ExportColumns.Of("a"), ["1"], ["2"], ["3"], ["4"]);

		source.BeforeRow = (index, _) => index is 2 ? throw new PostgreSqlException(PostgreSqlFailureReason.ServerError, "division by zero", "22012") : Task.CompletedTask;

		ExportResult result = await TableAsync(source, new ExportRequest(folder.File("out.csv")));

		Assert.AreEqual(ExportOutcome.Failed, result.Outcome);
		Assert.AreEqual(ExportFailureKind.SourceFailed, result.Failure!.Kind);
		Assert.AreEqual("The database rejected the request", result.Failure.Title);
		Assert.AreEqual("division by zero (SQLSTATE 22012) Nothing was kept.", result.Failure.Message);
		Assert.AreEqual(2, result.Rows, "the rows that were written before it failed");
		Assert.AreEqual("a\r\n1\r\n2\r\n".Length, result.Bytes, "and their bytes, none of which is kept");
		Assert.IsFalse(result.HasFile);
		Assert.IsEmpty(folder.Names());
	}

	[TestMethod]
	public async Task A_failure_in_the_middle_leaves_the_file_that_was_to_be_replaced_as_it_was()
	{
		using ExportFolder folder = new();
		string target = folder.File("out.csv");

		await File.WriteAllTextAsync(target, "the file of last week", Token);

		FakeExporter source = new(ExportColumns.Of("a"), ["1"], ["2"], ["3"]);

		source.BeforeRow = (index, _) => index is 2 ? throw new PostgreSqlException(PostgreSqlFailureReason.ConnectionFailed, "gone") : Task.CompletedTask;

		ExportResult result = await TableAsync(source, new ExportRequest(target) { Overwrite = true });

		Assert.AreEqual(ExportOutcome.Failed, result.Outcome);
		Assert.AreEqual("the file of last week", await File.ReadAllTextAsync(target, Token));
		CollectionAssert.AreEqual(new[] { "out.csv" }, folder.Names());
	}

	[TestMethod]
	public async Task An_export_that_is_asked_to_replace_a_file_replaces_it_whole_when_it_is_done()
	{
		using ExportFolder folder = new();
		string target = folder.File("out.csv");

		await File.WriteAllTextAsync(target, "the file of last week, which is longer than the new one will be", Token);

		ExportResult result = await TableAsync(new FakeExporter(ExportColumns.Of("a"), ["1"]), new ExportRequest(target) { Overwrite = true });

		Assert.AreEqual(ExportOutcome.Completed, result.Outcome);
		Assert.AreEqual("a\r\n1\r\n", await File.ReadAllTextAsync(target, Token));
		CollectionAssert.AreEqual(new[] { "out.csv" }, folder.Names());
	}

	[TestMethod]
	public async Task A_file_is_there_only_after_the_export_is_done_and_a_part_of_it_only_while_it_runs()
	{
		using ExportFolder folder = new();
		string target = folder.File("out.csv");
		FakeExporter source = new(ExportColumns.Of("a"), ["1"], ["2"], ["3"]);
		List<string> seen = [];

		source.BeforeRow = (index, _) =>
		{
			seen.Add($"{index}: target {(File.Exists(target) ? "there" : "absent")}, {folder.Parts().Length} part(s)");

			return Task.CompletedTask;
		};

		_ = await TableAsync(source, new ExportRequest(target));

		CollectionAssert.AreEqual(
			new[] { "0: target absent, 1 part(s)", "1: target absent, 1 part(s)", "2: target absent, 1 part(s)", "3: target absent, 1 part(s)" },
			seen);
		Assert.IsEmpty(folder.Parts());
		Assert.IsTrue(File.Exists(target));
	}

	[TestMethod]
	public async Task A_failure_before_the_first_row_gives_no_file()
	{
		using ExportFolder folder = new();
		FakeExporter source = new(ExportColumns.Of("a"), ["1"]);

		source.BeforeServing = _ => throw new PostgreSqlException(PostgreSqlFailureReason.ConnectionFailed, "refused");

		ExportResult result = await StatementAsync(source, "select 1", new ExportRequest(folder.File("out.csv")));

		Assert.AreEqual("The database cannot be reached", result.Failure!.Title);
		Assert.AreEqual(0, result.Rows);
		Assert.AreEqual(0, result.Bytes);
		Assert.IsEmpty(folder.Names());
	}

	[TestMethod]
	public async Task A_failure_while_the_source_is_closed_after_the_last_row_gives_no_file()
	{
		using ExportFolder folder = new();
		FakeExporter source = new(ExportColumns.Of("a"), ["1"], ["2"]);

		source.AfterServing = _ => throw new PostgreSqlException(PostgreSqlFailureReason.ConnectionFailed, "gone while closing");

		ExportResult result = await TableAsync(source, new ExportRequest(folder.File("out.csv")));

		Assert.AreEqual(ExportOutcome.Failed, result.Outcome);
		Assert.AreEqual(2, result.Rows);
		Assert.IsEmpty(folder.Names(), "a file that looks whole is not made while the stream can still fail");
	}

	[TestMethod]
	[DataRow(PostgreSqlFailureReason.Timeout, "The server did not answer in time")]
	[DataRow(PostgreSqlFailureReason.AuthenticationFailed, "The server refused the login")]
	[DataRow(PostgreSqlFailureReason.TlsVerificationFailed, "The server could not prove who it is")]
	[DataRow(PostgreSqlFailureReason.ConnectionFailed, "The database cannot be reached")]
	[DataRow(PostgreSqlFailureReason.ConnectionLost, "The rows could not be exported")]
	[DataRow(PostgreSqlFailureReason.ServerError, "The database rejected the request")]
	public async Task Every_failure_of_the_library_is_told_in_the_words_of_the_description_of_an_export(PostgreSqlFailureReason reason, string title)
	{
		using ExportFolder folder = new();
		FakeExporter source = new(ExportColumns.Of("a"), ["1"]);

		source.BeforeServing = _ => throw new PostgreSqlException(reason, "synthetic detail", "XX000");

		ExportResult result = await TableAsync(source, new ExportRequest(folder.File("out.csv")));

		Assert.AreEqual(ExportFailureKind.SourceFailed, result.Failure!.Kind);
		Assert.AreEqual(title, result.Failure.Title);
		Assert.EndsWith("Nothing was kept.", result.Failure.Message, StringComparison.Ordinal);
		Assert.IsEmpty(folder.Names());
	}

	[TestMethod]
	public async Task A_cancellation_in_the_middle_gives_no_file_says_nothing_of_failure_and_leaves_the_old_file_as_it_was()
	{
		using ExportFolder folder = new();
		string target = folder.File("out.csv");
		using CancellationTokenSource stop = new();

		await File.WriteAllTextAsync(target, "the old file", Token);

		FakeExporter source = new(ExportColumns.Of("a"), ["1"], ["2"], ["3"], ["4"], ["5"]);

		source.BeforeRow = (index, _) =>
		{
			if (index is 3)
				stop.Cancel();

			return Task.CompletedTask;
		};

		ExportResult result = await TableAsync(source, new ExportRequest(target) { Overwrite = true }, token: stop.Token);

		Assert.AreEqual(ExportOutcome.Canceled, result.Outcome);
		Assert.IsNull(result.Failure, "a person who stopped it does not need to be told that it failed");
		Assert.IsFalse(result.HasFile);
		Assert.AreEqual(3, result.Rows);
		Assert.AreEqual("the old file", await File.ReadAllTextAsync(target, Token));
		CollectionAssert.AreEqual(new[] { "out.csv" }, folder.Names());
		Assert.AreEqual(4, source.LastCursor!.RowsRead, "the fourth row was found, and the writing of it was what the cancellation stopped");
	}

	[TestMethod]
	public async Task A_token_that_was_canceled_before_the_start_gives_a_canceled_export_and_no_file()
	{
		using ExportFolder folder = new();
		using CancellationTokenSource stop = new();

		await stop.CancelAsync();

		ExportResult result = await TableAsync(new FakeExporter(ExportColumns.Of("a"), ["1"]), new ExportRequest(folder.File("out.csv")), token: stop.Token);

		Assert.AreEqual(ExportOutcome.Canceled, result.Outcome);
		Assert.AreEqual(0, result.Rows);
		Assert.IsEmpty(folder.Names());
	}

	[TestMethod]
	public async Task A_cancellation_while_the_source_is_slow_to_answer_is_a_cancellation_and_not_a_failure()
	{
		using ExportFolder folder = new();
		using CancellationTokenSource stop = new();
		FakeExporter source = new(ExportColumns.Of("a"), ["1"]);

		source.BeforeServing = async token =>
		{
			await stop.CancelAsync();
			await Task.Delay(Timeout.Infinite, token);
		};

		ExportResult result = await TableAsync(source, new ExportRequest(folder.File("out.csv")), token: stop.Token);

		Assert.AreEqual(ExportOutcome.Canceled, result.Outcome);
		Assert.IsEmpty(folder.Names());
	}

	[TestMethod]
	public async Task An_exception_of_the_cancellation_that_nobody_asked_for_is_a_failure_that_was_not_foreseen()
	{
		using ExportFolder folder = new();
		FakeExporter source = new(ExportColumns.Of("a"), ["1"]);

		source.BeforeServing = _ => throw new OperationCanceledException("a timeout of the program's own");

		ExportResult result = await TableAsync(source, new ExportRequest(folder.File("out.csv")));

		Assert.AreEqual(ExportOutcome.Failed, result.Outcome);
		Assert.AreEqual(ExportFailureKind.Unexpected, result.Failure!.Kind);
		Assert.IsEmpty(folder.Names());
	}

	[TestMethod]
	public async Task An_error_of_the_file_system_while_writing_is_told_by_what_it_is_and_gives_no_file_and_the_log_has_its_type_and_number_and_not_its_words()
	{
		(Exception Failure, ExportFailureKind Expected)[] cases =
		[
			(new IOException("No space left on /secret/place", 28), ExportFailureKind.DiskFull),
			(new IOException("There is not enough space on the disk. : '/secret/place'", unchecked((int)0x80070070)), ExportFailureKind.DiskFull),
			(new IOException("The process cannot access '/secret/place'", unchecked((int)0x80070020)), ExportFailureKind.FileLocked),
			(new UnauthorizedAccessException("Access to '/secret/place' is denied"), ExportFailureKind.AccessDenied),
			(new IOException("Some other trouble with /secret/place"), ExportFailureKind.FileError),
			(new DirectoryNotFoundException("Could not find a part of '/secret/place'"), ExportFailureKind.FolderMissing),
		];

		foreach ((Exception failure, ExportFailureKind expected) in cases)
		{
			using ExportFolder folder = new();
			FakeExporter source = new(ExportColumns.Of("a"), ["1"], ["2"]);
			CapturingLogger log = new();

			source.BeforeRow = (index, _) => index is 1 ? throw failure : Task.CompletedTask;

			ExportResult result = await TableAsync(source, new ExportRequest(folder.File("out.csv")), log);

			Assert.AreEqual(ExportOutcome.Failed, result.Outcome, failure.Message);
			Assert.AreEqual(expected, result.Failure!.Kind, failure.Message);
			Assert.AreEqual(1, result.Rows);
			Assert.IsEmpty(folder.Names(), failure.Message);
			Assert.DoesNotContain("secret", log.AllText, StringComparison.Ordinal, "what the runtime said names a path, and is not logged");
			Assert.DoesNotContain("secret", result.Failure.Message, StringComparison.Ordinal);
			Assert.Contains(failure.GetType().FullName!, log.AllText, StringComparison.Ordinal, "the type is");
			Assert.Contains($"error number {failure.HResult}", log.AllText, StringComparison.Ordinal, "and so is the number");
		}
	}

	[TestMethod]
	public async Task A_path_that_cannot_be_used_is_found_before_the_source_is_asked_for_anything()
	{
		using ExportFolder folder = new();
		string existing = folder.File("exists.csv");
		string asFolder = folder.File("a-folder.csv");

		await File.WriteAllTextAsync(existing, "keep", Token);
		_ = Directory.CreateDirectory(asFolder);

		(string Path, bool Overwrite, ExportFailureKind Expected)[] cases =
		[
			("relative.csv", false, ExportFailureKind.InvalidPath),
			(folder.File("missing/out.csv"), false, ExportFailureKind.FolderMissing),
			(asFolder, true, ExportFailureKind.TargetIsFolder),
			(existing, false, ExportFailureKind.TargetExists),
		];

		foreach ((string path, bool overwrite, ExportFailureKind expected) in cases)
		{
			FakeExporter source = new(ExportColumns.Of("a"), ["1"]);

			ExportResult result = await TableAsync(source, new ExportRequest(path) { Overwrite = overwrite });

			Assert.AreEqual(ExportOutcome.Failed, result.Outcome, path);
			Assert.AreEqual(expected, result.Failure!.Kind, path);
			Assert.IsEmpty(source.Calls, $"{path}: the server is not asked for rows that have nowhere to go");
		}

		Assert.AreEqual("keep", await File.ReadAllTextAsync(existing, Token));
		CollectionAssert.AreEquivalent(new[] { "a-folder.csv", "exists.csv" }, folder.Names());
	}

	[TestMethod]
	public async Task A_text_that_is_not_one_statement_is_told_as_that_and_any_other_mistake_of_an_argument_is_not()
	{
		using ExportFolder folder = new();
		FakeExporter refused = new(ExportColumns.Of("a"), ["1"]);
		FakeExporter mistaken = new(ExportColumns.Of("a"), ["1"]);

		refused.BeforeServing = _ => throw new ArgumentException("The text holds two statements.", "sql");
		mistaken.BeforeServing = _ => throw new ArgumentException("Something else.", "other");

		ExportResult first = await StatementAsync(refused, "select 1; select 2", new ExportRequest(folder.File("a.csv")));
		ExportResult second = await StatementAsync(mistaken, "select 1", new ExportRequest(folder.File("b.csv")));

		Assert.AreEqual(ExportFailureKind.InvalidStatement, first.Failure!.Kind);
		Assert.AreEqual(ExportFailureKind.Unexpected, second.Failure!.Kind);
		Assert.IsEmpty(folder.Names());
	}

	[TestMethod]
	public async Task Something_that_was_not_foreseen_is_told_in_general_terms_and_logged_by_its_type_alone()
	{
		using ExportFolder folder = new();
		FakeExporter source = new(ExportColumns.Of("a"), ["1"]);
		CapturingLogger log = new();

		source.BeforeServing = _ => throw new InvalidOperationException("secret detail of the program at /home/someone/file.csv");

		ExportResult result = await TableAsync(source, new ExportRequest(folder.File("out.csv")), log);

		Assert.AreEqual(ExportFailureKind.Unexpected, result.Failure!.Kind);
		Assert.AreEqual("The export failed", result.Failure.Title);
		Assert.DoesNotContain("secret", result.Failure.Message, StringComparison.Ordinal);
		Assert.DoesNotContain("secret", log.AllText, StringComparison.Ordinal);
		Assert.Contains("System.InvalidOperationException", log.AllText, StringComparison.Ordinal);
		Assert.IsEmpty(folder.Names());
		Assert.IsTrue(log.Entries.Any(static entry => entry is { Level: LogLevel.Error, EventId: 525 }));
	}

	[TestMethod]
	public async Task The_log_says_how_an_export_ended_and_never_a_path_a_name_a_statement_or_a_value()
	{
		using ExportFolder folder = new();
		FakeExporter source = new([ExportColumns.Text("secret_column")], ["secret-value"], ["=secret-formula"]);
		CapturingLogger log = new();
		ExportSource table = new(ExportSourceKind.Table, "secret_schema", "secret_table");

		ExportResult result = await ExportJob.RunAsync(source, table, null, new ExportRequest(folder.File("secret-file.csv")), null, log, Token);

		Assert.AreEqual(ExportOutcome.Completed, result.Outcome);
		Assert.IsGreaterThan(TimeSpan.Zero, result.Elapsed, "the result says how long the export took");

		foreach (string word in new[] { "secret", folder.Path })
			Assert.DoesNotContain(word, log.AllText, StringComparison.Ordinal);

		(LogLevel level, int eventId, string text) = log.Entries.Single();

		Assert.AreEqual(LogLevel.Information, level);
		Assert.AreEqual(522, eventId);
		Assert.MatchesRegex($@"^An export of a Table ended: Completed, 2 row\(s\), {result.Bytes} byte\(s\), 1 value\(s\) guarded, \d+ ms\.$", text);
	}

	[TestMethod]
	public async Task A_failure_is_logged_by_its_kind_and_nothing_else()
	{
		using ExportFolder folder = new();
		FakeExporter source = new(ExportColumns.Of("a"), ["1"]);
		CapturingLogger log = new();

		source.BeforeServing = _ => throw new PostgreSqlException(PostgreSqlFailureReason.ServerError, "permission denied for table secret_table", "42501");

		ExportResult result = await TableAsync(source, new ExportRequest(folder.File("out.csv")), log);

		Assert.IsGreaterThan(TimeSpan.Zero, result.Elapsed, "a result that is a failure says how long it took too");
		Assert.DoesNotContain("secret_table", log.AllText, StringComparison.Ordinal);
		Assert.DoesNotContain("42501", log.AllText, StringComparison.Ordinal);
		Assert.IsTrue(log.Entries.Any(static entry => entry is { Level: LogLevel.Warning, EventId: 523 } && entry.Text == "An export of a Table failed: SourceFailed."));
		Assert.IsTrue(log.Entries.Any(static entry => entry is { Level: LogLevel.Information, EventId: 522 } && entry.Text.Contains("Failed, 0 row(s)", StringComparison.Ordinal)));
	}

	[TestMethod]
	public async Task A_failure_that_the_code_found_is_logged_by_its_kind_alone_and_one_that_the_file_system_reported_by_its_type_and_number()
	{
		using ExportFolder folder = new();
		string existing = folder.File("exists.csv");

		await File.WriteAllTextAsync(existing, "keep", Token);

		// Found by the code before anything was read: the file system said nothing, so nothing is logged as if it had.
		CapturingLogger found = new();
		ExportResult refused = await TableAsync(new FakeExporter(ExportColumns.Of("a"), ["1"]), new ExportRequest(existing), found);

		Assert.AreEqual(ExportFailureKind.TargetExists, refused.Failure!.Kind);
		Assert.IsTrue(found.Entries.Any(static entry => entry is { Level: LogLevel.Warning, EventId: 523 } && entry.Text == "An export of a Table failed: TargetExists."));
		Assert.IsFalse(found.Entries.Any(static entry => entry.EventId is 524), "no word of the file system is logged when there was none");

		// Reported by the file system when the finished file is put in place: the exception that it threw, and not the one that this library made of it.
		CapturingLogger reported = new();
		string tooLong = folder.File(new string('n', 300) + ".csv");
		ExportResult failed = await TableAsync(new FakeExporter(ExportColumns.Of("a"), ["1"]), new ExportRequest(tooLong), reported);

		Assert.AreEqual(ExportFailureKind.InvalidPath, failed.Failure!.Kind);
		Assert.IsTrue(reported.Entries.Any(static entry => entry is { Level: LogLevel.Warning, EventId: 523 } && entry.Text == "An export of a Table failed: InvalidPath."));

		(LogLevel level, _, string text) = reported.Entries.Single(static entry => entry.EventId is 524);

		Assert.AreEqual(LogLevel.Warning, level);
		// The exception that names a name that is too long depends on the system: PathTooLongException on Unix, an IOException (ERROR_INVALID_NAME) on Windows.
		Assert.MatchesRegex(@"^The file system failed an export with System\.IO\.(PathTooLongException|IOException), error number -?\d+\.$", text);
		Assert.DoesNotContain("nnnn", reported.AllText, StringComparison.Ordinal, "the name of the file is not logged");
		Assert.DoesNotContain(folder.Path, reported.AllText, StringComparison.Ordinal);
		CollectionAssert.AreEqual(new[] { "exists.csv" }, folder.Names(), "nothing was left behind");
	}

	[TestMethod]
	public async Task Progress_is_reported_at_most_every_quarter_of_a_second_and_never_goes_back()
	{
		using ExportFolder folder = new();
		FakeExporter source = new() { Columns = ExportColumns.Of("a") };
		List<(long Rows, long Bytes)> reports = [];

		source.Generate = (30, index => [$"row {index}"]);
		source.BeforeRow = async (_, token) => await Task.Delay(40, token);

		ExportResult result = await TableAsync(source, new ExportRequest(folder.File("out.csv")), progress: (rows, bytes) => reports.Add((rows, bytes)));

		Assert.AreEqual(30, result.Rows);
		Assert.IsGreaterThanOrEqualTo(2, reports.Count, "an export of more than a second reports more than once");
		Assert.IsLessThanOrEqualTo(8, reports.Count, "and not for every row");
		Assert.IsTrue(reports.Zip(reports.Skip(1)).All(static pair => pair.Second.Rows > pair.First.Rows && pair.Second.Bytes > pair.First.Bytes), "what was written only grows");
		Assert.IsLessThanOrEqualTo(result.Bytes, reports[^1].Bytes);
		Assert.IsLessThanOrEqualTo(result.Rows, reports[^1].Rows);
	}

	[TestMethod]
	public async Task An_export_that_is_over_in_less_than_a_quarter_of_a_second_does_not_report_at_all_and_a_missing_listener_is_fine()
	{
		using ExportFolder folder = new();
		FakeExporter source = new(ExportColumns.Of("a"), ["1"], ["2"], ["3"]);
		List<(long Rows, long Bytes)> reports = [];

		_ = await TableAsync(source, new ExportRequest(folder.File("a.csv")), progress: (rows, bytes) => reports.Add((rows, bytes)));
		ExportResult withoutListener = await TableAsync(source, new ExportRequest(folder.File("b.csv")));

		Assert.IsEmpty(reports);
		Assert.AreEqual(ExportOutcome.Completed, withoutListener.Outcome);
	}

	[TestMethod]
	public async Task A_hundred_thousand_rows_are_written_in_order_and_whole()
	{
		using ExportFolder folder = new();
		FakeExporter source = new() { Columns = [ExportColumns.Integer("id"), ExportColumns.Text("name"), ExportColumns.Text("note")] };

		source.Generate = (100_000, index => [index.ToString(CultureInfo.InvariantCulture), $"name {index}", index % 3 is 0 ? null : $"note, \"{index}\""]);

		ExportRequest request = new(folder.File("out.csv"));
		ExportResult result = await TableAsync(source, request);

		StringBuilder expected = new("id,name,note\r\n");

		for (int index = 0; index < 100_000; index++)
			_ = expected.Append(CultureInfo.InvariantCulture, $"{index},name {index},{(index % 3 is 0 ? string.Empty : $"\"note, \"\"{index}\"\"\"")}\r\n");

		Assert.AreEqual(100_000, result.Rows);
		Assert.AreEqual(expected.ToString(), ExportedFile.Text(request.Path));
	}

	[TestMethod]
	public async Task A_request_that_is_not_valid_is_a_mistake_of_the_caller_and_is_not_a_result()
	{
		using ExportFolder folder = new();
		FakeExporter source = new(ExportColumns.Of("a"), ["1"]);
		ILogger log = new CapturingLogger();

		_ = await Assert.ThrowsExactlyAsync<ArgumentException>(() => ExportJob.RunAsync(source, s_table, null, new ExportRequest("  "), null, log, Token));
		_ = await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => ExportJob.RunAsync(source, s_table, null, new ExportRequest(folder.File("a.csv")) { Limits = new ExportLimits { MaxRows = 0 } }, null, log, Token));
		_ = await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => ExportJob.RunAsync(source, s_table, null, new ExportRequest(folder.File("a.csv")) { CommandTimeout = TimeSpan.FromMilliseconds(5) }, null, log, Token));
		_ = await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => ExportJob.RunAsync(null!, s_table, null, new ExportRequest(folder.File("a.csv")), null, log, Token));
		_ = await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => ExportJob.RunAsync(source, null!, null, new ExportRequest(folder.File("a.csv")), null, log, Token));
		_ = await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => ExportJob.RunAsync(source, s_table, null, null!, null, log, Token));
		_ = await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => ExportJob.RunAsync(source, s_table, null, new ExportRequest(folder.File("a.csv")), null, null!, Token));

		Assert.IsEmpty(source.Calls);
		Assert.IsEmpty(folder.Names());
	}

	private Task<ExportResult> TableAsync(FakeExporter source, ExportRequest request, CapturingLogger? log = null, Action<long, long>? progress = null, CancellationToken token = default)
		=> ExportJob.RunAsync(source, s_table, null, request, progress, log ?? new CapturingLogger(), token == default ? Token : token);

	private Task<ExportResult> StatementAsync(FakeExporter source, string sql, ExportRequest request, CapturingLogger? log = null, CancellationToken token = default)
		=> ExportJob.RunAsync(source, new ExportSource(ExportSourceKind.Statement), sql, request, null, log ?? new CapturingLogger(), token == default ? Token : token);
}
