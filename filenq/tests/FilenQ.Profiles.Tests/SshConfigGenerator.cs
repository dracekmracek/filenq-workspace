// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;

namespace FilenQ.Profiles.Tests;

/// <summary>
/// Makes client configurations from a seed, for the comparison with <c>ssh -G</c>: small pools of names and values, so that the same keyword is set again and again and the rule that the first
/// value wins is exercised, with <c>Host</c> lines that have wildcards and negations, <c>Match all</c>, files that include files (by absolute path, with and without wildcards) and the writing
/// variants that OpenSSH allows (quotes, <c>=</c>, comments, any case, any indentation). Only what OpenSSH accepts is made.
/// </summary>
internal sealed class SshConfigGenerator(int seed)
{
	private static readonly string[] s_hostPatterns = ["web", "db", "app1", "app2", "Web", "web*", "app*", "*", "?b", "*1", "cache", "10.0.0.5"];
	private static readonly string[] s_hostNames = ["a.example", "B.EXAMPLE", "10.0.0.7", "%h.lan", "h-%h", "web.example", "100%%.invalid"];
	private static readonly string[] s_users = ["alice", "bob", "root"];
	private static readonly string[] s_ports = ["22", "2200", "2222", "2022"];
	private static readonly string[] s_identities = ["{DIR}/keys/k1", "{DIR}/keys/k2", "{DIR}/keys/k 3", "{DIR}/keys/%n-key"];
	private static readonly string[] s_jumps = ["web", "db", "none", "alice@web", "web:2200", "cache,db"];
	private static readonly string[] s_commands = ["none", "ssh -W %h:%p web"];
	private static readonly string[] s_preferred = ["publickey", "password", "keyboard-interactive,password", "gssapi-with-mic,publickey"];

	private readonly Random _random = new(seed);
	private int _files;

	/// <summary>The files that the main configuration includes, by path relative to the folder of the test; <c>{DIR}</c> in the text stands for that folder.</summary>
	public Dictionary<string, string> Files { get; } = new(StringComparer.Ordinal);

	/// <summary>The names that a test asks about besides the literal names of the <c>Host</c> lines: names that only a pattern matches, and one that nothing matches.</summary>
	public static string[] ExtraNames { get; } = ["web1", "app3", "cb", "zzz", "WEB", "10.0.0.5"];

	public string Generate()
	{
		StringBuilder text = new();
		int blocks = 2 + Next(5);

		for (int index = 0; index < blocks; index++)
			AppendBlock(text, depth: 0);

		return text.ToString();
	}

	private void AppendBlock(StringBuilder text, int depth)
	{
		switch (Next(11))
		{
			case >= 0 and <= 5:
				AppendHost(text, depth);
				break;

			case 6:
				_ = text.Append("Match all\n");
				AppendDirectives(text, 1 + Next(3), "\t");
				break;

			case 7 when depth < 2:
				AppendInclude(text, depth);
				break;

			case 8:
				AppendDirectives(text, 1 + Next(3), string.Empty);
				break;

			case 9:
				_ = text.Append("# a comment\n\n");
				break;

			default:
				AppendHost(text, depth);
				break;
		}
	}

	private void AppendHost(StringBuilder text, int depth)
	{
		int count = 1 + Next(3);
		List<string> patterns = [];

		for (int index = 0; index < count; index++)
		{
			string pattern = Pick(s_hostPatterns);

			patterns.Add(Next(5) == 0 ? "!" + pattern : pattern);
		}

		_ = text.Append(Keyword("Host")).Append(Separator()).Append(string.Join(' ', patterns)).Append('\n');

		string indent = Pick(["", "\t", "  "]);

		AppendDirectives(text, Next(5), indent);

		// A file that is included below a Host line is read only for the names that the line applies to.
		if (depth < 2 && Next(6) == 0)
			AppendInclude(text, depth, indent);
	}

	private void AppendInclude(StringBuilder text, int depth, string indent = "")
	{
		if (Next(3) == 0)
		{
			string folder = $"inc{_files++}";
			int count = 1 + Next(3);

			for (int index = 0; index < count; index++)
				Files[$"{folder}/f{index}.conf"] = SubFile(depth + 1);

			Files[$"{folder}/.hidden.conf"] = SubFile(depth + 1);
			Files[$"{folder}/skipped.txt"] = SubFile(depth + 1);

			_ = text.Append(indent).Append(Keyword("Include")).Append(Separator()).Append("{DIR}/").Append(folder).Append("/*.conf\n");

			return;
		}

		string name = $"inc/f{_files++}.conf";

		Files[name] = SubFile(depth + 1);
		_ = text.Append(indent).Append(Keyword("Include")).Append(Separator()).Append(Next(2) == 0 ? "\"{DIR}/" + name + "\"" : "{DIR}/" + name).Append('\n');
	}

	private string SubFile(int depth)
	{
		StringBuilder text = new();
		int blocks = 1 + Next(3);

		for (int index = 0; index < blocks; index++)
			AppendBlock(text, depth);

		return text.ToString();
	}

	private void AppendDirectives(StringBuilder text, int count, string indent)
	{
		for (int index = 0; index < count; index++)
		{
			(string keyword, string value) = Directive();

			// OpenSSH takes the rest of the line of ProxyJump and ProxyCommand as it stands: quotation marks and remarks are part of the value there, and a value with them is refused or means
			// something else. They are written plain.
			bool raw = keyword is "ProxyJump" or "ProxyCommand";

			_ = text.Append(indent).Append(Keyword(keyword)).Append(Separator()).Append(raw ? value : Value(value));

			if (!raw && Next(10) == 0)
				_ = text.Append(" # a remark");

			_ = text.Append('\n');
		}
	}

	private (string Keyword, string Value) Directive()
		=> Next(8) switch
		{
			0 => ("HostName", Pick(s_hostNames)),
			1 => ("User", Pick(s_users)),
			2 => ("Port", Pick(s_ports)),
			3 or 4 => ("IdentityFile", Pick(s_identities)),
			5 => ("ProxyJump", Pick(s_jumps)),
			6 => ("ProxyCommand", Pick(s_commands)),
			_ => ("PreferredAuthentications", Pick(s_preferred)),
		};

	private string Keyword(string keyword)
		=> Next(6) switch
		{
			0 => keyword.ToUpperInvariant(),
			1 => keyword.ToLowerInvariant(),
			_ => keyword,
		};

	private string Separator()
		=> Next(8) switch
		{
			0 => "=",
			1 => " = ",
			2 => "\t",
			_ => " ",
		};

	/// <summary>A value, in quotes now and then (a value with a space or a comma-separated list is always quoted, as one word).</summary>
	private string Value(string value)
		=> value.Contains(' ', StringComparison.Ordinal) || Next(5) == 0 ? "\"" + value + "\"" : value;

	private string Pick(string[] pool)
		=> pool[Next(pool.Length)];

	private int Next(int maxExclusive)
		=> _random.Next(maxExclusive);
}
