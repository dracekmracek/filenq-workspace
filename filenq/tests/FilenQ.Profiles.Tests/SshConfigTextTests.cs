// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles.Import;

namespace FilenQ.Profiles.Tests;

[TestClass]
public sealed class SshConfigTextTests
{
	[TestMethod]
	[DataRow("Host web", "Host", new[] { "web" })]
	[DataRow("  Host\tweb  ", "Host", new[] { "web" })]
	[DataRow("Host=web", "Host", new[] { "web" })]
	[DataRow("Host = web", "Host", new[] { "web" })]
	[DataRow("Host =web", "Host", new[] { "web" })]
	[DataRow("Host= web", "Host", new[] { "web" })]
	[DataRow("Host a b  c", "Host", new[] { "a", "b", "c" })]
	[DataRow("HostName 10.0.0.1 # the router", "HostName", new[] { "10.0.0.1" })]
	[DataRow("HostName 10.0.0.1 #the router", "HostName", new[] { "10.0.0.1" })]
	[DataRow("HostName a#b", "HostName", new[] { "a#b" })]
	[DataRow("IdentityFile \"~/.ssh/my key\"", "IdentityFile", new[] { "~/.ssh/my key" })]
	[DataRow("IdentityFile '~/.ssh/my key'", "IdentityFile", new[] { "~/.ssh/my key" })]
	[DataRow("IdentityFile ~/.ssh/my\\ key", "IdentityFile", new[] { "~/.ssh/my key" })]
	[DataRow("User 'x y' z", "User", new[] { "x y", "z" })]
	[DataRow("ProxyCommand ssh -W %h:%p \"jump host\"", "ProxyCommand", new[] { "ssh", "-W", "%h:%p", "jump host" })]
	[DataRow("Host \"\"", "Host", new[] { "" })]
	[DataRow("Host a\"b c\"d", "Host", new[] { "ab cd" })]
	[DataRow("Host \"it's\"", "Host", new[] { "it's" })]
	[DataRow("Host a\\\"b", "Host", new[] { "a\"b" })]
	[DataRow("Host a\\\\b", "Host", new[] { "a\\b" })]
	[DataRow("Host a\\nb", "Host", new[] { "a\\nb" })]
	[DataRow("Host web\r", "Host", new[] { "web" })]
	[DataRow("Host web \f", "Host", new[] { "web" })]
	[DataRow("HostName a\\", "HostName", new[] { "a\\" })]
	[DataRow("Host x \ry", "Host", new[] { "x", "\ry" })]
	[DataRow("\rHost web", "Host", new[] { "web" })]
	[DataRow("Host\r web", "Host", new[] { "web" })]
	[DataRow("Key", "Key", new string[] { })]
	[DataRow("Key =", "Key", new string[] { })]
	public void A_line_is_split_into_its_keyword_and_its_words_the_way_OpenSSH_splits_it(string line, string keyword, string[] expectedWords)
	{
		Assert.IsTrue(SshConfigText.TryRead(line, out SshConfigLine read, out string? problem), problem);
		Assert.IsNull(problem);
		Assert.AreEqual(keyword, read.Keyword);
		CollectionAssert.AreEqual(expectedWords, read.Arguments.ToArray());
	}

	[TestMethod]
	[DataRow("")]
	[DataRow("   ")]
	[DataRow("\t")]
	[DataRow("# a comment")]
	[DataRow("   # an indented comment")]
	[DataRow("#Host web")]
	public void A_blank_line_or_a_comment_says_nothing_and_is_not_a_problem(string line)
	{
		Assert.IsFalse(SshConfigText.TryRead(line, out _, out string? problem));
		Assert.IsNull(problem);
	}

	[TestMethod]
	[DataRow("Host \"web")]
	[DataRow("Host 'web")]
	[DataRow("IdentityFile \"a b")]
	[DataRow("Host a \"b c")]
	public void A_quotation_mark_that_is_not_closed_makes_the_line_a_problem(string line)
	{
		Assert.IsFalse(SshConfigText.TryRead(line, out _, out string? problem));
		Assert.IsNotNull(problem);
	}

	[TestMethod]
	public void A_line_that_is_too_long_is_a_problem_and_a_line_of_the_longest_size_is_read()
	{
		Assert.IsFalse(SshConfigText.TryRead("Host " + new string('a', SshConfigText.MaxLineLength), out _, out string? problem));
		Assert.IsNotNull(problem);

		string longest = "Host " + new string('a', SshConfigText.MaxLineLength - 5);

		Assert.AreEqual(SshConfigText.MaxLineLength, longest.Length);
		Assert.IsTrue(SshConfigText.TryRead(longest, out SshConfigLine line, out problem), problem);
		Assert.AreEqual(SshConfigText.MaxLineLength - 5, line.Arguments[0].Length);
	}

	[TestMethod]
	[DataRow("web", "web", true)]
	[DataRow("web", "wEb", false)]
	[DataRow("web1", "web*", true)]
	[DataRow("web", "web?", false)]
	[DataRow("web1", "web?", true)]
	[DataRow("web12", "web?", false)]
	[DataRow("a.b.c", "*.c", true)]
	[DataRow("a.b.d", "*.c", false)]
	[DataRow("abc", "*", true)]
	[DataRow("", "*", true)]
	[DataRow("", "?", false)]
	[DataRow("", "", true)]
	[DataRow("abc", "a*c*", true)]
	[DataRow("abcd", "a*c", false)]
	[DataRow("aXb", "a?b", true)]
	[DataRow("ab", "a**b", true)]
	[DataRow("aab", "*ab", true)]
	[DataRow("abab", "*ab", true)]
	[DataRow("abac", "*ab", false)]
	[DataRow("a[b]", "a[b]", true)]
	[DataRow("ab", "a[b]", false)]
	public void A_name_is_matched_against_a_pattern_of_a_Host_line(string name, string pattern, bool expected)
	{
		Assert.AreEqual(expected, SshConfigText.MatchesPattern(name, pattern));
	}

	[TestMethod]
	[DataRow("web", false)]
	[DataRow("web*", true)]
	[DataRow("*", true)]
	[DataRow("we?", true)]
	[DataRow("a[bc]", false)]
	[DataRow("!web", false)]
	public void A_pattern_has_a_wildcard_when_it_has_a_star_or_a_question_mark(string pattern, bool expected)
	{
		Assert.AreEqual(expected, SshConfigText.HasWildcard(pattern));
	}
}
