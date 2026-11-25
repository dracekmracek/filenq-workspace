// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles;

namespace FilenQ.Remote.Tests;

/// <summary>The state of the permission editor of the details pane: the boxes, the octal field, and the request that applying an edit makes. Pure logic, no server.</summary>
[TestClass]
public sealed class PermissionEditorTests
{
	private static int Oct(string digits)
		=> Convert.ToInt32(digits, 8);

	private static string O(int mode)
		=> Convert.ToString(mode, 8);

	// ---- What the editor starts with ----

	[TestMethod]
	[DataRow("644", RemoteEntryKind.File, "644", "-rw-r--r--")]
	[DataRow("755", RemoteEntryKind.Directory, "755", "drwxr-xr-x")]
	[DataRow("4755", RemoteEntryKind.File, "4755", "-rwsr-xr-x")]
	[DataRow("1777", RemoteEntryKind.Directory, "1777", "drwxrwxrwt")]
	[DataRow("2770", RemoteEntryKind.Directory, "2770", "drwxrws---")]
	[DataRow("0", RemoteEntryKind.File, "000", "----------")]
	[DataRow("7777", RemoteEntryKind.File, "7777", "-rwsrwsrwt")]
	public void A_new_editor_shows_the_permissions_of_the_item_and_has_nothing_to_apply(string mode, RemoteEntryKind kind, string octal, string symbolic)
	{
		PermissionEditor editor = new(Oct(mode), kind);

		Assert.AreEqual(Oct(mode), editor.Mode);
		Assert.AreEqual(Oct(mode), editor.OriginalMode);
		Assert.AreEqual(kind, editor.Kind);
		Assert.AreEqual(octal, editor.Octal);
		Assert.AreEqual(symbolic, editor.Symbolic);
		Assert.IsFalse(editor.IsEdited);
		Assert.IsFalse(editor.CanApply);
		Assert.IsFalse(editor.Recursive);
		Assert.AreEqual(PermissionRecursion.ChangedOnly, editor.Recursion);
		Assert.AreEqual(PermissionTargets.All, editor.Targets);
		Assert.IsTrue(editor.ExecuteOnlyWhereUseful);
	}

	[TestMethod]
	[DataRow(-1)]
	[DataRow(0x1000)]
	[DataRow(0xFFFF)]
	[DataRow(int.MaxValue)]
	[DataRow(int.MinValue)]
	public void A_mode_that_is_not_a_mode_is_refused(int mode)
	{
		ArgumentOutOfRangeException refused = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new PermissionEditor(mode, RemoteEntryKind.File));

		Assert.AreEqual("mode", refused.ParamName);
	}

	[TestMethod]
	public void The_edges_of_the_modes_that_are_accepted_are_zero_and_all_twelve_bits()
	{
		Assert.AreEqual(0, new PermissionEditor(0, RemoteEntryKind.File).Mode);
		Assert.AreEqual(0xFFF, new PermissionEditor(0xFFF, RemoteEntryKind.File).Mode);
	}

	[TestMethod]
	public void A_kind_that_is_not_known_is_refused()
	{
		ArgumentOutOfRangeException refused = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new PermissionEditor(Oct("644"), (RemoteEntryKind)99));

		Assert.AreEqual("kind", refused.ParamName);
	}

	// ---- The boxes ----

	[TestMethod]
	[DataRow(PermissionClass.Owner, PermissionAccess.Read, "400")]
	[DataRow(PermissionClass.Owner, PermissionAccess.Write, "200")]
	[DataRow(PermissionClass.Owner, PermissionAccess.Execute, "100")]
	[DataRow(PermissionClass.Group, PermissionAccess.Read, "040")]
	[DataRow(PermissionClass.Group, PermissionAccess.Write, "020")]
	[DataRow(PermissionClass.Group, PermissionAccess.Execute, "010")]
	[DataRow(PermissionClass.Others, PermissionAccess.Read, "004")]
	[DataRow(PermissionClass.Others, PermissionAccess.Write, "002")]
	[DataRow(PermissionClass.Others, PermissionAccess.Execute, "001")]
	public void Every_box_switches_exactly_its_own_bit(PermissionClass who, PermissionAccess what, string bit)
	{
		int expected = Oct(bit);

		PermissionEditor empty = new(0, RemoteEntryKind.File);
		Assert.IsFalse(empty.IsAllowed(who, what));

		empty.SetAllowed(who, what, true);
		Assert.AreEqual(expected, empty.Mode, "on, from nothing");
		Assert.IsTrue(empty.IsAllowed(who, what));

		PermissionEditor full = new(Oct("7777"), RemoteEntryKind.File);
		Assert.IsTrue(full.IsAllowed(who, what));

		full.SetAllowed(who, what, false);
		Assert.AreEqual(Oct("7777") & ~expected, full.Mode, "off, from everything: the special bits stay");
		Assert.IsFalse(full.IsAllowed(who, what));

		// Setting what is set changes nothing, in both directions.
		empty.SetAllowed(who, what, true);
		full.SetAllowed(who, what, false);
		Assert.AreEqual(expected, empty.Mode);
		Assert.AreEqual(Oct("7777") & ~expected, full.Mode);
	}

	[TestMethod]
	public void Each_box_tells_only_about_its_own_bit()
	{
		PermissionEditor editor = new(Oct("640"), RemoteEntryKind.File);

		bool[] actual =
		[
			editor.IsAllowed(PermissionClass.Owner, PermissionAccess.Read),
			editor.IsAllowed(PermissionClass.Owner, PermissionAccess.Write),
			editor.IsAllowed(PermissionClass.Owner, PermissionAccess.Execute),
			editor.IsAllowed(PermissionClass.Group, PermissionAccess.Read),
			editor.IsAllowed(PermissionClass.Group, PermissionAccess.Write),
			editor.IsAllowed(PermissionClass.Group, PermissionAccess.Execute),
			editor.IsAllowed(PermissionClass.Others, PermissionAccess.Read),
			editor.IsAllowed(PermissionClass.Others, PermissionAccess.Write),
			editor.IsAllowed(PermissionClass.Others, PermissionAccess.Execute),
		];

		CollectionAssert.AreEqual(new[] { true, true, false, true, false, false, false, false, false }, actual);
	}

	[TestMethod]
	[DataRow(PermissionSpecialBit.SetUserId, "4000")]
	[DataRow(PermissionSpecialBit.SetGroupId, "2000")]
	[DataRow(PermissionSpecialBit.Sticky, "1000")]
	public void Every_special_bit_switches_exactly_its_own_bit(PermissionSpecialBit bit, string value)
	{
		int expected = Oct(value);

		PermissionEditor empty = new(0, RemoteEntryKind.Directory);
		Assert.IsFalse(empty.IsSet(bit));

		empty.SetSpecial(bit, true);
		Assert.AreEqual(expected, empty.Mode);
		Assert.IsTrue(empty.IsSet(bit));

		PermissionEditor full = new(Oct("7777"), RemoteEntryKind.Directory);
		Assert.IsTrue(full.IsSet(bit));

		full.SetSpecial(bit, false);
		Assert.AreEqual(Oct("7777") & ~expected, full.Mode, "the nine bits stay");
		Assert.IsFalse(full.IsSet(bit));
	}

	[TestMethod]
	public void A_box_that_is_switched_back_leaves_the_editor_as_it_was()
	{
		PermissionEditor editor = new(Oct("644"), RemoteEntryKind.File);

		editor.SetAllowed(PermissionClass.Group, PermissionAccess.Write, true);
		Assert.IsTrue(editor.IsEdited);
		Assert.IsTrue(editor.CanApply);

		editor.SetAllowed(PermissionClass.Group, PermissionAccess.Write, false);
		Assert.IsFalse(editor.IsEdited);
		Assert.IsFalse(editor.CanApply);
	}

	[TestMethod]
	public void Reset_shows_the_permissions_the_item_had_and_keeps_the_choices_about_the_folder()
	{
		PermissionEditor editor = new(Oct("755"), RemoteEntryKind.Directory) { Recursive = true, Recursion = PermissionRecursion.ExactlyThese, Targets = PermissionTargets.Files };

		editor.SetAllowed(PermissionClass.Others, PermissionAccess.Read, false);
		editor.SetSpecial(PermissionSpecialBit.Sticky, true);
		Assert.IsTrue(editor.IsEdited);

		editor.Reset();

		Assert.AreEqual(Oct("755"), editor.Mode);
		Assert.IsFalse(editor.IsEdited);
		Assert.IsTrue(editor.Recursive);
		Assert.AreEqual(PermissionRecursion.ExactlyThese, editor.Recursion);
		Assert.AreEqual(PermissionTargets.Files, editor.Targets);
	}

	[TestMethod]
	public void A_box_or_a_bit_that_does_not_exist_is_refused()
	{
		PermissionEditor editor = new(Oct("644"), RemoteEntryKind.File);

		_ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => editor.IsAllowed((PermissionClass)9, PermissionAccess.Read));
		_ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => editor.IsAllowed(PermissionClass.Owner, (PermissionAccess)9));
		_ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => editor.SetAllowed((PermissionClass)9, PermissionAccess.Read, true));
		_ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => editor.SetAllowed(PermissionClass.Owner, (PermissionAccess)9, true));
		_ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => editor.IsSet((PermissionSpecialBit)9));
		_ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => editor.SetSpecial((PermissionSpecialBit)9, true));
		Assert.AreEqual(Oct("644"), editor.Mode, "nothing was changed by the refusals");
	}

	// ---- The octal field ----

	[TestMethod]
	[DataRow("755", "755")]
	[DataRow("0755", "755")]
	[DataRow("4755", "4755")]
	[DataRow("1777", "1777")]
	[DataRow("7777", "7777")]
	[DataRow("0", "000")]
	[DataRow("00", "000")]
	[DataRow("000", "000")]
	[DataRow("7", "007")]
	[DataRow("64", "064")]
	public void The_octal_field_takes_one_to_four_octal_digits(string typed, string shown)
	{
		PermissionEditor editor = new(Oct("600"), RemoteEntryKind.File);

		Assert.IsTrue(editor.TrySetOctal(typed));
		Assert.AreEqual(Convert.ToInt32(typed, 8), editor.Mode, typed);
		Assert.AreEqual(shown, editor.Octal);
	}

	[TestMethod]
	[DataRow("")]
	[DataRow(" ")]
	[DataRow("8")]
	[DataRow("9")]
	[DataRow("789")]
	[DataRow("-1")]
	[DataRow("+7")]
	[DataRow("12345")]
	[DataRow("77777")]
	[DataRow("rwx")]
	[DataRow("0x1ff")]
	[DataRow("7 5")]
	[DataRow(" 755")]
	[DataRow("755 ")]
	[DataRow("٧٥٥")]
	public void Anything_else_in_the_octal_field_changes_nothing(string typed)
	{
		PermissionEditor editor = new(Oct("640"), RemoteEntryKind.File);

		Assert.IsFalse(editor.TrySetOctal(typed));
		Assert.AreEqual(Oct("640"), editor.Mode);
		Assert.IsFalse(editor.IsEdited);
	}

	[TestMethod]
	public void Nothing_typed_at_all_changes_nothing()
	{
		PermissionEditor editor = new(Oct("640"), RemoteEntryKind.File);

		Assert.IsFalse(editor.TrySetOctal(null));
		Assert.AreEqual(Oct("640"), editor.Mode);
	}

	[TestMethod]
	public void The_octal_field_and_the_boxes_show_the_same_permissions()
	{
		PermissionEditor editor = new(0, RemoteEntryKind.Directory);

		Assert.IsTrue(editor.TrySetOctal("2754"));

		Assert.IsTrue(editor.IsAllowed(PermissionClass.Owner, PermissionAccess.Read));
		Assert.IsTrue(editor.IsAllowed(PermissionClass.Owner, PermissionAccess.Write));
		Assert.IsTrue(editor.IsAllowed(PermissionClass.Owner, PermissionAccess.Execute));
		Assert.IsTrue(editor.IsAllowed(PermissionClass.Group, PermissionAccess.Read));
		Assert.IsFalse(editor.IsAllowed(PermissionClass.Group, PermissionAccess.Write));
		Assert.IsTrue(editor.IsAllowed(PermissionClass.Group, PermissionAccess.Execute));
		Assert.IsTrue(editor.IsAllowed(PermissionClass.Others, PermissionAccess.Read));
		Assert.IsFalse(editor.IsAllowed(PermissionClass.Others, PermissionAccess.Write));
		Assert.IsFalse(editor.IsAllowed(PermissionClass.Others, PermissionAccess.Execute));
		Assert.IsTrue(editor.IsSet(PermissionSpecialBit.SetGroupId));
		Assert.IsFalse(editor.IsSet(PermissionSpecialBit.SetUserId));
		Assert.IsFalse(editor.IsSet(PermissionSpecialBit.Sticky));
		Assert.AreEqual("drwxr-sr--", editor.Symbolic);
		Assert.AreEqual("2754", editor.Octal);
	}

	// ---- What can be recursive ----

	[TestMethod]
	[DataRow(RemoteEntryKind.File)]
	[DataRow(RemoteEntryKind.SymbolicLink)]
	[DataRow(RemoteEntryKind.Other)]
	public void Only_a_folder_can_be_recursive(RemoteEntryKind kind)
	{
		PermissionEditor editor = new(Oct("644"), kind);

		Assert.IsFalse(editor.CanRecurse);
		_ = Assert.ThrowsExactly<InvalidOperationException>(() => editor.Recursive = true);
		Assert.IsFalse(editor.Recursive);

		editor.Recursive = false;
		Assert.IsFalse(editor.Recursive);
	}

	[TestMethod]
	public void A_folder_can_be_recursive_and_can_stop_being_it()
	{
		PermissionEditor editor = new(Oct("755"), RemoteEntryKind.Directory);

		Assert.IsTrue(editor.CanRecurse);

		editor.Recursive = true;
		Assert.IsTrue(editor.Recursive);

		editor.Recursive = false;
		Assert.IsFalse(editor.Recursive);
	}

	[TestMethod]
	[DataRow(PermissionTargets.None)]
	[DataRow(PermissionTargets.Files)]
	[DataRow(PermissionTargets.Folders)]
	[DataRow(PermissionTargets.All)]
	public void The_targets_are_files_and_folders(PermissionTargets targets)
	{
		PermissionEditor editor = new(Oct("755"), RemoteEntryKind.Directory) { Targets = targets };

		Assert.AreEqual(targets, editor.Targets);
	}

	[TestMethod]
	[DataRow(4)]
	[DataRow(8)]
	[DataRow(-1)]
	[DataRow(7)]
	public void Targets_that_are_neither_files_nor_folders_are_refused(int targets)
	{
		PermissionEditor editor = new(Oct("755"), RemoteEntryKind.Directory) { Targets = PermissionTargets.Files };

		_ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => editor.Targets = (PermissionTargets)targets);
		Assert.AreEqual(PermissionTargets.Files, editor.Targets, "the refused value was not taken");
	}

	// ---- When there is something to apply ----

	[TestMethod]
	[DataRow(false, false, PermissionRecursion.ChangedOnly, false)]
	[DataRow(false, false, PermissionRecursion.ExactlyThese, false)]
	[DataRow(true, false, PermissionRecursion.ChangedOnly, true)]
	[DataRow(true, false, PermissionRecursion.ExactlyThese, true)]
	[DataRow(false, true, PermissionRecursion.ChangedOnly, false)]
	[DataRow(false, true, PermissionRecursion.ExactlyThese, true)]
	[DataRow(true, true, PermissionRecursion.ChangedOnly, true)]
	[DataRow(true, true, PermissionRecursion.ExactlyThese, true)]
	public void There_is_something_to_apply_when_the_permissions_were_edited_or_are_to_be_set_everywhere(bool edited, bool recursive, PermissionRecursion recursion, bool expected)
	{
		PermissionEditor editor = new(Oct("755"), RemoteEntryKind.Directory) { Recursive = recursive, Recursion = recursion };

		if (edited)
			editor.SetAllowed(PermissionClass.Group, PermissionAccess.Write, true);

		Assert.AreEqual(expected, editor.CanApply);
	}

	[TestMethod]
	public void An_edit_of_a_file_can_be_applied()
	{
		PermissionEditor editor = new(Oct("644"), RemoteEntryKind.File);
		editor.SetAllowed(PermissionClass.Owner, PermissionAccess.Execute, true);

		Assert.IsTrue(editor.CanApply);
	}

	[TestMethod]
	public void Nothing_to_apply_makes_no_request()
	{
		PermissionEditor editor = new(Oct("644"), RemoteEntryKind.File);

		_ = Assert.ThrowsExactly<InvalidOperationException>(() => editor.CreateRequest());

		PermissionEditor folder = new(Oct("755"), RemoteEntryKind.Directory) { Recursive = true };

		_ = Assert.ThrowsExactly<InvalidOperationException>(() => folder.CreateRequest());
	}

	// ---- The request for one item ----

	[TestMethod]
	public void An_edit_of_one_item_asks_for_exactly_the_permissions_that_are_shown()
	{
		PermissionEditor editor = new(Oct("600"), RemoteEntryKind.File);
		editor.SetAllowed(PermissionClass.Group, PermissionAccess.Read, true);

		PermissionRequest request = editor.CreateRequest();

		Assert.IsFalse(request.Options.Recursive);

		// Whatever the item has when the request arrives, it ends with what the person saw; the special bits that the editor does not show as on are cleared too.
		foreach (string had in new[] { "000", "600", "777", "4755", "7777", "2000" })
			Assert.AreEqual(Oct("640"), request.Change.ApplyTo(Oct(had), RemoteEntryKind.File), $"had {had}");
	}

	[TestMethod]
	public void The_choices_about_what_is_inside_a_folder_do_not_matter_while_it_is_not_recursive()
	{
		PermissionEditor editor = new(Oct("755"), RemoteEntryKind.Directory) { Recursion = PermissionRecursion.ExactlyThese, Targets = PermissionTargets.Files, ExecuteOnlyWhereUseful = false };
		editor.SetAllowed(PermissionClass.Others, PermissionAccess.Read, false);
		editor.SetAllowed(PermissionClass.Others, PermissionAccess.Execute, false);

		PermissionRequest request = editor.CreateRequest();

		Assert.IsFalse(request.Options.Recursive);
		Assert.AreEqual(PermissionTargets.All, request.Options.Targets);
		Assert.AreEqual(Oct("750"), request.Change.ApplyTo(Oct("777"), RemoteEntryKind.Directory));
		Assert.AreEqual(Oct("750"), request.Change.ApplyTo(Oct("000"), RemoteEntryKind.Directory));
		Assert.AreEqual(0, request.Change.SetWhereUseful);
	}

	// ---- The request for a folder: what was changed ----

	[TestMethod]
	public void A_recursive_edit_can_change_only_what_was_edited()
	{
		PermissionEditor editor = new(Oct("755"), RemoteEntryKind.Directory) { Recursive = true, Targets = PermissionTargets.Files };
		editor.SetAllowed(PermissionClass.Group, PermissionAccess.Write, true);
		editor.SetAllowed(PermissionClass.Others, PermissionAccess.Execute, false);

		PermissionRequest request = editor.CreateRequest();

		Assert.IsTrue(request.Options.Recursive);
		Assert.AreEqual(PermissionTargets.Files, request.Options.Targets);
		Assert.AreEqual(Oct("020"), request.Change.Set);
		Assert.AreEqual(Oct("001"), request.Change.Clear);
		Assert.AreEqual(0, request.Change.SetWhereUseful);

		// The item that the editor showed ends as shown; every other item keeps what the person did not touch.
		Assert.AreEqual(Oct("774"), request.Change.ApplyTo(Oct("755"), RemoteEntryKind.Directory));
		Assert.AreEqual(Oct("664"), request.Change.ApplyTo(Oct("644"), RemoteEntryKind.File));
		Assert.AreEqual(Oct("620"), request.Change.ApplyTo(Oct("600"), RemoteEntryKind.File));
		Assert.AreEqual(Oct("720"), request.Change.ApplyTo(Oct("700"), RemoteEntryKind.Directory));
		Assert.AreEqual(Oct("4774"), request.Change.ApplyTo(Oct("4755"), RemoteEntryKind.File));
	}

	[TestMethod]
	public void A_recursive_edit_of_a_special_bit_changes_that_bit_and_nothing_else()
	{
		PermissionEditor editor = new(Oct("755"), RemoteEntryKind.Directory) { Recursive = true, Targets = PermissionTargets.Folders };
		editor.SetSpecial(PermissionSpecialBit.SetGroupId, true);

		PermissionRequest request = editor.CreateRequest();

		Assert.AreEqual(PermissionTargets.Folders, request.Options.Targets);
		Assert.AreEqual(Oct("2000"), request.Change.Set);
		Assert.AreEqual(0, request.Change.Clear);
		Assert.AreEqual(Oct("2770"), request.Change.ApplyTo(Oct("770"), RemoteEntryKind.Directory));
		Assert.AreEqual(Oct("2700"), request.Change.ApplyTo(Oct("700"), RemoteEntryKind.Directory));
	}

	// ---- The request for a folder: exactly these ----

	[TestMethod]
	public void A_recursive_edit_to_exactly_these_permissions_puts_them_on_folders_and_on_files_that_are_executable()
	{
		PermissionEditor editor = new(Oct("755"), RemoteEntryKind.Directory) { Recursive = true, Recursion = PermissionRecursion.ExactlyThese };

		PermissionRequest request = editor.CreateRequest();

		Assert.IsTrue(request.Options.Recursive);
		Assert.AreEqual(PermissionTargets.All, request.Options.Targets);

		// A folder gets what is shown; a plain file never becomes a program; a program stays one.
		Assert.AreEqual(Oct("755"), request.Change.ApplyTo(Oct("700"), RemoteEntryKind.Directory));
		Assert.AreEqual(Oct("755"), request.Change.ApplyTo(Oct("000"), RemoteEntryKind.Directory));
		Assert.AreEqual(Oct("755"), request.Change.ApplyTo(Oct("777"), RemoteEntryKind.Directory));
		Assert.AreEqual(Oct("644"), request.Change.ApplyTo(Oct("666"), RemoteEntryKind.File));
		Assert.AreEqual(Oct("644"), request.Change.ApplyTo(Oct("600"), RemoteEntryKind.File));
		Assert.AreEqual(Oct("644"), request.Change.ApplyTo(Oct("000"), RemoteEntryKind.File));
		Assert.AreEqual(Oct("755"), request.Change.ApplyTo(Oct("700"), RemoteEntryKind.File));
		Assert.AreEqual(Oct("755"), request.Change.ApplyTo(Oct("744"), RemoteEntryKind.File));
		Assert.AreEqual(Oct("755"), request.Change.ApplyTo(Oct("001"), RemoteEntryKind.File));
	}

	[TestMethod]
	public void A_recursive_edit_to_exactly_these_permissions_can_put_the_execute_bits_on_everything()
	{
		PermissionEditor editor = new(Oct("755"), RemoteEntryKind.Directory) { Recursive = true, Recursion = PermissionRecursion.ExactlyThese, ExecuteOnlyWhereUseful = false };

		PermissionRequest request = editor.CreateRequest();

		Assert.AreEqual(0, request.Change.SetWhereUseful);
		Assert.AreEqual(Oct("755"), request.Change.ApplyTo(Oct("600"), RemoteEntryKind.File));
		Assert.AreEqual(Oct("755"), request.Change.ApplyTo(Oct("666"), RemoteEntryKind.File));
		Assert.AreEqual(Oct("755"), request.Change.ApplyTo(Oct("000"), RemoteEntryKind.Directory));
	}

	[TestMethod]
	public void Exactly_these_with_fewer_bits_takes_the_others_away_from_everything()
	{
		PermissionEditor editor = new(Oct("755"), RemoteEntryKind.Directory) { Recursive = true, Recursion = PermissionRecursion.ExactlyThese };
		Assert.IsTrue(editor.TrySetOctal("750"));

		PermissionRequest request = editor.CreateRequest();

		Assert.AreEqual(Oct("750"), request.Change.ApplyTo(Oct("777"), RemoteEntryKind.Directory));
		Assert.AreEqual(Oct("640"), request.Change.ApplyTo(Oct("666"), RemoteEntryKind.File));
		Assert.AreEqual(Oct("750"), request.Change.ApplyTo(Oct("777"), RemoteEntryKind.File), "an executable file keeps the bits that were asked for");
		Assert.AreEqual(Oct("750"), request.Change.ApplyTo(Oct("000"), RemoteEntryKind.Directory), "a folder without a single bit gets what is shown");
	}

	[TestMethod]
	public void Exactly_these_leaves_a_special_bit_alone_unless_it_was_switched()
	{
		// Not touched: whatever the items have, they keep.
		PermissionEditor untouched = new(Oct("755"), RemoteEntryKind.Directory) { Recursive = true, Recursion = PermissionRecursion.ExactlyThese };
		PermissionChange same = untouched.CreateRequest().Change;

		Assert.AreEqual(Oct("4644"), same.ApplyTo(Oct("4666"), RemoteEntryKind.File), "setuid stays");
		Assert.AreEqual(Oct("2755"), same.ApplyTo(Oct("2700"), RemoteEntryKind.Directory), "setgid stays");
		Assert.AreEqual(Oct("1755"), same.ApplyTo(Oct("1777"), RemoteEntryKind.Directory), "sticky stays");
		Assert.AreEqual(Oct("644"), same.ApplyTo(Oct("666"), RemoteEntryKind.File), "and none is added");

		// Switched on: every item gets it.
		PermissionEditor on = new(Oct("755"), RemoteEntryKind.Directory) { Recursive = true, Recursion = PermissionRecursion.ExactlyThese };
		on.SetSpecial(PermissionSpecialBit.Sticky, true);
		PermissionChange added = on.CreateRequest().Change;

		Assert.AreEqual(Oct("1755"), added.ApplyTo(Oct("700"), RemoteEntryKind.Directory));
		Assert.AreEqual(Oct("1644"), added.ApplyTo(Oct("600"), RemoteEntryKind.File));
		Assert.AreEqual(Oct("5644"), added.ApplyTo(Oct("4600"), RemoteEntryKind.File));

		// Switched off: every item loses that one and keeps the others.
		PermissionEditor off = new(Oct("3755"), RemoteEntryKind.Directory) { Recursive = true, Recursion = PermissionRecursion.ExactlyThese };
		off.SetSpecial(PermissionSpecialBit.Sticky, false);
		PermissionChange removed = off.CreateRequest().Change;

		Assert.AreEqual(Oct("2755"), removed.ApplyTo(Oct("3755"), RemoteEntryKind.Directory));
		Assert.AreEqual(Oct("2644"), removed.ApplyTo(Oct("3600"), RemoteEntryKind.File));
		Assert.AreEqual(Oct("4644"), removed.ApplyTo(Oct("4600"), RemoteEntryKind.File), "a bit that the person did not touch stays");
	}

	[TestMethod]
	public void The_targets_reach_the_request_of_exactly_these_too()
	{
		PermissionEditor editor = new(Oct("755"), RemoteEntryKind.Directory) { Recursive = true, Recursion = PermissionRecursion.ExactlyThese, Targets = PermissionTargets.Folders };

		Assert.AreEqual(PermissionTargets.Folders, editor.CreateRequest().Options.Targets);
	}

	// ---- What to warn about ----

	[TestMethod]
	[DataRow("644", RemoteEntryKind.File, "")]
	[DataRow("600", RemoteEntryKind.File, "")]
	[DataRow("755", RemoteEntryKind.Directory, "")]
	[DataRow("700", RemoteEntryKind.Directory, "")]
	[DataRow("500", RemoteEntryKind.Directory, "")]
	[DataRow("666", RemoteEntryKind.File, "W")]
	[DataRow("777", RemoteEntryKind.Directory, "W")]
	[DataRow("002", RemoteEntryKind.Directory, "WL")]
	[DataRow("1777", RemoteEntryKind.Directory, "")]
	[DataRow("1777", RemoteEntryKind.File, "W")]
	[DataRow("000", RemoteEntryKind.File, "L")]
	[DataRow("000", RemoteEntryKind.Directory, "L")]
	[DataRow("044", RemoteEntryKind.File, "L")]
	[DataRow("200", RemoteEntryKind.File, "L")]
	[DataRow("600", RemoteEntryKind.Directory, "L")]
	[DataRow("300", RemoteEntryKind.Directory, "L")]
	[DataRow("100", RemoteEntryKind.Directory, "L")]
	[DataRow("400", RemoteEntryKind.Directory, "L")]
	[DataRow("4755", RemoteEntryKind.File, "R")]
	[DataRow("2755", RemoteEntryKind.File, "R")]
	[DataRow("6755", RemoteEntryKind.File, "R")]
	[DataRow("2755", RemoteEntryKind.Directory, "")]
	[DataRow("4755", RemoteEntryKind.Directory, "")]
	[DataRow("4777", RemoteEntryKind.File, "WR")]
	[DataRow("4002", RemoteEntryKind.File, "WLR")]
	public void A_person_is_warned_about_permissions_that_are_often_a_mistake(string mode, RemoteEntryKind kind, string expectedLetters)
	{
		PermissionEditor editor = new(Oct(mode), kind);

		string letters = string.Concat(editor.Warnings.Select(static warning => warning switch
		{
			PermissionWarning.WritableByEveryone => "W",
			PermissionWarning.OwnerLockedOut => "L",
			PermissionWarning.RunsWithOtherRights => "R",
			_ => "?",
		}));

		Assert.AreEqual(expectedLetters, letters, O(Oct(mode)));
	}

	[TestMethod]
	public void The_warnings_follow_the_edit_and_not_the_original()
	{
		PermissionEditor editor = new(Oct("644"), RemoteEntryKind.File);
		Assert.IsEmpty(editor.Warnings);

		editor.SetAllowed(PermissionClass.Others, PermissionAccess.Write, true);
		Assert.HasCount(1, editor.Warnings);
		Assert.AreEqual(PermissionWarning.WritableByEveryone, editor.Warnings[0]);

		editor.Reset();
		Assert.IsEmpty(editor.Warnings);
	}
}
