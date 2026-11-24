// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Sql.PostgreSql;

/// <summary>
/// What a window needs to know about the text of a request before it offers something that depends on it, answered by the same reader of statements that the session uses, so that an
/// offer is never made for a text that the session then refuses.
/// </summary>
public static class PostgreSqlStatementText
{
	/// <summary>
	/// Whether <paramref name="sql"/> is a text that <see cref="PostgreSqlSession.StreamStatementAsync"/> accepts: exactly one statement, which is not empty and holds no NUL character. A request with several
	/// statements has several results, so its rows cannot be streamed as one.
	/// </summary>
	/// <param name="sql">The text, as it was sent to the server; <see langword="null"/> is not a statement.</param>
	public static bool IsOneStatement(string? sql)
		=> !string.IsNullOrWhiteSpace(sql) && !sql.Contains('\0') && SqlStatements.CountStatements(sql) is 1;
}
