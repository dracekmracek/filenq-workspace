// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Runtime.CompilerServices;

namespace FilenQ.Sql.PostgreSql;

/// <summary>
/// Names of schemas, tables and columns in SQL text. A name that came from the catalog, or from a person, becomes part of a statement only through
/// <see cref="Quote"/>: it is wrapped in double quotes and a double quote inside it is doubled, which is what the server reads back as exactly that name, whatever it contains
/// (spaces, capitals, semicolons, quotes, backslashes, comment marks, any language).
/// </summary>
/// <remarks>
/// The server keeps at most 63 bytes of a name and cuts a longer one without a word when it reads the SQL. A name from the catalog is never longer. A name that a person typed
/// can be, and then names whatever object carries the cut name; a caller that takes names from people must check the length against the server's encoding, which only the server knows.
/// </remarks>
public static class PostgreSqlIdentifier
{
	/// <summary>
	/// Whether <paramref name="name"/> can be written as a name: it is not empty, has no NUL character, which PostgreSQL cannot receive, and is valid text. Half of a surrogate pair is not
	/// valid text; the driver would replace it with another character on its way to the server, and the name would then be a different one.
	/// </summary>
	public static bool IsName(string? name)
		=> !string.IsNullOrEmpty(name) && !name.Contains('\0') && !HasUnpairedSurrogate(name);

	/// <summary>The name for use in SQL text: <c>a"b</c> becomes <c>"a""b"</c>.</summary>
	/// <exception cref="ArgumentException">The name is not a possible name, see <see cref="IsName"/>.</exception>
	public static string Quote(string name)
	{
		ThrowIfNotAName(name);
		return string.Concat("\"", name.Replace("\"", "\"\"", StringComparison.Ordinal), "\"");
	}

	/// <summary>The name of an object in a schema for use in SQL text: <c>"schema"."name"</c>.</summary>
	/// <exception cref="ArgumentException">A name is not a possible name, see <see cref="IsName"/>.</exception>
	public static string Qualify(string schema, string name)
		=> string.Concat(Quote(schema), ".", Quote(name));

	internal static void ThrowIfNotAName(string? name, [CallerArgumentExpression(nameof(name))] string? parameterName = null)
	{
		ArgumentNullException.ThrowIfNull(name, parameterName);

		if (name.Length is 0)
			throw new ArgumentException("A name must not be empty.", parameterName);

		if (name.Contains('\0'))
			throw new ArgumentException("A name must not contain NUL characters; PostgreSQL cannot receive them.", parameterName);

		if (HasUnpairedSurrogate(name))
			throw new ArgumentException("A name must be valid text; it has half of a surrogate pair.", parameterName);
	}

	/// <summary>Whether the text has a high surrogate that no low one follows, or a low one that no high one precedes.</summary>
	internal static bool HasUnpairedSurrogate(string text)
	{
		for (int i = 0; i < text.Length; i++)
		{
			char c = text[i];
			if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
				i++;
			else if (char.IsSurrogate(c))
				return true;
		}

		return false;
	}
}
