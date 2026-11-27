// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

[TestClass]
public sealed class TileKindsTests
{
	[TestMethod]
	[DataRow(TileKind.Empty, "empty", HostUse.Never, false)]
	[DataRow(TileKind.Files, "files", HostUse.Optional, true)]
	[DataRow(TileKind.Hosts, "hosts", HostUse.Never, false)]
	[DataRow(TileKind.Terminal, "terminal", HostUse.Optional, true)]
	[DataRow(TileKind.Sql, "sql", HostUse.Required, true)]
	[DataRow(TileKind.Transfers, "transfers", HostUse.Never, false)]
	[DataRow(TileKind.RemoteDesktop, "remoteDesktop", HostUse.Required, false)]
	public void Each_kind_has_the_name_and_the_rules_that_a_file_and_the_window_depend_on(TileKind kind, string name, HostUse host, bool usesLocation)
	{
		TileKindInfo info = TileKinds.Of(kind);

		Assert.AreEqual(kind, info.Kind);
		Assert.AreEqual(name, info.Name);
		Assert.AreEqual(host, info.Host);
		Assert.AreEqual(usesLocation, info.UsesLocation);
	}

	[TestMethod]
	public void The_list_has_every_kind_once_in_the_order_of_the_enumeration()
	{
		TileKind[] expected = Enum.GetValues<TileKind>();

		CollectionAssert.AreEqual(expected, TileKinds.All.Select(info => info.Kind).ToArray());
		Assert.AreEqual(expected.Length, TileKinds.All.Select(info => info.Name).Distinct(StringComparer.Ordinal).Count(), "Names are unique.");
	}

	[TestMethod]
	[DataRow(-1, false)]
	[DataRow(0, true)]
	[DataRow(6, true)]
	[DataRow(7, false)]
	[DataRow(100, false)]
	public void Only_the_kinds_of_the_enumeration_are_defined(int value, bool expected)
		=> Assert.AreEqual(expected, TileKinds.IsDefined((TileKind)value));

	[TestMethod]
	public void The_rules_of_a_kind_that_does_not_exist_are_refused()
		=> Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => TileKinds.Of((TileKind)7));

	[TestMethod]
	public void A_name_is_read_as_exactly_what_the_file_spells_and_as_nothing_else()
	{
		foreach (TileKindInfo info in TileKinds.All)
		{
			Assert.IsTrue(TileKinds.TryParse(info.Name, out TileKind kind), info.Name);
			Assert.AreEqual(info.Kind, kind);
		}
	}

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow("Files")]
	[DataRow("remotedesktop")]
	[DataRow("RemoteDesktop")]
	[DataRow(" files")]
	[DataRow("files ")]
	[DataRow("shell")]
	public void A_name_that_the_file_does_not_spell_is_not_a_kind(string? name)
		=> Assert.IsFalse(TileKinds.TryParse(name, out _));
}
