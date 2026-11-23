// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Databases;

/// <summary>
/// How the list that a window shows becomes the list that the explorer describes now: the first <see cref="Prefix"/> rows and the last <see cref="Suffix"/> rows stay where they are, the
/// <see cref="Removed"/> rows between them are taken out, and <see cref="Inserted"/> rows, the ones that the new list has between its prefix and its suffix, take their place.
/// </summary>
/// <remarks>The rows that stay are the same rows: a window updates them in place, so that what the person is doing with them (the keyboard focus, the place in the list) is not lost.</remarks>
public readonly record struct ObjectListEdit(int Prefix, int Removed, int Inserted, int Suffix)
{
	/// <summary>Whether the two lists name the same rows in the same order.</summary>
	public bool IsEmpty => Removed is 0 && Inserted is 0;
}

/// <summary>Works out what changed between two lists of rows, by the identity of the rows.</summary>
public static class ObjectListDiff
{
	/// <summary>
	/// Finds the rows that two lists have in common at their start and at their end. Opening or closing a schema or a group, which is what a person does most, adds or removes one block of
	/// rows in the middle, and this finds exactly that block; a change that is not of that kind shows up as a bigger block, never as a wrong one.
	/// </summary>
	/// <param name="shown">The keys of the rows that the window shows, in order.</param>
	/// <param name="rows">The rows that it is to show.</param>
	public static ObjectListEdit Between(IReadOnlyList<ObjectNodeKey> shown, IReadOnlyList<ObjectExplorerRow> rows)
	{
		ArgumentNullException.ThrowIfNull(shown);
		ArgumentNullException.ThrowIfNull(rows);

		int shared = Math.Min(shown.Count, rows.Count);
		int prefix = 0;

		while (prefix < shared && shown[prefix] == rows[prefix].Key)
			prefix++;

		int suffix = 0;

		while (suffix < shared - prefix && shown[shown.Count - 1 - suffix] == rows[rows.Count - 1 - suffix].Key)
			suffix++;

		return new ObjectListEdit(prefix, shown.Count - prefix - suffix, rows.Count - prefix - suffix, suffix);
	}
}
