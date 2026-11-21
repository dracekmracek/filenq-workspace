// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.Connections.Keys;
using FilenQ.TestSupport;

namespace FilenQ.Connections.Tests.Keys;

/// <summary>
/// The text logic of an <c>authorized_keys</c> file: when a key is in it, which lines count, and the file after a key was added. The real <c>ssh-keygen</c> reads the result.
/// </summary>
[TestClass]
public sealed class AuthorizedKeysTests
{
	private static readonly SshPublicKey Mine = Key(SshKeyKind.Ed25519);
	private static readonly SshPublicKey Other = Key(SshKeyKind.EcdsaP256);
	private static readonly SshPublicKey Third = Key(SshKeyKind.EcdsaP384);

	private static readonly string Plain = Mine.PublicKeyLine;
	private static readonly string DataOfMine = Convert.ToBase64String(Mine.AsSpan());

	public TestContext TestContext { get; set; } = null!;

	// ---------------------------------------------------------------------------------------------------- finding a key

	[TestMethod]
	public void Nothing_is_in_an_empty_file_and_a_key_is_in_a_file_that_has_its_line()
	{
		Assert.AreEqual(AuthorizedKeyState.NotPresent, Find(string.Empty));
		Assert.AreEqual(AuthorizedKeyState.Present, Find(Plain + "\n"));
		Assert.AreEqual(AuthorizedKeyState.Present, Find(Plain), "the last line needs no line break");
		Assert.AreEqual(AuthorizedKeyState.Present, Find(Other.PublicKeyLine + "\n" + Plain + "\n" + Third.PublicKeyLine + "\n"));
		Assert.AreEqual(AuthorizedKeyState.NotPresent, Find(Other.PublicKeyLine + "\n" + Third.PublicKeyLine + "\n"));
	}

	[TestMethod]
	public void The_comment_and_the_blanks_of_a_line_do_not_matter_but_the_key_type_and_the_key_do()
	{
		Assert.AreEqual(AuthorizedKeyState.Present, Find($"ssh-ed25519 {DataOfMine}\n"), "no comment");
		Assert.AreEqual(AuthorizedKeyState.Present, Find($"ssh-ed25519 {DataOfMine} some other comment\n"));
		Assert.AreEqual(AuthorizedKeyState.Present, Find($"   \t ssh-ed25519 \t {DataOfMine}\t comment\n"), "blanks and tabs");
		Assert.AreEqual(AuthorizedKeyState.NotPresent, Find($"ssh-rsa {DataOfMine}\n"), "the key type is part of the key");
		Assert.AreEqual(AuthorizedKeyState.NotPresent, Find($"ssh-ed25519 {DataOfMine[..^2]}\n"), "a key that is cut short");
		Assert.AreEqual(AuthorizedKeyState.NotPresent, Find($"ssh-ed25519 {DataOfMine}A\n"), "a key with more");
		Assert.AreEqual(AuthorizedKeyState.NotPresent, Find($"ssh-ed25519 {DataOfMine.ToUpperInvariant()}\n"), "base64 is case-sensitive");
		Assert.AreEqual(AuthorizedKeyState.NotPresent, Find($"no-pty ssh-rsa {DataOfMine}\n"), "also behind options");
		Assert.AreEqual(AuthorizedKeyState.NotPresent, Find($"no-pty {Other.PublicKeyLine}\n"), "another key behind options");
		Assert.AreEqual(AuthorizedKeyState.NotPresent, Find($"no-pty ssh-ed25519 {DataOfMine[..^2]}\n"), "a key that is cut short behind options");
	}

	[TestMethod]
	public void A_key_that_is_only_mentioned_is_not_in_the_file()
	{
		// In the comment of another key's line, in a commented-out line, and in the middle of a word.
		Assert.AreEqual(AuthorizedKeyState.NotPresent, Find($"{Other.PublicKeyLine} {Plain}\n"));
		Assert.AreEqual(AuthorizedKeyState.NotPresent, Find($"# {Plain}\n"));
		Assert.AreEqual(AuthorizedKeyState.NotPresent, Find($"#{Plain}\n"));
		Assert.AreEqual(AuthorizedKeyState.NotPresent, Find($"   # {Plain}\n"));
		Assert.AreEqual(AuthorizedKeyState.NotPresent, Find($"x{Plain}\n"));
		Assert.AreEqual(AuthorizedKeyState.Present, Find($"# {Plain}\n{Plain}\n"), "an active line after a commented-out one");
	}

	[TestMethod]
	[DataRow("no-pty")]
	[DataRow("restrict")]
	[DataRow("from=\"10.0.0.1,10.0.0.2\",no-pty")]
	[DataRow("command=\"echo \\\"hi\\\", there\"")]
	[DataRow("environment=\"A=b c\",no-agent-forwarding")]
	[DataRow("command=\"cert-authority\"")]
	[DataRow("command=\"a,cert-authority\"")]
	[DataRow("command=\"a,cert-authority,b\"")]
	[DataRow("command=\"a\\\",cert-authority,\\\"b\"")]
	[DataRow("permitopen=\"host:22\",command=\"/bin/true\"")]
	[DataRow("from=a\\")]
	[DataRow("\\")]
	public void A_key_with_options_is_in_the_file_but_with_options(string options)
	{
		Assert.AreEqual(AuthorizedKeyState.PresentWithOptions, Find($"{options} {Plain}\n"));
		Assert.AreEqual(AuthorizedKeyState.PresentWithOptions, Find($"  {options}\t{Plain}"));
		Assert.AreEqual(AuthorizedKeyState.PresentWithOptions, Find($"{Other.PublicKeyLine}\n{options} {Plain}\n"));
	}

	[TestMethod]
	public void A_line_without_options_counts_before_one_with_options_wherever_it_is()
	{
		Assert.AreEqual(AuthorizedKeyState.Present, Find($"no-pty {Plain}\n{Plain}\n"));
		Assert.AreEqual(AuthorizedKeyState.Present, Find($"{Plain}\nno-pty {Plain}\n"));
		Assert.AreEqual(AuthorizedKeyState.Present, Find($"no-pty {Plain}\n{Other.PublicKeyLine}\nrestrict {Plain}\n{Plain}"));
	}

	[TestMethod]
	[DataRow("cert-authority")]
	[DataRow("CERT-AUTHORITY")]
	[DataRow("Cert-Authority")]
	[DataRow("cert-authority,principals=\"alice\"")]
	[DataRow("from=\"*\",cert-authority")]
	[DataRow("command=\"x\",cert-authority,no-pty")]
	[DataRow("cert-authority=")]
	public void A_line_that_makes_the_key_a_certificate_authority_does_not_let_the_key_itself_in(string options)
	{
		Assert.AreEqual(AuthorizedKeyState.NotPresent, Find($"{options} {Plain}\n"));
		Assert.AreEqual(AuthorizedKeyState.Present, Find($"{options} {Plain}\n{Plain}\n"), "a plain line of the same key still does");
		Assert.AreEqual(AuthorizedKeyState.PresentWithOptions, Find($"{options} {Plain}\nno-pty {Plain}\n"), "and so does one with other options");
	}

	[TestMethod]
	public void Lines_that_cannot_be_read_are_ignored_and_neither_throw_nor_hide_a_key_on_the_next_line()
	{
		string[] unreadable =
		[
			"command=\"oops " + Plain,
			"command=\"oops\\\" " + Plain,
			"no-pty\\",
			"\\",
			"ssh-ed25519",
			"ssh-ed25519 ",
			"no-pty ssh-ed25519",
			"no-pty",
			"no-pty   ",
			"\"",
			"=",
			"ssh-ed25519-cert-v01@openssh.com " + DataOfMine,
			"ssh-dss " + DataOfMine,
			"unknown-type " + DataOfMine,
			"no-pty unknown-type " + DataOfMine,
			"\t",
			string.Empty,
			"# only a comment",
			"\0\0\0 binary \u00ff\u00fe",
		];

		foreach (string line in unreadable)
		{
			Assert.AreEqual(AuthorizedKeyState.NotPresent, Find(line + "\n"), line);
			Assert.AreEqual(AuthorizedKeyState.Present, Find(line + "\n" + Plain + "\n"), "the next line, after: " + line);
		}
	}

	[TestMethod]
	public void A_line_that_starts_with_any_kind_of_key_is_that_key_whatever_comes_after()
	{
		string[] names =
		[
			"ssh-rsa", "ssh-dss", "ssh-ed25519", "ecdsa-sha2-nistp256", "ecdsa-sha2-nistp384", "ecdsa-sha2-nistp521", "sk-ssh-ed25519@openssh.com", "sk-ecdsa-sha2-nistp256@openssh.com",
			"ssh-rsa-cert-v01@openssh.com", "ssh-rsa-cert-v00@openssh.com",
		];

		// A word that is a key type is never an option: the key of the line is the one that comes right after it, and the key text of this test is only a word of its comment.
		foreach (string name in names)
			Assert.AreEqual(AuthorizedKeyState.NotPresent, Find($"{name} {Plain}\n"), name);
	}

	[TestMethod]
	public void A_quoted_string_in_the_options_can_hold_blanks_and_escaped_quotes()
	{
		Assert.AreEqual(AuthorizedKeyState.PresentWithOptions, Find($"command=\"a b  c\\\" d\" {Plain}\n"));
		Assert.AreEqual(AuthorizedKeyState.PresentWithOptions, Find($"command=\"ssh-ed25519 {DataOfMine}\" {Plain}\n"), "the key inside a value is no key");
		Assert.AreEqual(AuthorizedKeyState.NotPresent, Find($"command=\"ssh-ed25519 {DataOfMine}\"\n"), "and the options alone make no line");
	}

	[TestMethod]
	public void A_line_that_ends_in_a_carriage_return_is_read_as_far_as_its_key_is_not_touched_by_it()
	{
		// With a comment, the key is a word of its own, and the carriage return is a part of the comment. Without one it would be a part of the key; such a line
		// is not taken for the key, and adding the key again does no harm, while a "present" that a server does not honor would.
		Assert.AreEqual(AuthorizedKeyState.Present, Find($"{Plain}\r\n"));
		Assert.AreEqual(AuthorizedKeyState.Present, Find($"ssh-ed25519 {DataOfMine} comment\r\n"));
		Assert.AreEqual(AuthorizedKeyState.NotPresent, Find($"ssh-ed25519 {DataOfMine}\r\n"));
	}

	[TestMethod]
	public void A_carriage_return_inside_a_line_is_no_blank_and_the_word_it_is_in_is_read_as_what_it_is()
	{
		Assert.AreEqual(AuthorizedKeyState.NotPresent, Find($"\r{Plain}\n"), "stuck to the key type it makes another word, which is no key type");
		Assert.AreEqual(AuthorizedKeyState.PresentWithOptions, Find($"  \r  {Plain}\n"), "a word of its own, it is an option");
		Assert.AreEqual(AuthorizedKeyState.NotPresent, Find($"ssh-ed25519 \r {Plain}\n"), "between the key type and the key it is a word that is no key, and the line is that of a key that is not this one");
	}

	[TestMethod]
	public void A_file_that_is_not_text_at_all_is_looked_through_without_a_failure()
	{
		byte[] noise = new byte[1024 * 1024];
		new Random(7).NextBytes(noise);

		Assert.AreEqual(AuthorizedKeyState.NotPresent, AuthorizedKeys.Find(noise, Mine));

		// One line of a megabyte that is nothing but blanks and options, then the key.
		byte[] huge = [.. Encoding.ASCII.GetBytes(new string('a', 1024 * 1024)), (byte)'\n', .. Encoding.ASCII.GetBytes(Plain)];
		Assert.AreEqual(AuthorizedKeyState.Present, AuthorizedKeys.Find(huge, Mine));

		// A quote that is never closed swallows its line and no more.
		Assert.AreEqual(AuthorizedKeyState.Present, Find("command=\"" + new string('b', 100_000) + "\n" + Plain + "\n"));
	}

	[TestMethod]
	public void Find_and_Append_refuse_no_key()
	{
		Assert.ThrowsExactly<ArgumentNullException>(() => AuthorizedKeys.Find([], null!));
		Assert.ThrowsExactly<ArgumentNullException>(() => AuthorizedKeys.Append([], null!));
	}

	// ---------------------------------------------------------------------------------------------------- adding a key

	[TestMethod]
	public void A_key_is_added_as_a_line_of_its_own_and_everything_before_it_stays_as_it_was()
	{
		byte[] empty = AuthorizedKeys.Append([], Mine);
		CollectionAssert.AreEqual(Bytes(Plain + "\n"), empty);

		string existing = $"# my keys\n{Other.PublicKeyLine}\n";
		byte[] appended = AuthorizedKeys.Append(Bytes(existing), Mine);
		CollectionAssert.AreEqual(Bytes(existing + Plain + "\n"), appended);
	}

	[TestMethod]
	public void A_last_line_without_a_line_break_gets_one_before_the_key_comes()
	{
		string existing = $"{Other.PublicKeyLine}";

		CollectionAssert.AreEqual(Bytes(existing + "\n" + Plain + "\n"), AuthorizedKeys.Append(Bytes(existing), Mine));

		// A carriage return alone is no line break for OpenSSH, and a file that ends with a line break of Windows has the one that matters.
		CollectionAssert.AreEqual(Bytes("x\r" + "\n" + Plain + "\n"), AuthorizedKeys.Append(Bytes("x\r"), Mine));
		CollectionAssert.AreEqual(Bytes("x\r\n" + Plain + "\n"), AuthorizedKeys.Append(Bytes("x\r\n"), Mine));
		CollectionAssert.AreEqual(Bytes("\n" + Plain + "\n"), AuthorizedKeys.Append(Bytes("\n"), Mine));
	}

	[TestMethod]
	public void Whatever_is_in_the_file_is_kept_byte_for_byte_also_when_it_is_not_text()
	{
		byte[] noise = new byte[10_000];
		new Random(11).NextBytes(noise);
		noise[^1] = (byte)'\n';

		byte[] appended = AuthorizedKeys.Append(noise, Mine);

		CollectionAssert.AreEqual(noise, appended[..noise.Length]);
		CollectionAssert.AreEqual(Bytes(Plain + "\n"), appended[noise.Length..]);

		noise[^1] = (byte)'x';
		byte[] separated = AuthorizedKeys.Append(noise, Mine);

		CollectionAssert.AreEqual(noise, separated[..noise.Length]);
		CollectionAssert.AreEqual(Bytes("\n" + Plain + "\n"), separated[noise.Length..]);
	}

	[TestMethod]
	public void The_line_is_written_in_UTF8_with_the_comment_in_it_and_the_file_finds_the_key_in_it()
	{
		SshPublicKey key = SshPublicKey.Parse($"ssh-ed25519 {DataOfMine} Žluťoučký kůň 日本");

		byte[] appended = AuthorizedKeys.Append([], key);

		CollectionAssert.AreEqual(Encoding.UTF8.GetBytes($"ssh-ed25519 {DataOfMine} Žluťoučký kůň 日本\n"), appended);
		Assert.AreEqual(AuthorizedKeyState.Present, AuthorizedKeys.Find(appended, key));
	}

	[TestMethod]
	public void Keys_added_one_after_the_other_are_each_found_and_each_on_its_own_line()
	{
		byte[] file = [];

		foreach (SshPublicKey key in new[] { Mine, Other, Third })
		{
			Assert.AreEqual(AuthorizedKeyState.NotPresent, AuthorizedKeys.Find(file, key));
			file = AuthorizedKeys.Append(file, key);
			Assert.AreEqual(AuthorizedKeyState.Present, AuthorizedKeys.Find(file, key));
		}

		Assert.AreEqual($"{Mine.PublicKeyLine}\n{Other.PublicKeyLine}\n{Third.PublicKeyLine}\n", Encoding.UTF8.GetString(file));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task OpenSSH_reads_every_line_of_the_file_that_was_made_and_finds_the_fingerprints()
	{
		string keygen = Integration.Require(() => ToolLocator.SshKeygen);
		using TempDirectory directory = new("filenq-authkeys");

		// A file that is not finished with a line break, as a hand-edited one often is, and one key that was already in it.
		byte[] file = AuthorizedKeys.Append(Bytes($"# keys of the team\n{Other.PublicKeyLine}"), Mine);
		file = AuthorizedKeys.Append(file, Third);
		string path = directory.Combine("authorized_keys");
		await File.WriteAllBytesAsync(path, file, TestContext.CancellationToken);

		string listing = (await ManagedProcess.RunAsync(keygen, ["-l", "-E", "sha256", "-f", path], TimeSpan.FromSeconds(60))).Trim();
		string[] lines = listing.Split('\n', StringSplitOptions.TrimEntries);

		Assert.HasCount(3, lines);
		Assert.AreEqual(Other.Description, lines[0]);
		Assert.AreEqual(Mine.Description, lines[1]);
		Assert.AreEqual(Third.Description, lines[2]);
	}

	// ---------------------------------------------------------------------------------------------------- helpers

	private static AuthorizedKeyState Find(string content)
		=> AuthorizedKeys.Find(Bytes(content), Mine);

	private static byte[] Bytes(string text)
		=> Encoding.UTF8.GetBytes(text);

	private static SshPublicKey Key(SshKeyKind kind)
		=> SshPublicKey.Parse(SshKeyGeneratorTests.SharedKey(kind).PublicKeyLine);
}
