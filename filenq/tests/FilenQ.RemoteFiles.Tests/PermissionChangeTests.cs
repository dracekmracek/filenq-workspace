// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.RemoteFiles.Tests;

/// <summary>What a change of permissions does to the bits of an item: pure arithmetic on the twelve bits, with no server.</summary>
[TestClass]
public sealed class PermissionChangeTests
{
	private static readonly RemoteEntryKind[] Kinds = [RemoteEntryKind.File, RemoteEntryKind.Directory, RemoteEntryKind.SymbolicLink, RemoteEntryKind.Other];

	/// <summary>The modes that tests start from: none, all, the usual ones, each bit alone, and mixtures with special bits.</summary>
	private static readonly int[] Samples = [0, 0xFFF, Oct("644"), Oct("755"), Oct("600"), Oct("4755"), Oct("2775"), Oct("1777"), 0x555, 0xAAA, 0x001, 0x008, 0x040, 0x200, 0x400, 0x800];

	private static int Oct(string octal)
		=> Convert.ToInt32(octal, 8);

	private static string O(int mode)
		=> Convert.ToString(mode, 8);

	[TestMethod]
	public void The_change_that_does_nothing_is_empty_and_changes_nothing()
	{
		Assert.IsTrue(PermissionChange.None.IsEmpty);
		Assert.IsTrue(new PermissionChange().IsEmpty);
		Assert.IsTrue(PermissionChange.Of(0, 0).IsEmpty);
		Assert.IsTrue(PermissionChange.Difference(Oct("755"), Oct("755")).IsEmpty);

		foreach (int mode in Samples)
		{
			foreach (RemoteEntryKind kind in Kinds)
				Assert.AreEqual(mode, PermissionChange.None.ApplyTo(mode, kind));
		}
	}

	[TestMethod]
	[DataRow(1, 0, 0)]
	[DataRow(0, 1, 0)]
	[DataRow(0, 0, 1)]
	public void A_change_with_anything_in_it_is_not_empty(int set, int clear, int whereUseful)
		=> Assert.IsFalse(PermissionChange.Of(set, clear, whereUseful).IsEmpty);

	[TestMethod]
	[DataRow("755", "644", "755")]
	[DataRow("644", "755", "644")]
	[DataRow("000", "777", "000")]
	[DataRow("777", "000", "777")]
	[DataRow("4755", "644", "4755")]
	[DataRow("755", "7777", "755")]
	[DataRow("1777", "755", "1777")]
	public void Exact_gives_the_mode_whatever_the_item_has(string wanted, string current, string expected)
	{
		PermissionChange change = PermissionChange.Exact(Oct(wanted));

		foreach (RemoteEntryKind kind in Kinds)
			Assert.AreEqual(Oct(expected), change.ApplyTo(Oct(current), kind), kind.ToString());
	}

	[TestMethod]
	public void Exact_gives_every_mode_from_every_start()
	{
		for (int wanted = 0; wanted <= UnixPermissions.AllBits; wanted++)
		{
			PermissionChange change = PermissionChange.Exact(wanted);

			foreach (int current in Samples)
				Assert.AreEqual(wanted, change.ApplyTo(current, RemoteEntryKind.File), $"{O(wanted)} on {O(current)}");
		}
	}

	[TestMethod]
	public void Exact_sets_the_bits_of_the_mode_and_clears_all_others()
	{
		PermissionChange change = PermissionChange.Exact(Oct("4750"));

		Assert.AreEqual(Oct("4750"), change.Set);
		Assert.AreEqual(UnixPermissions.AllBits & ~Oct("4750"), change.Clear);
		Assert.AreEqual(0, change.SetWhereUseful);
	}

	[TestMethod]
	public void Difference_applied_to_the_item_it_was_made_for_gives_the_new_mode()
	{
		foreach (int from in Samples)
		{
			foreach (int to in Samples)
				Assert.AreEqual(to, PermissionChange.Difference(from, to).ApplyTo(from, RemoteEntryKind.File), $"{O(from)} to {O(to)}");
		}
	}

	[TestMethod]
	public void Difference_leaves_every_bit_that_the_user_did_not_touch_alone()
	{
		foreach (int from in Samples)
		{
			foreach (int to in Samples)
			{
				PermissionChange change = PermissionChange.Difference(from, to);
				int touched = from ^ to;

				foreach (int other in Samples)
				{
					int result = change.ApplyTo(other, RemoteEntryKind.File);

					Assert.AreEqual(0, (result ^ other) & ~touched, $"{O(from)} to {O(to)} on {O(other)} changed an untouched bit");
					Assert.AreEqual(to & touched, result & touched, $"{O(from)} to {O(to)} on {O(other)} left a touched bit");
				}
			}
		}
	}

	[TestMethod]
	public void Difference_sets_what_was_added_and_clears_what_was_removed()
	{
		PermissionChange change = PermissionChange.Difference(Oct("644"), Oct("750"));

		Assert.AreEqual(Oct("750") & ~Oct("644"), change.Set);
		Assert.AreEqual(Oct("644") & ~Oct("750"), change.Clear);
		Assert.AreEqual(0, change.SetWhereUseful);

		// Taking the group's write bit away from a mixed tree: what has no such bit is as it was.
		PermissionChange noGroupWrite = PermissionChange.Difference(Oct("664"), Oct("644"));
		Assert.AreEqual(Oct("755"), noGroupWrite.ApplyTo(Oct("775"), RemoteEntryKind.Directory));
		Assert.AreEqual(Oct("644"), noGroupWrite.ApplyTo(Oct("644"), RemoteEntryKind.File));
		Assert.AreEqual(Oct("444"), noGroupWrite.ApplyTo(Oct("464"), RemoteEntryKind.File));
	}

	[TestMethod]
	public void Of_keeps_what_it_is_given()
	{
		PermissionChange change = PermissionChange.Of(Oct("600"), Oct("077"), Oct("111"));

		Assert.AreEqual(Oct("600"), change.Set);
		Assert.AreEqual(Oct("077"), change.Clear);
		Assert.AreEqual(Oct("111"), change.SetWhereUseful);
	}

	[TestMethod]
	public void A_change_clears_before_it_sets()
	{
		// The same bit cannot be in both, but the bits that "where useful" sets may be among those that are cleared: the clearing comes first, and it is the setting that stays.
		PermissionChange change = PermissionChange.Of(0, Oct("111"), Oct("100"));

		Assert.AreEqual(Oct("744"), change.ApplyTo(Oct("755"), RemoteEntryKind.Directory));
		Assert.AreEqual(Oct("744"), change.ApplyTo(Oct("655"), RemoteEntryKind.File), "655 has execute bits for the group and the others, which makes it executable already");
		Assert.AreEqual(Oct("644"), change.ApplyTo(Oct("644"), RemoteEntryKind.File), "644 has none");
	}

	[TestMethod]
	[DataRow(-1, 0, 0)]
	[DataRow(0, -1, 0)]
	[DataRow(0, 0, -1)]
	[DataRow(0x1000, 0, 0)]
	[DataRow(0, 0x1000, 0)]
	[DataRow(0, 0, 0x1000)]
	[DataRow(0, 0, 0x100)]
	[DataRow(0, 0, 0x002)]
	[DataRow(0, 0, 0x200)]
	[DataRow(0, 0, 0x1B6)]
	public void Of_refuses_values_that_are_not_what_they_are_said_to_be(int set, int clear, int whereUseful)
		=> _ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PermissionChange.Of(set, clear, whereUseful));

	[TestMethod]
	public void Of_refuses_a_bit_that_is_both_set_and_cleared()
	{
		_ = Assert.ThrowsExactly<ArgumentException>(() => PermissionChange.Of(Oct("100"), Oct("100")));
		_ = Assert.ThrowsExactly<ArgumentException>(() => PermissionChange.Of(Oct("644"), Oct("004")));

		// Next to each other is fine.
		_ = PermissionChange.Of(Oct("644"), Oct("133"));
	}

	[TestMethod]
	public void Exact_and_Difference_and_ApplyTo_refuse_what_is_not_a_mode()
	{
		_ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PermissionChange.Exact(-1));
		_ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PermissionChange.Exact(0x1000));
		_ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PermissionChange.Difference(-1, 0));
		_ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PermissionChange.Difference(0, 0x1000));
		_ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PermissionChange.None.ApplyTo(-1, RemoteEntryKind.File));
		_ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PermissionChange.None.ApplyTo(0x1000, RemoteEntryKind.File));

		// The edges are fine.
		_ = PermissionChange.Exact(0);
		_ = PermissionChange.Exact(UnixPermissions.AllBits);
		_ = PermissionChange.None.ApplyTo(UnixPermissions.AllBits, RemoteEntryKind.File);
	}

	[TestMethod]
	[DataRow("600", RemoteEntryKind.Directory, "711")]
	[DataRow("644", RemoteEntryKind.File, "644")]
	[DataRow("700", RemoteEntryKind.File, "711")]
	[DataRow("010", RemoteEntryKind.File, "111")]
	[DataRow("001", RemoteEntryKind.File, "111")]
	[DataRow("644", RemoteEntryKind.SymbolicLink, "644")]
	[DataRow("644", RemoteEntryKind.Other, "644")]
	[DataRow("700", RemoteEntryKind.Other, "711")]
	public void Execute_bits_where_useful_go_to_folders_and_to_items_that_are_executable_already(string current, RemoteEntryKind kind, string expected)
	{
		PermissionChange change = PermissionChange.Of(0, 0, Oct("111"));

		Assert.AreEqual(Oct(expected), change.ApplyTo(Oct(current), kind));
	}

	[TestMethod]
	public void Executable_already_is_judged_by_the_bits_before_the_change()
	{
		// The change takes the execute bit of the owner away and sets the execute bits of the others where useful: the file was executable before, so it stays so.
		PermissionChange change = PermissionChange.Of(0, Oct("100"), Oct("001"));

		Assert.AreEqual(Oct("601"), change.ApplyTo(Oct("700"), RemoteEntryKind.File));
		Assert.AreEqual(Oct("600"), change.ApplyTo(Oct("600"), RemoteEntryKind.File));
		Assert.AreEqual(Oct("601"), change.ApplyTo(Oct("700"), RemoteEntryKind.Directory));
		Assert.AreEqual(Oct("601"), change.ApplyTo(Oct("600"), RemoteEntryKind.Directory));
	}

	[TestMethod]
	public void WithExecuteWhereUseful_moves_the_execute_bits_and_nothing_else()
	{
		PermissionChange exact = PermissionChange.Exact(Oct("4755")).WithExecuteWhereUseful();

		Assert.AreEqual(Oct("4644"), exact.Set);
		Assert.AreEqual(UnixPermissions.AllBits & ~Oct("4755"), exact.Clear);
		Assert.AreEqual(Oct("111"), exact.SetWhereUseful);

		PermissionChange already = PermissionChange.Of(Oct("644"), Oct("002"), Oct("100")).WithExecuteWhereUseful();

		Assert.AreEqual(Oct("644"), already.Set);
		Assert.AreEqual(Oct("002"), already.Clear);
		Assert.AreEqual(Oct("100"), already.SetWhereUseful, "what was conditional stays so");
		Assert.AreEqual(PermissionChange.None, PermissionChange.None.WithExecuteWhereUseful());
	}

	[TestMethod]
	public void Exact_755_with_execute_where_useful_is_what_chmod_u_rwX_go_rX_gives()
	{
		PermissionChange change = PermissionChange.Exact(Oct("755")).WithExecuteWhereUseful();

		Assert.AreEqual(Oct("644"), change.ApplyTo(Oct("666"), RemoteEntryKind.File));
		Assert.AreEqual(Oct("644"), change.ApplyTo(Oct("000"), RemoteEntryKind.File));
		Assert.AreEqual(Oct("755"), change.ApplyTo(Oct("600"), RemoteEntryKind.Directory));
		Assert.AreEqual(Oct("755"), change.ApplyTo(Oct("000"), RemoteEntryKind.Directory));
		Assert.AreEqual(Oct("755"), change.ApplyTo(Oct("700"), RemoteEntryKind.File));
		Assert.AreEqual(Oct("755"), change.ApplyTo(Oct("777"), RemoteEntryKind.File));
		Assert.AreEqual(Oct("755"), change.ApplyTo(Oct("4711"), RemoteEntryKind.File), "the special bits are cleared as in any exact mode");
	}

	[TestMethod]
	public void A_mode_without_execute_bits_with_execute_where_useful_clears_them_everywhere()
	{
		PermissionChange change = PermissionChange.Exact(Oct("644")).WithExecuteWhereUseful();

		Assert.AreEqual(0, change.SetWhereUseful);
		Assert.AreEqual(Oct("644"), change.ApplyTo(Oct("755"), RemoteEntryKind.File));
		Assert.AreEqual(Oct("644"), change.ApplyTo(Oct("755"), RemoteEntryKind.Directory));
	}

	[TestMethod]
	public void A_change_is_equal_to_another_one_with_the_same_numbers()
	{
		Assert.AreEqual(PermissionChange.Exact(Oct("750")), PermissionChange.Exact(Oct("750")));
		Assert.AreNotEqual(PermissionChange.Exact(Oct("750")), PermissionChange.Exact(Oct("751")));
		Assert.AreEqual(PermissionChange.Of(1, 2, 0), PermissionChange.Of(1, 2));
	}

	[TestMethod]
	public void A_result_adds_up_everything_that_was_looked_at()
	{
		PermissionChangeResult result = new(Changed: 1, Unchanged: 2, LinksSkipped: 4, OthersSkipped: 8, FailuresTotal: 16, Failures: []);

		Assert.AreEqual(31, result.Visited);
		Assert.IsFalse(result.Succeeded);
		Assert.IsTrue(new PermissionChangeResult(1, 2, 4, 8, 0, []).Succeeded);
		Assert.IsFalse(new PermissionChangeResult(1, 2, 4, 8, 1, []).Succeeded, "one failure is a failure");
	}

	[TestMethod]
	public void The_defaults_of_the_options_are_the_item_alone_and_everything_inside_when_asked_for()
	{
		PermissionChangeOptions options = new();

		Assert.IsFalse(options.Recursive);
		Assert.AreEqual(PermissionTargets.All, options.Targets);
		PermissionTargets files = PermissionTargets.Files;
		Assert.AreEqual(PermissionTargets.All, files | PermissionTargets.Folders, "everything is files and folders");
		Assert.AreEqual(PermissionTargets.None, files & PermissionTargets.Folders, "and nothing is neither");
	}
}
