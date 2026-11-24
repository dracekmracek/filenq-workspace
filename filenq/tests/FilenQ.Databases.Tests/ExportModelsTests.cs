// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Databases.Export;
using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases.Tests;

/// <summary>What the models of an export say before anything runs: the defaults that a person gets, and the bounds that a request must keep.</summary>
[TestClass]
public sealed class ExportModelsTests
{
	[TestMethod]
	public void A_format_is_a_careful_one_unless_it_is_told_otherwise()
	{
		CsvFormat format = new();

		Assert.AreEqual(CsvDelimiter.Comma, format.Delimiter);
		Assert.AreEqual(CsvLineEnding.CrLf, format.LineEnding);
		Assert.IsTrue(format.IncludeHeader);
		Assert.IsTrue(format.GuardFormulas, "a file that holds what other people typed does not run what they typed when it is opened");
		Assert.IsFalse(format.ByteOrderMark, "the mark is for a program that needs it, not for every tool that reads the file");
	}

	[TestMethod]
	public void The_delimiter_and_the_line_end_of_a_format_are_the_characters_that_they_name()
	{
		Assert.AreEqual(',', new CsvFormat { Delimiter = CsvDelimiter.Comma }.DelimiterCharacter);
		Assert.AreEqual(';', new CsvFormat { Delimiter = CsvDelimiter.Semicolon }.DelimiterCharacter);
		Assert.AreEqual('\t', new CsvFormat { Delimiter = CsvDelimiter.Tab }.DelimiterCharacter);
		Assert.AreEqual("\r\n", new CsvFormat { LineEnding = CsvLineEnding.CrLf }.LineEndingText);
		Assert.AreEqual("\n", new CsvFormat { LineEnding = CsvLineEnding.Lf }.LineEndingText);
	}

	[TestMethod]
	public void The_limits_of_an_export_are_far_above_what_a_person_exports_on_purpose_and_finite()
	{
		ExportLimits limits = new();

		Assert.AreEqual(100_000_000L, limits.MaxRows);
		Assert.AreEqual(64L * 1024 * 1024 * 1024, limits.MaxBytes);
	}

	[TestMethod]
	[DataRow(1L, 1L)]
	[DataRow(10_000_000_000L, 1_099_511_627_776L, DisplayName = "ten thousand million rows and one tebibyte")]
	[DataRow(1_000L, 4_096L)]
	public void Limits_within_the_bounds_are_accepted(long rows, long bytes)
		=> new ExportLimits { MaxRows = rows, MaxBytes = bytes }.Validate();

	[TestMethod]
	[DataRow(0L, 1L, "MaxRows")]
	[DataRow(-1L, 1L, "MaxRows")]
	[DataRow(10_000_000_001L, 1L, "MaxRows")]
	[DataRow(1L, 0L, "MaxBytes")]
	[DataRow(1L, -1L, "MaxBytes")]
	[DataRow(1L, 1_099_511_627_777L, "MaxBytes")]
	public void Limits_outside_the_bounds_are_refused_by_name(long rows, long bytes, string parameter)
	{
		ArgumentOutOfRangeException refused = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new ExportLimits { MaxRows = rows, MaxBytes = bytes }.Validate());

		Assert.AreEqual(parameter, refused.ParamName);
	}

	[TestMethod]
	public void A_request_asks_for_what_a_careful_person_would_a_new_file_with_a_header_and_the_default_limits()
	{
		ExportRequest request = new(@"C:\exports\out.csv");

		Assert.AreEqual(@"C:\exports\out.csv", request.Path);
		Assert.IsFalse(request.Overwrite, "an existing file is replaced only when the person says so");
		Assert.AreEqual(new CsvFormat(), request.Format);
		Assert.AreEqual(new ExportLimits(), request.Limits);
		Assert.IsNull(request.CommandTimeout);
		Assert.IsNull(request.StreamOptions, "the library's own default of five minutes applies");
	}

	[TestMethod]
	public void A_command_timeout_of_a_request_is_what_the_stream_waits()
	{
		ExportRequest request = new("/x/out.csv") { CommandTimeout = TimeSpan.FromMinutes(20) };

		Assert.AreEqual(TimeSpan.FromMinutes(20), request.StreamOptions!.CommandTimeout);
		Assert.AreEqual(TimeSpan.FromSeconds(1), ExportRequest.ShortestCommandTimeout);
		Assert.AreEqual(TimeSpan.FromHours(1), ExportRequest.LongestCommandTimeout);
	}

	[TestMethod]
	public void A_request_that_keeps_its_bounds_is_valid()
	{
		new ExportRequest("/x/out.csv").Validate();
		new ExportRequest("/x/out.csv") { CommandTimeout = ExportRequest.ShortestCommandTimeout }.Validate();
		new ExportRequest("/x/out.csv") { CommandTimeout = ExportRequest.LongestCommandTimeout }.Validate();
		new ExportRequest("/x/out.csv") { Limits = new ExportLimits { MaxRows = 1, MaxBytes = 1 } }.Validate();
	}

	[TestMethod]
	[DataRow("")]
	[DataRow("   ")]
	[DataRow("\t")]
	public void A_request_without_a_path_is_refused(string path)
	{
		_ = Assert.ThrowsExactly<ArgumentException>(() => new ExportRequest(path).Validate());
	}

	[TestMethod]
	public void A_request_with_nothing_in_it_is_refused()
	{
		_ = Assert.ThrowsExactly<ArgumentNullException>(() => new ExportRequest(null!).Validate());
		_ = Assert.ThrowsExactly<ArgumentNullException>(() => new ExportRequest("/x/out.csv") { Format = null! }.Validate());
		_ = Assert.ThrowsExactly<ArgumentNullException>(() => new ExportRequest("/x/out.csv") { Limits = null! }.Validate());
	}

	[TestMethod]
	public void A_request_with_limits_outside_the_bounds_or_a_timeout_outside_them_is_refused()
	{
		_ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new ExportRequest("/x/out.csv") { Limits = new ExportLimits { MaxRows = 0 } }.Validate());
		_ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new ExportRequest("/x/out.csv") { Limits = new ExportLimits { MaxBytes = 0 } }.Validate());

		ArgumentOutOfRangeException tooShort = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new ExportRequest("/x/out.csv") { CommandTimeout = TimeSpan.FromMilliseconds(999) }.Validate());
		ArgumentOutOfRangeException tooLong = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new ExportRequest("/x/out.csv") { CommandTimeout = TimeSpan.FromHours(1) + TimeSpan.FromMilliseconds(1) }.Validate());

		Assert.AreEqual("CommandTimeout", tooShort.ParamName);
		Assert.AreEqual("CommandTimeout", tooLong.ParamName);
		_ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new ExportRequest("/x/out.csv") { CommandTimeout = TimeSpan.Zero }.Validate());
		_ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new ExportRequest("/x/out.csv") { CommandTimeout = TimeSpan.FromSeconds(-5) }.Validate());
	}

	[TestMethod]
	[DataRow(ExportOutcome.Completed, true)]
	[DataRow(ExportOutcome.StoppedAtRowLimit, true)]
	[DataRow(ExportOutcome.StoppedAtByteLimit, true)]
	[DataRow(ExportOutcome.Canceled, false)]
	[DataRow(ExportOutcome.Failed, false)]
	[DataRow(ExportOutcome.Rejected, false)]
	public void A_file_was_kept_when_the_export_was_completed_or_stopped_at_a_limit_and_never_otherwise(ExportOutcome outcome, bool hasFile)
		=> Assert.AreEqual(hasFile, new ExportResult(outcome, 0, 0, 0, TimeSpan.Zero).HasFile);

	[TestMethod]
	public void An_exporter_that_has_done_nothing_is_idle_and_has_no_connection()
	{
		ExportSnapshot snapshot = new();

		Assert.AreEqual(ExportState.Idle, snapshot.State);
		Assert.IsFalse(snapshot.Attached);
		Assert.AreEqual(0, snapshot.Revision);
		Assert.IsNull(snapshot.Source);
		Assert.IsNull(snapshot.Path);
		Assert.IsNull(snapshot.Result);
		Assert.AreEqual(0, snapshot.Rows);
		Assert.AreEqual(0, snapshot.Bytes);
		Assert.AreEqual(TimeSpan.Zero, snapshot.Elapsed);
	}

	[TestMethod]
	public void The_source_of_an_export_is_a_table_by_name_or_a_statement_by_nothing()
	{
		ExportSource table = new(ExportSourceKind.Table, "public", "orders");
		ExportSource statement = new(ExportSourceKind.Statement);

		Assert.AreEqual("public", table.Schema);
		Assert.AreEqual("orders", table.Relation);
		Assert.IsNull(statement.Schema);
		Assert.IsNull(statement.Relation, "the text of a statement is the person's own and can be long; it is not kept in the state");
	}

	[TestMethod]
	public void The_stream_options_that_a_request_makes_have_the_timeout_and_nothing_else()
	{
		PostgreSqlStreamOptions options = new ExportRequest("/x/out.csv") { CommandTimeout = TimeSpan.FromSeconds(30) }.StreamOptions!;

		Assert.AreEqual(TimeSpan.FromSeconds(30), options.CommandTimeout);
		Assert.AreEqual(new PostgreSqlStreamOptions { CommandTimeout = TimeSpan.FromSeconds(30) }, options);
	}
}
