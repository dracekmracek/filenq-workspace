// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles.Import;

namespace FilenQ.Profiles.Tests;

[TestClass]
public sealed class SshConfigPathsTests
{
	[TestMethod]
	public void The_home_folder_stands_for_a_tilde_and_a_tilde_with_a_slash_only()
	{
		string home = FakeImportFileSystem.Home;

		Assert.AreEqual(home, SshConfigPaths.ExpandHome("~", home));
		Assert.AreEqual(Path.Combine(home, "a", "b"), SshConfigPaths.ExpandHome("~/a/b", home));
		Assert.AreEqual("~other/a", SshConfigPaths.ExpandHome("~other/a", home));
		Assert.AreEqual("a~/b", SshConfigPaths.ExpandHome("a~/b", home));
		Assert.AreEqual("/etc/x", SshConfigPaths.ExpandHome("/etc/x", home));
		Assert.AreEqual("rel/x", SshConfigPaths.ExpandHome("rel/x", home));
	}

	[TestMethod]
	[DataRow("a.conf", "*.conf", true)]
	[DataRow("a.conf", "*.cfg", false)]
	[DataRow("a.conf", "?.conf", true)]
	[DataRow("ab.conf", "?.conf", false)]
	[DataRow(".hidden.conf", "*.conf", false)]
	[DataRow(".hidden.conf", ".*", true)]
	[DataRow(".hidden", "?hidden", false)]
	[DataRow("b1", "b[0-9]", true)]
	[DataRow("bx", "b[0-9]", false)]
	[DataRow("bx", "b[!0-9]", true)]
	[DataRow("b1", "b[^0-9]", false)]
	[DataRow("b]", "b[]]", true)]
	[DataRow("b-", "b[a-]", true)]
	[DataRow("ba", "b[a-]", true)]
	[DataRow("bb", "b[a-]", false)]
	[DataRow("b[", "b[", true)]
	[DataRow("b[x", "b[x", true)]
	[DataRow("[a-", "[a-", true)]
	[DataRow("b[a-", "b[a-", true)]
	[DataRow("ab", "a?", true)]
	[DataRow("a", "a*", true)]
	[DataRow("work", "w*k", true)]
	[DataRow("works", "w*k", false)]
	public void A_name_is_matched_against_a_part_of_a_path_with_wildcards(string name, string pattern, bool expected)
	{
		Assert.AreEqual(expected, SshConfigPaths.Matches(name, pattern));
	}

	[TestMethod]
	public void A_pattern_without_a_wildcard_names_the_file_when_it_exists_and_nothing_when_it_does_not()
	{
		string present = FakeImportFileSystem.UnderHome(".ssh", "extra.conf");
		FakeImportFileSystem files = new FakeImportFileSystem().Add(present, "x");

		CollectionAssert.AreEqual(new[] { present }, SshConfigPaths.Expand(files, present).ToArray());
		Assert.AreEqual(0, SshConfigPaths.Expand(files, FakeImportFileSystem.UnderHome(".ssh", "none.conf")).Count);
		Assert.AreEqual(0, SshConfigPaths.Expand(files, FakeImportFileSystem.UnderHome(".ssh")).Count, "a folder is no file");
		Assert.AreEqual(0, SshConfigPaths.Expand(files, string.Empty).Count);
	}

	[TestMethod]
	public void A_wildcard_names_every_file_that_matches_in_the_order_of_the_paths_and_not_a_name_with_a_dot_in_front()
	{
		string folder = FakeImportFileSystem.UnderHome(".ssh", "conf.d");
		FakeImportFileSystem files = new FakeImportFileSystem()
			.Add(Path.Combine(folder, "b.conf"), "b")
			.Add(Path.Combine(folder, "a.conf"), "a")
			.Add(Path.Combine(folder, "c.txt"), "c")
			.Add(Path.Combine(folder, ".hidden.conf"), "h")
			.Add(Path.Combine(folder, "deeper", "d.conf"), "d");

		string[] expected = [Path.Combine(folder, "a.conf"), Path.Combine(folder, "b.conf")];

		CollectionAssert.AreEqual(expected, SshConfigPaths.Expand(files, Path.Combine(folder, "*.conf")).ToArray());
	}

	[TestMethod]
	public void A_wildcard_in_a_folder_of_the_path_is_expanded_too()
	{
		FakeImportFileSystem files = new FakeImportFileSystem()
			.Add(FakeImportFileSystem.UnderHome("sites", "one", "ssh.conf"), "1")
			.Add(FakeImportFileSystem.UnderHome("sites", "two", "ssh.conf"), "2")
			.Add(FakeImportFileSystem.UnderHome("sites", "two", "other.conf"), "o")
			.Add(FakeImportFileSystem.UnderHome("sites", "plain.conf"), "p");

		string[] expected = [FakeImportFileSystem.UnderHome("sites", "one", "ssh.conf"), FakeImportFileSystem.UnderHome("sites", "two", "ssh.conf")];

		CollectionAssert.AreEqual(expected, SshConfigPaths.Expand(files, Path.Combine(FakeImportFileSystem.Home, "sites", "*", "ssh.conf")).ToArray());
	}

	[TestMethod]
	public void A_tilde_with_a_backslash_is_the_home_folder_only_where_the_backslash_is_the_separator()
	{
		string home = FakeImportFileSystem.Home;
		string expected = OperatingSystem.IsWindows() ? Path.Combine(home, "a") : "~\\a";

		Assert.AreEqual(expected, SshConfigPaths.ExpandHome("~\\a", home));
	}

	[TestMethod]
	public void A_backslash_in_a_folder_name_is_a_character_of_the_name_where_it_is_not_the_separator()
	{
		string file = Path.Combine(FakeImportFileSystem.Home, "odd\\name", "x.conf");
		FakeImportFileSystem files = new FakeImportFileSystem().Add(file, "x");

		CollectionAssert.AreEqual(new[] { file }, SshConfigPaths.Expand(files, Path.Combine(FakeImportFileSystem.Home, "odd\\name", "*.conf")).ToArray());
	}
}
