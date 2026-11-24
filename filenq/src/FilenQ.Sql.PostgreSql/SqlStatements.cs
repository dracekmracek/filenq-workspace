// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Sql.PostgreSql;

/// <summary>What the words of a request say about the transaction block; see <see cref="SqlStatements.Scan"/>.</summary>
/// <param name="ControlsTransaction">A statement of the request is one that starts, ends or changes a transaction block or a savepoint.</param>
/// <param name="StateAfterSuccess">
/// What the block is after the request when it succeeds, if the words alone say so: the request is one statement, <c>BEGIN</c> or <c>START TRANSACTION</c> (a block is open) or a
/// plain <c>COMMIT</c>, <c>END</c>, <c>ROLLBACK</c> or <c>ABORT</c> (none is). <see langword="null"/> otherwise, and then the server has to be asked.
/// </param>
internal readonly record struct SqlTransactionWords(bool ControlsTransaction, PostgreSqlTransactionState? StateAfterSuccess);

/// <summary>
/// Reads the first words of each statement of a request, which is all a session that keeps a transaction needs to know to decide whether it may wrap the request in a
/// savepoint, and whether the transaction can have changed. It is not a SQL parser. It skips what hides a semicolon or a word from a reader that looks only at the start of
/// each statement: quoted strings, quoted names, dollar-quoted text (a function body with its own <c>BEGIN</c>), and comments. Where it is unsure the answer is the careful
/// one, that the request controls the transaction, which costs a question to the server and never a wrong belief.
/// </summary>
internal static class SqlStatements
{
	/// <summary>The most words of a statement that are kept: the first says what it is, and the second tells <c>SET TRANSACTION</c> from <c>SET name</c> and <c>COMMIT WORK</c> from <c>COMMIT PREPARED</c>.</summary>
	private const int MaxWords = 2;

	/// <summary>Looks at every statement of <paramref name="sql"/>, split where the driver splits it: at each semicolon that is not quoted or commented out.</summary>
	public static SqlTransactionWords Scan(string sql)
	{
		ArgumentNullException.ThrowIfNull(sql);

		int position = 0;
		int statements = 0;
		bool controls = false;
		PostgreSqlTransactionState? stateAfterSuccess = null;

		while (position < sql.Length)
		{
			(List<string> words, int tokens) = ReadStatement(sql, ref position);

			if (tokens is 0)
				continue;

			statements++;
			controls |= Classify(words, tokens, out stateAfterSuccess);
		}

		return new SqlTransactionWords(controls, statements is 1 ? stateAfterSuccess : null);
	}

	/// <summary>How many statements the driver sends for <paramref name="sql"/>: the words between semicolons that are not quoted or commented out, leaving out what holds only comments and white space.</summary>
	public static int CountStatements(string sql)
	{
		ArgumentNullException.ThrowIfNull(sql);

		int position = 0;
		int statements = 0;

		while (position < sql.Length)
		{
			(_, int tokens) = ReadStatement(sql, ref position);

			if (tokens > 0)
				statements++;
		}

		return statements;
	}

	/// <summary>Reads one statement, up to and including its semicolon, and moves <paramref name="position"/> past it.</summary>
	private static (List<string> Words, int Tokens) ReadStatement(string sql, ref int position)
	{
		List<string> words = [];
		int tokens = 0;

		while (position < sql.Length)
		{
			char current = sql[position];

			if (current is ';')
			{
				position++;
				break;
			}

			if (char.IsWhiteSpace(current))
			{
				position++;
			}
			else if (current is '-' && Peek(sql, position + 1) is '-')
			{
				SkipLineComment(sql, ref position);
			}
			else if (current is '/' && Peek(sql, position + 1) is '*')
			{
				SkipBlockComment(sql, ref position);
			}
			else
			{
				tokens++;

				if (current is '\'')
					SkipQuoted(sql, ref position, '\'', backslashEscapes: IsEscapeStringStart(sql, position));
				else if (current is '"')
					SkipQuoted(sql, ref position, '"', backslashEscapes: false);
				else if (current is '$' && TryReadDollarDelimiter(sql, position, out string delimiter))
					SkipDollarQuoted(sql, ref position, delimiter);
				else if (IsWordStart(current))
					ReadWord(sql, ref position, words);
				else
					position++;
			}
		}

		return (words, tokens);
	}

	/// <summary>Whether the statement controls the transaction; <paramref name="stateAfterSuccess"/> is what the words say it leaves behind, if they say.</summary>
	private static bool Classify(List<string> words, int tokens, out PostgreSqlTransactionState? stateAfterSuccess)
	{
		stateAfterSuccess = null;

		if (words.Count is 0)
			return false;

		string first = words[0];

		if (Is(first, "begin") || Is(first, "start"))
		{
			stateAfterSuccess = PostgreSqlTransactionState.InTransaction;
			return true;
		}

		if (Is(first, "commit") || Is(first, "end") || Is(first, "rollback") || Is(first, "abort"))
		{
			// "COMMIT AND CHAIN" opens the next block at once, "ROLLBACK TO SAVEPOINT x" keeps the block, "COMMIT PREPARED 'x'" is something else: only the plain forms end it.
			if (tokens is 1 || (tokens is 2 && (Is(words[1], "work") || Is(words[1], "transaction"))))
				stateAfterSuccess = PostgreSqlTransactionState.Idle;

			return true;
		}

		if (Is(first, "savepoint") || Is(first, "release"))
			return true;

		// PREPARE TRANSACTION ends the block; SET TRANSACTION may only come first in a block, so it cannot sit inside a savepoint. "PREPARE name AS" and "SET name" are neither.
		return words.Count > 1 && (Is(first, "prepare") || Is(first, "set")) && Is(words[1], "transaction");
	}

	private static bool Is(string word, string keyword)
		=> word.Equals(keyword, StringComparison.OrdinalIgnoreCase);

	private static char Peek(string sql, int index)
		=> index < sql.Length ? sql[index] : '\0';

	/// <summary>A name starts with a letter or an underscore; letters beyond ASCII count, as they do for the server.</summary>
	private static bool IsWordStart(char value)
		=> value is '_' || char.IsLetter(value) || value > '\u007f';

	/// <summary>A name goes on with letters, digits, underscores and dollar signs.</summary>
	private static bool IsWordPart(char value)
		=> IsWordStart(value) || char.IsAsciiDigit(value) || value is '$';

	private static void ReadWord(string sql, ref int position, List<string> words)
	{
		int start = position;

		while (position < sql.Length && IsWordPart(sql[position]))
			position++;

		if (words.Count < MaxWords)
			words.Add(sql[start..position]);
	}

	/// <summary>An <c>E</c> that stands alone right before the quote makes it a string in which a backslash escapes the next character.</summary>
	private static bool IsEscapeStringStart(string sql, int quote)
		=> quote > 0 && sql[quote - 1] is 'e' or 'E' && (quote < 2 || !IsWordPart(sql[quote - 2]));

	private static void SkipLineComment(string sql, ref int position)
	{
		while (position < sql.Length && sql[position] is not ('\n' or '\r'))
			position++;
	}

	/// <summary>A block comment can hold another; the server counts them. A comment that is never closed runs to the end of the text.</summary>
	private static void SkipBlockComment(string sql, ref int position)
	{
		int depth = 1;
		position += 2;

		while (position < sql.Length && depth > 0)
		{
			if (sql[position] is '/' && Peek(sql, position + 1) is '*')
			{
				depth++;
				position += 2;
			}
			else if (sql[position] is '*' && Peek(sql, position + 1) is '/')
			{
				depth--;
				position += 2;
			}
			else
			{
				position++;
			}
		}
	}

	/// <summary>Skips a quoted string or name: the quote is doubled to put one inside it. A quote that is never closed runs to the end of the text.</summary>
	private static void SkipQuoted(string sql, ref int position, char quote, bool backslashEscapes)
	{
		position++;

		while (position < sql.Length)
		{
			char current = sql[position];

			if (backslashEscapes && current is '\\')
			{
				position = Math.Min(position + 2, sql.Length);
			}
			else if (current == quote && Peek(sql, position + 1) == quote)
			{
				position += 2;
			}
			else
			{
				position++;

				if (current == quote)
					return;
			}
		}
	}

	/// <summary>The opening of a dollar-quoted string: <c>$$</c>, or <c>$tag$</c> with a name for a tag. <c>$1</c> is a parameter, not a quote.</summary>
	private static bool TryReadDollarDelimiter(string sql, int position, out string delimiter)
	{
		delimiter = string.Empty;
		int index = position + 1;

		if (index < sql.Length && IsWordStart(sql[index]))
		{
			while (index < sql.Length && IsWordPart(sql[index]) && sql[index] is not '$')
				index++;
		}

		if (index >= sql.Length || sql[index] is not '$')
			return false;

		delimiter = sql[position..(index + 1)];

		return true;
	}

	private static void SkipDollarQuoted(string sql, ref int position, string delimiter)
	{
		int end = sql.IndexOf(delimiter, position + delimiter.Length, StringComparison.Ordinal);

		position = end < 0 ? sql.Length : end + delimiter.Length;
	}
}
