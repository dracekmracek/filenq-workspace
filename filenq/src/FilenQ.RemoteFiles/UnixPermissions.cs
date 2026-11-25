// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.RemoteFiles;

/// <summary>Reading and writing the Unix permission bits that SFTP carries and that FTP sets with <c>SITE CHMOD</c>, as the permission editor of the details pane shows them.</summary>
public static class UnixPermissions
{
	/// <summary>All permission bits (<c>0o7777</c>): read, write and execute for owner, group and others, and setuid, setgid and sticky.</summary>
	public const int AllBits = 0xFFF;

	public const int SetUserId = 0x800;
	public const int SetGroupId = 0x400;
	public const int Sticky = 0x200;

	public static bool IsValid(int mode)
		=> mode is >= 0 and <= AllBits;

	/// <summary>
	/// The mode as <c>ls -l</c> writes it, for example <c>drwxr-xr-x</c> or <c>-rwsr-xr-x</c> (a capital <c>S</c> or <c>T</c> marks a special bit
	/// without the execute bit under it).
	/// </summary>
	public static string ToSymbolic(int mode, RemoteEntryKind kind)
	{
		ArgumentOutOfRangeException.ThrowIfNegative(mode);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(mode, AllBits);

		char type = kind switch
		{
			RemoteEntryKind.Directory => 'd',
			RemoteEntryKind.SymbolicLink => 'l',
			RemoteEntryKind.File => '-',
			_ => '?',
		};

		return string.Create(10, (mode, type), static (span, state) =>
		{
			int m = state.mode;

			span[0] = state.type;
			span[1] = (m & 0x100) != 0 ? 'r' : '-';
			span[2] = (m & 0x080) != 0 ? 'w' : '-';
			span[3] = Execute(m, 0x040, SetUserId, 's');
			span[4] = (m & 0x020) != 0 ? 'r' : '-';
			span[5] = (m & 0x010) != 0 ? 'w' : '-';
			span[6] = Execute(m, 0x008, SetGroupId, 's');
			span[7] = (m & 0x004) != 0 ? 'r' : '-';
			span[8] = (m & 0x002) != 0 ? 'w' : '-';
			span[9] = Execute(m, 0x001, Sticky, 't');
		});
	}

	/// <summary>The mode in octal: three digits, or four when a special bit is set (<c>755</c>, <c>4755</c>, <c>1777</c>).</summary>
	public static string ToOctal(int mode)
	{
		ArgumentOutOfRangeException.ThrowIfNegative(mode);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(mode, AllBits);

		string digits = Convert.ToString(mode, 8);

		return digits.Length < 3 ? digits.PadLeft(3, '0') : digits;
	}

	/// <summary>Parses one to four octal digits (<c>644</c>, <c>0755</c>, <c>1777</c>). Rejects signs, other digits, spaces and anything above <c>7777</c>.</summary>
	public static bool TryParseOctal(string? text, out int mode)
	{
		mode = 0;

		if (string.IsNullOrEmpty(text) || text.Length > 4)
			return false;

		int value = 0;

		foreach (char c in text)
		{
			if (c is < '0' or > '7')
				return false;

			value = (value << 3) | (c - '0');
		}

		mode = value;
		return true;
	}

	/// <summary>Sets or clears the bits of <paramref name="bits"/> in <paramref name="mode"/>.</summary>
	public static int With(int mode, int bits, bool set)
	{
		if (!IsValid(mode) || !IsValid(bits))
			throw new ArgumentOutOfRangeException(nameof(mode), "A mode has at most the twelve permission bits.");

		return set ? mode | bits : mode & ~bits;
	}

	private static char Execute(int mode, int executeBit, int specialBit, char specialLetter)
	{
		bool execute = (mode & executeBit) != 0;
		bool special = (mode & specialBit) != 0;

		return (execute, special) switch
		{
			(true, true) => specialLetter,
			(false, true) => char.ToUpperInvariant(specialLetter),
			(true, false) => 'x',
			_ => '-',
		};
	}
}
