// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.Connections.HostKeys;
using FilenQ.Sftp;

namespace FilenQ.Remote.Tests;

/// <summary>The address of a place on an SFTP server, as a user types it and as the address bar shows it.</summary>
[TestClass]
public sealed class SftpUrlTests
{
	[TestMethod]
	[DataRow("sftp://host", null, "host", 22, null)]
	[DataRow("sftp://host/", null, "host", 22, "/")]
	[DataRow("sftp://host:2222/a/b", null, "host", 2222, "/a/b")]
	[DataRow("sftp://user@host/path", "user", "host", 22, "/path")]
	[DataRow("SFTP://User@Example.COM/Path", "User", "example.com", 22, "/Path")]
	[DataRow("sftp://[::1]:2222/x", null, "::1", 2222, "/x")]
	[DataRow("sftp://[2001:DB8::1]/x", null, "2001:db8::1", 22, "/x")]
	[DataRow("sftp://192.168.0.10:22/", null, "192.168.0.10", 22, "/")]
	[DataRow("  sftp://host/a  ", null, "host", 22, "/a")]
	[DataRow("sftp://host//a///b/./c/", null, "host", 22, "/a/b/c")]
	[DataRow("sftp://host/a/../b", null, "host", 22, "/a/../b")]
	[DataRow("sftp://host/my folder/file name.txt", null, "host", 22, "/my folder/file name.txt")]
	[DataRow("sftp://host/%C5%A1ed%C3%BD", null, "host", 22, "/šedý")]
	[DataRow("sftp://dom%5Cuser@host", @"dom\user", "host", 22, null)]
	[DataRow("sftp://user%40example.com@host", "user@example.com", "host", 22, null)]
	[DataRow("sftp://user@name@host", "user@name", "host", 22, null)]
	[DataRow("sftp://my_host.example.org/", null, "my_host.example.org", 22, "/")]
	[DataRow("sftp://host/%3F%23%25", null, "host", 22, "/?#%")]
	[DataRow("sftp://host/~/x", null, "host", 22, "/~/x")]
	[DataRow("sftp://münchen.example/", null, "xn--mnchen-3ya.example", 22, "/")]
	[DataRow("sftp://host:022/", null, "host", 22, "/")]
	[DataRow("sftp://host./", null, "host", 22, "/")]
	[DataRow("sftp://192.168.0.1/", null, "192.168.0.1", 22, "/")]
	public void An_address_is_read_into_its_parts(string text, string? userName, string host, int port, string? path)
	{
		Assert.IsTrue(SftpUrl.TryParse(text, out SftpUrl? url, out SftpUrlProblem problem), $"{text}: {problem}");
		Assert.AreEqual(SftpUrlProblem.None, problem);
		Assert.AreEqual(userName, url.UserName);
		Assert.AreEqual(host, url.Host);
		Assert.AreEqual(port, url.Port);
		Assert.AreEqual(path, url.Path);
		Assert.AreEqual(new HostEndpoint(host, port), url.Endpoint);
	}

	[TestMethod]
	[DataRow(null, SftpUrlProblem.Empty)]
	[DataRow("", SftpUrlProblem.Empty)]
	[DataRow("   ", SftpUrlProblem.Empty)]
	[DataRow("host", SftpUrlProblem.NotSftp)]
	[DataRow("http://host/", SftpUrlProblem.NotSftp)]
	[DataRow("ftp://host/", SftpUrlProblem.NotSftp)]
	[DataRow("sftp:/host/", SftpUrlProblem.NotSftp)]
	[DataRow("ssh://host/", SftpUrlProblem.NotSftp)]
	[DataRow("sftp://", SftpUrlProblem.MissingHost)]
	[DataRow("sftp:///path", SftpUrlProblem.MissingHost)]
	[DataRow("sftp://user@/path", SftpUrlProblem.MissingHost)]
	[DataRow("sftp://:22/", SftpUrlProblem.MissingHost)]
	[DataRow("sftp://ho st/", SftpUrlProblem.InvalidHost)]
	[DataRow("sftp://host :22/", SftpUrlProblem.InvalidHost)]
	[DataRow("sftp:// host/", SftpUrlProblem.InvalidHost)]
	[DataRow("sftp://host /x", SftpUrlProblem.InvalidHost)]
	[DataRow("sftp://host\u00A0/x", SftpUrlProblem.InvalidHost)]
	[DataRow("sftp://-bad.example/", SftpUrlProblem.InvalidHost)]
	[DataRow("sftp://bad-.example/", SftpUrlProblem.InvalidHost)]
	[DataRow("sftp://a..b/", SftpUrlProblem.InvalidHost)]
	[DataRow("sftp://1.2.3/", SftpUrlProblem.InvalidHost)]
	[DataRow("sftp://010.1.1.1/", SftpUrlProblem.InvalidHost)]
	[DataRow("sftp://256.1.1.1/", SftpUrlProblem.InvalidHost)]
	[DataRow("sftp://host.123/", SftpUrlProblem.InvalidHost)]
	[DataRow("sftp://ho%73t/", SftpUrlProblem.InvalidHost)]
	[DataRow("sftp://::1/", SftpUrlProblem.InvalidHost)]
	[DataRow("sftp://[::1/", SftpUrlProblem.InvalidHost)]
	[DataRow("sftp://[::1]x/", SftpUrlProblem.InvalidHost)]
	[DataRow("sftp://[fe80::1%25eth0]/", SftpUrlProblem.InvalidHost)]
	[DataRow("sftp://[1.2.3.4]/", SftpUrlProblem.InvalidHost)]
	[DataRow("sftp://[not:an:address]/", SftpUrlProblem.InvalidHost)]
	[DataRow("sftp://host:0/", SftpUrlProblem.InvalidPort)]
	[DataRow("sftp://host:65536/", SftpUrlProblem.InvalidPort)]
	[DataRow("sftp://host:abc/", SftpUrlProblem.InvalidPort)]
	[DataRow("sftp://host:/", SftpUrlProblem.InvalidPort)]
	[DataRow("sftp://host:-1/", SftpUrlProblem.InvalidPort)]
	[DataRow("sftp://host:+22/", SftpUrlProblem.InvalidPort)]
	[DataRow("sftp://host:222222/", SftpUrlProblem.InvalidPort)]
	[DataRow("sftp://[::1]:/", SftpUrlProblem.InvalidPort)]
	[DataRow("sftp://user:secret@host/", SftpUrlProblem.PasswordInUrl)]
	[DataRow("sftp://user:@host/", SftpUrlProblem.PasswordInUrl)]
	[DataRow("sftp://:secret@host/", SftpUrlProblem.PasswordInUrl)]
	[DataRow("sftp://@host/", SftpUrlProblem.InvalidUser)]
	[DataRow("sftp://%20user@host/", SftpUrlProblem.InvalidUser)]
	[DataRow("sftp://us%2Fer@host/", SftpUrlProblem.InvalidUser)]
	[DataRow("sftp://host/a%zz", SftpUrlProblem.InvalidEscape)]
	[DataRow("sftp://host/%", SftpUrlProblem.InvalidEscape)]
	[DataRow("sftp://host/%4", SftpUrlProblem.InvalidEscape)]
	[DataRow("sftp://host/%FF", SftpUrlProblem.InvalidEscape)]
	[DataRow("sftp://host/%C3", SftpUrlProblem.InvalidEscape)]
	[DataRow("sftp://host/a%2Fb", SftpUrlProblem.InvalidEscape)]
	[DataRow("sftp://host/a%2fb", SftpUrlProblem.InvalidEscape)]
	[DataRow("sftp://host/a\u0007b", SftpUrlProblem.InvalidCharacter)]
	[DataRow("sftp://host/a%00b", SftpUrlProblem.InvalidCharacter)]
	[DataRow("sftp://host/a%0Ab", SftpUrlProblem.InvalidCharacter)]
	[DataRow("sftp://host/a\u0085b", SftpUrlProblem.InvalidCharacter)]
	[DataRow("sftp://host/a?b", SftpUrlProblem.QueryOrFragment)]
	[DataRow("sftp://host/a#b", SftpUrlProblem.QueryOrFragment)]
	[DataRow("sftp://host?x", SftpUrlProblem.QueryOrFragment)]
	[DataRow("sftp://host#x", SftpUrlProblem.QueryOrFragment)]
	public void A_text_that_is_not_an_address_says_why(string? text, SftpUrlProblem expected)
	{
		Assert.IsFalse(SftpUrl.TryParse(text, out SftpUrl? url, out SftpUrlProblem problem), $"{text} was taken as {url}");
		Assert.IsNull(url);
		Assert.AreEqual(expected, problem);
	}

	[TestMethod]
	public void A_lone_surrogate_cannot_be_part_of_an_address()
	{
		Assert.IsFalse(SftpUrl.TryParse("sftp://host/a\uD800b", out _, out SftpUrlProblem problem));
		Assert.AreEqual(SftpUrlProblem.InvalidCharacter, problem);

		Assert.IsFalse(SftpUrl.TryParse("sftp://us\uDC00er@host/", out _, out problem));
		Assert.AreEqual(SftpUrlProblem.InvalidCharacter, problem);

		Assert.IsFalse(SftpUrl.TryParse("sftp://host/%41\uD800", out _, out problem));
		Assert.AreEqual(SftpUrlProblem.InvalidCharacter, problem);

		Assert.IsTrue(SftpUrl.TryParse("sftp://host/\uD83D\uDE00", out SftpUrl? emoji, out _), "a pair of surrogates is a character");
		Assert.AreEqual("/\uD83D\uDE00", emoji.Path);
	}

	[TestMethod]
	public void A_path_may_be_as_long_as_a_server_takes_and_not_longer()
	{
		string longest = "/" + new string('a', SftpPath.MaxPathBytes - 1);

		Assert.IsTrue(SftpUrl.TryParse("sftp://host" + longest, out SftpUrl? url, out SftpUrlProblem problem), problem.ToString());
		Assert.AreEqual(longest, url.Path);

		Assert.IsFalse(SftpUrl.TryParse("sftp://host" + longest + "a", out _, out problem));
		Assert.AreEqual(SftpUrlProblem.PathTooLong, problem);

		// Bytes count and not characters: 1,366 characters of three bytes are 4,098 bytes.
		Assert.IsFalse(SftpUrl.TryParse("sftp://host/" + new string('日', 1366), out _, out problem));
		Assert.AreEqual(SftpUrlProblem.PathTooLong, problem);
	}

	[TestMethod]
	public void A_user_name_may_be_as_long_as_the_library_takes_and_not_longer()
	{
		Assert.IsTrue(SftpUrl.TryParse("sftp://" + new string('u', 256) + "@host", out _, out _));
		Assert.IsFalse(SftpUrl.TryParse("sftp://" + new string('u', 257) + "@host", out _, out SftpUrlProblem problem));
		Assert.AreEqual(SftpUrlProblem.InvalidUser, problem);
	}

	[TestMethod]
	public void A_password_never_gets_into_an_address_not_even_through_the_builder()
	{
		Assert.IsFalse(SftpUrl.TryParse("sftp://admin:hunter2@host/", out SftpUrl? url, out SftpUrlProblem problem));
		Assert.IsNull(url);
		Assert.AreEqual(SftpUrlProblem.PasswordInUrl, problem);

		FormatException exception = Assert.Throws<FormatException>(() => SftpUrl.Parse("sftp://admin:hunter2@host/"));
		Assert.DoesNotContain("hunter2", exception.Message, StringComparison.Ordinal);

		_ = Assert.Throws<ArgumentException>(() => SftpUrl.Create("host", userName: "admin:hunter2"));
	}

	[TestMethod]
	public void Parse_throws_a_format_exception_that_names_the_problem()
	{
		FormatException exception = Assert.Throws<FormatException>(() => SftpUrl.Parse("sftp://host:99999/"));
		Assert.Contains(nameof(SftpUrlProblem.InvalidPort), exception.Message, StringComparison.Ordinal);

		Assert.AreEqual("host", SftpUrl.Parse("sftp://host").Host);
	}

	[TestMethod]
	[DataRow("sftp://host", "sftp://host")]
	[DataRow("sftp://host:22/", "sftp://host/")]
	[DataRow("sftp://host:2222", "sftp://host:2222")]
	[DataRow("SFTP://User@HOST/a b/c", "sftp://User@host/a%20b/c")]
	[DataRow("sftp://[::1]:22/x", "sftp://[::1]/x")]
	[DataRow("sftp://[0:0:0:0:0:0:0:1]:2200/x", "sftp://[::1]:2200/x")]
	[DataRow("sftp://host//a///b/./c/", "sftp://host/a/b/c")]
	[DataRow("sftp://host/šedý/%3F%23%25", "sftp://host/%C5%A1ed%C3%BD/%3F%23%25")]
	[DataRow("sftp://dom%5Cuser@host", "sftp://dom%5Cuser@host")]
	[DataRow("sftp://user@name@host", "sftp://user%40name@host")]
	[DataRow("sftp://host/a/../b/~", "sftp://host/a/../b/~")]
	[DataRow("sftp://host/it's (1) [x] {y} +z=1;&!$*,", "sftp://host/it%27s%20%281%29%20%5Bx%5D%20%7By%7D%20%2Bz%3D1%3B%26%21%24%2A%2C")]
	public void An_address_is_written_in_one_canonical_form_that_reads_back_as_the_same_address(string text, string canonical)
	{
		SftpUrl url = SftpUrl.Parse(text);

		Assert.AreEqual(canonical, url.ToString());
		Assert.AreEqual(url, SftpUrl.Parse(url.ToString()));
		Assert.AreEqual(canonical, SftpUrl.Parse(canonical).ToString(), "writing is idempotent");
	}

	[TestMethod]
	public void Whatever_a_path_is_made_of_it_is_written_and_read_back_unchanged()
	{
		Random random = new(20261120);
		string[] pieces = ["a", "B", "0", " ", "%", "#", "?", "&", "=", "+", "~", "é", "č", "日", "😀", "\u00A0", "\\", "'", "\"", "<", ">", "|", "*", ":", ";", "@", "[", "]", ".", "-", "_", "..."];

		for (int round = 0; round < 500; round++)
		{
			StringBuilder path = new();

			for (int segment = 0; segment < random.Next(1, 6); segment++)
			{
				path.Append('/');

				for (int piece = 0; piece < random.Next(1, 8); piece++)
					path.Append(pieces[random.Next(pieces.Length)]);
			}

			string user = pieces[random.Next(pieces.Length)] + pieces[random.Next(pieces.Length)];

			if (user.Contains(':', StringComparison.Ordinal) || char.IsWhiteSpace(user[0]) || char.IsWhiteSpace(user[^1]))
				user = "user";

			SftpUrl url = SftpUrl.Create("host.example", random.Next(1, 65536), user, path.ToString());
			SftpUrl back = SftpUrl.Parse(url.ToString());

			Assert.AreEqual(url, back, $"{url}");
			Assert.AreEqual(url.ToString(), back.ToString());
			Assert.AreEqual(user, back.UserName);
			Assert.AreEqual(SftpPath.Normalize(path.ToString()), back.Path);
		}
	}

	[TestMethod]
	public void The_text_of_an_address_has_nothing_in_it_that_would_end_the_path_early()
	{
		SftpUrl url = SftpUrl.Create("host", path: "/a?b#c%d e\u00e9");

		Assert.AreEqual("sftp://host/a%3Fb%23c%25d%20e%C3%A9", url.ToString());
		Assert.DoesNotContain('?', url.ToString(), "no query");
		Assert.DoesNotContain('#', url.ToString(), "no fragment");
	}

	[TestMethod]
	public void An_address_is_built_from_parts_by_the_same_rules()
	{
		SftpUrl url = SftpUrl.Create("Example.COM", 2222, "root", "/var//log/");

		Assert.AreEqual("example.com", url.Host);
		Assert.AreEqual("/var/log", url.Path);
		Assert.AreEqual("sftp://root@example.com:2222/var/log", url.ToString());

		Assert.AreEqual("::1", SftpUrl.Create("::1").Host);
		Assert.AreEqual("::1", SftpUrl.Create("[::1]").Host);
		Assert.AreEqual("sftp://[::1]", SftpUrl.Create("::1").ToString());
		Assert.IsNull(SftpUrl.Create("host").Path);
		Assert.AreEqual(22, SftpUrl.Create("host").Port);
	}

	[TestMethod]
	public void The_builder_refuses_what_a_text_would_be_refused_for()
	{
		_ = Assert.Throws<ArgumentException>(() => SftpUrl.Create(" "));
		_ = Assert.Throws<ArgumentException>(() => SftpUrl.Create("ho st"));
		_ = Assert.Throws<ArgumentException>(() => SftpUrl.Create("host:22"));
		_ = Assert.Throws<ArgumentException>(() => SftpUrl.Create("fe80::1%eth0"));
		_ = Assert.Throws<ArgumentException>(() => SftpUrl.Create("host", userName: ""));
		_ = Assert.Throws<ArgumentException>(() => SftpUrl.Create("host", userName: "a/b"));
		_ = Assert.Throws<ArgumentException>(() => SftpUrl.Create("host", path: "relative"));
		_ = Assert.Throws<ArgumentException>(() => SftpUrl.Create("host", path: "/a\0b"));
		_ = Assert.Throws<ArgumentException>(() => SftpUrl.Create("host", path: "/a\nb"));
		_ = Assert.Throws<ArgumentException>(() => SftpUrl.Create("host", path: "/a\uD800b"));
		_ = Assert.Throws<ArgumentException>(() => SftpUrl.Create("host", path: "/" + new string('a', SftpPath.MaxPathBytes)));
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => SftpUrl.Create("host", 0));
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => SftpUrl.Create("host", 65536));
	}

	[TestMethod]
	public void Another_place_on_the_same_server_keeps_the_account_and_the_port()
	{
		SftpUrl url = SftpUrl.Parse("sftp://root@host:2222/a");

		Assert.AreEqual("sftp://root@host:2222/b/c", url.WithPath("/b//c").ToString());
		Assert.AreEqual("sftp://root@host:2222", url.WithPath(null).ToString());
		Assert.AreEqual("sftp://other@host:2222/a", url.WithUserName("other").ToString());
		Assert.AreEqual("sftp://host:2222/a", url.WithUserName(null).ToString());
		_ = Assert.Throws<ArgumentException>(() => url.WithPath("relative"));
		_ = Assert.Throws<ArgumentException>(() => url.WithUserName("a:b"));
		Assert.AreEqual("sftp://root@host:2222/a", url.ToString(), "the original does not change");
	}

	[TestMethod]
	public void Two_addresses_are_equal_when_every_part_is_and_the_host_is_compared_without_case()
	{
		SftpUrl a = SftpUrl.Parse("sftp://user@Host.Example/a");
		SftpUrl same = SftpUrl.Parse("SFTP://user@host.example:22/a/");

		Assert.AreEqual(a, same);
		Assert.AreEqual(a.GetHashCode(), same.GetHashCode());
		Assert.IsTrue(a.Equals((object)same));

		Assert.AreNotEqual(a, SftpUrl.Parse("sftp://User@host.example/a"), "user names are case sensitive");
		Assert.AreNotEqual(a, SftpUrl.Parse("sftp://user@host.example/A"), "paths are case sensitive");
		Assert.AreNotEqual(a, SftpUrl.Parse("sftp://user@host.example:2222/a"));
		Assert.AreNotEqual(a, SftpUrl.Parse("sftp://user@host.example"));
		Assert.AreNotEqual(a, SftpUrl.Parse("sftp://host.example/a"));
		Assert.IsFalse(a.Equals(null));
		Assert.IsFalse(a.Equals("sftp://user@host.example/a"));
	}
}
