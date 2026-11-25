// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.RemoteFiles;

namespace FilenQ.Remote.Tests;

/// <summary>
/// The form in which a file manager writes the place of an item: the path is exactly what it is. A file manager puts a name behind a folder and cuts the last
/// name off a path with plain string operations, so what a name holds (a percent sign, a hash, a question mark) must come back as it went in.
/// </summary>
[TestClass]
public sealed class RemoteExplorerPathTests
{
	private static RemoteUrl Read(string text)
	{
		Assert.IsTrue(RemoteUrl.TryParseExplorerPath(text, out RemoteUrl? url, out RemoteUrlProblem problem), $"{text}: {problem}");
		Assert.AreEqual(RemoteUrlProblem.None, problem);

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
		RemoteUrl url = Read(text);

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
		Assert.IsTrue(RemoteUrl.TryParse("sftp://host/100%25/a%20b", out RemoteUrl? url, out _));
		Assert.AreEqual("/100%/a b", url.Path);

		Assert.IsFalse(RemoteUrl.TryParse("sftp://host/100%", out _, out RemoteUrlProblem problem));
		Assert.AreEqual(RemoteUrlProblem.InvalidEscape, problem, "in an address a percent sign starts an escape");

		Assert.IsFalse(RemoteUrl.TryParse("sftp://host/a?b", out _, out problem));
		Assert.AreEqual(RemoteUrlProblem.QueryOrFragment, problem, "in an address a question mark starts a query");
	}

	[TestMethod]
	public void What_ends_the_text_is_part_of_the_path_but_what_starts_it_is_not()
	{
		Assert.AreEqual("/a ", Read("sftp://host/a ").Path);
		Assert.AreEqual("/a", Read("   sftp://host/a").Path);

		Assert.IsTrue(RemoteUrl.TryParse("sftp://host/a ", out RemoteUrl? typed, out _));
		Assert.AreEqual("/a", typed.Path, "a typed address is trimmed on both sides, as before");
	}

	[TestMethod]
	[DataRow(null, RemoteUrlProblem.Empty)]
	[DataRow("", RemoteUrlProblem.Empty)]
	[DataRow("   ", RemoteUrlProblem.Empty)]
	[DataRow("host/a", RemoteUrlProblem.UnknownScheme)]
	[DataRow("http://host/a", RemoteUrlProblem.UnknownScheme)]
	[DataRow("ftpx://host/a", RemoteUrlProblem.UnknownScheme)]
	[DataRow("ftp:/host/a", RemoteUrlProblem.UnknownScheme)]
	[DataRow("ftpes://", RemoteUrlProblem.MissingHost)]
	[DataRow("ftps://user:secret@host/a", RemoteUrlProblem.PasswordInUrl)]
	[DataRow("sftp:/host/a", RemoteUrlProblem.UnknownScheme)]
	[DataRow("sftp://", RemoteUrlProblem.MissingHost)]
	[DataRow("sftp:///a", RemoteUrlProblem.MissingHost)]
	[DataRow("sftp://user@/a", RemoteUrlProblem.MissingHost)]
	[DataRow("sftp://ho st/a", RemoteUrlProblem.InvalidHost)]
	[DataRow("sftp://host :22/a", RemoteUrlProblem.InvalidHost)]
	[DataRow("sftp:// host/a", RemoteUrlProblem.InvalidHost)]
	[DataRow("sftp://host /a", RemoteUrlProblem.InvalidHost)]
	[DataRow("sftp://host\u00A0/a", RemoteUrlProblem.InvalidHost)]
	[DataRow("sftp://host:0/a", RemoteUrlProblem.InvalidPort)]
	[DataRow("sftp://host:65536/a", RemoteUrlProblem.InvalidPort)]
	[DataRow("sftp://host:x/a", RemoteUrlProblem.InvalidPort)]
	[DataRow("sftp://user:secret@host/a", RemoteUrlProblem.PasswordInUrl)]
	[DataRow("sftp://user:@host/a", RemoteUrlProblem.PasswordInUrl)]
	[DataRow("sftp://%20@host/a", RemoteUrlProblem.InvalidUser)]
	[DataRow("sftp://us%2Fer@host/a", RemoteUrlProblem.InvalidUser)]
	[DataRow("sftp://us%zzer@host/a", RemoteUrlProblem.InvalidEscape)]
	[DataRow("sftp://host?x=1/a", RemoteUrlProblem.QueryOrFragment)]
	[DataRow("sftp://host#frag/a", RemoteUrlProblem.QueryOrFragment)]
	[DataRow("sftp://us?er@host/a", RemoteUrlProblem.QueryOrFragment)]
	[DataRow("sftp://host/a\nb", RemoteUrlProblem.InvalidCharacter)]
	[DataRow("sftp://host/a\tb", RemoteUrlProblem.InvalidCharacter)]
	[DataRow("sftp://host/a\u0085b", RemoteUrlProblem.InvalidCharacter)]
	public void A_text_that_is_not_a_place_says_what_is_wrong(string? text, RemoteUrlProblem expected)
	{
		Assert.IsFalse(RemoteUrl.TryParseExplorerPath(text, out RemoteUrl? url, out RemoteUrlProblem problem));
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
			Assert.IsFalse(RemoteUrl.TryParseExplorerPath(text, out RemoteUrl? url, out RemoteUrlProblem problem), text);
			Assert.IsNull(url);
			Assert.AreEqual(RemoteUrlProblem.InvalidCharacter, problem, text);
		}
	}

	[TestMethod]
	public void A_path_that_is_too_long_is_refused_and_one_that_just_fits_is_not()
	{
		string fits = "/" + new string('a', RemotePaths.MaxPathBytes - 1);
		string tooLong = fits + "b";

		Assert.AreEqual(fits, Read("sftp://host" + fits).Path);

		Assert.IsFalse(RemoteUrl.TryParseExplorerPath("sftp://host" + tooLong, out _, out RemoteUrlProblem problem));
		Assert.AreEqual(RemoteUrlProblem.PathTooLong, problem);

		string multiByte = "/" + new string('\u00E9', RemotePaths.MaxPathBytes / 2);

		Assert.IsFalse(RemoteUrl.TryParseExplorerPath("sftp://host" + multiByte, out _, out problem), "the limit is in bytes, not in characters");
		Assert.AreEqual(RemoteUrlProblem.PathTooLong, problem);
	}

	[TestMethod]
	[DataRow("ftpes://host/a%b", RemoteUrlScheme.FtpExplicit, "/a%b", "ftpes://host/a%b")]
	[DataRow("ftp://host/a%b", RemoteUrlScheme.FtpExplicit, "/a%b", "ftpes://host/a%b")]
	[DataRow("ftps://user@host:2121/c#d", RemoteUrlScheme.FtpImplicit, "/c#d", "ftps://user@host:2121/c#d")]
	[DataRow("ftps://host:990/", RemoteUrlScheme.FtpImplicit, "/", "ftps://host")]
	[DataRow("ftp-insecure://host:21/what?", RemoteUrlScheme.FtpPlain, "/what?", "ftp-insecure://host/what?")]
	[DataRow("FTP-INSECURE://host", RemoteUrlScheme.FtpPlain, "/", "ftp-insecure://host")]
	public void A_place_on_an_ftp_server_is_written_with_the_scheme_that_says_how_it_is_protected(string text, RemoteUrlScheme scheme, string path, string written)
	{
		RemoteUrl url = Read(text);

		Assert.AreEqual(scheme, url.Scheme);
		Assert.AreEqual(path, url.Path);
		Assert.AreEqual(written, url.ToExplorerPath());
		Assert.AreEqual(url, Read(url.ToExplorerPath()), "what is written is read back as the same place");
	}

	[TestMethod]
	public void The_root_is_written_without_a_path_and_everything_else_with_it()
	{
		Assert.AreEqual("sftp://host", RemoteUrl.CreateSftp("host", path: "/").ToExplorerPath());
		Assert.AreEqual("sftp://host", RemoteUrl.CreateSftp("host").ToExplorerPath(), "an address without a path has no form here and is the root");
		Assert.AreEqual("sftp://host/home", RemoteUrl.CreateSftp("host", path: "/home").ToExplorerPath());
		Assert.AreEqual("sftp://user@host:2222/home/user", RemoteUrl.CreateSftp("host", 2222, "user", "/home/user").ToExplorerPath());
		Assert.AreEqual("sftp://[::1]/x", RemoteUrl.CreateSftp("::1", path: "/x").ToExplorerPath());
		Assert.AreEqual("sftp://[2001:db8::1]:2222", RemoteUrl.CreateSftp("2001:DB8::1", 2222, path: "/").ToExplorerPath());
	}

	[TestMethod]
	public void The_user_name_is_encoded_in_the_form_but_the_path_is_not()
	{
		RemoteUrl url = RemoteUrl.CreateSftp("host", 22, "user@example.com", "/100%/a b?#");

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
		foreach (RemoteUrl url in new[]
		{
			RemoteUrl.CreateSftp("host", path: path),
			RemoteUrl.CreateSftp("host", 2222, "dom\\user", path),
			RemoteUrl.CreateSftp("::1", 22, "user@example.com", path),
			RemoteUrl.CreateSftp("MÜNCHEN.example", 22, null, path),
			RemoteUrl.Create(RemoteUrlScheme.FtpExplicit, "host", null, null, path),
			RemoteUrl.Create(RemoteUrlScheme.FtpImplicit, "host", 2121, "dom\\user", path),
			RemoteUrl.Create(RemoteUrlScheme.FtpPlain, "::1", 21, "user@example.com", path),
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
		RemoteUrl folder = RemoteUrl.CreateSftp("host", 22, "user", "/home/user/work");

		// What a file manager does: join with a slash, and cut at the last slash.
		string itemPath = folder.ToExplorerPath() + "/" + name;
		RemoteUrl item = Read(itemPath);

		Assert.AreEqual(RemotePaths.Combine("/home/user/work", name), item.Path);
		Assert.AreEqual(name, RemotePaths.GetName(item.Path!));
		Assert.AreEqual("/home/user/work", RemotePaths.GetParent(item.Path!));

		string cutAt = itemPath[..itemPath.LastIndexOf('/')];

		Assert.AreEqual(folder, Read(cutAt), "cutting the name off leaves the folder");
		Assert.AreEqual(item, Read(item.ToExplorerPath()), "and writing what was read gives the same text again");
	}

	[TestMethod]
	public void A_first_level_folder_cut_at_its_last_slash_is_the_root()
	{
		const string text = "sftp://user@host/home";
		RemoteUrl folder = Read(text);
		string cutAt = text[..text.LastIndexOf('/')];

		Assert.AreEqual("sftp://user@host", cutAt);
		Assert.AreEqual("/", Read(cutAt).Path, "the text a file manager makes of the parent of a first-level folder is the root, not the folder the server starts in");
		Assert.AreEqual("/home", folder.Path);
	}

	[TestMethod]
	public void The_form_keeps_only_what_the_place_has()
	{
		RemoteUrl url = Read("sftp://User@Host.Example:2022/a/b");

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
		RemoteUrl folder = RemoteUrl.CreateSftp("host", path: "/f");
		RemoteUrl item = Read(folder.ToExplorerPath() + "/" + name);

		Assert.AreEqual(name, RemotePaths.GetName(item.Path!));
		Assert.AreEqual("/f", RemotePaths.GetParent(item.Path!));
	}
}
