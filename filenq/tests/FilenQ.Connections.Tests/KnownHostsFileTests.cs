// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using FilenQ.Connections.HostKeys;

namespace FilenQ.Connections.Tests;

[TestClass]
public sealed class KnownHostsFileTests
{
	private static readonly HostPublicKey s_one = TestKeys.Key(1);
	private static readonly HostPublicKey s_two = TestKeys.Key(2);
	private static readonly HostPublicKey s_three = TestKeys.Key(3);

	private static string KeyText(HostPublicKey key)
		=> $"{key.KeyType} {Convert.ToBase64String(key.AsSpan())}";

	/// <summary>The hashed form of a name as <c>HashKnownHosts</c> writes it: the name is the message and a salt of twenty bytes is the key of an HMAC-SHA1.</summary>
	private static string Hashed(string name, byte seed = 9)
	{
		byte[] salt = new byte[20];

		for (int i = 0; i < salt.Length; i++)
			salt[i] = unchecked((byte)(seed + i));

#pragma warning disable CA5350 // The format of OpenSSH.
		byte[] hash = HMACSHA1.HashData(salt, Encoding.UTF8.GetBytes(name));
#pragma warning restore CA5350

		return $"|1|{Convert.ToBase64String(salt)}|{Convert.ToBase64String(hash)}";
	}

	private static bool Applies(string hosts, string host, int port = 22)
	{
		KnownHostsFile file = KnownHostsFile.Parse($"{hosts} {KeyText(s_one)}\n");

		Assert.AreEqual(0, file.ProblemsTotal, "the line itself is fine");
		KnownHostsEntry entry = Assert.ContainsSingle(file.Entries);

		return entry.AppliesTo(new HostEndpoint(host, port));
	}

	[TestMethod]
	public void A_line_is_the_names_then_the_key_and_what_follows_is_a_comment()
	{
		KnownHostsFile file = KnownHostsFile.Parse($"example.com {KeyText(s_one)} my own comment here\n");

		KnownHostsEntry entry = Assert.ContainsSingle(file.Entries);
		Assert.AreEqual(1, entry.Line);
		Assert.AreEqual("example.com", entry.Hosts);
		Assert.AreEqual(s_one, entry.Key);
		Assert.AreEqual(KnownHostsMarker.None, entry.Marker);
		Assert.IsFalse(entry.IsHashed);
		Assert.IsEmpty(file.Problems);
		Assert.AreEqual(0, file.ProblemsTotal);
	}

	[TestMethod]
	public void Comments_blank_lines_and_blanks_before_a_line_are_allowed_and_every_line_has_its_number()
	{
		string text = $"# a comment\n\n   \t\n  \t a.example {KeyText(s_one)}\n   # indented comment\nb.example {KeyText(s_two)}\n";

		KnownHostsFile file = KnownHostsFile.Parse(text);

		CollectionAssert.AreEqual(new[] { 4, 6 }, file.Entries.Select(static e => e.Line).ToArray());
		Assert.AreEqual(0, file.ProblemsTotal);
	}

	[TestMethod]
	public void The_last_line_needs_no_line_feed_and_a_line_may_end_in_carriage_return_and_line_feed()
	{
		KnownHostsFile file = KnownHostsFile.Parse($"a.example {KeyText(s_one)}\r\nb.example {KeyText(s_two)}\r\nc.example {KeyText(s_three)}");

		CollectionAssert.AreEqual(new[] { "a.example", "b.example", "c.example" }, file.Entries.Select(static e => e.Hosts).ToArray());
		Assert.AreEqual(0, file.ProblemsTotal);
	}

	[TestMethod]
	public void Nothing_and_a_file_of_only_comments_are_no_entries()
	{
		Assert.IsEmpty(KnownHostsFile.Parse(string.Empty).Entries);
		Assert.IsEmpty(KnownHostsFile.Parse("\n\n").Entries);
		Assert.IsEmpty(KnownHostsFile.Parse("# only\n#comments").Entries);
		Assert.IsEmpty(KnownHostsFile.Empty.Entries);
		Assert.AreEqual(0, KnownHostsFile.Empty.ProblemsTotal);
	}

	[TestMethod]
	public void A_byte_order_mark_that_an_editor_added_is_not_part_of_the_first_name()
	{
		KnownHostsFile file = KnownHostsFile.Parse($"\uFEFFa.example {KeyText(s_one)}\nb.example {KeyText(s_two)}\n");

		Assert.AreEqual("a.example", file.Entries[0].Hosts);
		Assert.HasCount(2, file.Entries);
	}

	[TestMethod]
	public void Tabs_separate_the_fields_like_spaces()
	{
		KnownHostsFile file = KnownHostsFile.Parse($"a.example\t{s_one.KeyType}\t{Convert.ToBase64String(s_one.AsSpan())}\tcomment\n@revoked \t * \t{KeyText(s_two)}\n");

		Assert.HasCount(2, file.Entries);
		Assert.AreEqual(s_one, file.Entries[0].Key);
		Assert.AreEqual(KnownHostsMarker.Revoked, file.Entries[1].Marker);
		Assert.AreEqual("*", file.Entries[1].Hosts);
	}

	[TestMethod]
	public void The_markers_of_a_line_are_read_and_the_hosts_follow_them()
	{
		KnownHostsFile file = KnownHostsFile.Parse($"@revoked * {KeyText(s_one)}\n@cert-authority   *.corp   {KeyText(s_two)}\nplain {KeyText(s_three)}\n");

		CollectionAssert.AreEqual(
			new[] { KnownHostsMarker.Revoked, KnownHostsMarker.CertificateAuthority, KnownHostsMarker.None },
			file.Entries.Select(static e => e.Marker).ToArray());
		CollectionAssert.AreEqual(new[] { "*", "*.corp", "plain" }, file.Entries.Select(static e => e.Hosts).ToArray());
		Assert.AreEqual(0, file.ProblemsTotal);
	}

	[TestMethod]
	[DataRow("@bogus * {KEY}", "marker")]
	[DataRow("@Revoked * {KEY}", "marker")]
	[DataRow("@revoked@x * {KEY}", "marker")]
	[DataRow("@CERT-AUTHORITY * {KEY}", "marker")]
	[DataRow("@revoked @cert-authority * {KEY}", "more than one marker")]
	[DataRow("@revoked @revoked * {KEY}", "more than one marker")]
	[DataRow("@revoked", "no key")]
	[DataRow("@revoked *", "no key")]
	[DataRow("example.com", "no key")]
	[DataRow("example.com   ", "no key")]
	[DataRow("example.com ssh-ed25519", "not one that is understood")]
	[DataRow("example.com ssh-ed25519 !!!not-base64", "not one that is understood")]
	[DataRow("example.com 2048 65537 12345678901234567890", "not one that is understood")]
	[DataRow("example.com ssh-rsa {BLOB}", "not one that is understood")]
	[DataRow("|1|AAAA|BBBB {KEY}", "hashed name")]
	[DataRow("|1|onlyone {KEY}", "hashed name")]
	[DataRow("|1|a|b|c {KEY}", "hashed name")]
	[DataRow("|1|!!!!|???? {KEY}", "hashed name")]
	[DataRow("|1|AAAAAAAAAAAAAAAAAAAAAAAAAAA=|???? {KEY}", "hashed name")]
	[DataRow("|1|AAAAAAAAAAAAAAAAAAAAAAAAAAA= {KEY}", "hashed name")]
	[DataRow("|1|AAAAAAAAAAAAAAAAAAAAAAAAAAA=|AAAAAAAAAAAAAAAAAAAAAAAAAAA=|AAAAAAAAAAAAAAAAAAAAAAAAAAA= {KEY}", "hashed name")]
	public void A_line_that_is_not_understood_is_left_out_and_reported_with_its_number(string line, string expected)
	{
		// {KEY} is the key of the test; {BLOB} is the data of an ed25519 key, to be put under the name of another type.
		string text = line.Replace("{BLOB}", Convert.ToBase64String(s_one.AsSpan()), StringComparison.Ordinal).Replace("{KEY}", KeyText(s_one), StringComparison.Ordinal);

		KnownHostsFile file = KnownHostsFile.Parse($"fine.example {KeyText(s_two)}\n{text}\nalso.fine {KeyText(s_three)}\n");

		CollectionAssert.AreEqual(new[] { 1, 3 }, file.Entries.Select(static e => e.Line).ToArray(), "the lines around it are read");
		KnownHostsProblem problem = Assert.ContainsSingle(file.Problems);
		Assert.AreEqual(2, problem.Line);
		Assert.Contains(expected, problem.Message, StringComparison.Ordinal);
		Assert.AreEqual(1, file.ProblemsTotal);
	}

	[TestMethod]
	public void Lines_that_end_in_a_carriage_return_are_read_like_the_others_and_a_blank_one_is_no_problem()
	{
		KnownHostsFile file = KnownHostsFile.Parse($"\r\nexample.com {KeyText(s_one)}\r\n\r\n# a comment\r\nother.example {KeyText(s_two)} a note\r\n");

		CollectionAssert.AreEqual(new[] { 2, 5 }, file.Entries.Select(static e => e.Line).ToArray());
		Assert.AreEqual(s_two, file.Entries[1].Key);
		Assert.AreEqual(0, file.ProblemsTotal);
	}

	[TestMethod]
	public void A_line_is_read_up_to_the_longest_length_and_a_longer_one_is_left_out()
	{
		string tail = $" {KeyText(s_one)}";
		string atTheLimit = new string('a', KnownHostsFile.MaxLineLength - tail.Length) + tail;
		string over = new string('a', KnownHostsFile.MaxLineLength - tail.Length + 1) + tail;

		KnownHostsFile atLimit = KnownHostsFile.Parse(atTheLimit + "\n");
		KnownHostsFile tooLong = KnownHostsFile.Parse(over + "\n" + $"ok.example {KeyText(s_two)}\n");

		Assert.HasCount(1, atLimit.Entries);
		Assert.AreEqual(0, atLimit.ProblemsTotal);
		Assert.AreEqual("ok.example", Assert.ContainsSingle(tooLong.Entries).Hosts);
		KnownHostsProblem problem = Assert.ContainsSingle(tooLong.Problems);
		Assert.AreEqual(1, problem.Line);
		Assert.Contains("too long", problem.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void Only_the_first_problems_are_listed_and_all_of_them_are_counted()
	{
		string text = string.Concat(Enumerable.Range(1, KnownHostsFile.MaxProblems + 50).Select(static i => $"bad{i}\n"));

		KnownHostsFile file = KnownHostsFile.Parse(text);

		Assert.HasCount(KnownHostsFile.MaxProblems, file.Problems);
		Assert.AreEqual(KnownHostsFile.MaxProblems + 50, file.ProblemsTotal);
		Assert.AreEqual(1, file.Problems[0].Line);
		Assert.AreEqual(KnownHostsFile.MaxProblems, file.Problems[^1].Line);
	}

	[TestMethod]
	public void Only_so_many_key_lines_are_read_and_the_rest_is_left_out_with_one_report()
	{
		string text = $"a.example {KeyText(s_one)}\nb.example {KeyText(s_two)}\nc.example {KeyText(s_three)}\nd.example {KeyText(s_one)}\n";

		KnownHostsFile file = KnownHostsFile.Parse(text, maxEntries: 2);

		CollectionAssert.AreEqual(new[] { "a.example", "b.example" }, file.Entries.Select(static e => e.Hosts).ToArray());
		KnownHostsProblem problem = Assert.ContainsSingle(file.Problems);
		Assert.AreEqual(3, problem.Line);
		Assert.Contains("more key lines", problem.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void The_limit_on_key_lines_is_not_reached_by_comments_and_the_last_line_that_fits_is_read()
	{
		string text = $"a.example {KeyText(s_one)}\n# c\n\nb.example {KeyText(s_two)}\n# d\n";

		KnownHostsFile file = KnownHostsFile.Parse(text, maxEntries: 2);

		Assert.HasCount(2, file.Entries);
		Assert.AreEqual(0, file.ProblemsTotal);
	}

	[TestMethod]
	public void No_text_is_refused()
		=> _ = Assert.Throws<ArgumentNullException>(() => KnownHostsFile.Parse(null!));

	[TestMethod]
	[DataRow("example.com", "example.com", 22, true)]
	[DataRow("example.com", "other.com", 22, false)]
	[DataRow("example.com", "example.com", 2222, false)]
	[DataRow("[example.com]:2222", "example.com", 2222, true)]
	[DataRow("[example.com]:2222", "example.com", 22, false)]
	[DataRow("[example.com]:2222", "example.com", 2223, false)]
	[DataRow("[example.com]:22", "example.com", 22, false)]
	[DataRow("EXAMPLE.COM", "example.com", 22, true)]
	[DataRow("Example.Com,Other.Net", "other.net", 22, true)]
	[DataRow("*.example.com", "a.example.com", 22, true)]
	[DataRow("*.example.com", "a.b.example.com", 22, true)]
	[DataRow("*.example.com", "example.com", 22, false)]
	[DataRow("*", "anything.example", 22, true)]
	[DataRow("*", "anything.example", 2222, true)]
	[DataRow("host?", "hostx", 22, true)]
	[DataRow("host?", "host", 22, false)]
	[DataRow("host?", "hostxy", 22, false)]
	[DataRow("a?c*", "abc", 22, true)]
	[DataRow("a?c*", "abcdef", 22, true)]
	[DataRow("a?c*", "ac", 22, false)]
	[DataRow("*a*b", "xxaxxb", 22, true)]
	[DataRow("*a*b", "xxaxx", 22, false)]
	[DataRow("a*", "a", 22, true)]
	[DataRow("*b", "ab", 22, true)]
	[DataRow("*b", "ba", 22, false)]
	[DataRow("a.example,b.example", "b.example", 22, true)]
	[DataRow("a.example,b.example", "c.example", 22, false)]
	[DataRow("*.example,!bad.example", "ok.example", 22, true)]
	[DataRow("*.example,!bad.example", "bad.example", 22, false)]
	[DataRow("!bad.example,*.example", "bad.example", 22, false)]
	[DataRow("!bad.example,*.example", "ok.example", 22, true)]
	[DataRow("*.example,!BAD.example", "bad.example", 22, false)]
	[DataRow("!only.example", "ok.example", 22, false)]
	[DataRow("!only.example", "only.example", 22, false)]
	[DataRow("a.example,,b.example", "b.example", 22, true)]
	[DataRow("a.example,", "a.example", 22, true)]
	[DataRow("[*.example.com]:2222", "a.example.com", 2222, true)]
	[DataRow("[*.example.com]:2222", "a.example.com", 22, false)]
	[DataRow("::1", "::1", 22, true)]
	[DataRow("[::1]:2222", "::1", 2222, true)]
	[DataRow("10.0.0.5", "10.0.0.5", 22, true)]
	[DataRow("10.0.0.*", "10.0.0.5", 22, true)]
	[DataRow("10.0.0.*", "10.0.1.5", 22, false)]
	[DataRow("\u00C9.example", "\u00E9.example", 22, false)]
	public void The_names_of_a_line_take_in_a_host_by_the_rules_of_OpenSSH(string hosts, string host, int port, bool expected)
		=> Assert.AreEqual(expected, Applies(hosts, host, port));

	[TestMethod]
	public void A_pattern_that_is_too_long_makes_the_whole_list_match_nothing()
	{
		Assert.IsTrue(Applies("a.example," + new string('x', 1023), "a.example"), "the longest pattern that OpenSSH takes");
		Assert.IsFalse(Applies("a.example," + new string('x', 1024), "a.example"));
		Assert.IsFalse(Applies(new string('x', 1024) + ",a.example", "a.example"));
		Assert.IsFalse(Applies("a.example,!" + new string('x', 1024), "a.example"));
		Assert.IsTrue(Applies("a.example,!" + new string('x', 1023), "a.example"));
	}

	[TestMethod]
	public void A_pattern_with_many_stars_that_cannot_match_does_not_take_forever()
	{
		string pattern = string.Concat(Enumerable.Repeat("*a", 30)) + "*b";
		string host = new('a', 20_000);
		Stopwatch watch = Stopwatch.StartNew();

		Assert.IsFalse(Applies(pattern, host));
		Assert.IsLessThan(TimeSpan.FromSeconds(5), watch.Elapsed);
	}

	[TestMethod]
	public void A_hashed_name_takes_in_the_host_that_it_was_made_from_and_no_other()
	{
		Assert.IsTrue(Applies(Hashed("example.com"), "example.com"));
		Assert.IsFalse(Applies(Hashed("example.com"), "example.org"));
		Assert.IsFalse(Applies(Hashed("example.com"), "example.com", 2222), "the name with a port is another name");
		Assert.IsTrue(Applies(Hashed("[example.com]:2222"), "example.com", 2222));
		Assert.IsFalse(Applies(Hashed("[example.com]:2222"), "example.com"));
		Assert.IsTrue(Applies(Hashed("::1"), "::1"));
		Assert.IsFalse(Applies(Hashed("example.com", seed: 1), "example.org"), "another salt does not change that");
		Assert.IsTrue(Applies(Hashed("example.com", seed: 200), "example.com"), "a salt of any bytes");
	}

	[TestMethod]
	public void A_hashed_entry_says_so_and_holds_its_name_as_the_file_has_it()
	{
		string hashed = Hashed("example.com");

		KnownHostsEntry entry = Assert.ContainsSingle(KnownHostsFile.Parse($"{hashed} {KeyText(s_one)}\n").Entries);

		Assert.IsTrue(entry.IsHashed);
		Assert.AreEqual(hashed, entry.Hosts);
	}

	[TestMethod]
	public void Applying_to_nothing_is_refused()
	{
		KnownHostsEntry entry = Assert.ContainsSingle(KnownHostsFile.Parse($"a {KeyText(s_one)}\n").Entries);

		_ = Assert.Throws<ArgumentNullException>(() => entry.AppliesTo(null!));
		_ = Assert.Throws<ArgumentNullException>(() => KnownHostsFile.Empty.Find(null!).ToList());
		_ = Assert.Throws<ArgumentNullException>(() => KnownHostsFile.Empty.Lookup(null!));
	}

	[TestMethod]
	public void Find_gives_the_entries_of_every_marker_that_name_the_host_in_the_order_of_the_file()
	{
		KnownHostsFile file = KnownHostsFile.Parse(
			$"other.example {KeyText(s_one)}\n" +
			$"@revoked * {KeyText(s_two)}\n" +
			$"host.example {KeyText(s_three)}\n" +
			$"@cert-authority *.example {KeyText(s_one)}\n");

		CollectionAssert.AreEqual(new[] { 2, 3, 4 }, file.Find(new HostEndpoint("host.example", 22)).Select(static e => e.Line).ToArray());
	}

	[TestMethod]
	public void Lookup_gives_the_keys_of_a_host_in_the_order_of_the_file_each_once()
	{
		KnownHostsFile file = KnownHostsFile.Parse(
			$"host.example {KeyText(s_two)}\n" +
			$"*.example {KeyText(s_one)}\n" +
			$"host.example,other.example {KeyText(s_two)}\n" +
			$"unrelated {KeyText(s_three)}\n");

		KnownHostsLookup lookup = file.Lookup(new HostEndpoint("host.example", 22));

		CollectionAssert.AreEqual(new[] { s_two, s_one }, lookup.Keys.ToArray());
		Assert.IsEmpty(lookup.Revoked);
		Assert.IsFalse(lookup.HasCertificateAuthority);
		Assert.IsFalse(lookup.IsEmpty);
		Assert.AreEqual(new HostEndpoint("host.example", 22), lookup.Host);
	}

	[TestMethod]
	public void A_key_that_the_file_revokes_for_the_host_is_not_one_of_its_keys_and_is_reported()
	{
		KnownHostsFile file = KnownHostsFile.Parse(
			$"host.example {KeyText(s_one)}\n" +
			$"host.example {KeyText(s_two)}\n" +
			$"@revoked * {KeyText(s_one)}\n" +
			$"@revoked * {KeyText(s_three)}\n");

		KnownHostsLookup lookup = file.Lookup(new HostEndpoint("host.example", 22));

		CollectionAssert.AreEqual(new[] { s_two }, lookup.Keys.ToArray());
		CollectionAssert.AreEqual(new[] { s_one }, lookup.Revoked.ToArray(), "a revoked key that the host does not have is of no interest here");
	}

	[TestMethod]
	public void A_revocation_for_other_hosts_does_not_touch_this_one()
	{
		KnownHostsFile file = KnownHostsFile.Parse(
			$"host.example {KeyText(s_one)}\n" +
			$"@revoked other.example {KeyText(s_one)}\n");

		KnownHostsLookup lookup = file.Lookup(new HostEndpoint("host.example", 22));

		CollectionAssert.AreEqual(new[] { s_one }, lookup.Keys.ToArray());
		Assert.IsEmpty(lookup.Revoked);
	}

	[TestMethod]
	public void A_certificate_authority_for_the_host_is_told_and_is_no_key_of_the_host()
	{
		KnownHostsFile file = KnownHostsFile.Parse($"@cert-authority *.corp {KeyText(s_one)}\n");

		KnownHostsLookup lookup = file.Lookup(new HostEndpoint("a.corp", 22));

		Assert.IsEmpty(lookup.Keys);
		Assert.IsTrue(lookup.HasCertificateAuthority);
		Assert.IsFalse(lookup.IsEmpty, "the file does say something about the host");
		Assert.IsTrue(file.Lookup(new HostEndpoint("a.example", 22)).IsEmpty);
	}

	[TestMethod]
	public void A_host_that_the_file_does_not_name_has_an_empty_lookup()
	{
		KnownHostsFile file = KnownHostsFile.Parse($"a.example {KeyText(s_one)}\n");

		KnownHostsLookup lookup = file.Lookup(new HostEndpoint("b.example", 22));

		Assert.IsTrue(lookup.IsEmpty);
		Assert.IsEmpty(lookup.Keys);
	}

	[TestMethod]
	public void Keys_of_every_type_are_taken()
	{
		HostPublicKey ecdsa = TestKeys.Key(4, "ecdsa-sha2-nistp256");
		HostPublicKey rsa = TestKeys.Key(5, "ssh-rsa");
		HostPublicKey security = TestKeys.Key(6, "sk-ssh-ed25519@openssh.com");

		KnownHostsFile file = KnownHostsFile.Parse($"h {KeyText(ecdsa)}\nh {KeyText(rsa)}\nh {KeyText(security)}\n");

		CollectionAssert.AreEqual(new[] { ecdsa, rsa, security }, file.Lookup(new HostEndpoint("h", 22)).Keys.ToArray());
	}
}
