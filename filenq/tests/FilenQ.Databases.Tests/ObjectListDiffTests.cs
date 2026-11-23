// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Databases.Tests;

/// <summary>How a window finds out which rows of its list stay, which go and which are new.</summary>
[TestClass]
public sealed class ObjectListDiffTests
{
	private static ObjectNodeKey Key(string name)
		=> ObjectNodeKey.ForRelation("public", name);

	private static ObjectExplorerRow Row(string name)
		=> new(Key(name), 2, IsExpandable: false, IsExpanded: false, IsSelected: false);

	private static ObjectNodeKey[] Keys(params string[] names)
		=> [.. names.Select(Key)];

	private static ObjectExplorerRow[] Rows(params string[] names)
		=> [.. names.Select(Row)];

	/// <summary>What a window does with an edit: keeps the prefix, drops the removed rows, puts the inserted ones in and keeps the suffix.</summary>
	private static string[] Apply(ObjectNodeKey[] shown, ObjectExplorerRow[] rows, ObjectListEdit edit)
	{
		List<string> result = [];

		result.AddRange(shown.Take(edit.Prefix).Select(static key => key.Name));
		result.AddRange(rows.Skip(edit.Prefix).Take(edit.Inserted).Select(static row => row.Key.Name));
		result.AddRange(shown.Skip(shown.Length - edit.Suffix).Select(static key => key.Name));

		return [.. result];
	}

	[TestMethod]
	public void The_same_rows_in_the_same_order_are_an_empty_edit_that_keeps_every_row()
	{
		ObjectListEdit edit = ObjectListDiff.Between(Keys("a", "b", "c"), Rows("a", "b", "c"));

		Assert.AreEqual(new ObjectListEdit(3, 0, 0, 0), edit);
		Assert.IsTrue(edit.IsEmpty);
	}

	[TestMethod]
	public void Two_empty_lists_are_an_empty_edit()
	{
		ObjectListEdit edit = ObjectListDiff.Between([], []);

		Assert.AreEqual(new ObjectListEdit(0, 0, 0, 0), edit);
		Assert.IsTrue(edit.IsEmpty);
	}

	[TestMethod]
	public void Rows_that_appear_in_the_middle_are_one_block_of_inserted_rows()
	{
		ObjectListEdit edit = ObjectListDiff.Between(Keys("a", "b", "c"), Rows("a", "b", "x", "y", "c"));

		Assert.AreEqual(new ObjectListEdit(2, 0, 2, 1), edit);
		Assert.IsFalse(edit.IsEmpty);
	}

	[TestMethod]
	public void Rows_that_disappear_from_the_middle_are_one_block_of_removed_rows()
	{
		ObjectListEdit edit = ObjectListDiff.Between(Keys("a", "x", "y", "z", "b"), Rows("a", "b"));

		Assert.AreEqual(new ObjectListEdit(1, 3, 0, 1), edit);
		Assert.IsFalse(edit.IsEmpty, "rows were taken out and none were put in: that is a change");
	}

	[TestMethod]
	public void Rows_that_are_added_at_the_end_or_at_the_start_leave_the_rest_where_it_is()
	{
		Assert.AreEqual(new ObjectListEdit(2, 0, 1, 0), ObjectListDiff.Between(Keys("a", "b"), Rows("a", "b", "c")));
		Assert.AreEqual(new ObjectListEdit(0, 0, 1, 2), ObjectListDiff.Between(Keys("b", "c"), Rows("a", "b", "c")));
	}

	[TestMethod]
	public void Rows_that_are_taken_from_the_end_or_from_the_start_leave_the_rest_where_it_is()
	{
		Assert.AreEqual(new ObjectListEdit(2, 1, 0, 0), ObjectListDiff.Between(Keys("a", "b", "c"), Rows("a", "b")));
		Assert.AreEqual(new ObjectListEdit(0, 1, 0, 2), ObjectListDiff.Between(Keys("a", "b", "c"), Rows("b", "c")));
	}

	[TestMethod]
	public void Lists_with_nothing_in_common_replace_everything()
	{
		Assert.AreEqual(new ObjectListEdit(0, 2, 3, 0), ObjectListDiff.Between(Keys("a", "b"), Rows("x", "y", "z")));
	}

	[TestMethod]
	public void An_empty_list_that_is_filled_inserts_everything_and_a_list_that_is_emptied_removes_everything()
	{
		Assert.AreEqual(new ObjectListEdit(0, 0, 3, 0), ObjectListDiff.Between([], Rows("a", "b", "c")));
		Assert.AreEqual(new ObjectListEdit(0, 3, 0, 0), ObjectListDiff.Between(Keys("a", "b", "c"), []));
	}

	[TestMethod]
	public void A_row_that_changed_in_place_but_keeps_its_key_is_the_same_row()
	{
		// The row of a schema that was opened has the same key as before: the window updates it, it does not replace it.
		ObjectExplorerRow open = new(ObjectNodeKey.ForSchema("public"), 0, IsExpandable: true, IsExpanded: true, IsSelected: true);

		Assert.AreEqual(new ObjectListEdit(1, 0, 0, 0), ObjectListDiff.Between([ObjectNodeKey.ForSchema("public")], [open]));
	}

	[TestMethod]
	public void The_prefix_and_the_suffix_never_overlap_when_a_row_is_repeated()
	{
		// "a" at both ends: the suffix must not take a row that the prefix has taken already.
		ObjectListEdit edit = ObjectListDiff.Between(Keys("a"), Rows("a", "a"));

		Assert.AreEqual(1, edit.Prefix + edit.Suffix);
		Assert.AreEqual(1, edit.Inserted);
		CollectionAssert.AreEqual(new[] { "a", "a" }, Apply(Keys("a"), Rows("a", "a"), edit));
	}

	[TestMethod]
	public void An_edit_turns_the_list_that_is_shown_into_the_list_that_is_wanted_for_any_two_lists()
	{
		Random random = new(2024);
		string[] names = ["a", "b", "c", "d", "e", "f"];

		for (int round = 0; round < 5_000; round++)
		{
			string[] before = [.. Enumerable.Range(0, random.Next(0, 9)).Select(_ => names[random.Next(names.Length)])];
			string[] after = [.. Enumerable.Range(0, random.Next(0, 9)).Select(_ => names[random.Next(names.Length)])];

			ObjectNodeKey[] shown = Keys(before);
			ObjectExplorerRow[] rows = Rows(after);
			ObjectListEdit edit = ObjectListDiff.Between(shown, rows);

			CollectionAssert.AreEqual(after, Apply(shown, rows, edit), $"[{string.Join(',', before)}] -> [{string.Join(',', after)}] with {edit}");
			Assert.AreEqual(before.Length, edit.Prefix + edit.Removed + edit.Suffix, "the edit accounts for every row that was shown");
			Assert.AreEqual(after.Length, edit.Prefix + edit.Inserted + edit.Suffix, "the edit accounts for every row that is wanted");
		}
	}

	[TestMethod]
	public void An_edit_keeps_as_many_rows_at_the_start_and_the_end_as_there_are()
	{
		Random random = new(7);
		string[] names = ["a", "b", "c", "d"];

		for (int round = 0; round < 3_000; round++)
		{
			string[] before = [.. Enumerable.Range(0, random.Next(0, 9)).Select(_ => names[random.Next(names.Length)])];
			string[] after = [.. Enumerable.Range(0, random.Next(0, 9)).Select(_ => names[random.Next(names.Length)])];

			ObjectListEdit edit = ObjectListDiff.Between(Keys(before), Rows(after));

			int expectedPrefix = 0;

			while (expectedPrefix < Math.Min(before.Length, after.Length) && before[expectedPrefix] == after[expectedPrefix])
				expectedPrefix++;

			int expectedSuffix = 0;

			while (expectedSuffix < Math.Min(before.Length, after.Length) - expectedPrefix && before[^(expectedSuffix + 1)] == after[^(expectedSuffix + 1)])
				expectedSuffix++;

			Assert.AreEqual(expectedPrefix, edit.Prefix, $"[{string.Join(',', before)}] -> [{string.Join(',', after)}]");
			Assert.AreEqual(expectedSuffix, edit.Suffix, $"[{string.Join(',', before)}] -> [{string.Join(',', after)}]");
		}
	}

	[TestMethod]
	public void Lists_that_are_not_there_are_refused()
	{
		_ = Assert.ThrowsExactly<ArgumentNullException>(() => ObjectListDiff.Between(null!, []));
		_ = Assert.ThrowsExactly<ArgumentNullException>(() => ObjectListDiff.Between([], null!));
	}
}
