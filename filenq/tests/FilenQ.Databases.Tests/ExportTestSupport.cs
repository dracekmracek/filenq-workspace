// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.Databases.Export;
using FilenQ.Sql.PostgreSql;
using FilenQ.TestSupport;

namespace FilenQ.Databases.Tests;

/// <summary>
/// A cursor over rows that a test wrote down. It holds the driver's rules, so that a writer that breaks them fails here as it would against the server: the columns of a row are read in order,
/// each once (a null check and the text of the same column are one use), and a column that was passed cannot be read again.
/// </summary>
internal sealed class FakeRowCursor(IReadOnlyList<QueryColumn> columns, long rowCount, Func<long, object?[]> row) : IPostgreSqlRowCursor
{
	private long _current = -1;
	private int _floor;
	private object?[] _values = [];
	private TextReader? _text;
	private int _textOrdinal = -1;

	public FakeRowCursor(IReadOnlyList<QueryColumn> columns, params object?[][] rows)
		: this(columns, rows.Length, index => rows[index])
	{
	}

	public IReadOnlyList<QueryColumn> Columns { get; } = columns;

	/// <summary>How many times <see cref="ReadRowAsync"/> found a row.</summary>
	public long RowsRead { get; private set; }

	/// <summary>Runs before the row with the given zero-based index is looked for; the row after the last is looked for too. A test uses it to hang, to fail, or to cancel.</summary>
	public Func<long, CancellationToken, Task>? BeforeRow { get; init; }

	public async ValueTask<bool> ReadRowAsync(CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();

		if (BeforeRow is not null)
			await BeforeRow(_current + 1, cancellationToken).ConfigureAwait(false);

		_floor = 0;
		EndText();

		if (_current + 1 >= rowCount)
		{
			_current = rowCount;

			return false;
		}

		_current++;
		RowsRead++;
		_values = row(_current);

		return true;
	}

	public ValueTask<bool> IsNullAsync(int ordinal, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		EndText();
		Touch(ordinal, passes: false);

		return ValueTask.FromResult(_values[ordinal] is null);
	}

	public async ValueTask<int> ReadTextAsync(int ordinal, Memory<char> buffer, CancellationToken cancellationToken)
	{
		if (buffer.IsEmpty)
			throw new ArgumentException("A piece of text needs room for at least one character.", nameof(buffer));

		if (_textOrdinal != ordinal)
		{
			EndText();
			Touch(ordinal, passes: true);

			_text = _values[ordinal] switch
			{
				string text => new StringReader(text),
				Func<TextReader> factory => factory(),
				null => throw new InvalidOperationException("The value is NULL and has no text."),
				var other => throw new InvalidOperationException($"A test cell must be text or a reader, not {other.GetType().Name}."),
			};
			_textOrdinal = ordinal;
		}

		if (_text is null)
			return 0;

		int read = await _text.ReadBlockAsync(buffer, cancellationToken).ConfigureAwait(false);

		if (read < buffer.Length)
		{
			_text.Dispose();
			_text = null;
		}

		return read;
	}

	private void EndText()
	{
		_text?.Dispose();
		_text = null;
		_textOrdinal = -1;
	}

	private void Touch(int ordinal, bool passes)
	{
		if (_current < 0 || _current >= rowCount)
			throw new InvalidOperationException("There is no row to read.");

		ArgumentOutOfRangeException.ThrowIfNegative(ordinal);
		ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(ordinal, Columns.Count);

		if (ordinal < _floor)
			throw new InvalidOperationException($"Column {ordinal} was passed; the driver reads forward only, and a column once.");

		_floor = passes ? ordinal + 1 : ordinal;
	}
}

/// <summary>A reader of a given number of one character that holds nothing in memory, for a value that is larger than a test may keep.</summary>
internal sealed class RepeatingReader : TextReader
{
	private readonly char _character;
	private readonly long _length;
	private readonly Action<long>? _onRead;
	private long _left;

	public RepeatingReader(char character, long length, Action<long>? onRead = null)
	{
		_character = character;
		_length = length;
		_left = length;
		_onRead = onRead;
	}

	public override int Read(Span<char> buffer)
	{
		int count = (int)Math.Min(buffer.Length, _left);

		buffer[..count].Fill(_character);
		_left -= count;
		_onRead?.Invoke(_length - _left);

		return count;
	}

	public override int Read(char[] buffer, int index, int count)
		=> Read(buffer.AsSpan(index, count));

	public override int Read()
	{
		if (_left is 0)
			return -1;

		_left--;

		return _character;
	}

	// The base class reads on the thread pool unless these are overridden; a test that measures what one thread allocates needs a reader that answers where it is asked.
	public override ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();

		return ValueTask.FromResult(Read(buffer.Span));
	}

	public override ValueTask<int> ReadBlockAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
		=> ReadAsync(buffer, cancellationToken);
}

/// <summary>One request that a <see cref="FakeExporter"/> was asked for.</summary>
/// <param name="Kind">A table or a statement.</param>
/// <param name="Schema">The schema, for a table.</param>
/// <param name="Relation">The table or view, for a table.</param>
/// <param name="Sql">The statement, for a statement.</param>
/// <param name="Options">The options that came with it.</param>
internal sealed record ExporterCall(ExportSourceKind Kind, string? Schema, string? Relation, string? Sql, PostgreSqlStreamOptions? Options);

/// <summary>A source of rows that does what a test says.</summary>
internal sealed class FakeExporter : IDatabaseExporter
{
	private readonly object _gate = new();
	private readonly List<ExporterCall> _calls = [];

	public FakeExporter()
	{
	}

	public FakeExporter(IReadOnlyList<QueryColumn> columns, params object?[][] rows)
	{
		Columns = columns;
		Rows = rows;
	}

	/// <summary>The columns the cursor has.</summary>
	public IReadOnlyList<QueryColumn> Columns { get; set; } = [];

	/// <summary>The rows the cursor has; <see cref="Generate"/> is used instead when it is set.</summary>
	public object?[][] Rows { get; set; } = [];

	/// <summary>Makes the rows one at a time, for a count that a test may not keep in memory: how many, and how to make the row with a given index.</summary>
	public (long Count, Func<long, object?[]> Row)? Generate { get; set; }

	/// <summary>Whether a table is there; a request for one that is not gets <see langword="false"/>.</summary>
	public bool TableExists { get; set; } = true;

	/// <summary>Runs before a cursor is handed out; a test makes the source answer late or fail here.</summary>
	public Func<CancellationToken, Task>? BeforeServing { get; set; }

	/// <summary>Runs before a row is looked for; see <see cref="FakeRowCursor.BeforeRow"/>.</summary>
	public Func<long, CancellationToken, Task>? BeforeRow { get; set; }

	/// <summary>Runs after the consumer has returned, as the closing of a stream does; a test makes the source fail there.</summary>
	public Func<CancellationToken, Task>? AfterServing { get; set; }

	/// <summary>Whether the source hands out a cursor; one that does not returns as if there were nothing to hand out.</summary>
	public bool CallConsumer { get; set; } = true;

	/// <summary>The last cursor that was handed out.</summary>
	public FakeRowCursor? LastCursor { get; private set; }

	public IReadOnlyList<ExporterCall> Calls
	{
		get
		{
			lock (_gate)
				return _calls.ToArray();
		}
	}

	public async Task<bool> StreamTableAsync(string schema, string relation, Func<IPostgreSqlRowCursor, CancellationToken, Task> consume, PostgreSqlStreamOptions? options = null, CancellationToken cancellationToken = default)
	{
		Record(new ExporterCall(ExportSourceKind.Table, schema, relation, null, options));

		if (BeforeServing is not null)
			await BeforeServing(cancellationToken).ConfigureAwait(false);

		if (!TableExists)
			return false;

		await ServeAsync(consume, cancellationToken).ConfigureAwait(false);

		return true;
	}

	public async Task StreamStatementAsync(string sql, Func<IPostgreSqlRowCursor, CancellationToken, Task> consume, PostgreSqlStreamOptions? options = null, CancellationToken cancellationToken = default)
	{
		Record(new ExporterCall(ExportSourceKind.Statement, null, null, sql, options));

		if (BeforeServing is not null)
			await BeforeServing(cancellationToken).ConfigureAwait(false);

		await ServeAsync(consume, cancellationToken).ConfigureAwait(false);
	}

	private async Task ServeAsync(Func<IPostgreSqlRowCursor, CancellationToken, Task> consume, CancellationToken cancellationToken)
	{
		FakeRowCursor cursor = Generate is { } generated
			? new FakeRowCursor(Columns, generated.Count, generated.Row) { BeforeRow = BeforeRow }
			: new FakeRowCursor(Columns, Rows.Length, index => Rows[index]) { BeforeRow = BeforeRow };

		LastCursor = cursor;

		if (CallConsumer)
			await consume(cursor, cancellationToken).ConfigureAwait(false);

		if (AfterServing is not null)
			await AfterServing(cancellationToken).ConfigureAwait(false);
	}

	private void Record(ExporterCall call)
	{
		lock (_gate)
			_calls.Add(call);
	}
}

/// <summary>Columns of the types that a test needs, by name.</summary>
internal static class ExportColumns
{
	public static QueryColumn Text(string name)
		=> new(name, "text");

	public static QueryColumn Integer(string name)
		=> new(name, "integer");

	public static IReadOnlyList<QueryColumn> Of(params string[] namesOfText)
		=> [.. namesOfText.Select(Text)];
}

/// <summary>A folder for the files of an export, which restores what a test took away from it before it is deleted.</summary>
internal sealed class ExportFolder : IDisposable
{
	private readonly TempDirectory _directory = new("filenq-export");

	public string Path => _directory.Path;

	public string File(string name)
		=> _directory.Combine(name);

	/// <summary>The names of what is in the folder, sorted; the temporary files of an export show here when they are left behind.</summary>
	public string[] Names()
		=> [.. Directory.GetFileSystemEntries(Path).Select(System.IO.Path.GetFileName).Order(StringComparer.Ordinal)!];

	public string[] Parts()
		=> [.. Names().Where(static name => name.EndsWith(".filenq-part", StringComparison.Ordinal))];

	public void ReadOnly(bool value)
	{
		if (OperatingSystem.IsWindows())
			return;

		System.IO.File.SetUnixFileMode(Path, value ? UnixFileMode.UserRead | UnixFileMode.UserExecute : UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
	}

	public void Dispose()
	{
		ReadOnly(false);
		_directory.Dispose();
	}
}

/// <summary>What a test reads from a file that an export wrote.</summary>
internal static class ExportedFile
{
	/// <summary>The text of the file as UTF-8, with the byte order mark kept as the character it decodes to, so that a test sees it.</summary>
	public static string Text(string path)
		=> new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(System.IO.File.ReadAllBytes(path));
}
