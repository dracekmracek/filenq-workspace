// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace Files.App.Workspace.Sql
{
	/// <summary>
	/// One line of the structure of an object: a column, an index or a constraint, as three texts that the line shows next to each other. The texts are worked out once, from what the
	/// catalog says, so that the list can show a thousand lines without working anything out while it scrolls.
	/// </summary>
	internal sealed class SqlDetailLine(string name, string kind, string info, string? tooltip)
	{
		/// <summary>The name of the column, the index or the constraint.</summary>
		public string Name { get; } = name;

		/// <summary>The type of a column, what kind of constraint it is, or what an index is.</summary>
		public string Kind { get; } = kind;

		/// <summary>The rest: what a column is and does, how an index is made, what a constraint demands.</summary>
		public string Info { get; } = info;

		/// <summary>What the line says in full when the pointer rests on it; <see langword="null"/> when the line says it all.</summary>
		public string? Tooltip { get; } = tooltip;

		/// <summary>A line that is not a control is announced from its text; without this a screen reader would read the name of the type.</summary>
		public override string ToString()
			=> string.Join(", ", new[] { Name, Kind, Info }.Where(static text => text.Length > 0));
	}
}
