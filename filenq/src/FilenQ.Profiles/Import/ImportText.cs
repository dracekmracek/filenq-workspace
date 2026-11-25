// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;

namespace FilenQ.Profiles.Import;

/// <summary>Reads the text of files that other programs wrote.</summary>
internal static class ImportText
{
	/// <summary>
	/// The text of the bytes of a file. A byte order mark says how it is coded (UTF-8, UTF-16 in either order); without one the file is taken for UTF-8, and a byte that is not part of a character
	/// becomes the replacement character, so that one bad byte does not make a whole file of settings unreadable.
	/// </summary>
	public static string Decode(byte[] bytes)
	{
		ArgumentNullException.ThrowIfNull(bytes);

		if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
			return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);

		if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
			return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

		if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
			return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);

		return Encoding.UTF8.GetString(bytes);
	}
}
