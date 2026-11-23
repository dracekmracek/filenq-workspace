// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Databases;
using FilenQ.Sql.PostgreSql;

namespace Files.App.Workspace.Sql
{
	/// <summary>
	/// The names of schemas, tables and columns, and the definitions of indexes and views, come from the server, so they are shown the way a value is: what cannot be seen (a control
	/// character, a character that turns the text around) is written out, so that a name cannot pass for another.
	/// </summary>
	internal static class SqlNames
	{
		/// <summary>The text of a name or a short definition with what cannot be seen written out.</summary>
		public static string Visible(string text)
			=> SqlCellText.Preview(new QueryCell(text, IsTruncated: false)).Text;

		/// <summary>The text of a long definition, kept to <paramref name="maxChars"/> characters.</summary>
		public static string Visible(string text, int maxChars)
			=> SqlCellText.Preview(new QueryCell(text, IsTruncated: false), maxChars).Text;

		/// <summary>The text of a definition or a comment, which has lines: the line breaks and the tabs stay, and the rest that cannot be seen is written out.</summary>
		public static string VisibleLines(string text, int maxChars = SqlCellText.MaxAllowedLinesChars)
			=> SqlCellText.PreviewLines(text, maxChars).Text;

		/// <summary>The name of a relation with its schema, as a person reads it: <c>schema.name</c>, not quoted.</summary>
		public static string Qualified(string schema, string name)
			=> schema.Length is 0 ? Visible(name) : $"{Visible(schema)}.{Visible(name)}";

		/// <summary>
		/// The name quoted so that a statement can use it, for the clipboard. <see langword="null"/> when a name is not one that PostgreSQL can have, so that nothing wrong is copied.
		/// A schema is quoted alone; a relation with its schema.
		/// </summary>
		public static string? ForStatement(string schema, string? relation = null)
		{
			if (!PostgreSqlIdentifier.IsName(schema))
				return null;

			if (relation is null)
				return PostgreSqlIdentifier.Quote(schema);

			return PostgreSqlIdentifier.IsName(relation) ? PostgreSqlIdentifier.Qualify(schema, relation) : null;
		}
	}
}
