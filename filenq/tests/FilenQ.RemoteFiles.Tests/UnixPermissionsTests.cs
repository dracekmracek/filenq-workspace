// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.RemoteFiles.Tests;

[TestClass]
public sealed class UnixPermissionsTests
{
	[TestMethod]
	[DataRow("755", RemoteEntryKind.Directory, "drwxr-xr-x")]
	[DataRow("644", RemoteEntryKind.File, "-rw-r--r--")]
	[DataRow("000", RemoteEntryKind.File, "----------")]
	[DataRow("777", RemoteEntryKind.SymbolicLink, "lrwxrwxrwx")]
	[DataRow("600", RemoteEntryKind.Other, "?rw-------")]
	[DataRow("4755", RemoteEntryKind.File, "-rwsr-xr-x")]
	[DataRow("4644", RemoteEntryKind.File, "-rwSr--r--")]
	[DataRow("2755", RemoteEntryKind.File, "-rwxr-sr-x")]
	[DataRow("2745", RemoteEntryKind.File, "-rwxr-Sr-x")]
	[DataRow("1777", RemoteEntryKind.Directory, "drwxrwxrwt")]
	[DataRow("1776", RemoteEntryKind.Directory, "drwxrwxrwT")]
	[DataRow("7777", RemoteEntryKind.File, "-rwsrwsrwt")]
	[DataRow("7666", RemoteEntryKind.File, "-rwSrwSrwT")]
	public void The_symbolic_form_is_what_ls_shows(string octal, RemoteEntryKind kind, string expected)
		=> Assert.AreEqual(expected, UnixPermissions.ToSymbolic(Convert.ToInt32(octal, 8), kind));

	[TestMethod]
	[DataRow(0, "000")]
	[DataRow(7, "007")]
	[DataRow(15, "017")]
	[DataRow(420, "644")]
	[DataRow(493, "755")]
	[DataRow(2541, "4755")]
	[DataRow(4095, "7777")]
	public void The_octal_form_has_three_digits_or_four_with_a_special_bit(int mode, string expected)
		=> Assert.AreEqual(expected, UnixPermissions.ToOctal(mode));

	[TestMethod]
	[DataRow("0", 0)]
	[DataRow("7", 7)]
	[DataRow("644", 420)]
	[DataRow("0755", 493)]
	[DataRow("1777", 1023)]
	[DataRow("7777", 4095)]
	public void Octal_digits_are_parsed(string text, int expected)
	{
		Assert.IsTrue(UnixPermissions.TryParseOctal(text, out int mode));
		Assert.AreEqual(expected, mode);
	}

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow("8")]
	[DataRow("9")]
	[DataRow("-1")]
	[DataRow("+1")]
	[DataRow(" 644")]
	[DataRow("644 ")]
	[DataRow("0x1ff")]
	[DataRow("12345")]
	[DataRow("77777")]
	[DataRow("rwx")]
	[DataRow("６４４")] // full-width digits that char.IsDigit would accept
	public void Anything_that_is_not_one_to_four_octal_digits_is_rejected(string? text)
	{
		Assert.IsFalse(UnixPermissions.TryParseOctal(text, out int mode));
		Assert.AreEqual(0, mode);
	}

	[TestMethod]
	public void Every_possible_mode_survives_the_trip_through_text()
	{
		for (int mode = 0; mode <= UnixPermissions.AllBits; mode++)
		{
			Assert.IsTrue(UnixPermissions.TryParseOctal(UnixPermissions.ToOctal(mode), out int parsed), $"{mode}");
			Assert.AreEqual(mode, parsed);

			Assert.AreEqual(10, UnixPermissions.ToSymbolic(mode, RemoteEntryKind.File).Length);
		}
	}

	[TestMethod]
	public void Bits_are_set_and_cleared_without_touching_the_others()
	{
		Assert.AreEqual(0x1ED, UnixPermissions.With(0x1A4, 0x049, set: true)); // 644 + x for all = 755
		Assert.AreEqual(0x1A4, UnixPermissions.With(0x1ED, 0x049, set: false));
		Assert.AreEqual(0x1ED, UnixPermissions.With(0x1ED, 0x049, set: true), "setting what is set changes nothing");
		Assert.AreEqual(0x1A4, UnixPermissions.With(0x1A4, 0x049, set: false), "clearing what is clear changes nothing");
		Assert.AreEqual(UnixPermissions.SetUserId | 0x1ED, UnixPermissions.With(0x1ED, UnixPermissions.SetUserId, set: true));
		Assert.AreEqual(0x1ED, UnixPermissions.With(0x1ED, 0, set: true));

		Assert.Throws<ArgumentOutOfRangeException>(() => UnixPermissions.With(-1, 1, set: true));
		Assert.Throws<ArgumentOutOfRangeException>(() => UnixPermissions.With(0x1000, 1, set: true));
		Assert.Throws<ArgumentOutOfRangeException>(() => UnixPermissions.With(0, 0x1000, set: true));
	}

	[TestMethod]
	public void Only_twelve_bits_make_a_mode()
	{
		Assert.IsTrue(UnixPermissions.IsValid(0));
		Assert.IsTrue(UnixPermissions.IsValid(UnixPermissions.AllBits));
		Assert.IsFalse(UnixPermissions.IsValid(-1));
		Assert.IsFalse(UnixPermissions.IsValid(UnixPermissions.AllBits + 1));
		Assert.Throws<ArgumentOutOfRangeException>(() => UnixPermissions.ToSymbolic(-1, RemoteEntryKind.File));
		Assert.Throws<ArgumentOutOfRangeException>(() => UnixPermissions.ToSymbolic(0x1000, RemoteEntryKind.File));
		Assert.Throws<ArgumentOutOfRangeException>(() => UnixPermissions.ToOctal(-1));
		Assert.Throws<ArgumentOutOfRangeException>(() => UnixPermissions.ToOctal(0x1000));
	}
}
