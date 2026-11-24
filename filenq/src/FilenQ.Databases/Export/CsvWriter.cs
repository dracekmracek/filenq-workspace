// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers;
using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases.Export;

/// <summary>
/// Writes CSV, a value at a time, from what the cursor of a stream holds. A value is read in chunks and written as it is read, so a value of any size is written in the memory of one chunk.
/// A value that is short enough to be seen whole in the first chunk is put in double quotes only if it needs them; a value that is longer is always put in them, because the quote has to be
/// written before the rest is known, and a quoted value is valid whatever it holds.
/// </summary>
internal sealed class CsvWriter
{
	/// <summary>The number of characters a value is read in; a value shorter than this is seen whole.</summary>
	internal const int ChunkSize = 4096;

	// The columns whose values the server writes in forms of its own, which a spreadsheet never takes for a formula: numbers, dates, times, intervals, truth values and the like. A value of a
	// column of a type that is not here is text, or is something that can hold text (an enumerated type, a domain, an array), and is guarded. A type is looked up without its modifier: the
	// driver names a column of numeric(12,2) "numeric(12, 2)", and a negative amount in it is a number.
	private static readonly HashSet<string> s_formulaSafeTypes = new(StringComparer.Ordinal)
	{
		"smallint", "integer", "bigint", "real", "double precision", "numeric", "money", "oid", "boolean",
		"date", "time without time zone", "time with time zone", "timestamp without time zone", "timestamp with time zone", "interval",
		"uuid", "inet", "cidr", "macaddr", "macaddr8",
	};

	private static readonly ReadOnlyMemory<char> s_quote = "\"".AsMemory();
	private static readonly ReadOnlyMemory<char> s_emptyQuoted = "\"\"".AsMemory();
	private static readonly ReadOnlyMemory<char> s_apostrophe = "'".AsMemory();

	private readonly Utf8Sink _sink;
	private readonly CsvFormat _format;
	private readonly ReadOnlyMemory<char> _delimiter;
	private readonly ReadOnlyMemory<char> _lineEnding;
	private readonly SearchValues<char> _needsQuotes;
	private readonly char[] _chunk = new char[ChunkSize];

	public CsvWriter(Utf8Sink sink, CsvFormat format)
	{
		ArgumentNullException.ThrowIfNull(sink);
		ArgumentNullException.ThrowIfNull(format);

		_sink = sink;
		_format = format;
		_delimiter = new[] { format.DelimiterCharacter };
		_lineEnding = format.LineEndingText.AsMemory();
		_needsQuotes = SearchValues.Create([format.DelimiterCharacter, '"', '\r', '\n']);
	}

	/// <summary>How many values were written with an apostrophe before them, because a spreadsheet would take them for a formula.</summary>
	public long GuardedCells { get; private set; }

	/// <summary>Whether the values of a column are text that a spreadsheet could take for a formula; see <see cref="CsvFormat.GuardFormulas"/>.</summary>
	public static bool CanHoldFormula(QueryColumn column)
	{
		ArgumentNullException.ThrowIfNull(column);

		return !s_formulaSafeTypes.Contains(WithoutModifier(column.DataTypeName));
	}

	/// <summary>The name of a type without its modifier: <c>numeric(12, 2)</c> is <c>numeric</c>, and <c>timestamp(3) without time zone</c> is <c>timestamp without time zone</c>.</summary>
	internal static string WithoutModifier(string dataTypeName)
	{
		int open = dataTypeName.IndexOf('(', StringComparison.Ordinal);

		if (open < 0)
			return dataTypeName;

		int close = dataTypeName.IndexOf(')', open + 1);

		return close < 0 ? dataTypeName : dataTypeName.Remove(open, close - open + 1);
	}

	/// <summary>Writes the row of the names of the columns.</summary>
	public async ValueTask WriteHeaderAsync(IReadOnlyList<QueryColumn> columns, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(columns);

		for (int index = 0; index < columns.Count; index++)
		{
			if (index > 0)
				await _sink.WriteAsync(_delimiter, cancellationToken).ConfigureAwait(false);

			ReadOnlyMemory<char> name = columns[index].Name.AsMemory();

			// A name is held whole, so it is written like a value that is seen whole; a name that is empty is written as the empty text, as a value is.
			await WriteValueAsync(name, rest: null, ordinal: 0, _format.GuardFormulas, cancellationToken).ConfigureAwait(false);
		}

		await _sink.WriteAsync(_lineEnding, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>Writes the row the cursor is at, a value after the other in the order of the columns, which is the only order the cursor reads in.</summary>
	/// <param name="cursor">The cursor.</param>
	/// <param name="guarded">For each column, whether the values of it are guarded when they start like a formula; see <see cref="CanHoldFormula"/>.</param>
	/// <param name="cancellationToken">Stops the writing.</param>
	public async ValueTask WriteRowAsync(IPostgreSqlRowCursor cursor, bool[] guarded, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(cursor);
		ArgumentNullException.ThrowIfNull(guarded);

		int count = cursor.Columns.Count;

		for (int ordinal = 0; ordinal < count; ordinal++)
		{
			if (ordinal > 0)
				await _sink.WriteAsync(_delimiter, cancellationToken).ConfigureAwait(false);

			if (await cursor.IsNullAsync(ordinal, cancellationToken).ConfigureAwait(false))
			{
				// NULL is nothing between two delimiters. A row of one column would then be an empty line, which readers skip, so it is the empty text there, and a row is never lost.
				if (count is 1)
					await _sink.WriteAsync(s_emptyQuoted, cancellationToken).ConfigureAwait(false);

				continue;
			}

			int read = await cursor.ReadTextAsync(ordinal, _chunk.AsMemory(), cancellationToken).ConfigureAwait(false);

			await WriteValueAsync(_chunk.AsMemory(0, read), read < ChunkSize ? null : cursor, ordinal, _format.GuardFormulas && guarded[ordinal], cancellationToken).ConfigureAwait(false);
		}

		await _sink.WriteAsync(_lineEnding, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Writes one value. <paramref name="first"/> is all of it when <paramref name="rest"/> is null, and otherwise the first chunk of a value that goes on in the column <paramref name="ordinal"/> of the cursor <paramref name="rest"/>.
	/// </summary>
	private async ValueTask WriteValueAsync(ReadOnlyMemory<char> first, IPostgreSqlRowCursor? rest, int ordinal, bool guard, CancellationToken cancellationToken)
	{
		bool seenWhole = rest is null;
		bool quote = !seenWhole || first.IsEmpty || first.Span.IndexOfAny(_needsQuotes) >= 0;

		if (quote)
			await _sink.WriteAsync(s_quote, cancellationToken).ConfigureAwait(false);

		if (guard && !first.IsEmpty && StartsLikeFormula(first.Span[0]))
		{
			GuardedCells++;

			await _sink.WriteAsync(s_apostrophe, cancellationToken).ConfigureAwait(false);
		}

		if (!quote)
		{
			await _sink.WriteAsync(first, cancellationToken).ConfigureAwait(false);

			return;
		}

		await WriteQuotedAsync(first, cancellationToken).ConfigureAwait(false);

		if (rest is not null)
		{
			// The chunk that was written is the buffer of the next read; a read that returns fewer characters than the chunk holds is the last.
			int read;

			do
			{
				read = await rest.ReadTextAsync(ordinal, _chunk.AsMemory(), cancellationToken).ConfigureAwait(false);

				await WriteQuotedAsync(_chunk.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
			}
			while (read == ChunkSize);
		}

		await _sink.WriteAsync(s_quote, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>Writes text that is in double quotes: each double quote in it is written twice.</summary>
	private async ValueTask WriteQuotedAsync(ReadOnlyMemory<char> text, CancellationToken cancellationToken)
	{
		while (true)
		{
			int quote = text.Span.IndexOf('"');

			if (quote < 0)
			{
				await _sink.WriteAsync(text, cancellationToken).ConfigureAwait(false);

				return;
			}

			// Up to and including the quote, then the quote again.
			await _sink.WriteAsync(text[..(quote + 1)], cancellationToken).ConfigureAwait(false);
			await _sink.WriteAsync(s_quote, cancellationToken).ConfigureAwait(false);

			text = text[(quote + 1)..];
		}
	}

	/// <summary>The characters that make a spreadsheet read a value as a formula when it starts with them: the equals sign, plus, minus, at, a tab and a carriage return.</summary>
	internal static bool StartsLikeFormula(char first) => first is '=' or '+' or '-' or '@' or '\t' or '\r';
}
