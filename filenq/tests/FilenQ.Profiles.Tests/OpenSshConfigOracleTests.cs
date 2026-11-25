// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Text;
using FilenQ.Profiles.Import;
using FilenQ.TestSupport;

namespace FilenQ.Profiles.Tests;

/// <summary>
/// The configuration reader against the program that defines what a configuration means: for every name, <c>ssh -G</c> says what applies, and the reader must say the same about the keywords that
/// the import uses (<c>HostName</c>, <c>User</c>, <c>Port</c>, <c>IdentityFile</c>, <c>ProxyJump</c>, <c>ProxyCommand</c>, <c>PreferredAuthentications</c>). Runs only where an OpenSSH client is
/// found (it is a prerequisite that <c>FILENQ_REQUIRE_INTEGRATION</c> turns into a failure when it is missing). Relative <c>Include</c> paths are not compared here: OpenSSH resolves them
/// below the home folder of the account in the account database, and a test must not write there.
/// </summary>
[TestClass]
public sealed class OpenSshConfigOracleTests
{
	[TestMethod]
	public async Task Hand_written_configurations_give_every_name_what_ssh_gives_it()
	{
		SshGOracle oracle = await CreateOracleAsync();

		foreach ((string description, string config, Dictionary<string, string> files) in HandWritten())
			await CompareAsync(oracle, description, config, files);
	}

	[TestMethod]
	public async Task Generated_configurations_give_every_name_what_ssh_gives_it()
	{
		SshGOracle oracle = await CreateOracleAsync();
		int seeds = int.TryParse(Environment.GetEnvironmentVariable("FILENQ_ORACLE_SEEDS"), NumberStyles.None, CultureInfo.InvariantCulture, out int configured) ? configured : 60;

		for (int seed = 1; seed <= seeds; seed++)
		{
			SshConfigGenerator generator = new(seed);
			string config = generator.Generate();

			await CompareAsync(oracle, $"generated, seed {seed}", config, generator.Files);
		}
	}

	private static async Task<SshGOracle> CreateOracleAsync()
	{
		try
		{
			return await SshGOracle.CreateAsync();
		}
		catch (IntegrationPrerequisiteMissingException ex) when (!ToolLocator.RequireIntegration)
		{
			Assert.Inconclusive(ex.Message);

			throw;
		}
	}

	private static IEnumerable<(string Description, string Config, Dictionary<string, string> Files)> HandWritten()
	{
		Dictionary<string, string> none = [];

		yield return ("first value wins, wildcard after", "Host web\n\tUser a\n\tPort 2200\nHost *\n\tUser b\n\tPort 22\n\tIdentityFile {DIR}/keys/k1\n", none);
		yield return ("global first", "User g\nPort 2000\nHost web\n\tUser h\n", none);
		yield return ("negation", "Host * !web\n\tUser all-but-web\nHost web\n\tUser web\n", none);
		yield return ("negation first", "Host !web *\n\tUser all-but-web\n", none);
		yield return ("only negations", "Host !web\n\tUser nobody\nHost web\n", none);
		yield return ("case matters in Host", "Host Web\n\tUser upper\nHost web\n\tUser lower\n", none);
		yield return ("question mark and star", "Host ?b app*\n\tUser pat\nHost cb app1 x\n", none);
		yield return ("identity files add up", "Host web\n\tIdentityFile {DIR}/keys/k1\n\tIdentityFile {DIR}/keys/k2\nHost *\n\tIdentityFile {DIR}/keys/k1\n\tIdentityFile {DIR}/keys/k3\n", none);
		yield return ("quoted values and equals signs", "Host=web\n\tUser = \"quoted user\"\n\tPort=2200\n\tIdentityFile \"{DIR}/keys/k 3\" # comment\n", none);
		yield return ("comments and odd case", "# top\nHOST web # trailing\n\thostname=Example.COM\n\tUSER x\n\n\t# inner\n\tPORT 2222\n", none);
		yield return ("hostname with the typed name", "Host Web\n\tHostName %h.lan\nHost other\n\tHostName h-%h\n", none);
		yield return ("match all", "Host web\n\tPort 1\nMatch all\n\tUser everyone\n\tPort 2\nHost late\n\tUser late\n", none);
		yield return ("proxy jump and none", "Host a\n\tProxyJump web\nHost b\n\tProxyJump none\nHost c\n\tProxyJump alice@web:2200,db\nHost web\nHost d\n\tProxyCommand ssh -W %h:%p web\nHost e\n\tProxyCommand none\n", none);
		yield return (
			"proxy command and proxy jump share one place",
			"Host a\n\tProxyCommand ssh a\n\tProxyJump web\nHost b\n\tProxyJump web\n\tProxyCommand ssh a\nHost c\n\tProxyCommand none\n\tProxyJump web\nHost d\n\tProxyJump none\n\tProxyCommand ssh a\n"
			+ "Host e\n\tProxyJump none\n\tProxyJump web\nHost f\n\tProxyCommand NONE\n\tProxyJump web\nHost g\n\tProxyJump NONE\n\tProxyJump web\nHost h\n\tProxyCommand none\n\tProxyCommand ssh b\nHost web\n",
			none);
		yield return ("preferred authentications", "Host a\n\tPreferredAuthentications password,publickey\nHost b\n\tPreferredAuthentications keyboard-interactive\n", none);

		yield return (
			"include at the top",
			"Include {DIR}/inc/one.conf\nUser after\nHost web\n\tPort 1\n",
			new Dictionary<string, string> { ["inc/one.conf"] = "Host web\n\tUser fromfile\n\tPort 9\nHost other\n\tUser o\n" });

		yield return (
			"include under a Host line",
			"Host web\n\tInclude {DIR}/inc/one.conf\n\tUser z\nHost other\n",
			new Dictionary<string, string> { ["inc/one.conf"] = "Host other\n\tUser y\nHost web\n\tPort 7\n" });

		yield return (
			"include with a wildcard",
			"Include {DIR}/inc/*.conf\nHost web\n",
			new Dictionary<string, string>
			{
				["inc/a.conf"] = "Host web\n\tPort 1\n",
				["inc/b.conf"] = "Host web\n\tPort 2\n\tUser b\n",
				["inc/.hidden.conf"] = "Host web\n\tUser hidden\n",
				["inc/c.txt"] = "Host web\n\tUser txt\n",
			});

		yield return (
			"include of a missing file and a nested include",
			"Include {DIR}/inc/missing.conf {DIR}/inc/outer.conf\nHost web\n\tUser main\n",
			new Dictionary<string, string>
			{
				["inc/outer.conf"] = "Include {DIR}/inc/inner.conf\nHost web\n\tPort 3\n",
				["inc/inner.conf"] = "Host web\n\tUser inner\nHost nested\n\tUser n\n",
			});

		yield return (
			"match all in an included file",
			"Include {DIR}/inc/m.conf\nHost web\n",
			new Dictionary<string, string> { ["inc/m.conf"] = "Match all\n\tUser everyone\nHost nobody\n" });
	}

	private static async Task CompareAsync(SshGOracle oracle, string description, string mainText, Dictionary<string, string> files)
	{
		using TempDirectory directory = new("filenq-sshcfg");
		string folder = directory.Path;

		foreach ((string relative, string text) in files)
		{
			string path = Path.Combine(folder, relative);

			_ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			await File.WriteAllTextAsync(path, text.Replace("{DIR}", folder, StringComparison.Ordinal));
		}

		string configPath = Path.Combine(folder, "config");

		await File.WriteAllTextAsync(configPath, mainText.Replace("{DIR}", folder, StringComparison.Ordinal));

		LocalImportFileSystem fileSystem = new();
		SshConfigParser parser = new(fileSystem, folder);
		SshConfigDocument document = parser.ReadFile(configPath)!;
		ImportScan scan = new OpenSshConfigImporter(fileSystem, folder, oracle.LocalUser).ScanFile(configPath);

		string[] literal = [.. SshConfigResolver.LiteralAliases(document)];
		string[] names = [.. literal, .. SshConfigGenerator.ExtraNames.Where(name => !literal.Contains(name))];

		SshGResult[] expected = await Task.WhenAll(names.Select(name => SshGOracle.RunAsync(configPath, name)));

		for (int index = 0; index < names.Length; index++)
		{
			string context = Describe(description, names[index], mainText, files);

			CompareName(context, names[index], document, scan, oracle, expected[index], literal.Contains(names[index]), folder);
		}
	}

	private static void CompareName(string context, string name, SshConfigDocument document, ImportScan scan, SshGOracle oracle, SshGResult expected, bool isLiteral, string folder)
	{
		ResolvedSshHost actual = SshConfigResolver.Resolve(document, name);

		if (expected.Error is not null)
		{
			// ssh refuses a name whose jump host is itself, before it prints anything: the reader must have the same jump host.
			Assert.IsNotNull(actual.First("proxyjump"), $"ssh found a loop of jump hosts that the reader does not have\n{context}");
			Assert.IsTrue(expected.Error.Contains(name, StringComparison.OrdinalIgnoreCase) && actual.First("proxyjump")!.Contains(name, StringComparison.OrdinalIgnoreCase), $"loop\n{context}");

			return;
		}

		Assert.AreEqual(expected.First("user"), actual.First("user") ?? oracle.LocalUser, $"user\n{context}");
		Assert.AreEqual(expected.First("port"), actual.First("port") ?? "22", $"port\n{context}");

		if (actual.IdentityFiles.Length > 0)
		{
			// ssh -G prints the paths as they stand in the file; the % sequences are filled in when a key is looked for.
			CollectionAssert.AreEqual(actual.IdentityFiles.ToArray(), expected.All("identityfile").ToArray(), $"identityfile\n{context}");
		}
		else
		{
			Assert.IsFalse(expected.All("identityfile").Any(path => path.StartsWith(folder, StringComparison.Ordinal)), $"identityfile (ssh has one where none applies)\n{context}");
		}

		Assert.AreEqual(Jump(expected.First("proxyjump")), Jump(actual.First("proxyjump")), $"proxyjump\n{context}");
		Assert.AreEqual(IsCommand(expected.First("proxycommand")), IsCommand(actual.First("proxycommand")), $"proxycommand\n{context}");

		if (actual.Has("preferredauthentications"))
			Assert.AreEqual(expected.First("preferredauthentications"), actual.First("preferredauthentications"), $"preferredauthentications\n{context}");

		ImportCandidate? candidate = scan.Candidates.FirstOrDefault(item => item.Name == name);
		bool addressIsUsable = HostAddress.TryNormalize(expected.First("hostname"), out string? address, out _);

		if (candidate is not null)
		{
			Assert.IsTrue(isLiteral && actual.NamedByHostLine, $"candidate for a name that is no host\n{context}");
			Assert.IsTrue(addressIsUsable, $"candidate although ssh's address is not usable: {expected.First("hostname")}\n{context}");
			Assert.AreEqual(address, candidate.Address, $"address\n{context}");
			Assert.AreEqual(int.Parse(expected.First("port")!, CultureInfo.InvariantCulture), candidate.Port ?? 22, $"candidate port\n{context}");
			Assert.AreEqual(expected.First("user"), candidate.UserName ?? oracle.LocalUser, $"candidate user\n{context}");
		}
		else if (isLiteral && actual.NamedByHostLine)
		{
			Assert.IsFalse(addressIsUsable, $"left out although ssh's address is usable: {expected.First("hostname")}\n{context}");
		}
	}

	/// <summary>A jump host as <c>ssh -G</c> prints it, or <see langword="null"/> when there is none (<c>none</c> is no jump).</summary>
	private static string? Jump(string? value)
		=> value is null || value.Equals("none", StringComparison.OrdinalIgnoreCase) ? null : value;

	private static bool IsCommand(string? value)
		=> value is not null && !value.Equals("none", StringComparison.OrdinalIgnoreCase);

	private static string Describe(string description, string name, string mainText, Dictionary<string, string> files)
	{
		StringBuilder text = new();
		_ = text.Append(CultureInfo.InvariantCulture, $"[{description}] name '{name}'\n--- config ---\n{mainText}");

		foreach ((string relative, string content) in files.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
			_ = text.Append(CultureInfo.InvariantCulture, $"--- {relative} ---\n{content}");

		return text.ToString();
	}
}
