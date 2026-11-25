// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles.Import;
using FilenQ.TestSupport;

namespace FilenQ.Profiles.Tests;

/// <summary>The real files of an import: bounded, and never an exception for what is not there.</summary>
[TestClass]
public sealed class LocalImportFileSystemTests
{
	private static readonly LocalImportFileSystem s_files = new();

	[TestMethod]
	public void A_file_is_read_whole()
	{
		using TempDirectory folder = new("filenq-import-fs");
		byte[] content = [0, 1, 2, 255, 254, 10, 13];
		File.WriteAllBytes(folder.Combine("config"), content);

		CollectionAssert.AreEqual(content, s_files.ReadFile(folder.Combine("config")));
	}

	[TestMethod]
	public void An_empty_file_is_an_empty_array_and_not_a_missing_file()
	{
		using TempDirectory folder = new("filenq-import-fs");
		File.WriteAllBytes(folder.Combine("config"), []);

		byte[]? bytes = s_files.ReadFile(folder.Combine("config"));

		Assert.IsNotNull(bytes);
		Assert.IsEmpty(bytes);
	}

	[TestMethod]
	public void A_file_of_the_largest_size_is_read_and_one_byte_more_is_not()
	{
		using TempDirectory folder = new("filenq-import-fs");
		File.WriteAllBytes(folder.Combine("limit"), new byte[LocalImportFileSystem.MaxFileBytes]);
		File.WriteAllBytes(folder.Combine("over"), new byte[LocalImportFileSystem.MaxFileBytes + 1]);

		byte[]? atTheLimit = s_files.ReadFile(folder.Combine("limit"));

		Assert.IsNotNull(atTheLimit);
		Assert.AreEqual(LocalImportFileSystem.MaxFileBytes, atTheLimit.LongLength);
		Assert.IsNull(s_files.ReadFile(folder.Combine("over")));
	}

	[TestMethod]
	public void What_is_not_a_readable_file_is_nothing_and_not_an_exception()
	{
		using TempDirectory folder = new("filenq-import-fs");
		_ = Directory.CreateDirectory(folder.Combine("a-folder"));

		Assert.IsNull(s_files.ReadFile(folder.Combine("missing")));
		Assert.IsNull(s_files.ReadFile(folder.Combine("a-folder")), "a folder is no file");
		Assert.IsNull(s_files.ReadFile(Path.Combine(folder.Combine("missing"), "deeper")));
		Assert.IsNull(s_files.ReadFile(string.Empty));
		Assert.IsNull(s_files.ReadFile("bad\0name"));
	}

	[TestMethod]
	public void A_file_that_is_read_by_someone_else_at_the_same_time_can_be_read()
	{
		using TempDirectory folder = new("filenq-import-fs");
		string path = folder.Combine("config");
		File.WriteAllText(path, "Host a");

		using FileStream holder = new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);

		Assert.AreEqual("Host a", System.Text.Encoding.UTF8.GetString(s_files.ReadFile(path)!));
	}

	[TestMethod]
	public void A_folder_lists_the_names_of_what_is_in_it_and_nothing_else()
	{
		using TempDirectory folder = new("filenq-import-fs");
		File.WriteAllText(folder.Combine("a.conf"), "x");
		File.WriteAllText(folder.Combine(".hidden"), "x");
		_ = Directory.CreateDirectory(folder.Combine("sub"));
		File.WriteAllText(Path.Combine(folder.Combine("sub"), "inner.conf"), "x");

		CollectionAssert.AreEquivalent(new[] { "a.conf", ".hidden", "sub" }, s_files.ListEntries(folder.Path).ToArray());
	}

	[TestMethod]
	public void What_is_not_a_folder_has_no_entries()
	{
		using TempDirectory folder = new("filenq-import-fs");
		File.WriteAllText(folder.Combine("a-file"), "x");

		Assert.IsEmpty(s_files.ListEntries(folder.Combine("missing")));
		Assert.IsEmpty(s_files.ListEntries(folder.Combine("a-file")));
		Assert.IsEmpty(s_files.ListEntries(string.Empty));
		Assert.IsEmpty(s_files.ListEntries("bad\0name"));
	}

	[TestMethod]
	public void A_file_and_a_folder_are_told_apart_and_what_is_not_there_is_neither()
	{
		using TempDirectory folder = new("filenq-import-fs");
		File.WriteAllText(folder.Combine("a-file"), "x");
		_ = Directory.CreateDirectory(folder.Combine("a-folder"));

		Assert.IsTrue(s_files.FileExists(folder.Combine("a-file")));
		Assert.IsFalse(s_files.FileExists(folder.Combine("a-folder")));
		Assert.IsFalse(s_files.FileExists(folder.Combine("missing")));
		Assert.IsFalse(s_files.FileExists("bad\0name"));

		Assert.IsTrue(s_files.FolderExists(folder.Combine("a-folder")));
		Assert.IsFalse(s_files.FolderExists(folder.Combine("a-file")));
		Assert.IsFalse(s_files.FolderExists(folder.Combine("missing")));
		Assert.IsFalse(s_files.FolderExists("bad\0name"));
	}
}
