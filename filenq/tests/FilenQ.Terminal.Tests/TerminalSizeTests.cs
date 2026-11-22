// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Terminal.Tests;

[TestClass]
public sealed class TerminalSizeTests
{
	[TestMethod]
	public void A_size_inside_the_limits_keeps_its_numbers()
	{
		TerminalSize size = new(120, 40);

		Assert.AreEqual(120, size.Columns);
		Assert.AreEqual(40, size.Rows);
		Assert.IsTrue(size.IsValid);
	}

	[TestMethod]
	public void The_limits_themselves_are_sizes()
	{
		Assert.AreEqual(2, new TerminalSize(TerminalSize.MinColumns, TerminalSize.MinRows).Columns);
		Assert.AreEqual(1, new TerminalSize(TerminalSize.MinColumns, TerminalSize.MinRows).Rows);
		Assert.AreEqual(1000, new TerminalSize(TerminalSize.MaxColumns, TerminalSize.MaxRows).Columns);
		Assert.AreEqual(500, new TerminalSize(TerminalSize.MaxColumns, TerminalSize.MaxRows).Rows);
	}

	[TestMethod]
	[DataRow(1, 24)]
	[DataRow(0, 24)]
	[DataRow(-80, 24)]
	[DataRow(1001, 24)]
	[DataRow(int.MaxValue, 24)]
	[DataRow(80, 0)]
	[DataRow(80, -1)]
	[DataRow(80, 501)]
	[DataRow(80, int.MinValue)]
	public void A_size_outside_the_limits_is_refused(int columns, int rows)
	{
		Assert.Throws<ArgumentOutOfRangeException>(() => new TerminalSize(columns, rows));
		Assert.IsFalse(TerminalSize.TryCreate(columns, rows, out TerminalSize size));
		Assert.IsFalse(size.IsValid);
	}

	[TestMethod]
	public void TryCreate_makes_a_size_from_numbers_inside_the_limits()
	{
		Assert.IsTrue(TerminalSize.TryCreate(100, 30, out TerminalSize size));
		Assert.AreEqual(new TerminalSize(100, 30), size);
	}

	[TestMethod]
	[DataRow(TerminalSize.MinColumns, TerminalSize.MinRows)]
	[DataRow(TerminalSize.MaxColumns, TerminalSize.MinRows)]
	[DataRow(TerminalSize.MinColumns, TerminalSize.MaxRows)]
	[DataRow(TerminalSize.MaxColumns, TerminalSize.MaxRows)]
	public void TryCreate_accepts_every_corner_of_the_limits(int columns, int rows)
	{
		Assert.IsTrue(TerminalSize.TryCreate(columns, rows, out TerminalSize size));
		Assert.AreEqual(columns, size.Columns);
		Assert.AreEqual(rows, size.Rows);
	}

	[TestMethod]
	public void The_default_value_of_the_type_is_not_a_size_and_is_refused_where_a_size_is_needed()
	{
		TerminalSize none = default;

		Assert.IsFalse(none.IsValid);

		ArgumentException refused = Assert.Throws<ArgumentException>(() => TerminalSize.ThrowIfInvalid(none));
		Assert.AreEqual("none", refused.ParamName);

		TerminalSize.ThrowIfInvalid(new TerminalSize(2, 1));
	}

	[TestMethod]
	public void A_new_terminal_starts_at_80_by_24_and_a_size_prints_as_columns_by_rows()
	{
		Assert.AreEqual(new TerminalSize(80, 24), TerminalSize.Default);
		Assert.AreEqual("80x24", TerminalSize.Default.ToString());
		Assert.AreEqual("132x43", new TerminalSize(132, 43).ToString());
	}
}
