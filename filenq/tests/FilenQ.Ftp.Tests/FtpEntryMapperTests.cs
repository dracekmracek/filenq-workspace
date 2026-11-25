// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FluentFTP;

namespace FilenQ.Ftp.Tests;

[TestClass]
public sealed class FtpEntryMapperTests
{
	private static FtpListItem Item(string name, FtpObjectType type = FtpObjectType.File)
		=> new() { Name = name, FullName = "/x/" + name, Type = type, Size = 12, Modified = new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc) };

	[TestMethod]
	public void The_path_of_an_entry_is_made_from_the_folder_and_the_name_never_taken_from_the_listing()
	{
		FtpListItem item = Item("report.txt");
		item.FullName = "/somewhere/else/entirely.txt";

		Assert.IsTrue(FtpEntryMapper.TryCreate(item, "/docs", out FtpEntry? entry));

		Assert.AreEqual("report.txt", entry.Name);
		Assert.AreEqual("/docs/report.txt", entry.FullPath);
	}

	[TestMethod]
	[DataRow("..")]
	[DataRow(".")]
	[DataRow("")]
	[DataRow("../../etc/passwd")]
	[DataRow("a/b")]
	[DataRow("a\r\nDELE /")]
	[DataRow("x\0y")]
	public void An_entry_with_a_name_that_could_lead_out_of_the_folder_or_end_a_command_is_not_returned(string name)
		=> Assert.IsFalse(FtpEntryMapper.TryCreate(Item(name), "/docs", out _));

	[TestMethod]
	public void The_entries_for_the_folder_itself_and_the_one_above_are_not_returned()
	{
		FtpListItem self = Item("anything", FtpObjectType.Directory);
		self.SubType = FtpObjectSubType.SelfDirectory;
		FtpListItem parent = Item("anything", FtpObjectType.Directory);
		parent.SubType = FtpObjectSubType.ParentDirectory;

		Assert.IsFalse(FtpEntryMapper.TryCreate(self, "/docs", out _));
		Assert.IsFalse(FtpEntryMapper.TryCreate(parent, "/docs", out _));
	}

	[TestMethod]
	public void The_name_that_was_asked_for_replaces_the_one_the_server_listed()
	{
		Assert.IsTrue(FtpEntryMapper.TryCreate(Item("/full/path/of/it"), "/full/path/of", out FtpEntry? entry, "it"));

		Assert.AreEqual("it", entry.Name);
		Assert.AreEqual("/full/path/of/it", entry.FullPath);
	}

	[TestMethod]
	public void Kinds_sizes_and_times_are_carried_over()
	{
		Assert.IsTrue(FtpEntryMapper.TryCreate(Item("d", FtpObjectType.Directory), "/", out FtpEntry? directory));
		Assert.IsTrue(FtpEntryMapper.TryCreate(Item("l", FtpObjectType.Link), "/", out FtpEntry? link));
		Assert.IsTrue(FtpEntryMapper.TryCreate(Item("f"), "/", out FtpEntry? file));

		Assert.AreEqual(FtpEntryKind.Directory, directory.Kind);
		Assert.AreEqual(FtpEntryKind.SymbolicLink, link.Kind);
		Assert.AreEqual(FtpEntryKind.File, file.Kind);
		Assert.AreEqual(12L, file.Size);
		Assert.AreEqual(new DateTimeOffset(2024, 5, 6, 7, 8, 9, TimeSpan.Zero), file.Modified);
		Assert.IsTrue(file.IsModifiedExact, "A time in UTC comes from a machine-readable listing and is exact.");
	}

	[TestMethod]
	[DataRow(DateTimeKind.Utc)]
	[DataRow(DateTimeKind.Unspecified)]
	public void A_time_with_fractions_of_a_second_is_given_to_the_second(DateTimeKind kind)
	{
		FtpListItem item = Item("f");
		item.Modified = new DateTime(2024, 5, 6, 7, 8, 9, kind).AddTicks(9_999_999);

		Assert.IsTrue(FtpEntryMapper.TryCreate(item, "/", out FtpEntry? entry));

		Assert.AreEqual(new DateTimeOffset(2024, 5, 6, 7, 8, 9, TimeSpan.Zero), entry.Modified, "cut, not rounded");
		Assert.AreEqual(kind is DateTimeKind.Utc, entry.IsModifiedExact);
	}

	[TestMethod]
	public void A_time_without_a_zone_is_shown_but_not_taken_for_exact()
	{
		FtpListItem item = Item("f");
		item.Modified = new DateTime(2024, 5, 6, 7, 8, 0, DateTimeKind.Unspecified);

		Assert.IsTrue(FtpEntryMapper.TryCreate(item, "/", out FtpEntry? entry));

		Assert.IsNotNull(entry.Modified);
		Assert.IsFalse(entry.IsModifiedExact);
	}

	[TestMethod]
	public void An_unknown_size_or_time_is_null_not_a_made_up_value()
	{
		FtpListItem item = Item("f");
		item.Size = -1;
		item.Modified = DateTime.MinValue;

		Assert.IsTrue(FtpEntryMapper.TryCreate(item, "/", out FtpEntry? entry));

		Assert.IsNull(entry.Size);
		Assert.IsNull(entry.Modified);
		Assert.IsNull(entry.Mode, "A listing without permissions has no mode.");
	}

	[TestMethod]
	public void A_size_of_zero_and_a_time_in_1970_are_values_and_a_time_before_that_is_not()
	{
		FtpListItem item = Item("f");
		item.Size = 0;
		item.Modified = new DateTime(1970, 1, 1, 0, 0, 1, DateTimeKind.Utc);

		Assert.IsTrue(FtpEntryMapper.TryCreate(item, "/", out FtpEntry? entry));

		Assert.AreEqual(0L, entry.Size);
		Assert.AreEqual(new DateTimeOffset(1970, 1, 1, 0, 0, 1, TimeSpan.Zero), entry.Modified);

		item.Modified = new DateTime(1969, 12, 31, 23, 59, 59, DateTimeKind.Utc);

		Assert.IsTrue(FtpEntryMapper.TryCreate(item, "/", out FtpEntry? before));
		Assert.IsNull(before.Modified);
	}

	[TestMethod]
	public void The_permissions_of_a_listing_become_the_number_that_chmod_takes()
	{
		FtpListItem item = Item("f");
		item.RawPermissions = "-rwxr-x--x";
		item.OwnerPermissions = FtpPermission.Read | FtpPermission.Write | FtpPermission.Execute;
		item.GroupPermissions = FtpPermission.Read | FtpPermission.Execute;
		item.OthersPermissions = FtpPermission.Execute;

		Assert.IsTrue(FtpEntryMapper.TryCreate(item, "/", out FtpEntry? entry));

		Assert.AreEqual(Convert.ToInt32("751", 8), entry.Mode);
	}

	[TestMethod]
	public void The_special_bits_are_carried_over()
	{
		FtpListItem item = Item("f");
		item.RawPermissions = "-rwsr-sr-t";
		item.OwnerPermissions = FtpPermission.Read | FtpPermission.Write | FtpPermission.Execute;
		item.GroupPermissions = FtpPermission.Read | FtpPermission.Execute;
		item.OthersPermissions = FtpPermission.Read | FtpPermission.Execute;
		item.SpecialPermissions = FtpSpecialPermissions.SetUserID | FtpSpecialPermissions.SetGroupID | FtpSpecialPermissions.Sticky;

		Assert.IsTrue(FtpEntryMapper.TryCreate(item, "/", out FtpEntry? entry));

		Assert.AreEqual(Convert.ToInt32("7755", 8), entry.Mode);
	}

	[TestMethod]
	[DataRow(FtpSpecialPermissions.SetUserID, "4000")]
	[DataRow(FtpSpecialPermissions.SetGroupID, "2000")]
	[DataRow(FtpSpecialPermissions.Sticky, "1000")]
	public void Each_special_bit_is_carried_over_alone_and_adds_nothing_else(FtpSpecialPermissions special, string expectedOctal)
	{
		FtpListItem item = Item("f");
		item.RawPermissions = "-rw-r--r--";
		item.OwnerPermissions = FtpPermission.Read | FtpPermission.Write;
		item.GroupPermissions = FtpPermission.Read;
		item.OthersPermissions = FtpPermission.Read;
		item.SpecialPermissions = special;

		Assert.IsTrue(FtpEntryMapper.TryCreate(item, "/", out FtpEntry? entry));

		Assert.AreEqual(Convert.ToInt32("0644", 8) | Convert.ToInt32(expectedOctal, 8), entry.Mode);
	}

	[TestMethod]
	public void Owner_group_and_link_target_are_shown_only_when_they_are_clean()
	{
		FtpListItem clean = Item("l", FtpObjectType.Link);
		clean.RawOwner = "alice";
		clean.RawGroup = "staff";
		clean.LinkTarget = "target.txt";

		FtpListItem dirty = Item("m", FtpObjectType.Link);
		dirty.RawOwner = "al\u001bice";
		dirty.RawGroup = " ";
		dirty.LinkTarget = "target\r\n.txt";

		Assert.IsTrue(FtpEntryMapper.TryCreate(clean, "/", out FtpEntry? shown));
		Assert.IsTrue(FtpEntryMapper.TryCreate(dirty, "/", out FtpEntry? hidden));

		Assert.AreEqual("alice", shown.Owner);
		Assert.AreEqual("staff", shown.Group);
		Assert.AreEqual("target.txt", shown.LinkTarget);
		Assert.IsNull(hidden.Owner);
		Assert.IsNull(hidden.Group);
		Assert.IsNull(hidden.LinkTarget);
	}
}
