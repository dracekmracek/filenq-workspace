// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Ftp.Tests;

[TestClass]
public sealed class FtpPathTests
{
	[TestMethod]
	[DataRow("a")]
	[DataRow("file name.txt")]
	[DataRow("žluťoučký kůň.txt")]
	[DataRow(".hidden")]
	[DataRow("..hidden")]
	[DataRow("a b")]
	[DataRow("a\u00a0b")]
	[DataRow("\u200bzero-width-space")]
	[DataRow("zero-width-space\u200b")]
	[DataRow(" leading space")]
	[DataRow("\u00a0leading nbsp")]
	[DataRow("100%25.txt")]
	[DataRow("a;b&c=d")]
	public void Ordinary_names_are_valid(string name)
		=> Assert.IsTrue(FtpPath.IsValidName(name));

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow(".")]
	[DataRow("..")]
	[DataRow("a/b")]
	[DataRow("/")]
	[DataRow("a\nb")]
	[DataRow("a\rb")]
	[DataRow("a\r\nDELE b")]
	[DataRow("a\0b")]
	[DataRow("a\tb")]
	[DataRow("a\u2028b")]
	[DataRow("a\u2029b")]
	[DataRow("a\u0085b")]
	public void Names_that_could_leave_the_folder_or_end_a_command_are_invalid(string? name)
		=> Assert.IsFalse(FtpPath.IsValidName(name));

	// The client library takes a backslash for a separator and cuts white space from the ends of a path: it would address another file than the one named.
	[TestMethod]
	[DataRow("a\\b")]
	[DataRow("a\\")]
	[DataRow("\\a")]
	[DataRow("..\\..\\x")]
	[DataRow(" ")]
	[DataRow("a ")]
	[DataRow("a\u00a0")]
	[DataRow("a\u3000")]
	[DataRow("a\u2003")]
	public void Names_that_the_client_library_would_change_on_the_way_to_the_server_are_invalid(string? name)
		=> Assert.IsFalse(FtpPath.IsValidName(name));

	[TestMethod]
	public void A_name_is_limited_in_bytes_not_in_characters()
	{
		Assert.IsTrue(FtpPath.IsValidName(new string('a', FtpPath.MaxNameBytes)));
		Assert.IsFalse(FtpPath.IsValidName(new string('a', FtpPath.MaxNameBytes + 1)));

		// Two bytes each in UTF-8.
		Assert.IsTrue(FtpPath.IsValidName(new string('ž', 127)));
		Assert.IsFalse(FtpPath.IsValidName(new string('ž', 128)));
	}

	[TestMethod]
	[DataRow("/", "a", "/a")]
	[DataRow("/a", "b", "/a/b")]
	[DataRow("/a/", "b", "/a/b")]
	[DataRow("", "b", "b")]
	[DataRow("rel", "b", "rel/b")]
	public void A_name_is_appended_to_a_folder(string directory, string name, string expected)
		=> Assert.AreEqual(expected, FtpPath.Combine(directory, name));

	[TestMethod]
	[DataRow("..")]
	[DataRow("a/b")]
	[DataRow("")]
	[DataRow("a\r\nb")]
	public void An_invalid_name_is_never_appended(string name)
		=> Assert.Throws<ArgumentException>(() => FtpPath.Combine("/a", name));

	[TestMethod]
	[DataRow("/a//b/./c/", "/a/b/c")]
	[DataRow("/", "/")]
	[DataRow("//", "/")]
	[DataRow("/.", "/")]
	[DataRow("", "")]
	[DataRow(".", ".")]
	[DataRow("a/./b", "a/b")]
	[DataRow("a/b/", "a/b")]
	public void Paths_are_made_plain(string path, string expected)
		=> Assert.AreEqual(expected, FtpPath.Normalize(path));

	[TestMethod]
	public void Double_dots_are_never_collapsed_because_a_link_may_lead_anywhere()
	{
		Assert.AreEqual("/a/../b", FtpPath.Normalize("/a/../b"));
		Assert.AreEqual("../..", FtpPath.Normalize("../../"));
	}

	[TestMethod]
	[DataRow("/a/b", "/a")]
	[DataRow("/a", "/")]
	[DataRow("a/b", "a")]
	[DataRow("/a/b/", "/a")]
	public void The_parent_is_the_folder_above(string path, string expected)
		=> Assert.AreEqual(expected, FtpPath.GetParent(path));

	[TestMethod]
	[DataRow("/")]
	[DataRow("a")]
	[DataRow("")]
	public void The_root_and_a_bare_name_have_no_parent(string path)
		=> Assert.IsNull(FtpPath.GetParent(path));

	[TestMethod]
	[DataRow("/a/b", "b")]
	[DataRow("/a/b/", "b")]
	[DataRow("a", "a")]
	[DataRow("/", "")]
	public void The_name_is_the_last_segment(string path, string expected)
		=> Assert.AreEqual(expected, FtpPath.GetName(path));

	[TestMethod]
	[DataRow("/", true)]
	[DataRow("/a", true)]
	[DataRow("a", false)]
	[DataRow("", false)]
	public void Absolute_paths_start_with_a_slash(string path, bool expected)
		=> Assert.AreEqual(expected, FtpPath.IsAbsolute(path));

	[TestMethod]
	[DataRow("")]
	[DataRow("/a\r\nDELE /b")]
	[DataRow("/a\nb")]
	[DataRow("/a\0b")]
	[DataRow("/a\\b")]
	[DataRow("\\a")]
	[DataRow("/trail ")]
	[DataRow("/trail\u00a0")]
	[DataRow("/trail\u3000")]
	[DataRow("/dir/trail /")]
	[DataRow("/dir/ ")]
	[DataRow("rel")]
	[DataRow("a/b")]
	[DataRow("./x")]
	[DataRow("../x")]
	[DataRow(".")]
	[DataRow(" /x")]
	public void A_path_that_no_server_could_be_asked_about_is_refused(string path)
		=> Assert.Throws<ArgumentException>(() => FtpPath.ThrowIfInvalid(path, nameof(path)));

	// What the client library leaves alone is sent as written, spaces inside a path and unusual characters included.
	[TestMethod]
	[DataRow("/ x")]
	[DataRow("/a b /c")]
	[DataRow("/x/ y /z")]
	[DataRow("/ /x")]
	[DataRow("/\u200bzero")]
	[DataRow("/zero\u200b")]
	[DataRow("/a;b&c")]
	[DataRow("/$HOME/`id`/$(id)")]
	[DataRow("/a%00b")]
	public void A_path_that_the_client_library_sends_as_written_is_accepted(string path)
		=> FtpPath.ThrowIfInvalid(path, nameof(path));

	[TestMethod]
	public void A_path_is_limited_in_bytes()
	{
		FtpPath.ThrowIfInvalid("/" + new string('a', FtpPath.MaxPathBytes - 1), "path");

		Assert.Throws<ArgumentException>(() => FtpPath.ThrowIfInvalid("/" + new string('a', FtpPath.MaxPathBytes), "path"));
	}

	[TestMethod]
	[DataRow("/")]
	[DataRow("//")]
	[DataRow("/a/.")]
	[DataRow("/a/..")]
	[DataRow(".")]
	[DataRow("..")]
	[DataRow("")]
	public void A_path_that_names_no_entry_is_no_target_for_a_delete_or_a_rename(string path)
		=> Assert.Throws<ArgumentException>(() => FtpPath.ThrowIfNamesNoEntry(path, nameof(path)));

	[TestMethod]
	[DataRow("/a")]
	[DataRow("/a/b")]
	[DataRow("/a/b/")]
	[DataRow("a")]
	[DataRow("/.hidden")]
	public void A_path_that_ends_in_a_name_is_a_target(string path)
		=> FtpPath.ThrowIfNamesNoEntry(path, nameof(path));
}
