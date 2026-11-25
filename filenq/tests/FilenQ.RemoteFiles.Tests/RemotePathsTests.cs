// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.RemoteFiles.Tests;

[TestClass]
public sealed class RemotePathsTests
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
		=> Assert.AreEqual(expected, RemotePaths.Normalize(input));

	[TestMethod]
	[DataRow("a/..")]
	[DataRow("/a/../b")]
	[DataRow("/a/link/../b")]
	[DataRow("..")]
	public void Dot_dot_is_never_collapsed_because_a_link_may_make_it_mean_something_else(string path)
		=> Assert.AreEqual(path, RemotePaths.Normalize(path));

	[TestMethod]
	[DataRow("a")]
	[DataRow("/a")]
	[DataRow("a/b")]
	[DataRow("/a/b/")]
	[DataRow("a/.hidden")]
	[DataRow("a/..b")]
	[DataRow("a/b..")]
	[DataRow("a/...")]
	public void A_path_that_ends_in_a_name_names_something(string path)
		=> RemotePaths.ThrowIfNamesNoEntry(path, "path");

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
	public void A_path_that_ends_in_the_root_or_a_dot_segment_names_nothing(string path)
	{
		ArgumentException refused = Assert.Throws<ArgumentException>(() => RemotePaths.ThrowIfNamesNoEntry(path, "somewhere"));

		Assert.AreEqual("somewhere", refused.ParamName);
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
		Assert.AreEqual(parent, RemotePaths.GetParent(path));
		Assert.AreEqual(name, RemotePaths.GetName(path));
	}

	[TestMethod]
	public void Absolute_paths_start_with_a_slash()
	{
		Assert.IsTrue(RemotePaths.IsAbsolute("/"));
		Assert.IsTrue(RemotePaths.IsAbsolute("/a"));
		Assert.IsFalse(RemotePaths.IsAbsolute("a"));
		Assert.IsFalse(RemotePaths.IsAbsolute("."));
		Assert.IsFalse(RemotePaths.IsAbsolute(string.Empty));
		_ = Assert.Throws<ArgumentNullException>(() => RemotePaths.IsAbsolute(null!));
	}

	[TestMethod]
	[DataRow("/a")]
	[DataRow("/")]
	[DataRow("/příliš/žluťoučký")]
	[DataRow("/with space/ and trailing ")]
	public void A_path_that_a_protocol_may_take_is_accepted(string path)
		=> RemotePaths.ThrowIfInvalid(path, "p");

	[TestMethod]
	[DataRow("a")]
	[DataRow(".")]
	[DataRow("relative/path")]
	[DataRow("/a\0b")]
	[DataRow("/a\nb")]
	[DataRow("/a\rb")]
	[DataRow("/a\tb")]
	[DataRow("/a\u2028b")]
	[DataRow("/a\u2029b")]
	public void A_path_that_no_protocol_could_use_is_refused(string path)
	{
		ArgumentException refused = Assert.Throws<ArgumentException>(() => RemotePaths.ThrowIfInvalid(path, "p"));

		Assert.AreEqual("p", refused.ParamName);
	}

	[TestMethod]
	public void A_missing_path_is_refused_with_the_exception_of_its_kind()
	{
		_ = Assert.Throws<ArgumentNullException>(() => RemotePaths.ThrowIfInvalid(null!, "p"));
		_ = Assert.Throws<ArgumentException>(() => RemotePaths.ThrowIfInvalid(string.Empty, "p"));
	}

	[TestMethod]
	[DataRow("/a", "b", "/a/b")]
	[DataRow("/a/", "b", "/a/b")]
	[DataRow("", "b", "b")]
	[DataRow("/", "b", "/b")]
	[DataRow(".", "b", "./b")]
	[DataRow("rel", "name with space", "rel/name with space")]
	[DataRow("/a", "x\\y", "/a/x\\y")]
	public void A_name_is_appended_to_a_folder_with_one_separator(string directory, string name, string expected)
		=> Assert.AreEqual(expected, RemotePaths.Combine(directory, name));

	[TestMethod]
	[DataRow("")]
	[DataRow(".")]
	[DataRow("..")]
	[DataRow("a/b")]
	[DataRow("/")]
	[DataRow("a\0b")]
	public void A_name_that_could_lead_out_of_the_folder_is_refused(string name)
	{
		ArgumentException refused = Assert.Throws<ArgumentException>(() => RemotePaths.Combine("/folder", name));

		Assert.AreEqual("name", refused.ParamName);
	}

	[TestMethod]
	[DataRow("a", true)]
	[DataRow("příliš žluťoučký.txt", true)]
	[DataRow("x\\y", true)]
	[DataRow(".hidden", true)]
	[DataRow("...", true)]
	[DataRow("", false)]
	[DataRow(".", false)]
	[DataRow("..", false)]
	[DataRow("a/b", false)]
	[DataRow("a\0b", false)]
	[DataRow("/", false)]
	[DataRow("/a", false)]
	[DataRow("a/", false)]
	[DataRow("\0", false)]
	[DataRow("\0a", false)]
	[DataRow("a\0", false)]
	public void A_name_is_valid_when_it_is_one_segment_that_cannot_lead_out_of_its_folder(string name, bool valid)
		=> Assert.AreEqual(valid, RemotePaths.IsValidName(name));

	[TestMethod]
	public void A_name_is_limited_by_its_utf8_length_not_by_its_characters()
	{
		Assert.IsFalse(RemotePaths.IsValidName(null));
		Assert.IsTrue(RemotePaths.IsValidName(new string('a', RemotePaths.MaxNameBytes)));
		Assert.IsFalse(RemotePaths.IsValidName(new string('a', RemotePaths.MaxNameBytes + 1)));
		Assert.IsTrue(RemotePaths.IsValidName(new string('\u00e1', RemotePaths.MaxNameBytes / 2)), "127 two-byte characters are 254 bytes");
		Assert.IsFalse(RemotePaths.IsValidName(new string('\u00e1', (RemotePaths.MaxNameBytes / 2) + 1)), "128 two-byte characters are 256 bytes");
	}

	[TestMethod]
	public void A_missing_name_or_folder_is_refused_with_the_exception_of_its_kind()
	{
		_ = Assert.Throws<ArgumentNullException>(() => RemotePaths.Combine(null!, "b"));
		_ = Assert.Throws<ArgumentException>(() => RemotePaths.Combine("/a", null!));
	}
}
