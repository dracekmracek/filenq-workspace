// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.Databases.Export;
using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases.Tests;

/// <summary>
/// What a CSV file holds for the values of a result: quoting, NULL and the empty text, delimiters and line ends, the byte order mark, the guard against formulas, values of any size and
/// text that is split between chunks. Every test reads the columns through a cursor that holds the driver's rules, so a writer that reads a column twice or backwards fails here.
/// </summary>
[TestClass]
public sealed class CsvWriterTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	public async Task A_file_has_the_names_of_the_columns_and_a_row_for_each_row_with_the_values_as_the_server_wrote_them()
	{
		Written file = await WriteAsync(ExportColumns.Of("id", "name"), [["1", "alice"], ["2", "bob"]]);

		Assert.AreEqual("id,name\r\n1,alice\r\n2,bob\r\n", file.Text);
		Assert.AreEqual(file.Text.Length, file.Bytes, "ASCII text is a byte for a character, and the count is the size of the file");
		Assert.AreEqual(0, file.Guarded);
	}

	[TestMethod]
	[DataRow("a,b", "\"a,b\"", DisplayName = "a comma")]
	[DataRow("say \"hi\"", "\"say \"\"hi\"\"\"", DisplayName = "quotes are doubled")]
	[DataRow("\"", "\"\"\"\"", DisplayName = "a quote alone")]
	[DataRow("line\nbreak", "\"line\nbreak\"", DisplayName = "a line feed")]
	[DataRow("line\rbreak", "\"line\rbreak\"", DisplayName = "a carriage return")]
	[DataRow("line\r\nbreak", "\"line\r\nbreak\"", DisplayName = "both")]
	[DataRow(" padded ", " padded ", DisplayName = "spaces are not a reason")]
	[DataRow("semi;colon", "semi;colon", DisplayName = "a semicolon in a comma file")]
	[DataRow("tab\there", "tab\there", DisplayName = "a tab in a comma file")]
	[DataRow("plain", "plain", DisplayName = "plain text")]
	[DataRow("it's", "it's", DisplayName = "an apostrophe")]
	public async Task A_value_is_in_quotes_only_when_it_holds_the_delimiter_a_quote_or_a_line_break(string value, string expected)
	{
		Written file = await WriteAsync(ExportColumns.Of("v", "w"), [[value, "x"]], new CsvFormat { IncludeHeader = false });

		Assert.AreEqual($"{expected},x\r\n", file.Text);
	}

	[TestMethod]
	public async Task NULL_is_nothing_between_two_delimiters_and_the_empty_text_is_two_quotes_so_that_the_two_can_be_told_apart()
	{
		Written file = await WriteAsync(ExportColumns.Of("a", "b", "c"), [[null, "", "x"], ["", null, null], [null, null, ""]], new CsvFormat { IncludeHeader = false });

		Assert.AreEqual(",\"\",x\r\n\"\",,\r\n,,\"\"\r\n", file.Text);
	}

	[TestMethod]
	public async Task A_row_of_one_column_is_never_an_empty_line_because_a_reader_would_skip_it()
	{
		Written file = await WriteAsync(ExportColumns.Of("v"), [[null], ["a"], [""], [null]]);

		Assert.AreEqual("v\r\n\"\"\r\na\r\n\"\"\r\n\"\"\r\n", file.Text, "a NULL in a file of one column is the empty text, which is the price of keeping the number of rows");
	}

	[TestMethod]
	[DataRow(CsvDelimiter.Comma, "a;b,c\td", "\"a;b,c\td\"")]
	[DataRow(CsvDelimiter.Semicolon, "a;b,c\td", "\"a;b,c\td\"")]
	[DataRow(CsvDelimiter.Tab, "a;b,c\td", "\"a;b,c\td\"")]
	[DataRow(CsvDelimiter.Comma, "a;b\td", "a;b\td")]
	[DataRow(CsvDelimiter.Semicolon, "a,b\td", "a,b\td")]
	[DataRow(CsvDelimiter.Tab, "a,b;c", "a,b;c")]
	public async Task Only_the_delimiter_that_is_in_use_is_a_reason_for_quotes(CsvDelimiter delimiter, string value, string expected)
	{
		char separator = delimiter switch { CsvDelimiter.Semicolon => ';', CsvDelimiter.Tab => '\t', _ => ',' };
		Written file = await WriteAsync(ExportColumns.Of("v", "w"), [[value, "x"]], new CsvFormat { Delimiter = delimiter, IncludeHeader = false });

		Assert.AreEqual($"{expected}{separator}x\r\n", file.Text);
	}

	[TestMethod]
	public async Task The_header_is_separated_by_the_delimiter_that_is_in_use()
	{
		Written semicolon = await WriteAsync(ExportColumns.Of("a", "b", "c"), [["1", "2", "3"]], new CsvFormat { Delimiter = CsvDelimiter.Semicolon });
		Written tab = await WriteAsync(ExportColumns.Of("a", "b", "c"), [["1", "2", "3"]], new CsvFormat { Delimiter = CsvDelimiter.Tab });

		Assert.AreEqual("a;b;c\r\n1;2;3\r\n", semicolon.Text);
		Assert.AreEqual("a\tb\tc\r\n1\t2\t3\r\n", tab.Text);
	}

	[TestMethod]
	public async Task A_row_ends_as_the_format_says_and_a_line_break_inside_a_value_is_kept_as_it_is()
	{
		IReadOnlyList<QueryColumn> columns = ExportColumns.Of("a", "b");
		object?[][] rows = [["x\r\ny", "1"], ["z", "2"]];

		Written crlf = await WriteAsync(columns, rows, new CsvFormat { LineEnding = CsvLineEnding.CrLf });
		Written lf = await WriteAsync(columns, rows, new CsvFormat { LineEnding = CsvLineEnding.Lf });

		Assert.AreEqual("a,b\r\n\"x\r\ny\",1\r\nz,2\r\n", crlf.Text);
		Assert.AreEqual("a,b\n\"x\r\ny\",1\nz,2\n", lf.Text);
	}

	[TestMethod]
	public async Task A_file_without_a_header_starts_with_the_first_row_and_an_empty_result_is_an_empty_file()
	{
		Written withoutHeader = await WriteAsync(ExportColumns.Of("a"), [["1"]], new CsvFormat { IncludeHeader = false });
		Written empty = await WriteAsync(ExportColumns.Of("a"), [], new CsvFormat { IncludeHeader = false });
		Written headerOnly = await WriteAsync(ExportColumns.Of("a", "b"), []);

		Assert.AreEqual("1\r\n", withoutHeader.Text);
		Assert.AreEqual(string.Empty, empty.Text);
		Assert.AreEqual(0, empty.Bytes);
		Assert.AreEqual("a,b\r\n", headerOnly.Text);
	}

	[TestMethod]
	public async Task The_byte_order_mark_is_written_once_at_the_start_and_only_when_it_is_asked_for()
	{
		Written with = await WriteAsync(ExportColumns.Of("a"), [["é"]], new CsvFormat { ByteOrderMark = true });
		Written without = await WriteAsync(ExportColumns.Of("a"), [["é"]]);
		Written onlyTheMark = await WriteAsync(ExportColumns.Of("a"), [], new CsvFormat { ByteOrderMark = true, IncludeHeader = false });

		CollectionAssert.AreEqual(new byte[] { 0xEF, 0xBB, 0xBF, (byte)'a', (byte)'\r', (byte)'\n', 0xC3, 0xA9, (byte)'\r', (byte)'\n' }, with.Raw);
		CollectionAssert.AreEqual(new byte[] { (byte)'a', (byte)'\r', (byte)'\n', 0xC3, 0xA9, (byte)'\r', (byte)'\n' }, without.Raw);
		CollectionAssert.AreEqual(new byte[] { 0xEF, 0xBB, 0xBF }, onlyTheMark.Raw);
		Assert.AreEqual(with.Raw.Length, with.Bytes, "the mark is part of the size");
	}

	[TestMethod]
	public async Task A_name_is_written_as_a_value_is_in_quotes_when_it_needs_them_and_as_two_quotes_when_it_is_empty()
	{
		Written file = await WriteAsync([ExportColumns.Text("a,b"), ExportColumns.Text("say \"x\""), ExportColumns.Text(string.Empty), ExportColumns.Text("é日本😀")], [["1", "2", "3", "4"]]);

		Assert.AreEqual("\"a,b\",\"say \"\"x\"\"\",\"\",é日本😀\r\n1,2,3,4\r\n", file.Text);
	}

	[TestMethod]
	[DataRow("=1+1", "'=1+1", true, DisplayName = "equals")]
	[DataRow("+1", "'+1", true, DisplayName = "plus")]
	[DataRow("-1", "'-1", true, DisplayName = "minus")]
	[DataRow("@SUM(A1)", "'@SUM(A1)", true, DisplayName = "at")]
	[DataRow("\t=1", "'\t=1", true, DisplayName = "tab")]
	[DataRow("\r=1", "\"'\r=1\"", true, DisplayName = "carriage return, which also needs quotes")]
	[DataRow("=", "'=", true, DisplayName = "equals alone")]
	[DataRow("-", "'-", true, DisplayName = "minus alone")]
	[DataRow("=HYPERLINK(\"http://x\",\"y\")", "\"'=HYPERLINK(\"\"http://x\"\",\"\"y\"\")\"", true, DisplayName = "a link with quotes")]
	[DataRow("=a,b", "\"'=a,b\"", true, DisplayName = "the apostrophe is inside the quotes")]
	[DataRow("'=1", "'=1", false, DisplayName = "an apostrophe first")]
	[DataRow("a=b", "a=b", false, DisplayName = "equals inside")]
	[DataRow(" =1", " =1", false, DisplayName = "a space first")]
	[DataRow("1-1", "1-1", false, DisplayName = "minus inside")]
	[DataRow("x@y", "x@y", false, DisplayName = "at inside")]
	[DataRow("", "\"\"", false, DisplayName = "empty")]
	public async Task A_text_that_a_spreadsheet_would_take_for_a_formula_is_written_with_an_apostrophe_before_it(string value, string expected, bool guarded)
	{
		Written file = await WriteAsync(ExportColumns.Of("v"), [[value]], new CsvFormat { IncludeHeader = false });

		Assert.AreEqual($"{expected}\r\n", file.Text);
		Assert.AreEqual(guarded ? 1 : 0, file.Guarded);
	}

	[TestMethod]
	public async Task The_guard_can_be_turned_off_and_then_writes_the_value_as_it_is()
	{
		Written file = await WriteAsync(ExportColumns.Of("=name", "v"), [["=1+1", "-1"]], new CsvFormat { GuardFormulas = false });

		Assert.AreEqual("=name,v\r\n=1+1,-1\r\n", file.Text);
		Assert.AreEqual(0, file.Guarded);
	}

	[TestMethod]
	public async Task A_name_that_looks_like_a_formula_is_guarded_too_and_is_counted()
	{
		Written file = await WriteAsync(ExportColumns.Of("=name", "+b", "c"), [["=1", "x", "y"]]);

		Assert.AreEqual("'=name,'+b,c\r\n'=1,x,y\r\n", file.Text);
		Assert.AreEqual(3, file.Guarded, "two names and one value");
	}

	[TestMethod]
	public async Task The_values_of_columns_of_numbers_and_dates_are_not_guarded_because_the_server_writes_them_in_forms_of_its_own()
	{
		QueryColumn[] columns =
		[
			ExportColumns.Integer("n"),
			new("d", "numeric"),
			new("m", "money"),
			new("t", "timestamp with time zone"),
			new("i", "interval"),
			new("x", "text"),
		];

		Written file = await WriteAsync(columns, [["-5", "-1.5", "-$5.00", "-infinity", "-00:00:05", "-5"]], new CsvFormat { IncludeHeader = false });

		Assert.AreEqual("-5,-1.5,-$5.00,-infinity,-00:00:05,'-5\r\n", file.Text, "only the text column is guarded");
		Assert.AreEqual(1, file.Guarded);
	}

	[TestMethod]
	[DataRow("smallint")]
	[DataRow("integer")]
	[DataRow("bigint")]
	[DataRow("real")]
	[DataRow("double precision")]
	[DataRow("numeric")]
	[DataRow("money")]
	[DataRow("oid")]
	[DataRow("boolean")]
	[DataRow("date")]
	[DataRow("time without time zone")]
	[DataRow("time with time zone")]
	[DataRow("timestamp without time zone")]
	[DataRow("timestamp with time zone")]
	[DataRow("interval")]
	[DataRow("uuid")]
	[DataRow("inet")]
	[DataRow("cidr")]
	[DataRow("macaddr")]
	[DataRow("macaddr8")]
	public void A_column_of_a_type_that_has_a_form_of_its_own_cannot_hold_a_formula(string dataType)
		=> Assert.IsFalse(CsvWriter.CanHoldFormula(new QueryColumn("c", dataType)));

	// The driver names a column with its modifier: what a column of numeric(12,2) holds is a number, and a negative amount is not text that a spreadsheet would run.
	[TestMethod]
	[DataRow("numeric(12, 2)")]
	[DataRow("numeric(12,2)")]
	[DataRow("numeric(5, 0)")]
	[DataRow("timestamp(3) without time zone")]
	[DataRow("timestamp(2) with time zone")]
	[DataRow("time(0) without time zone")]
	[DataRow("time(1) with time zone")]
	[DataRow("interval(2)")]
	public void A_column_whose_type_has_a_modifier_is_known_by_the_type_without_it(string dataType)
		=> Assert.IsFalse(CsvWriter.CanHoldFormula(new QueryColumn("c", dataType)));

	[TestMethod]
	[DataRow("character varying(20)")]
	[DataRow("character(3)")]
	[DataRow("bit(8)")]
	[DataRow("numeric(5, 1)[]")]
	[DataRow("numeric(12")]
	[DataRow("numeric)12(")]
	[DataRow("(numeric)")]
	[DataRow("public.amount(2)")]
	public void A_modifier_does_not_make_a_type_that_can_hold_text_safe(string dataType)
		=> Assert.IsTrue(CsvWriter.CanHoldFormula(new QueryColumn("c", dataType)));

	[TestMethod]
	[DataRow("numeric(12, 2)", "numeric")]
	[DataRow("numeric", "numeric")]
	[DataRow("timestamp(3) without time zone", "timestamp without time zone")]
	[DataRow("interval(2)", "interval")]
	[DataRow("numeric(5, 1)[]", "numeric[]")]
	[DataRow("numeric(12", "numeric(12")]
	[DataRow("numeric)12(", "numeric)12(")]
	[DataRow("()", "")]
	[DataRow("a(b)c(d)e", "ac(d)e")]
	[DataRow("", "")]
	public void The_modifier_of_a_type_is_the_first_group_in_parentheses_and_what_has_none_stays_as_it_is(string dataType, string expected)
		=> Assert.AreEqual(expected, CsvWriter.WithoutModifier(dataType));

	[TestMethod]
	[DataRow("text")]
	[DataRow("character varying")]
	[DataRow("character")]
	[DataRow("name")]
	[DataRow("json")]
	[DataRow("jsonb")]
	[DataRow("bytea")]
	[DataRow("xml")]
	[DataRow("citext")]
	[DataRow("integer[]")]
	[DataRow("public.mood")]
	[DataRow("bit")]
	[DataRow("tsvector")]
	[DataRow(QueryColumn.UnknownDataTypeName)]
	[DataRow("")]
	[DataRow("INTEGER")]
	public void A_column_of_any_other_type_can_hold_text_and_is_guarded(string dataType)
		=> Assert.IsTrue(CsvWriter.CanHoldFormula(new QueryColumn("c", dataType)));

	[TestMethod]
	public void A_missing_column_is_refused()
	{
		_ = Assert.ThrowsExactly<ArgumentNullException>(() => CsvWriter.CanHoldFormula(null!));
	}

	[TestMethod]
	[DataRow(4094)]
	[DataRow(4095)]
	[DataRow(4096)]
	[DataRow(4097)]
	[DataRow(8191)]
	[DataRow(8192)]
	[DataRow(8193)]
	[DataRow(12288)]
	[DataRow(100_000)]
	public async Task A_value_of_any_length_is_written_whole_and_in_quotes_when_it_may_be_longer_than_a_chunk(int length)
	{
		string value = new('x', length);
		Written file = await WriteAsync(ExportColumns.Of("v", "w"), [[value, "y"]], new CsvFormat { IncludeHeader = false });

		string expected = length < CsvWriter.ChunkSize ? $"{value},y\r\n" : $"\"{value}\",y\r\n";

		Assert.AreEqual(expected, file.Text);
	}

	[TestMethod]
	[DataRow(0)]
	[DataRow(4094)]
	[DataRow(4095)]
	[DataRow(4096)]
	[DataRow(4097)]
	[DataRow(8191)]
	[DataRow(8192)]
	[DataRow(8193)]
	public async Task A_quote_at_the_edge_of_a_chunk_is_doubled_like_every_other(int position)
	{
		string value = new string('x', position) + "\"" + new string('y', 5000);
		Written file = await WriteAsync(ExportColumns.Of("v"), [[value]], new CsvFormat { IncludeHeader = false });

		string expected = "\"" + new string('x', position) + "\"\"" + new string('y', 5000) + "\"\r\n";

		Assert.AreEqual(expected, file.Text);
	}

	[TestMethod]
	public async Task A_quote_in_every_position_of_a_long_value_is_doubled_and_a_value_that_is_only_quotes_survives_the_chunks()
	{
		string quotes = new('"', 10_000);
		Written file = await WriteAsync(ExportColumns.Of("v"), [[quotes]], new CsvFormat { IncludeHeader = false });

		Assert.AreEqual("\"" + new string('"', 20_000) + "\"\r\n", file.Text);
	}

	[TestMethod]
	public async Task A_long_value_that_starts_like_a_formula_has_the_apostrophe_inside_its_quotes_once()
	{
		string value = "=" + new string('x', 9_000);
		Written file = await WriteAsync(ExportColumns.Of("v"), [[value]], new CsvFormat { IncludeHeader = false });

		Assert.AreEqual("\"'" + value + "\"\r\n", file.Text);
		Assert.AreEqual(1, file.Guarded);
	}

	[TestMethod]
	public async Task A_value_that_ends_exactly_at_a_chunk_is_followed_by_the_next_value_and_not_by_a_piece_of_it()
	{
		string value = new('a', CsvWriter.ChunkSize);
		Written file = await WriteAsync(ExportColumns.Of("v", "w", "x"), [[value, "b", value], ["c", value, "d"]], new CsvFormat { IncludeHeader = false });

		Assert.AreEqual($"\"{value}\",b,\"{value}\"\r\nc,\"{value}\",d\r\n", file.Text);
	}

	[TestMethod]
	public async Task Text_that_is_split_between_chunks_in_the_middle_of_a_character_that_takes_two_units_is_written_as_the_one_character_it_is()
	{
		string value = new string('a', CsvWriter.ChunkSize - 1) + "😀" + new string('b', 10);
		Written file = await WriteAsync(ExportColumns.Of("v"), [[value]], new CsvFormat { IncludeHeader = false });

		Assert.AreEqual($"\"{value}\"\r\n", file.Text, "the pair is split after its first unit and is whole in the file");
		Assert.IsFalse(file.Text.Contains('\uFFFD', StringComparison.Ordinal), "no replacement character is written for a character that is only split");
		CollectionAssert.AreEqual(new byte[] { 0xF0, 0x9F, 0x98, 0x80 }, file.Raw.AsSpan(1 + CsvWriter.ChunkSize - 1, 4).ToArray());
	}

	[TestMethod]
	public async Task Text_that_cannot_be_encoded_is_written_as_the_replacement_character_and_never_throws()
	{
		Written file = await WriteAsync(ExportColumns.Of("v", "w", "x"), [["a\uD83Db", "c\uDE00d", "e\uD83D"]], new CsvFormat { IncludeHeader = false });

		Assert.AreEqual("a\uFFFDb,c\uFFFDd,e\uFFFD\r\n", file.Text, "a lone half of a pair in the middle, a lone second half, and a first half at the very end of a value");
	}

	[TestMethod]
	public async Task Accented_and_asian_and_astral_text_is_written_as_UTF_8()
	{
		Written file = await WriteAsync(ExportColumns.Of("é", "日本", "😀"), [["žluťoučký kůň", "データ", "🎉 party"]], new CsvFormat { IncludeHeader = true });

		Assert.AreEqual("é,日本,😀\r\nžluťoučký kůň,データ,🎉 party\r\n", file.Text);
		Assert.AreEqual(Encoding.UTF8.GetByteCount(file.Text), file.Bytes, "the size counts bytes and not characters");
	}

	[TestMethod]
	public async Task A_value_of_sixty_four_megabytes_goes_through_in_the_memory_of_a_chunk()
	{
		const long Length = 64L * 1024 * 1024;
		CountingStream stream = new();
		Utf8Sink sink = new(stream);
		CsvWriter writer = new(sink, new CsvFormat());
		QueryColumn[] columns = [ExportColumns.Text("v")];
		FakeRowCursor cursor = new(columns, 1, _ => [(Func<TextReader>)(() => new RepeatingReader('x', Length))]);

		// Everything runs on this thread, because nothing waits: what this thread allocates is what the export allocates.
		long before = GC.GetAllocatedBytesForCurrentThread();

		Assert.IsTrue(await cursor.ReadRowAsync(Token));
		await writer.WriteRowAsync(cursor, [true], Token);
		await sink.CompleteAsync(Token);

		long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

		Assert.AreEqual(Length + 4, stream.Length, "two quotes and the line end around the value");
		Assert.AreEqual(Length + 4, sink.BytesTotal);
		Assert.IsLessThan(2L * 1024 * 1024, allocated, $"{allocated:N0} bytes were allocated for a value of {Length:N0}");
	}

	[TestMethod]
	public async Task The_writer_allocates_a_few_hundred_bytes_at_most_for_a_row_of_three_values_and_holds_none_of_them()
	{
		CountingStream stream = new();
		Utf8Sink sink = new(stream);
		CsvWriter writer = new(sink, new CsvFormat());
		QueryColumn[] columns = [ExportColumns.Integer("id"), ExportColumns.Text("name"), ExportColumns.Text("note")];
		FakeRowCursor cursor = new(columns, 1_000_000, static index => [index.ToString(System.Globalization.CultureInfo.InvariantCulture), "name", null]);
		bool[] guarded = [.. columns.Select(CsvWriter.CanHoldFormula)];

		await writer.WriteHeaderAsync(columns, Token);

		long before = GC.GetAllocatedBytesForCurrentThread();

		while (await cursor.ReadRowAsync(Token))
			await writer.WriteRowAsync(cursor, guarded, Token);

		await sink.CompleteAsync(Token);

		long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

		Assert.AreEqual(1_000_000, cursor.RowsRead);
		Assert.IsGreaterThan(1_000_000L * 10, stream.Length);

		// The cursor of the test makes the text of a row; what the writer allocates beyond that is a reader for each value that is not NULL and the strings of the cursor itself.
		Assert.IsLessThan(1_000_000L * 400, allocated, $"{allocated:N0} bytes for a million rows");
	}

	[TestMethod]
	public async Task A_writer_reads_each_column_of_a_row_once_and_in_order_and_never_the_text_of_a_value_that_is_null()
	{
		// The cursor throws when a column is read twice or a column that was passed is read; a row with every kind of value goes through it.
		Written file = await WriteAsync(ExportColumns.Of("a", "b", "c", "d"), [[null, "x", null, "y"], ["", null, "z", null]], new CsvFormat { IncludeHeader = false });

		Assert.AreEqual(",x,,y\r\n\"\",,z,\r\n", file.Text);
	}

	[TestMethod]
	public void A_writer_refuses_missing_arguments()
	{
		using MemoryStream stream = new();
		Utf8Sink sink = new(stream);

		_ = Assert.ThrowsExactly<ArgumentNullException>(() => new Utf8Sink(null!));
		_ = Assert.ThrowsExactly<ArgumentNullException>(() => new CsvWriter(null!, new CsvFormat()));
		_ = Assert.ThrowsExactly<ArgumentNullException>(() => new CsvWriter(sink, null!));
	}

	[TestMethod]
	public async Task A_writer_refuses_a_missing_cursor_and_missing_columns()
	{
		using MemoryStream stream = new();
		CsvWriter writer = new(new Utf8Sink(stream), new CsvFormat());

		_ = await Assert.ThrowsExactlyAsync<ArgumentNullException>(async () => await writer.WriteHeaderAsync(null!, Token));
		_ = await Assert.ThrowsExactlyAsync<ArgumentNullException>(async () => await writer.WriteRowAsync(null!, [], Token));
		_ = await Assert.ThrowsExactlyAsync<ArgumentNullException>(async () => await writer.WriteRowAsync(new FakeRowCursor(ExportColumns.Of("a"), ["x"]), null!, Token));
	}

	[TestMethod]
	public async Task A_long_value_stops_being_written_a_chunk_after_the_token_is_canceled()
	{
		CountingStream stream = new();
		Utf8Sink sink = new(stream);
		CsvWriter writer = new(sink, new CsvFormat());
		using CancellationTokenSource canceled = new();

		// The reader cancels while it is read, in its third chunk, as a person does who presses Stop in the middle of a long value.
		FakeRowCursor cursor = new(
			ExportColumns.Of("a"),
			1,
			_ => [(Func<TextReader>)(() => new RepeatingReader('x', 100_000_000, read =>
			{
				if (read >= 3L * CsvWriter.ChunkSize)
					canceled.Cancel();
			}))]);

		Assert.IsTrue(await cursor.ReadRowAsync(Token));

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await writer.WriteRowAsync(cursor, [true], canceled.Token));

		await sink.FlushAsync(Token);

		Assert.IsLessThan(10L * CsvWriter.ChunkSize, sink.BytesTotal, "the value is 100 million characters; what was written is a few chunks");
	}

	private async Task<Written> WriteAsync(IReadOnlyList<QueryColumn> columns, object?[][] rows, CsvFormat? format = null)
	{
		format ??= new CsvFormat();

		using MemoryStream stream = new();
		Utf8Sink sink = new(stream);
		CsvWriter writer = new(sink, format);
		FakeRowCursor cursor = new(columns, rows);
		bool[] guarded = [.. columns.Select(CsvWriter.CanHoldFormula)];

		if (format.ByteOrderMark)
			sink.WriteByteOrderMark();

		if (format.IncludeHeader)
			await writer.WriteHeaderAsync(columns, Token);

		while (await cursor.ReadRowAsync(Token))
			await writer.WriteRowAsync(cursor, guarded, Token);

		await sink.CompleteAsync(Token);

		byte[] raw = stream.ToArray();

		return new Written(Encoding.UTF8.GetString(raw), raw, sink.BytesTotal, writer.GuardedCells);
	}

	private sealed record Written(string Text, byte[] Raw, long Bytes, long Guarded);
}

/// <summary>A stream that only counts what is written to it.</summary>
internal sealed class CountingStream : Stream
{
	private long _length;

	public override bool CanRead => false;

	public override bool CanSeek => false;

	public override bool CanWrite => true;

	public override long Length => _length;

	public override long Position
	{
		get => _length;
		set => throw new NotSupportedException();
	}

	public override void Flush()
	{
	}

	public override int Read(byte[] buffer, int offset, int count)
		=> throw new NotSupportedException();

	public override long Seek(long offset, SeekOrigin origin)
		=> throw new NotSupportedException();

	public override void SetLength(long value)
		=> throw new NotSupportedException();

	public override void Write(byte[] buffer, int offset, int count)
		=> _length += count;

	public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		_length += buffer.Length;

		return ValueTask.CompletedTask;
	}
}
