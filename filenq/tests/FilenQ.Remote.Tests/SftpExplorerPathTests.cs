// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.Sftp;

namespace FilenQ.Remote.Tests;

/// <summary>
/// The form in which a file manager writes the place of an item: the path is exactly what it is. A file manager puts a name behind a folder and cuts the last
/// name off a path with plain string operations, so what a name holds (a percent sign, a hash, a question mark) must come back as it went in.
/// </summary>
[TestClass]
public sealed class SftpExplorerPathTests
{
	private static SftpUrl Read(string text)
	{
		Assert.IsTrue(SftpUrl.TryParseExplorerPath(text, out SftpUrl? url, out SftpUrlProblem problem), $"{text}: {problem}");
		Assert.AreEqual(SftpUrlProblem.None, problem);

		return url;
	}

	[TestMethod]
	[DataRow("sftp://host", null, "host", 22, "/")]
	[DataRow("sftp://host/", null, "host", 22, "/")]
	[DataRow("sftp://host:2222", null, "host", 2222, "/")]
	[DataRow("sftp://user@host", "user", "host", 22, "/")]
	[DataRow("sftp://user@host:2222/a/b", "user", "host", 2222, "/a/b")]
	[DataRow("SFTP://User@Example.COM/Path", "User", "example.com", 22, "/Path")]
	[DataRow("sftp://[::1]:2222/x", null, "::1", 2222, "/x")]
	[DataRow("sftp://dom%5Cuser@host/x", @"dom\user", "host", 22, "/x")]
	[DataRow("sftp://host//a///b/./c/", null, "host", 22, "/a/b/c")]
	[DataRow("sftp://host/a/../b", null, "host", 22, "/a/../b")]
	[DataRow("  sftp://host/a", null, "host", 22, "/a")]
	public void A_place_is_read_into_its_parts(string text, string? userName, string host, int port, string path)
	{
		SftpUrl url = Read(text);

		Assert.AreEqual(userName, url.UserName);
		Assert.AreEqual(host, url.Host);
		Assert.AreEqual(port, url.Port);
		Assert.AreEqual(path, url.Path);
	}

	[TestMethod]
	[DataRow("sftp://host/100%", "/100%")]
	[DataRow("sftp://host/a%20b", "/a%20b")]
	[DataRow("sftp://host/%zz", "/%zz")]
	[DataRow("sftp://host/50%25", "/50%25")]
	[DataRow("sftp://host/what?", "/what?")]
	[DataRow("sftp://host/c#sharp", "/c#sharp")]
	[DataRow("sftp://host/a?b=c#d", "/a?b=c#d")]
	[DataRow("sftp://host/a%2Fb", "/a%2Fb")]
	[DataRow("sftp://host/my folder/file name.txt", "/my folder/file name.txt")]
	[DataRow("sftp://host/šedý kůň/ünï", "/šedý kůň/ünï")]
	[DataRow("sftp://host/\U0001F600/x", "/\U0001F600/x")]
	[DataRow("sftp://host/ends with a space ", "/ends with a space ")]
	[DataRow("sftp://host/~/x", "/~/x")]
	public void A_path_is_taken_literally(string text, string path)
	{
		Assert.AreEqual(path, Read(text).Path);
	}

	[TestMethod]
	public void The_address_form_reads_the_same_text_the_other_way()
	{
		Assert.IsTrue(SftpUrl.TryParse("sftp://host/100%25/a%20b", out SftpUrl? url, out _));
		Assert.AreEqual("/100%/a b", url.Path);

		Assert.IsFalse(SftpUrl.TryParse("sftp://host/100%", out _, out SftpUrlProblem problem));
		Assert.AreEqual(SftpUrlProblem.InvalidEscape, problem, "in an address a percent sign starts an escape");

		Assert.IsFalse(SftpUrl.TryParse("sftp://host/a?b", out _, out problem));
		Assert.AreEqual(SftpUrlProblem.QueryOrFragment, problem, "in an address a question mark starts a query");
	}

	[TestMethod]
	public void What_ends_the_text_is_part_of_the_path_but_what_starts_it_is_not()
	{
		Assert.AreEqual("/a ", Read("sftp://host/a ").Path);
		Assert.AreEqual("/a", Read("   sftp://host/a").Path);

		Assert.IsTrue(SftpUrl.TryParse("sftp://host/a ", out SftpUrl? typed, out _));
		Assert.AreEqual("/a", typed.Path, "a typed address is trimmed on both sides, as before");
	}

	[TestMethod]
	[DataRow(null, SftpUrlProblem.Empty)]
	[DataRow("", SftpUrlProblem.Empty)]
	[DataRow("   ", SftpUrlProblem.Empty)]
	[DataRow("host/a", SftpUrlProblem.NotSftp)]
	[DataRow("ftp://host/a", SftpUrlProblem.NotSftp)]
	[DataRow("sftp:/host/a", SftpUrlProblem.NotSftp)]
	[DataRow("sftp://", SftpUrlProblem.MissingHost)]
	[DataRow("sftp:///a", SftpUrlProblem.MissingHost)]
	[DataRow("sftp://user@/a", SftpUrlProblem.MissingHost)]
	[DataRow("sftp://ho st/a", SftpUrlProblem.InvalidHost)]
	[DataRow("sftp://host :22/a", SftpUrlProblem.InvalidHost)]
	[DataRow("sftp:// host/a", SftpUrlProblem.InvalidHost)]
	[DataRow("sftp://host /a", SftpUrlProblem.InvalidHost)]
	[DataRow("sftp://host\u00A0/a", SftpUrlProblem.InvalidHost)]
	[DataRow("sftp://host:0/a", SftpUrlProblem.InvalidPort)]
	[DataRow("sftp://host:65536/a", SftpUrlProblem.InvalidPort)]
	[DataRow("sftp://host:x/a", SftpUrlProblem.InvalidPort)]
	[DataRow("sftp://user:secret@host/a", SftpUrlProblem.PasswordInUrl)]
	[DataRow("sftp://user:@host/a", SftpUrlProblem.PasswordInUrl)]
	[DataRow("sftp://%20@host/a", SftpUrlProblem.InvalidUser)]
	[DataRow("sftp://us%2Fer@host/a", SftpUrlProblem.InvalidUser)]
	[DataRow("sftp://us%zzer@host/a", SftpUrlProblem.InvalidEscape)]
	[DataRow("sftp://host?x=1/a", SftpUrlProblem.QueryOrFragment)]
	[DataRow("sftp://host#frag/a", SftpUrlProblem.QueryOrFragment)]
	[DataRow("sftp://us?er@host/a", SftpUrlProblem.QueryOrFragment)]
	[DataRow("sftp://host/a\nb", SftpUrlProblem.InvalidCharacter)]
	[DataRow("sftp://host/a\tb", SftpUrlProblem.InvalidCharacter)]
	[DataRow("sftp://host/a\u0085b", SftpUrlProblem.InvalidCharacter)]
	public void A_text_that_is_not_a_place_says_what_is_wrong(string? text, SftpUrlProblem expected)
	{
		Assert.IsFalse(SftpUrl.TryParseExplorerPath(text, out SftpUrl? url, out SftpUrlProblem problem));
		Assert.IsNull(url);
		Assert.AreEqual(expected, problem);
	}

	[TestMethod]
	public void Half_of_a_surrogate_pair_is_not_a_character_of_a_path_or_of_a_user_name()
	{
		// Built here: a literal like this does not survive being passed through the test host's serialization.
		string halfOfAPair = new([(char)0xD800]);

		foreach (string text in new[] { "sftp://host/a" + halfOfAPair + "b", "sftp://us" + halfOfAPair + "er@host/a" })
		{
			Assert.IsFalse(SftpUrl.TryParseExplorerPath(text, out SftpUrl? url, out SftpUrlProblem problem), text);
			Assert.IsNull(url);
			Assert.AreEqual(SftpUrlProblem.InvalidCharacter, problem, text);
		}
	}

	[TestMethod]
	public void A_path_that_is_too_long_is_refused_and_one_that_just_fits_is_not()
	{
		string fits = "/" + new string('a', SftpPath.MaxPathBytes - 1);
		string tooLong = fits + "b";

		Assert.AreEqual(fits, Read("sftp://host" + fits).Path);

		Assert.IsFalse(SftpUrl.TryParseExplorerPath("sftp://host" + tooLong, out _, out SftpUrlProblem problem));
		Assert.AreEqual(SftpUrlProblem.PathTooLong, problem);

		string multiByte = "/" + new string('\u00E9', SftpPath.MaxPathBytes / 2);

		Assert.IsFalse(SftpUrl.TryParseExplorerPath("sftp://host" + multiByte, out _, out problem), "the limit is in bytes, not in characters");
		Assert.AreEqual(SftpUrlProblem.PathTooLong, problem);
	}

	[TestMethod]
	public void The_root_is_written_without_a_path_and_everything_else_with_it()
	{
		Assert.AreEqual("sftp://host", SftpUrl.Create("host", path: "/").ToExplorerPath());
		Assert.AreEqual("sftp://host", SftpUrl.Create("host").ToExplorerPath(), "an address without a path has no form here and is the root");
		Assert.AreEqual("sftp://host/home", SftpUrl.Create("host", path: "/home").ToExplorerPath());
		Assert.AreEqual("sftp://user@host:2222/home/user", SftpUrl.Create("host", 2222, "user", "/home/user").ToExplorerPath());
		Assert.AreEqual("sftp://[::1]/x", SftpUrl.Create("::1", path: "/x").ToExplorerPath());
		Assert.AreEqual("sftp://[2001:db8::1]:2222", SftpUrl.Create("2001:DB8::1", 2222, path: "/").ToExplorerPath());
	}

	[TestMethod]
	public void The_user_name_is_encoded_in_the_form_but_the_path_is_not()
	{
		SftpUrl url = SftpUrl.Create("host", 22, "user@example.com", "/100%/a b?#");

		Assert.AreEqual("sftp://user%40example.com@host/100%/a b?#", url.ToExplorerPath());
		Assert.AreEqual("sftp://user%40example.com@host/100%25/a%20b%3F%23", url.ToString());
	}

	[TestMethod]
	[DataRow("/")]
	[DataRow("/home")]
	[DataRow("/home/user/100%")]
	[DataRow("/a b/c#d/e?f/g%20h/i%zz")]
	[DataRow("/šedý/\U0001F600/名前")]
	[DataRow("/trailing space /x")]
	[DataRow("/a/../b")]
	[DataRow("/%2F")]
	public void A_place_that_is_written_is_read_back_as_the_same_place(string path)
	{
		foreach (SftpUrl url in new[]
		{
			SftpUrl.Create("host", path: path),
			SftpUrl.Create("host", 2222, "dom\\user", path),
			SftpUrl.Create("::1", 22, "user@example.com", path),
			SftpUrl.Create("MÜNCHEN.example", 22, null, path),
		})
		{
			string text = url.ToExplorerPath();

			Assert.AreEqual(url, Read(text), text);
		}
	}

	[TestMethod]
	[DataRow("100%")]
	[DataRow("a%20b")]
	[DataRow("what?")]
	[DataRow("c#sharp")]
	[DataRow("%")]
	[DataRow("%%")]
	[DataRow("?")]
	[DataRow("#")]
	[DataRow("name with spaces ")]
	[DataRow(" leading space")]
	[DataRow("šedý kůň")]
	[DataRow("\U0001F600")]
	[DataRow("~")]
	[DataRow("-rf")]
	[DataRow("a\\b")]
	public void A_name_put_behind_a_folder_and_cut_off_again_with_string_operations_is_the_same_name(string name)
	{
		SftpUrl folder = SftpUrl.Create("host", 22, "user", "/home/user/work");

		// What a file manager does: join with a slash, and cut at the last slash.
		string itemPath = folder.ToExplorerPath() + "/" + name;
		SftpUrl item = Read(itemPath);

		Assert.AreEqual(SftpPath.Combine("/home/user/work", name), item.Path);
		Assert.AreEqual(name, SftpPath.GetName(item.Path!));
		Assert.AreEqual("/home/user/work", SftpPath.GetParent(item.Path!));

		string cutAt = itemPath[..itemPath.LastIndexOf('/')];

		Assert.AreEqual(folder, Read(cutAt), "cutting the name off leaves the folder");
		Assert.AreEqual(item, Read(item.ToExplorerPath()), "and writing what was read gives the same text again");
	}

	[TestMethod]
	public void A_first_level_folder_cut_at_its_last_slash_is_the_root()
	{
		const string text = "sftp://user@host/home";
		SftpUrl folder = Read(text);
		string cutAt = text[..text.LastIndexOf('/')];

		Assert.AreEqual("sftp://user@host", cutAt);
		Assert.AreEqual("/", Read(cutAt).Path, "the text a file manager makes of the parent of a first-level folder is the root, not the folder the server starts in");
		Assert.AreEqual("/home", folder.Path);
	}

	[TestMethod]
	public void The_form_keeps_only_what_the_place_has()
	{
		SftpUrl url = Read("sftp://User@Host.Example:2022/a/b");

		Assert.AreEqual("sftp://User@host.example:2022/a/b", url.ToExplorerPath(), "the host is in lower case, the user as written");
		Assert.AreEqual("sftp://host.example/a/b", Read("sftp://host.example:22/a/b").ToExplorerPath(), "the default port is left out");
		Assert.AreEqual("host.example", url.Host);
		Assert.AreEqual(2022, url.Port);
	}

	[TestMethod]
	public void A_name_with_every_byte_that_a_server_may_hold_is_still_one_name()
	{
		// Linux allows every byte except '/' and NUL; the control characters are not shown by the library at all, so they never get here.
		StringBuilder printable = new();

		for (int c = 0x20; c < 0x7F; c++)
		{
			if (c != '/')
				printable.Append((char)c);
		}

		string name = printable.ToString();
		SftpUrl folder = SftpUrl.Create("host", path: "/f");
		SftpUrl item = Read(folder.ToExplorerPath() + "/" + name);

		Assert.AreEqual(name, SftpPath.GetName(item.Path!));
		Assert.AreEqual("/f", SftpPath.GetParent(item.Path!));
	}
}
