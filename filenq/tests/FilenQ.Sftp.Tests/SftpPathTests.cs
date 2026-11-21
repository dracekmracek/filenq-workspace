// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Sftp.Tests;

[TestClass]
public sealed class SftpPathTests
{
	[TestMethod]
	[DataRow("", "")]
	[DataRow("/", "/")]
	[DataRow("//", "/")]
	[DataRow("/a//b/./c/", "/a/b/c")]
	[DataRow("a/./b", "a/b")]
	[DataRow(".", ".")]
	[DataRow("./", ".")]
	[DataRow("./.", ".")]
	[DataRow("/a/b", "/a/b")]
	[DataRow("a/b/", "a/b")]
	public void Separators_and_dot_segments_are_collapsed_and_nothing_else(string input, string expected)
		=> Assert.AreEqual(expected, SftpPath.Normalize(input));

	[TestMethod]
	[DataRow("a/..")]
	[DataRow("/a/../b")]
	[DataRow("/a/link/../b")]
	[DataRow("..")]
	public void Dot_dot_is_never_collapsed_because_a_link_may_make_it_mean_something_else(string path)
		=> Assert.AreEqual(path, SftpPath.Normalize(path));

	[TestMethod]
	[DataRow("a")]
	[DataRow("/a")]
	[DataRow("a/b")]
	[DataRow("/a/b/")]
	[DataRow("a/.hidden")]
	[DataRow("a/..b")]
	[DataRow("a/b..")]
	[DataRow("a/...")]
	public void A_path_that_ends_in_a_name_may_be_deleted_or_renamed(string path)
		=> SftpPath.ThrowIfNamesNoEntry(path, "path");

	[TestMethod]
	[DataRow("/")]
	[DataRow("//")]
	[DataRow("")]
	[DataRow(".")]
	[DataRow("..")]
	[DataRow("./")]
	[DataRow("a/.")]
	[DataRow("a/..")]
	[DataRow("/a/b/.")]
	[DataRow("/a/b/./")]
	[DataRow("/a/b/../")]
	[DataRow("/a/b//..//")]
	public void A_path_that_ends_in_the_root_or_a_dot_segment_names_nothing_to_delete_or_rename(string path)
	{
		ArgumentException refused = Assert.Throws<ArgumentException>(() => SftpPath.ThrowIfNamesNoEntry(path, "somewhere"));

		Assert.AreEqual("somewhere", refused.ParamName);
	}

	[TestMethod]
	[DataRow("/a", "b", "/a/b")]
	[DataRow("/a/", "b", "/a/b")]
	[DataRow("", "b", "b")]
	[DataRow("/", "b", "/b")]
	[DataRow(".", "b", "./b")]
	[DataRow("rel", "name with space", "rel/name with space")]
	public void A_name_is_appended_to_a_folder(string directory, string name, string expected)
		=> Assert.AreEqual(expected, SftpPath.Combine(directory, name));

	[TestMethod]
	[DataRow("")]
	[DataRow(".")]
	[DataRow("..")]
	[DataRow("a/b")]
	[DataRow("/")]
	[DataRow("a\0b")]
	public void A_name_that_could_lead_out_of_the_folder_is_refused(string name)
	{
		Assert.IsFalse(SftpPath.IsValidName(name));
		Assert.Throws<ArgumentException>(() => SftpPath.Combine("/folder", name));
	}

	[TestMethod]
	public void A_name_is_limited_by_its_utf8_length_not_by_its_characters()
	{
		Assert.IsTrue(SftpPath.IsValidName(new string('a', SftpPath.MaxNameBytes)));
		Assert.IsFalse(SftpPath.IsValidName(new string('a', SftpPath.MaxNameBytes + 1)));

		// "é" is two bytes in UTF-8.
		Assert.IsTrue(SftpPath.IsValidName(new string('é', 127)));
		Assert.IsFalse(SftpPath.IsValidName(new string('é', 128)));
		Assert.IsFalse(SftpPath.IsValidName(null));
	}

	[TestMethod]
	public void The_limit_of_a_name_can_be_lowered_and_counts_bytes()
	{
		// Five characters of three bytes and ".txt": nineteen bytes, ten characters.
		string name = new string('日', 5) + ".txt";

		Assert.IsTrue(SftpPath.IsValidName(name, 19));
		Assert.IsFalse(SftpPath.IsValidName(name, 18));
		Assert.IsTrue(SftpPath.IsValidName(name));
		Assert.IsFalse(SftpPath.IsValidName("..", 255));
	}

	[TestMethod]
	[DataRow("/a/b/c", "/a/b", "c")]
	[DataRow("/a", "/", "a")]
	[DataRow("/", null, "")]
	[DataRow(".", null, "")]
	[DataRow("", null, "")]
	[DataRow("name", null, "name")]
	[DataRow("rel/name", "rel", "name")]
	[DataRow("/a/b/", "/a", "b")]
	[DataRow("/a//b", "/a", "b")]
	public void The_parent_and_the_name_of_a_path(string path, string? parent, string name)
	{
		Assert.AreEqual(parent, SftpPath.GetParent(path));
		Assert.AreEqual(name, SftpPath.GetName(path));
	}

	[TestMethod]
	public void Absolute_paths_start_with_a_slash()
	{
		Assert.IsTrue(SftpPath.IsAbsolute("/"));
		Assert.IsTrue(SftpPath.IsAbsolute("/a"));
		Assert.IsFalse(SftpPath.IsAbsolute("a"));
		Assert.IsFalse(SftpPath.IsAbsolute("."));
		Assert.IsFalse(SftpPath.IsAbsolute(string.Empty));
		Assert.Throws<ArgumentNullException>(() => SftpPath.IsAbsolute(null!));
	}

	[TestMethod]
	public void A_path_no_server_could_use_is_rejected()
	{
		Assert.Throws<ArgumentNullException>(() => SftpPath.ThrowIfInvalid(null!, "p"));
		Assert.Throws<ArgumentException>(() => SftpPath.ThrowIfInvalid(string.Empty, "p"));
		Assert.Throws<ArgumentException>(() => SftpPath.ThrowIfInvalid("/a\0b", "p"));
		Assert.Throws<ArgumentException>(() => SftpPath.ThrowIfInvalid("/" + new string('a', SftpPath.MaxPathBytes), "p"));

		// The limit is in bytes: 2049 characters of two bytes each are too long, 2047 are not.
		Assert.Throws<ArgumentException>(() => SftpPath.ThrowIfInvalid("/" + new string('é', SftpPath.MaxPathBytes / 2), "p"));

		SftpPath.ThrowIfInvalid("/" + new string('a', SftpPath.MaxPathBytes - 1), "p");
		SftpPath.ThrowIfInvalid("/" + new string('é', (SftpPath.MaxPathBytes - 1) / 2), "p");
		SftpPath.ThrowIfInvalid("/příliš/žluťoučký", "p");
	}
}
