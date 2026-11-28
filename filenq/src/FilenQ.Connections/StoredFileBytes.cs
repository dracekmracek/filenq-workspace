// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;

namespace FilenQ.Connections;

/// <summary>What the files of the stores of this library go through before they are read as JSON.</summary>
internal static class StoredFileBytes
{
	private static ReadOnlySpan<byte> Utf16LittleEndianMark => [0xFF, 0xFE];

	private static ReadOnlySpan<byte> Utf16BigEndianMark => [0xFE, 0xFF];

	/// <summary>Whether the file starts with the byte order mark of UTF-16 (the mark of UTF-32 in little-endian order starts the same way): text that no reader of JSON here can read.</summary>
	public static bool IsUtf16(ReadOnlySpan<byte> bytes)
		=> bytes.StartsWith(Utf16LittleEndianMark) || bytes.StartsWith(Utf16BigEndianMark);

	/// <summary>
	/// The bytes without a byte order mark of UTF-8 at their start. An editor, or a script of Windows PowerShell 5.1, puts the three bytes in front of a file that a person changed; that has not damaged the file, and
	/// the next write of the store has none (the files that the stores write never have one).
	/// </summary>
	public static ReadOnlyMemory<byte> WithoutUtf8Mark(byte[] bytes)
	{
		ArgumentNullException.ThrowIfNull(bytes);

		ReadOnlySpan<byte> mark = Encoding.UTF8.Preamble;

		return bytes.AsSpan().StartsWith(mark) ? bytes.AsMemory(mark.Length) : bytes;
	}
}
