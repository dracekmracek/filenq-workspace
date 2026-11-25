// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using FilenQ.Connections.HostKeys;
using FilenQ.TestSupport;

namespace FilenQ.Connections.Tests;

/// <summary>
/// The reader of a <c>known_hosts</c> file against the program that defines what such a file says: <c>ssh-keygen -F name -f file</c> lists the lines that name a host, with their number and whether
/// they are marked as revoked or as a certificate authority; the reader must find the same lines for the same names, in files that are written by hand, generated at random (names, patterns,
/// negations, ports, markers) and hashed by <c>ssh-keygen -H</c>. The files are made in a private folder and given to the tool by path, so no file of the account is read or written. Runs where OpenSSH
/// is found; <c>FILENQ_REQUIRE_INTEGRATION</c> turns its absence into a failure.
/// </summary>
[TestClass]
public sealed partial class KnownHostsOracleTests
{
	private static readonly HostPublicKey s_key = TestKeys.Key(1);

	[GeneratedRegex(@"^# Host .* found: line (\d+)( REVOKED| CA)? *$", RegexOptions.CultureInvariant)]
	private static partial Regex FoundLine();

	[TestMethod]
	public async Task Hand_written_files_give_every_host_what_ssh_keygen_finds()
	{
		string key = $"{s_key.KeyType} {Convert.ToBase64String(s_key.AsSpan())}";
		string longPattern = new('h', 1100);
		StringBuilder text = new();

		foreach (string line in new[]
		{
			"# a comment",
			$"example.com {key}",
			$"EXAMPLE.org,Other.Net {key}",
			$"*.lab.example.com,!bad.lab.example.com {key}",
			$"[host.example]:2222 {key} with a comment",
			$"@revoked * {key}",
			$"@cert-authority *.corp {key}",
			$"host? {key}",
			string.Empty,
			$"   indented.example {key}",
			$"tab.example\t{key}",
			$"@bogus unknown-marker.example {key}",
			$"@revoked @revoked twice.example {key}",
			"no-key.example",
			$"{longPattern},long.example {key}",
			$"long.example,short.example {key}",
			$"|1|AAAA|BBBB bad-hash.example {key}",
			$"!only.example {key}",
			$"a.example,,b.example {key}",
			$"[*.lab.example.com]:2200 {key}",
			$"10.0.0.* {key}",
			$"::1 {key}",
			$"[::1]:2222 {key}",
		})
		{
			_ = text.Append(line).Append('\n');
		}

		HostEndpoint[] hosts =
		[
			.. new[]
			{
				"example.com", "example.org", "other.net", "good.lab.example.com", "bad.lab.example.com", "host.example", "hostx", "a.corp", "indented.example", "tab.example",
				"unknown-marker.example", "twice.example", "no-key.example", "long.example", "short.example", "bad-hash.example", "only.example", "a.example", "b.example", "10.0.0.5", "::1", "unlisted.example",
			}.SelectMany(static name => new[] { new HostEndpoint(name, 22), new HostEndpoint(name, 2222), new HostEndpoint(name, 2200) }),
		];

		await CompareAsync("hand-written", text.ToString(), hosts, hash: false);
	}

	[TestMethod]
	public async Task Hand_written_files_that_ssh_keygen_has_hashed_give_every_host_what_it_finds()
	{
		string key = $"{s_key.KeyType} {Convert.ToBase64String(s_key.AsSpan())}";
		string text =
			$"example.com,other.net {key}\n" +
			$"[host.example]:2222 {key}\n" +
			$"@revoked plain.example {key}\n" +
			$"@cert-authority ca.example {key}\n" +
			$"*.lab.example.com,!bad.lab.example.com {key}\n" +
			$"::1 {key}\n";
		HostEndpoint[] hosts =
		[
			.. new[] { "example.com", "other.net", "host.example", "plain.example", "ca.example", "good.lab.example.com", "bad.lab.example.com", "::1", "unlisted.example" }
				.SelectMany(static name => new[] { new HostEndpoint(name, 22), new HostEndpoint(name, 2222) }),
		];

		await CompareAsync("hand-written, hashed", text, hosts, hash: true);
	}

	[TestMethod]
	public async Task Generated_files_give_every_host_what_ssh_keygen_finds()
	{
		int seeds = int.TryParse(Environment.GetEnvironmentVariable("FILENQ_ORACLE_SEEDS"), NumberStyles.None, CultureInfo.InvariantCulture, out int configured) ? configured : 60;

		for (int seed = 1; seed <= seeds; seed++)
		{
			KnownHostsGenerator generator = new(seed);

			await CompareAsync($"generated, seed {seed}{(generator.Hash ? ", hashed" : string.Empty)}", generator.Generate(), generator.Queries(), generator.Hash);
		}
	}

	private static async Task CompareAsync(string description, string text, IEnumerable<HostEndpoint> hosts, bool hash)
	{
		using TempDirectory folder = new("filenq-known-hosts");
		string path = folder.Combine("known_hosts");

		await File.WriteAllTextAsync(path, text);

		try
		{
			if (hash)
				_ = await ManagedProcess.RunAsync(ToolLocator.SshKeygen, ["-H", "-f", path], TimeSpan.FromSeconds(30));

			string read = await File.ReadAllTextAsync(path);
			KnownHostsFile file = KnownHostsFile.Parse(read);

			foreach (HostEndpoint host in hosts)
			{
				string query = host.ToString();
				(int Line, KnownHostsMarker Marker)[] expected = await FindAsync(path, query);
				(int Line, KnownHostsMarker Marker)[] actual = [.. file.Find(host).Select(static entry => (entry.Line, entry.Marker))];

				CollectionAssert.AreEqual(
					expected,
					actual,
					$"{description}: for '{query}' ssh-keygen finds {Describe(expected)} and the reader {Describe(actual)}. The file:\n{(read.Length > 3000 ? read[..3000] : read)}");
			}
		}
		catch (IntegrationPrerequisiteMissingException ex) when (!ToolLocator.RequireIntegration)
		{
			Assert.Inconclusive(ex.Message);
		}
	}

	private static string Describe((int Line, KnownHostsMarker Marker)[] found)
		=> found.Length == 0 ? "nothing" : string.Join(", ", found.Select(static f => $"{f.Line}{(f.Marker is KnownHostsMarker.None ? string.Empty : f.Marker.ToString())}"));

	/// <summary>The lines that <c>ssh-keygen -F</c> says name <paramref name="name"/>, as number and marker, in the order of the file.</summary>
	private static async Task<(int Line, KnownHostsMarker Marker)[]> FindAsync(string path, string name)
	{
		string output = await ManagedProcess.RunAsync(ToolLocator.SshKeygen, ["-F", name, "-f", path], TimeSpan.FromSeconds(30), acceptedExitCodes: [0, 1]);
		List<(int, KnownHostsMarker)> found = [];

		foreach (string line in output.Split('\n'))
		{
			Match match = FoundLine().Match(line.TrimEnd('\r'));

			if (!match.Success)
				continue;

			KnownHostsMarker marker = match.Groups[2].Value.Trim() switch
			{
				"REVOKED" => KnownHostsMarker.Revoked,
				"CA" => KnownHostsMarker.CertificateAuthority,
				_ => KnownHostsMarker.None,
			};

			found.Add((int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), marker));
		}

		return [.. found];
	}
}

/// <summary>Random files of the kind that people have: names, patterns with a star or a question mark, negations, lists, ports, markers, comments, blanks.</summary>
internal sealed class KnownHostsGenerator(int seed)
{
	private static readonly string[] s_names = ["a.example", "b.example", "host1.lab.example", "host2.lab.example", "db.corp", "10.0.0.5", "::1", "mixed.case.example", "x", "y1", "y2"];
	private static readonly string[] s_wildcards = ["*.example", "*.lab.example", "host?.lab.example", "*", "10.0.0.*", "*.corp", "y?", "?", "[*.lab.example]:2222", "[host?.lab.example]:2200", "*a*"];
	private static readonly int[] s_ports = [2222, 2200, 22];

	private readonly Random _random = new(seed);

	/// <summary>Odd seeds are hashed by <c>ssh-keygen -H</c>; their names are lower case, as OpenSSH writes them.</summary>
	public bool Hash { get; } = seed % 2 == 1;

	public string Generate()
	{
		StringBuilder text = new();
		int lines = _random.Next(3, 18);

		for (int i = 0; i < lines; i++)
		{
			int kind = _random.Next(12);

			if (kind == 0)
			{
				_ = text.Append("# comment ").Append(i).Append('\n');
			}
			else if (kind == 1)
			{
				_ = text.Append('\n');
			}
			else
			{
				string marker = _random.Next(100) switch
				{
					< 12 => "@revoked ",
					< 20 => "@cert-authority ",
					_ => string.Empty,
				};
				string indent = _random.Next(10) == 0 ? "  " : string.Empty;
				HostPublicKey key = TestKeys.Key((byte)_random.Next(1, 8));

				_ = text.Append(indent).Append(marker).Append(Patterns()).Append(' ').Append(key.KeyType).Append(' ').Append(Convert.ToBase64String(key.AsSpan())).Append(_random.Next(8) == 0 ? " comment" : string.Empty).Append('\n');
			}
		}

		return text.ToString();
	}

	/// <summary>The hosts to ask about: names that the file may have, with the usual port and with others, and one that it does not have.</summary>
	public IReadOnlyList<HostEndpoint> Queries()
	{
		List<HostEndpoint> all = [new HostEndpoint("unlisted.example", 22)];

		foreach (string name in s_names)
		{
			all.Add(new HostEndpoint(name, 22));
			all.Add(new HostEndpoint(name, 2222));
			all.Add(new HostEndpoint(name, 2200));
		}

		return [.. all.OrderBy(_ => _random.Next()).Take(16)];
	}

	private string Patterns()
	{
		int count = _random.Next(10) switch
		{
			< 7 => 1,
			< 9 => 2,
			_ => 3,
		};

		return string.Join(',', Enumerable.Range(0, count).Select(_ => One()));
	}

	private string One()
	{
		int roll = _random.Next(100);

		if (roll < 40)
			return Cased(Pick(s_names));

		if (roll < 55)
			return $"[{Cased(Pick(s_names))}]:{s_ports[_random.Next(s_ports.Length)].ToString(CultureInfo.InvariantCulture)}";

		if (roll < 80)
			return Pick(s_wildcards);

		return "!" + (_random.Next(2) == 0 ? Cased(Pick(s_names)) : Pick(s_wildcards));
	}

	private string Pick(string[] pool)
		=> pool[_random.Next(pool.Length)];

	/// <summary>A name in another case: the file may say <c>Example.COM</c> for <c>example.com</c>; a hashed file only has the names that OpenSSH would have written.</summary>
	private string Cased(string name)
		=> Hash ? name : _random.Next(4) switch
		{
			0 => name.ToUpperInvariant(),
			1 => string.Concat(name.Select((c, index) => index % 2 == 0 ? char.ToUpperInvariant(c) : c)),
			_ => name,
		};
}
