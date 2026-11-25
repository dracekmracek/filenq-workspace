// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.TestSupport;

namespace FilenQ.Ftp.Tests;

[TestClass]
public sealed class FtpPartFileTests
{
	private static readonly FtpFileVersion s_version = new(123, new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero), IsExact: true);

	[TestMethod]
	public void The_part_file_is_next_to_the_target_and_its_name_holds_the_size_and_the_time_of_the_remote_file()
	{
		string directory = Path.Combine(Path.GetTempPath(), "filenq-part-name");

		string path = FtpPartFile.PathFor(Path.Combine(directory, "report.txt"), s_version);

		Assert.AreEqual(Path.Combine(directory, "report.txt.filenq-123-1577934245000.part"), path);
	}

	[TestMethod]
	public void Another_size_or_another_millisecond_is_another_part_file()
	{
		string target = Path.Combine(Path.GetTempPath(), "filenq-part-name", "a.bin");
		string same = FtpPartFile.PathFor(target, s_version);

		Assert.AreEqual(same, FtpPartFile.PathFor(target, s_version with { }));
		Assert.AreNotEqual(same, FtpPartFile.PathFor(target, s_version with { Size = 124 }));
		Assert.AreNotEqual(same, FtpPartFile.PathFor(target, s_version with { Modified = s_version.Modified.AddMilliseconds(1) }));
	}

	[TestMethod]
	public void A_short_name_stands_for_itself()
		=> Assert.AreEqual("small.txt", FtpPartFile.Prefix("small.txt"));

	[TestMethod]
	public void A_name_of_the_longest_size_that_fits_is_kept_and_one_byte_more_is_shortened()
	{
		string fits = new('x', 160);
		string toolong = new('x', 161);

		Assert.AreEqual(fits, FtpPartFile.Prefix(fits));
		Assert.AreNotEqual(toolong, FtpPartFile.Prefix(toolong));
		Assert.AreEqual(100 + 1 + 16, FtpPartFile.Prefix(toolong).Length);
	}

	[TestMethod]
	public void A_long_name_is_shortened_with_a_hash_of_the_whole_name_so_that_the_part_file_can_be_created()
	{
		string name = new string('x', 300) + ".txt";
		string other = new string('x', 300) + ".dat";

		string prefix = FtpPartFile.Prefix(name);

		Assert.AreEqual(100 + 1 + 16, prefix.Length, "A hundred characters, a tilde and sixteen digits of the hash.");
		Assert.IsLessThanOrEqualTo(100 + 1 + 16, Encoding.UTF8.GetByteCount(prefix));
		Assert.StartsWith(new string('x', 100) + "~", prefix, StringComparison.Ordinal);
		Assert.AreNotEqual(prefix, FtpPartFile.Prefix(other), "Two files that differ only at the end of a long name must not share a part file.");
		Assert.AreEqual(prefix, FtpPartFile.Prefix(name), "The name of the part file of a file must not change from one attempt to the next.");
	}

	[TestMethod]
	public void A_long_name_of_two_byte_characters_is_cut_between_characters()
	{
		string prefix = FtpPartFile.Prefix(new string('ě', 200));

		Assert.IsLessThanOrEqualTo(100 + 1 + 16, Encoding.UTF8.GetByteCount(prefix));
		Assert.IsTrue(prefix.StartsWith('ě'));
	}

	[TestMethod]
	[DataRow("abcdef", 3, "abc")]
	[DataRow("abc", 3, "abc")]
	[DataRow("abc", 10, "abc")]
	[DataRow("abc", 0, "")]
	[DataRow("abc", -1, "")]
	[DataRow("ěščř", 5, "ěš")]
	[DataRow("ěščř", 4, "ěš")]
	[DataRow("ěščř", 1, "")]
	public void Text_is_cut_to_at_most_the_bytes_that_were_asked_for(string text, int maxBytes, string expected)
		=> Assert.AreEqual(expected, FtpPartFile.CutToBytes(text, maxBytes));

	[TestMethod]
	[DataRow("a\U0001F600b", 4, "a")]
	[DataRow("a\U0001F600b", 5, "a\U0001F600")]
	[DataRow("\U0001F600", 3, "")]
	[DataRow("\U0001F600", 4, "\U0001F600")]
	public void A_surrogate_pair_is_never_cut_in_two(string text, int maxBytes, string expected)
	{
		string cut = FtpPartFile.CutToBytes(text, maxBytes);

		Assert.AreEqual(expected, cut);
		Assert.IsFalse(cut.Length > 0 && char.IsHighSurrogate(cut[^1]), "A lone high surrogate cannot be written as UTF-8.");
	}

	[TestMethod]
	public void Nothing_is_kept_of_a_part_file_that_is_not_there()
	{
		using TempDirectory directory = new("filenq-part");

		Assert.AreEqual(0L, FtpPartFile.PrepareResume(directory.Combine("a.part"), 100, resume: true));
	}

	[TestMethod]
	public void A_shorter_part_file_is_continued_where_it_ends()
	{
		using TempDirectory directory = new("filenq-part");
		File.WriteAllBytes(directory.Combine("a.part"), new byte[40]);

		Assert.AreEqual(40L, FtpPartFile.PrepareResume(directory.Combine("a.part"), 100, resume: true));
		Assert.IsTrue(File.Exists(directory.Combine("a.part")));
	}

	[TestMethod]
	public void A_part_file_as_long_as_the_file_is_kept_for_the_final_check()
	{
		using TempDirectory directory = new("filenq-part");
		File.WriteAllBytes(directory.Combine("a.part"), new byte[100]);

		Assert.AreEqual(100L, FtpPartFile.PrepareResume(directory.Combine("a.part"), 100, resume: true));
	}

	[TestMethod]
	public void A_part_file_longer_than_the_file_is_somebody_elses_data_and_goes()
	{
		using TempDirectory directory = new("filenq-part");
		File.WriteAllBytes(directory.Combine("a.part"), new byte[101]);

		Assert.AreEqual(0L, FtpPartFile.PrepareResume(directory.Combine("a.part"), 100, resume: true));
		Assert.IsFalse(File.Exists(directory.Combine("a.part")));
	}

	[TestMethod]
	public void Without_resume_the_part_file_goes_so_that_the_copy_is_fresh()
	{
		using TempDirectory directory = new("filenq-part");
		File.WriteAllBytes(directory.Combine("a.part"), new byte[40]);

		Assert.AreEqual(0L, FtpPartFile.PrepareResume(directory.Combine("a.part"), 100, resume: false));
		Assert.IsFalse(File.Exists(directory.Combine("a.part")));
	}

	[TestMethod]
	public void The_part_files_of_other_versions_of_the_target_go_and_nothing_else_does()
	{
		using TempDirectory directory = new("filenq-part");
		string target = directory.Combine("a.txt");
		string keep = directory.Combine("a.txt.filenq-20-2.part");
		string[] stale = [directory.Combine("a.txt.filenq-10-1.part"), directory.Combine("a.txt.filenq-999-123456789.part")];
		string[] untouched =
		[
			directory.Combine("a.txt.filenq-xx-2.part"),
			directory.Combine("a.txt.filenq-10-.part"),
			directory.Combine("a.txt.filenq-10-1.part.bak"),
			directory.Combine("a.txt.filenq-10-1x.part"),
			directory.Combine("b.txt.filenq-10-1.part"),
			directory.Combine("a.txt2.filenq-10-1.part"),
			directory.Combine("xa.txt.filenq-10-1.part"),
			directory.Combine("A.TXT.filenq-10-1.part.txt"),
			directory.Combine("a.txt"),
			directory.Combine("other.part"),
		];

		foreach (string path in (string[])[keep, .. stale, .. untouched])
			File.WriteAllText(path, "x");

		FtpPartFile.DeleteStale(target, keep);

		Assert.IsTrue(File.Exists(keep), "The part file that is continued was deleted.");

		foreach (string path in stale)
			Assert.IsFalse(File.Exists(path), $"{Path.GetFileName(path)} was not deleted.");

		foreach (string path in untouched)
			Assert.IsTrue(File.Exists(path), $"{Path.GetFileName(path)} was deleted, and is not a part file of this target.");
	}

	[TestMethod]
	public void On_a_system_that_tells_case_apart_a_part_file_that_differs_only_in_case_is_another_files()
	{
		// Windows does not tell case apart: there the names are the same file, which is cleaned up like the others.
		if (OperatingSystem.IsWindows())
			return;

		using TempDirectory directory = new("filenq-part");
		string other = directory.Combine("A.TXT.filenq-10-1.part");
		File.WriteAllText(other, "x");

		FtpPartFile.DeleteStale(directory.Combine("a.txt"), directory.Combine("a.txt.filenq-20-2.part"));

		Assert.IsTrue(File.Exists(other), "The part file of a file whose name differs only in case was deleted.");
	}

	[TestMethod]
	public void Cleaning_up_in_a_folder_that_is_not_there_is_not_an_error()
	{
		using TempDirectory directory = new("filenq-part");

		FtpPartFile.DeleteStale(Path.Combine(directory.Path, "missing", "a.txt"), Path.Combine(directory.Path, "missing", "a.txt.filenq-1-1.part"));
	}

	[TestMethod]
	public void Deleting_a_file_that_is_not_there_is_not_an_error_and_a_file_that_is_there_goes()
	{
		using TempDirectory directory = new("filenq-part");
		File.WriteAllText(directory.Combine("a.part"), "x");

		FtpPartFile.TryDelete(directory.Combine("missing.part"));
		FtpPartFile.TryDelete(directory.Combine("a.part"));

		Assert.IsFalse(File.Exists(directory.Combine("a.part")));
	}
}
