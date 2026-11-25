// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.Connections.HostKeys;
using FilenQ.RemoteFiles;

namespace FilenQ.Remote.Tests;

/// <summary>The address of a place on an SFTP or an FTP server, as a user types it and as the address bar shows it.</summary>
[TestClass]
public sealed class RemoteUrlTests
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
		Assert.IsTrue(RemoteUrl.TryParse(text, out RemoteUrl? url, out RemoteUrlProblem problem), $"{text}: {problem}");
		Assert.AreEqual(RemoteUrlProblem.None, problem);
		Assert.AreEqual(userName, url.UserName);
		Assert.AreEqual(host, url.Host);
		Assert.AreEqual(port, url.Port);
		Assert.AreEqual(path, url.Path);
		Assert.AreEqual(new HostEndpoint(host, port), url.Endpoint);
	}

	[TestMethod]
	[DataRow(null, RemoteUrlProblem.Empty)]
	[DataRow("", RemoteUrlProblem.Empty)]
	[DataRow("   ", RemoteUrlProblem.Empty)]
	[DataRow("host", RemoteUrlProblem.UnknownScheme)]
	[DataRow("http://host/", RemoteUrlProblem.UnknownScheme)]
	[DataRow("ftp:/host/", RemoteUrlProblem.UnknownScheme)]
	[DataRow("ftp:host", RemoteUrlProblem.UnknownScheme)]
	[DataRow("ftp//host/", RemoteUrlProblem.UnknownScheme)]
	[DataRow("ftpx://host/", RemoteUrlProblem.UnknownScheme)]
	[DataRow("ftpss://host/", RemoteUrlProblem.UnknownScheme)]
	[DataRow("xftp://host/", RemoteUrlProblem.UnknownScheme)]
	[DataRow("ftp-secure://host/", RemoteUrlProblem.UnknownScheme)]
	[DataRow("ftp-insecure//host/", RemoteUrlProblem.UnknownScheme)]
	[DataRow("://host/", RemoteUrlProblem.UnknownScheme)]
	[DataRow("host/a://b", RemoteUrlProblem.UnknownScheme)]
	[DataRow("file:///x", RemoteUrlProblem.UnknownScheme)]
	[DataRow("sftp:/host/", RemoteUrlProblem.UnknownScheme)]
	[DataRow("ssh://host/", RemoteUrlProblem.UnknownScheme)]
	[DataRow("scp://host/", RemoteUrlProblem.UnknownScheme)]
	[DataRow("https://host/", RemoteUrlProblem.UnknownScheme)]
	[DataRow("ftpes://", RemoteUrlProblem.MissingHost)]
	[DataRow("ftps:///path", RemoteUrlProblem.MissingHost)]
	[DataRow("ftp-insecure://user@/path", RemoteUrlProblem.MissingHost)]
	[DataRow("ftp://admin:hunter2@host/", RemoteUrlProblem.PasswordInUrl)]
	[DataRow("ftps://user:@host/", RemoteUrlProblem.PasswordInUrl)]
	[DataRow("ftpes://host:0/", RemoteUrlProblem.InvalidPort)]
	[DataRow("ftps://host:65536/", RemoteUrlProblem.InvalidPort)]
	[DataRow("ftp://host/a?b", RemoteUrlProblem.QueryOrFragment)]
	[DataRow("ftp-insecure://host/a#b", RemoteUrlProblem.QueryOrFragment)]
	[DataRow("ftpes://ho st/", RemoteUrlProblem.InvalidHost)]
	[DataRow("ftpes://host/a%zz", RemoteUrlProblem.InvalidEscape)]
	[DataRow("sftp://", RemoteUrlProblem.MissingHost)]
	[DataRow("sftp:///path", RemoteUrlProblem.MissingHost)]
	[DataRow("sftp://user@/path", RemoteUrlProblem.MissingHost)]
	[DataRow("sftp://:22/", RemoteUrlProblem.MissingHost)]
	[DataRow("sftp://ho st/", RemoteUrlProblem.InvalidHost)]
	[DataRow("sftp://host :22/", RemoteUrlProblem.InvalidHost)]
	[DataRow("sftp:// host/", RemoteUrlProblem.InvalidHost)]
	[DataRow("sftp://host /x", RemoteUrlProblem.InvalidHost)]
	[DataRow("sftp://host\u00A0/x", RemoteUrlProblem.InvalidHost)]
	[DataRow("sftp://-bad.example/", RemoteUrlProblem.InvalidHost)]
	[DataRow("sftp://bad-.example/", RemoteUrlProblem.InvalidHost)]
	[DataRow("sftp://a..b/", RemoteUrlProblem.InvalidHost)]
	[DataRow("sftp://1.2.3/", RemoteUrlProblem.InvalidHost)]
	[DataRow("sftp://010.1.1.1/", RemoteUrlProblem.InvalidHost)]
	[DataRow("sftp://256.1.1.1/", RemoteUrlProblem.InvalidHost)]
	[DataRow("sftp://host.123/", RemoteUrlProblem.InvalidHost)]
	[DataRow("sftp://ho%73t/", RemoteUrlProblem.InvalidHost)]
	[DataRow("sftp://::1/", RemoteUrlProblem.InvalidHost)]
	[DataRow("sftp://[::1/", RemoteUrlProblem.InvalidHost)]
	[DataRow("sftp://[::1]x/", RemoteUrlProblem.InvalidHost)]
	[DataRow("sftp://[fe80::1%25eth0]/", RemoteUrlProblem.InvalidHost)]
	[DataRow("sftp://[1.2.3.4]/", RemoteUrlProblem.InvalidHost)]
	[DataRow("sftp://[not:an:address]/", RemoteUrlProblem.InvalidHost)]
	[DataRow("sftp://host:0/", RemoteUrlProblem.InvalidPort)]
	[DataRow("sftp://host:65536/", RemoteUrlProblem.InvalidPort)]
	[DataRow("sftp://host:abc/", RemoteUrlProblem.InvalidPort)]
	[DataRow("sftp://host:/", RemoteUrlProblem.InvalidPort)]
	[DataRow("sftp://host:-1/", RemoteUrlProblem.InvalidPort)]
	[DataRow("sftp://host:+22/", RemoteUrlProblem.InvalidPort)]
	[DataRow("sftp://host:222222/", RemoteUrlProblem.InvalidPort)]
	[DataRow("sftp://[::1]:/", RemoteUrlProblem.InvalidPort)]
	[DataRow("sftp://user:secret@host/", RemoteUrlProblem.PasswordInUrl)]
	[DataRow("sftp://user:@host/", RemoteUrlProblem.PasswordInUrl)]
	[DataRow("sftp://:secret@host/", RemoteUrlProblem.PasswordInUrl)]
	[DataRow("sftp://@host/", RemoteUrlProblem.InvalidUser)]
	[DataRow("sftp://%20user@host/", RemoteUrlProblem.InvalidUser)]
	[DataRow("sftp://us%2Fer@host/", RemoteUrlProblem.InvalidUser)]
	[DataRow("sftp://host/a%zz", RemoteUrlProblem.InvalidEscape)]
	[DataRow("sftp://host/%", RemoteUrlProblem.InvalidEscape)]
	[DataRow("sftp://host/%4", RemoteUrlProblem.InvalidEscape)]
	[DataRow("sftp://host/%FF", RemoteUrlProblem.InvalidEscape)]
	[DataRow("sftp://host/%C3", RemoteUrlProblem.InvalidEscape)]
	[DataRow("sftp://host/a%2Fb", RemoteUrlProblem.InvalidEscape)]
	[DataRow("sftp://host/a%2fb", RemoteUrlProblem.InvalidEscape)]
	[DataRow("sftp://host/a\u0007b", RemoteUrlProblem.InvalidCharacter)]
	[DataRow("sftp://host/a%00b", RemoteUrlProblem.InvalidCharacter)]
	[DataRow("sftp://host/a%0Ab", RemoteUrlProblem.InvalidCharacter)]
	[DataRow("sftp://host/a\u0085b", RemoteUrlProblem.InvalidCharacter)]
	[DataRow("sftp://host/a?b", RemoteUrlProblem.QueryOrFragment)]
	[DataRow("sftp://host/a#b", RemoteUrlProblem.QueryOrFragment)]
	[DataRow("sftp://host?x", RemoteUrlProblem.QueryOrFragment)]
	[DataRow("sftp://host#x", RemoteUrlProblem.QueryOrFragment)]
	public void A_text_that_is_not_an_address_says_why(string? text, RemoteUrlProblem expected)
	{
		Assert.IsFalse(RemoteUrl.TryParse(text, out RemoteUrl? url, out RemoteUrlProblem problem), $"{text} was taken as {url}");
		Assert.IsNull(url);
		Assert.AreEqual(expected, problem);
	}

	[TestMethod]
	public void A_lone_surrogate_cannot_be_part_of_an_address()
	{
		Assert.IsFalse(RemoteUrl.TryParse("sftp://host/a\uD800b", out _, out RemoteUrlProblem problem));
		Assert.AreEqual(RemoteUrlProblem.InvalidCharacter, problem);

		Assert.IsFalse(RemoteUrl.TryParse("sftp://us\uDC00er@host/", out _, out problem));
		Assert.AreEqual(RemoteUrlProblem.InvalidCharacter, problem);

		Assert.IsFalse(RemoteUrl.TryParse("sftp://host/%41\uD800", out _, out problem));
		Assert.AreEqual(RemoteUrlProblem.InvalidCharacter, problem);

		Assert.IsTrue(RemoteUrl.TryParse("sftp://host/\uD83D\uDE00", out RemoteUrl? emoji, out _), "a pair of surrogates is a character");
		Assert.AreEqual("/\uD83D\uDE00", emoji.Path);
	}

	[TestMethod]
	public void A_path_may_be_as_long_as_a_server_takes_and_not_longer()
	{
		string longest = "/" + new string('a', RemotePaths.MaxPathBytes - 1);

		Assert.IsTrue(RemoteUrl.TryParse("sftp://host" + longest, out RemoteUrl? url, out RemoteUrlProblem problem), problem.ToString());
		Assert.AreEqual(longest, url.Path);

		Assert.IsFalse(RemoteUrl.TryParse("sftp://host" + longest + "a", out _, out problem));
		Assert.AreEqual(RemoteUrlProblem.PathTooLong, problem);

		// Bytes count and not characters: 1,366 characters of three bytes are 4,098 bytes.
		Assert.IsFalse(RemoteUrl.TryParse("sftp://host/" + new string('日', 1366), out _, out problem));
		Assert.AreEqual(RemoteUrlProblem.PathTooLong, problem);
	}

	[TestMethod]
	public void A_user_name_may_be_as_long_as_the_library_takes_and_not_longer()
	{
		Assert.IsTrue(RemoteUrl.TryParse("sftp://" + new string('u', 256) + "@host", out _, out _));
		Assert.IsFalse(RemoteUrl.TryParse("sftp://" + new string('u', 257) + "@host", out _, out RemoteUrlProblem problem));
		Assert.AreEqual(RemoteUrlProblem.InvalidUser, problem);
	}

	[TestMethod]
	public void A_password_never_gets_into_an_address_not_even_through_the_builder()
	{
		Assert.IsFalse(RemoteUrl.TryParse("sftp://admin:hunter2@host/", out RemoteUrl? url, out RemoteUrlProblem problem));
		Assert.IsNull(url);
		Assert.AreEqual(RemoteUrlProblem.PasswordInUrl, problem);

		FormatException exception = Assert.Throws<FormatException>(() => RemoteUrl.Parse("sftp://admin:hunter2@host/"));
		Assert.DoesNotContain("hunter2", exception.Message, StringComparison.Ordinal);

		_ = Assert.Throws<ArgumentException>(() => RemoteUrl.CreateSftp("host", userName: "admin:hunter2"));
	}

	[TestMethod]
	public void Parse_throws_a_format_exception_that_names_the_problem()
	{
		FormatException exception = Assert.Throws<FormatException>(() => RemoteUrl.Parse("sftp://host:99999/"));
		Assert.Contains(nameof(RemoteUrlProblem.InvalidPort), exception.Message, StringComparison.Ordinal);

		Assert.AreEqual("host", RemoteUrl.Parse("sftp://host").Host);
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
		RemoteUrl url = RemoteUrl.Parse(text);

		Assert.AreEqual(canonical, url.ToString());
		Assert.AreEqual(url, RemoteUrl.Parse(url.ToString()));
		Assert.AreEqual(canonical, RemoteUrl.Parse(canonical).ToString(), "writing is idempotent");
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

			RemoteUrl url = RemoteUrl.CreateSftp("host.example", random.Next(1, 65536), user, path.ToString());
			RemoteUrl back = RemoteUrl.Parse(url.ToString());

			Assert.AreEqual(url, back, $"{url}");
			Assert.AreEqual(url.ToString(), back.ToString());
			Assert.AreEqual(user, back.UserName);
			Assert.AreEqual(RemotePaths.Normalize(path.ToString()), back.Path);
		}
	}

	[TestMethod]
	public void The_text_of_an_address_has_nothing_in_it_that_would_end_the_path_early()
	{
		RemoteUrl url = RemoteUrl.CreateSftp("host", path: "/a?b#c%d e\u00e9");

		Assert.AreEqual("sftp://host/a%3Fb%23c%25d%20e%C3%A9", url.ToString());
		Assert.DoesNotContain('?', url.ToString(), "no query");
		Assert.DoesNotContain('#', url.ToString(), "no fragment");
	}

	[TestMethod]
	public void An_address_is_built_from_parts_by_the_same_rules()
	{
		RemoteUrl url = RemoteUrl.CreateSftp("Example.COM", 2222, "root", "/var//log/");

		Assert.AreEqual("example.com", url.Host);
		Assert.AreEqual("/var/log", url.Path);
		Assert.AreEqual("sftp://root@example.com:2222/var/log", url.ToString());

		Assert.AreEqual("::1", RemoteUrl.CreateSftp("::1").Host);
		Assert.AreEqual("::1", RemoteUrl.CreateSftp("[::1]").Host);
		Assert.AreEqual("sftp://[::1]", RemoteUrl.CreateSftp("::1").ToString());
		Assert.IsNull(RemoteUrl.CreateSftp("host").Path);
		Assert.AreEqual(22, RemoteUrl.CreateSftp("host").Port);
	}

	[TestMethod]
	public void The_builder_refuses_what_a_text_would_be_refused_for()
	{
		_ = Assert.Throws<ArgumentException>(() => RemoteUrl.CreateSftp(" "));
		_ = Assert.Throws<ArgumentException>(() => RemoteUrl.CreateSftp("ho st"));
		_ = Assert.Throws<ArgumentException>(() => RemoteUrl.CreateSftp("host:22"));
		_ = Assert.Throws<ArgumentException>(() => RemoteUrl.CreateSftp("fe80::1%eth0"));
		_ = Assert.Throws<ArgumentException>(() => RemoteUrl.CreateSftp("host", userName: ""));
		_ = Assert.Throws<ArgumentException>(() => RemoteUrl.CreateSftp("host", userName: "a/b"));
		_ = Assert.Throws<ArgumentException>(() => RemoteUrl.CreateSftp("host", path: "relative"));
		_ = Assert.Throws<ArgumentException>(() => RemoteUrl.CreateSftp("host", path: "/a\0b"));
		_ = Assert.Throws<ArgumentException>(() => RemoteUrl.CreateSftp("host", path: "/a\nb"));
		_ = Assert.Throws<ArgumentException>(() => RemoteUrl.CreateSftp("host", path: "/a\uD800b"));
		_ = Assert.Throws<ArgumentException>(() => RemoteUrl.CreateSftp("host", path: "/" + new string('a', RemotePaths.MaxPathBytes)));
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => RemoteUrl.CreateSftp("host", 0));
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => RemoteUrl.CreateSftp("host", 65536));
	}

	[TestMethod]
	public void Another_place_on_the_same_server_keeps_the_account_and_the_port()
	{
		RemoteUrl url = RemoteUrl.Parse("sftp://root@host:2222/a");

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
		RemoteUrl a = RemoteUrl.Parse("sftp://user@Host.Example/a");
		RemoteUrl same = RemoteUrl.Parse("SFTP://user@host.example:22/a/");

		Assert.AreEqual(a, same);
		Assert.AreEqual(a.GetHashCode(), same.GetHashCode());
		Assert.IsTrue(a.Equals((object)same));

		Assert.AreNotEqual(a, RemoteUrl.Parse("sftp://User@host.example/a"), "user names are case sensitive");
		Assert.AreNotEqual(a, RemoteUrl.Parse("sftp://user@host.example/A"), "paths are case sensitive");
		Assert.AreNotEqual(a, RemoteUrl.Parse("sftp://user@host.example:2222/a"));
		Assert.AreNotEqual(a, RemoteUrl.Parse("sftp://user@host.example"));
		Assert.AreNotEqual(a, RemoteUrl.Parse("sftp://host.example/a"));
		Assert.IsFalse(a.Equals(null));
		Assert.IsFalse(a.Equals("sftp://user@host.example/a"));
	}

	[TestMethod]
	[DataRow("sftp://host", RemoteUrlScheme.Sftp, RemoteProtocol.Sftp, 22)]
	[DataRow("ftpes://host", RemoteUrlScheme.FtpExplicit, RemoteProtocol.Ftp, 21)]
	[DataRow("ftp://host", RemoteUrlScheme.FtpExplicit, RemoteProtocol.Ftp, 21)]
	[DataRow("ftps://host", RemoteUrlScheme.FtpImplicit, RemoteProtocol.Ftp, 990)]
	[DataRow("ftp-insecure://host", RemoteUrlScheme.FtpPlain, RemoteProtocol.Ftp, 21)]
	[DataRow("FTPES://host", RemoteUrlScheme.FtpExplicit, RemoteProtocol.Ftp, 21)]
	[DataRow("Ftp://host", RemoteUrlScheme.FtpExplicit, RemoteProtocol.Ftp, 21)]
	[DataRow("FtpS://host", RemoteUrlScheme.FtpImplicit, RemoteProtocol.Ftp, 990)]
	[DataRow("FTP-INSECURE://host", RemoteUrlScheme.FtpPlain, RemoteProtocol.Ftp, 21)]
	[DataRow("  ftps://host/x ", RemoteUrlScheme.FtpImplicit, RemoteProtocol.Ftp, 990)]
	public void The_scheme_says_what_the_address_speaks_and_which_port_it_means_without_one(string text, RemoteUrlScheme scheme, RemoteProtocol protocol, int port)
	{
		RemoteUrl url = RemoteUrl.Parse(text);

		Assert.AreEqual(scheme, url.Scheme);
		Assert.AreEqual(protocol, url.Protocol);
		Assert.AreEqual(port, url.Port);
		Assert.AreEqual(port, RemoteUrl.DefaultPortOf(scheme));
	}

	[TestMethod]
	[DataRow("ftpes://host", null, "host", 21, null)]
	[DataRow("ftp://User@Host.Example:2121/a b", "User", "host.example", 2121, "/a b")]
	[DataRow("ftps://host:21/", null, "host", 21, "/")]
	[DataRow("ftps://[::1]/x", null, "::1", 990, "/x")]
	[DataRow("ftp-insecure://user@192.168.0.5:2121/%C5%A1", "user", "192.168.0.5", 2121, "/š")]
	[DataRow("ftpes://dom%5Cuser@host//a///b/./c/", @"dom\user", "host", 21, "/a/b/c")]
	[DataRow("ftpes://host:022/", null, "host", 22, "/")]
	public void An_ftp_address_is_read_into_its_parts_by_the_rules_of_an_sftp_one(string text, string? userName, string host, int port, string? path)
	{
		Assert.IsTrue(RemoteUrl.TryParse(text, out RemoteUrl? url, out RemoteUrlProblem problem), $"{text}: {problem}");
		Assert.AreEqual(RemoteUrlProblem.None, problem);
		Assert.AreEqual(userName, url.UserName);
		Assert.AreEqual(host, url.Host);
		Assert.AreEqual(port, url.Port);
		Assert.AreEqual(path, url.Path);
		Assert.AreEqual(new HostEndpoint(host, port), url.Endpoint);
	}

	[TestMethod]
	[DataRow("ftp://host", "ftpes://host")]
	[DataRow("ftpes://host:21/", "ftpes://host/")]
	[DataRow("ftp://host:990/x", "ftpes://host:990/x")]
	[DataRow("ftpes://host:22", "ftpes://host:22")]
	[DataRow("ftps://host:990", "ftps://host")]
	[DataRow("ftps://host:21", "ftps://host:21")]
	[DataRow("FTPS://User@HOST:2121/a b", "ftps://User@host:2121/a%20b")]
	[DataRow("ftp-insecure://user@host:21/a b", "ftp-insecure://user@host/a%20b")]
	[DataRow("FTP-INSECURE://host:2121", "ftp-insecure://host:2121")]
	[DataRow("ftp-insecure://[::1]:2121/x", "ftp-insecure://[::1]:2121/x")]
	[DataRow("sftp://host:21", "sftp://host:21")]
	[DataRow("sftp://host:990/", "sftp://host:990/")]
	public void The_text_of_an_address_names_the_protection_and_leaves_out_only_the_port_of_its_own_scheme(string text, string canonical)
	{
		RemoteUrl url = RemoteUrl.Parse(text);

		Assert.AreEqual(canonical, url.ToString());
		Assert.AreEqual(url, RemoteUrl.Parse(url.ToString()));
		Assert.AreEqual(canonical, RemoteUrl.Parse(canonical).ToString(), "writing is idempotent");
	}

	[TestMethod]
	public void Whatever_the_scheme_the_text_of_a_name_is_written_and_read_back_unchanged()
	{
		Random random = new(20261125);
		string[] pieces = ["a", "B", "0", " ", "%", "#", "?", "&", "=", "+", "~", "é", "č", "日", "😀", "\u00A0", "\\", "'", ":", ";", "@", "[", "]", ".", "-", "_"];

		foreach (RemoteUrlScheme scheme in Enum.GetValues<RemoteUrlScheme>())
		{
			for (int round = 0; round < 200; round++)
			{
				StringBuilder path = new();

				for (int segment = 0; segment < random.Next(1, 5); segment++)
				{
					path.Append('/');

					for (int piece = 0; piece < random.Next(1, 6); piece++)
						path.Append(pieces[random.Next(pieces.Length)]);
				}

				string user = pieces[random.Next(pieces.Length)] + pieces[random.Next(pieces.Length)];

				if (user.Contains(':', StringComparison.Ordinal) || char.IsWhiteSpace(user[0]) || char.IsWhiteSpace(user[^1]))
					user = "user";

				RemoteUrl url = RemoteUrl.Create(scheme, "host.example", random.Next(1, 65536), user, path.ToString());
				RemoteUrl back = RemoteUrl.Parse(url.ToString());

				Assert.AreEqual(url, back, $"{url}");
				Assert.AreEqual(url.ToString(), back.ToString());
				Assert.AreEqual(scheme, back.Scheme);
				Assert.AreEqual(RemotePaths.Normalize(path.ToString()), back.Path);
			}
		}
	}

	[TestMethod]
	public void An_address_is_built_for_every_scheme_and_the_port_that_is_left_out_is_the_one_of_the_scheme()
	{
		Assert.AreEqual("sftp://root@example.com/x", RemoteUrl.Create(RemoteUrlScheme.Sftp, "Example.COM", null, "root", "/x").ToString());
		Assert.AreEqual("ftpes://root@example.com/x", RemoteUrl.Create(RemoteUrlScheme.FtpExplicit, "Example.COM", null, "root", "/x").ToString());
		Assert.AreEqual("ftps://root@example.com/x", RemoteUrl.Create(RemoteUrlScheme.FtpImplicit, "Example.COM", null, "root", "/x").ToString());
		Assert.AreEqual("ftp-insecure://root@example.com/x", RemoteUrl.Create(RemoteUrlScheme.FtpPlain, "Example.COM", null, "root", "/x").ToString());

		Assert.AreEqual(990, RemoteUrl.Create(RemoteUrlScheme.FtpImplicit, "host").Port);
		Assert.AreEqual(21, RemoteUrl.Create(RemoteUrlScheme.FtpExplicit, "host").Port);
		Assert.AreEqual(21, RemoteUrl.Create(RemoteUrlScheme.FtpPlain, "host").Port);
		Assert.AreEqual(22, RemoteUrl.CreateSftp("host").Port);
		Assert.AreEqual(2121, RemoteUrl.Create(RemoteUrlScheme.FtpExplicit, "host", 2121).Port);

		Assert.AreEqual(RemoteUrl.Parse("ftps://user@host/a"), RemoteUrl.Create(RemoteUrlScheme.FtpImplicit, "host", userName: "user", path: "/a"));
	}

	[TestMethod]
	public void The_builder_refuses_what_a_text_would_be_refused_for_in_an_ftp_address_too()
	{
		_ = Assert.Throws<ArgumentException>(() => RemoteUrl.Create(RemoteUrlScheme.FtpImplicit, " "));
		_ = Assert.Throws<ArgumentException>(() => RemoteUrl.Create(RemoteUrlScheme.FtpExplicit, "host:21"));
		_ = Assert.Throws<ArgumentException>(() => RemoteUrl.Create(RemoteUrlScheme.FtpPlain, "host", userName: "a:b"));
		_ = Assert.Throws<ArgumentException>(() => RemoteUrl.Create(RemoteUrlScheme.FtpExplicit, "host", path: "relative"));
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => RemoteUrl.Create(RemoteUrlScheme.FtpExplicit, "host", 0));
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => RemoteUrl.Create(RemoteUrlScheme.FtpImplicit, "host", 65536));
	}

	[TestMethod]
	public void A_scheme_that_this_version_does_not_know_is_refused_and_never_taken_for_a_default()
	{
		const RemoteUrlScheme unknown = (RemoteUrlScheme)99;

		_ = Assert.Throws<ArgumentOutOfRangeException>(() => RemoteUrl.Create(unknown, "host"));
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => RemoteUrl.Create(unknown, "host", 21));
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => RemoteUrl.DefaultPortOf(unknown));
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => RemoteUrl.SchemeText(unknown));
	}

	[TestMethod]
	public void The_same_server_with_another_scheme_is_another_address()
	{
		RemoteUrl explicitTls = RemoteUrl.Parse("ftpes://user@host:2121/a");

		Assert.AreEqual(explicitTls, RemoteUrl.Parse("ftp://user@host:2121/a"), "ftp:// is how a person writes ftpes://");
		Assert.AreEqual(explicitTls.GetHashCode(), RemoteUrl.Parse("ftp://user@host:2121/a").GetHashCode());
		Assert.AreNotEqual(explicitTls, RemoteUrl.Parse("ftps://user@host:2121/a"));
		Assert.AreNotEqual(explicitTls, RemoteUrl.Parse("ftp-insecure://user@host:2121/a"));
		Assert.AreNotEqual(explicitTls, RemoteUrl.Parse("sftp://user@host:2121/a"));
		Assert.AreNotEqual(RemoteUrl.Parse("ftps://host:21"), RemoteUrl.Parse("ftpes://host:21"), "the same port, another protection");
		Assert.AreNotEqual(RemoteUrl.Parse("sftp://host:21").GetHashCode(), RemoteUrl.Parse("ftpes://host:21").GetHashCode(), "the scheme is part of the hash");
	}

	[TestMethod]
	public void Another_place_or_another_user_keeps_the_scheme_and_the_port()
	{
		RemoteUrl url = RemoteUrl.Parse("ftps://root@host:2121/a");

		Assert.AreEqual("ftps://root@host:2121/b/c", url.WithPath("/b//c").ToString());
		Assert.AreEqual("ftps://root@host:2121", url.WithPath(null).ToString());
		Assert.AreEqual("ftps://other@host:2121/a", url.WithUserName("other").ToString());
		Assert.AreEqual("ftps://host:2121/a", url.WithUserName(null).ToString());
		Assert.AreEqual(RemoteProtocol.Ftp, url.WithPath("/x").Protocol);

		RemoteUrl plain = RemoteUrl.Parse("ftp-insecure://root@host/a");

		Assert.AreEqual(RemoteUrlScheme.FtpPlain, plain.WithPath("/b").Scheme);
		Assert.AreEqual(RemoteUrlScheme.FtpPlain, plain.WithUserName("x").Scheme);
	}

	[TestMethod]
	public void A_path_may_be_as_long_as_the_layer_takes_for_every_scheme_and_not_longer()
	{
		string longest = "/" + new string('a', RemotePaths.MaxPathBytes - 1);

		foreach (string scheme in new[] { "sftp", "ftpes", "ftps", "ftp-insecure" })
		{
			Assert.IsTrue(RemoteUrl.TryParse($"{scheme}://host{longest}", out RemoteUrl? url, out RemoteUrlProblem problem), $"{scheme}: {problem}");
			Assert.AreEqual(longest, url.Path);

			Assert.IsFalse(RemoteUrl.TryParse($"{scheme}://host{longest}a", out _, out problem), scheme);
			Assert.AreEqual(RemoteUrlProblem.PathTooLong, problem, scheme);
		}
	}

	[TestMethod]
	public void A_password_never_gets_into_an_ftp_address_either()
	{
		Assert.IsFalse(RemoteUrl.TryParse("ftpes://admin:hunter2@host/", out RemoteUrl? url, out RemoteUrlProblem problem));
		Assert.IsNull(url);
		Assert.AreEqual(RemoteUrlProblem.PasswordInUrl, problem);

		FormatException exception = Assert.Throws<FormatException>(() => RemoteUrl.Parse("ftps://admin:hunter2@host/"));
		Assert.DoesNotContain("hunter2", exception.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void The_scheme_is_written_the_way_that_names_the_protection()
	{
		Assert.AreEqual("sftp", RemoteUrl.SchemeText(RemoteUrlScheme.Sftp));
		Assert.AreEqual("ftpes", RemoteUrl.SchemeText(RemoteUrlScheme.FtpExplicit));
		Assert.AreEqual("ftps", RemoteUrl.SchemeText(RemoteUrlScheme.FtpImplicit));
		Assert.AreEqual("ftp-insecure", RemoteUrl.SchemeText(RemoteUrlScheme.FtpPlain));

		foreach (RemoteUrlScheme scheme in Enum.GetValues<RemoteUrlScheme>())
			Assert.AreEqual(scheme, RemoteUrl.Parse($"{RemoteUrl.SchemeText(scheme)}://host").Scheme, $"{scheme} is read back from the way it is written");
	}
}
