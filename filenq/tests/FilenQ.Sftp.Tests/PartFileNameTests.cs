// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;

namespace FilenQ.Sftp.Tests;

/// <summary>The name of a part file: unchanged for ordinary names, and a legal file name whatever the name of the target is.</summary>
[TestClass]
public sealed class PartFileNameTests
{
	private static readonly string Folder = Path.Combine(Path.GetTempPath(), "nested", "deeper");
	private static readonly SftpFileVersion Version = new(1234, new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero));

	/// <summary>The biggest size and the latest time the protocol and the type can express: the longest suffix there can be.</summary>
	private static readonly SftpFileVersion Largest = new(long.MaxValue, DateTimeOffset.FromUnixTimeSeconds(253_402_300_799));

	private static string NameOfPartFile(string targetName, SftpFileVersion version)
		=> Path.GetFileName(SftpSession.PartFilePath(Path.Combine(Folder, targetName), version));

	[TestMethod]
	public void An_ordinary_name_keeps_its_name_and_gets_the_suffix_of_the_version()
	{
		Assert.AreEqual(Path.Combine(Folder, "report.final.docx.filenq-1234-1577934245.part"), SftpSession.PartFilePath(Path.Combine(Folder, "report.final.docx"), Version));
	}

	[TestMethod]
	public void A_target_without_a_folder_gets_a_part_file_without_a_folder()
	{
		Assert.AreEqual("data.bin.filenq-1234-1577934245.part", SftpSession.PartFilePath("data.bin", Version));
	}

	[TestMethod]
	public void The_part_file_is_next_to_its_target_whatever_the_length_of_the_name()
	{
		Assert.AreEqual(Folder, Path.GetDirectoryName(SftpSession.PartFilePath(Path.Combine(Folder, new string('x', 200)), Version)));
	}

	[TestMethod]
	public void A_name_of_160_bytes_is_kept_and_one_byte_more_is_shortened_to_a_prefix_and_a_hash()
	{
		Assert.AreEqual(new string('k', 160) + ".filenq-1234-1577934245.part", NameOfPartFile(new string('k', 160), Version));

		string shortened = NameOfPartFile(new string('s', 161), Version);

		Assert.StartsWith(new string('s', 100) + "~", shortened);
		Assert.AreEqual(100 + 1 + 16 + ".filenq-1234-1577934245.part".Length, shortened.Length, "a hundred characters, a mark, sixteen hexadecimal digits and the suffix");
	}

	[TestMethod]
	public void Whatever_the_length_and_the_kind_of_characters_the_part_file_name_fits_a_file_name_and_is_valid_text()
	{
		// Throws on a half of a surrogate pair, which no file system takes.
		UTF8Encoding strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

		foreach (string piece in new[] { "n", "é", "日", "😀" })
		{
			for (int repeat = 1; repeat <= 255; repeat++)
			{
				string name = string.Concat(Enumerable.Repeat(piece, repeat));

				if (strict.GetByteCount(name) > 255)
					break;

				foreach (SftpFileVersion version in new[] { Version, Largest })
				{
					int bytes = strict.GetByteCount(NameOfPartFile(name, version));

					Assert.IsLessThanOrEqualTo(255, bytes, $"{repeat} times {piece} with the suffix of {version}");
				}
			}
		}
	}

	[TestMethod]
	public void Two_long_names_that_differ_only_after_the_cut_have_different_part_files_and_the_same_name_always_the_same_one()
	{
		string common = new('c', 120);

		string first = NameOfPartFile(common + "-first.bin", Version);
		string second = NameOfPartFile(common + "-second.bin", Version);

		Assert.AreNotEqual(first, second);
		Assert.AreEqual(first, NameOfPartFile(common + "-first.bin", Version), "a download that is continued finds the file again");
	}

	[TestMethod]
	public void A_long_name_is_not_cut_inside_a_surrogate_pair()
	{
		// 60 times 4 bytes: cut at 100 bytes, which is after 25 of them.
		string name = string.Concat(Enumerable.Repeat("😀", 60));

		string part = NameOfPartFile(name, Version);

		Assert.StartsWith(string.Concat(Enumerable.Repeat("😀", 25)) + "~", part);
		_ = new UTF8Encoding(false, true).GetBytes(part);
	}
}
