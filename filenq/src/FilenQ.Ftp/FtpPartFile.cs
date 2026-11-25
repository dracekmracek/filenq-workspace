// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace FilenQ.Ftp;

/// <summary>
/// The partial file of a download: <c>&lt;target&gt;.filenq-&lt;size&gt;-&lt;modified&gt;.part</c> next to the target, where size and modified (milliseconds since 1970) are those of the remote file it continues, so a
/// part file of another version of the file is never continued. The target takes the final name only when the transfer is complete.
/// </summary>
internal static partial class FtpPartFile
{
	/// <summary>A name longer than this many bytes of UTF-8 is shortened for its part file (the suffix adds up to about 45, and a file name may have 255 bytes or characters, depending on the system).</summary>
	private const int FullPrefixBytes = 160;
	private const int ShortenedPrefixBytes = 100;

	public static string PathFor(string target, FtpFileVersion version)
	{
		string name = Prefix(Path.GetFileName(target))
			+ string.Create(CultureInfo.InvariantCulture, $".filenq-{version.Size}-{version.Modified.ToUnixTimeMilliseconds()}.part");

		return Path.Join(Path.GetDirectoryName(target), name);
	}

	/// <summary>What stands for the target's file name in the name of its part file: the name itself, or, for a long name, its first characters and a hash of the whole name.</summary>
	internal static string Prefix(string fileName)
	{
		if (Encoding.UTF8.GetByteCount(fileName) <= FullPrefixBytes)
			return fileName;

		string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(fileName)).AsSpan(0, 8));

		return string.Concat(CutToBytes(fileName, ShortenedPrefixBytes), "~", hash);
	}

	/// <summary>How much of a part file can be kept: all of it, or nothing (and then the file is gone).</summary>
	public static long PrepareResume(string partPath, long size, bool resume)
	{
		FileInfo part = new(partPath);

		if (!part.Exists)
			return 0;

		// More than the file has can only be somebody else's data, and without resume the caller wants a fresh copy.
		if (!resume || part.Length > size)
		{
			part.Delete();

			return 0;
		}

		return part.Length;
	}

	/// <summary>Removes the part files of other versions of the same target: they can never be continued.</summary>
	public static void DeleteStale(string target, string keepPath)
	{
		string? directory = Path.GetDirectoryName(target);

		if (directory is null || !Directory.Exists(directory))
			return;

		StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
		string prefix = Prefix(Path.GetFileName(target)) + ".filenq-";

		try
		{
			foreach (string candidate in Directory.EnumerateFiles(directory, "*.part"))
			{
				string name = Path.GetFileName(candidate);

				// The exact shape, so that another file's part file (or any other file) with a similar name is never touched.
				if (name.StartsWith(prefix, comparison)
					&& Suffix().IsMatch(name.AsSpan(prefix.Length))
					&& !string.Equals(candidate, keepPath, comparison))
				{
					TryDelete(candidate);
				}
			}
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			// Leftovers are a nuisance, not a reason to fail the download.
		}
	}

	public static void TryDelete(string path)
	{
		try
		{
			File.Delete(path);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			// A leftover is better than a failure that hides the real error.
		}
	}

	/// <summary>The longest beginning of <paramref name="text"/> that has at most <paramref name="maxBytes"/> bytes in UTF-8, cut between characters (never inside a surrogate pair).</summary>
	internal static string CutToBytes(string text, int maxBytes)
	{
		if (maxBytes <= 0)
			return string.Empty;

		if (Encoding.UTF8.GetByteCount(text) <= maxBytes)
			return text;

		int length = 0;
		int bytes = 0;

		while (length < text.Length)
		{
			int step = char.IsHighSurrogate(text[length]) && length + 1 < text.Length ? 2 : 1;
			int size = Encoding.UTF8.GetByteCount(text.AsSpan(length, step));

			if (bytes + size > maxBytes)
				break;

			bytes += size;
			length += step;
		}

		return text[..length];
	}

	[GeneratedRegex(@"^\d+-\d+\.part$", RegexOptions.CultureInvariant)]
	private static partial Regex Suffix();
}
