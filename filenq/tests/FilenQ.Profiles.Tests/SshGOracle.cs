// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.TestSupport;

namespace FilenQ.Profiles.Tests;

/// <summary>What <c>ssh -G</c> printed for a name: every setting that applies to it, one list of values per keyword (in lower case).</summary>
internal sealed class SshGResult(Dictionary<string, List<string>> lines)
{
	/// <summary>What <c>ssh</c> said instead of printing the settings, when it refuses the name: a jump host that is the host itself ends in <c>jumphost loop via</c>.</summary>
	public string? Error { get; init; }

	public string? First(string keyword)
		=> lines.TryGetValue(keyword, out List<string>? values) && values.Count > 0 ? values[0] : null;

	public IReadOnlyList<string> All(string keyword)
		=> lines.TryGetValue(keyword, out List<string>? values) ? values : [];
}

/// <summary>
/// The OpenSSH client as the oracle for what a client configuration gives a name. <c>ssh -G -F file name</c> reads only the file given (the configuration of the system and of the account are
/// not read), makes no connection and writes nothing; it prints the settings that apply.
/// </summary>
internal sealed class SshGOracle
{
	private SshGOracle(string user)
	{
		LocalUser = user;
	}

	/// <summary>The account that <c>ssh</c> uses when no <c>User</c> applies: the account that runs the tests.</summary>
	public string LocalUser { get; }

	public static async Task<SshGOracle> CreateAsync()
	{
		using TempDirectory probe = new("filenq-sshg");
		string config = probe.Combine("config");
		await File.WriteAllTextAsync(config, "Host probe\n").ConfigureAwait(false);

		SshGResult result = await RunAsync(config, "probe").ConfigureAwait(false);

		return new SshGOracle(result.First("user") ?? throw new InvalidOperationException("ssh -G printed no user."));
	}

	public static async Task<SshGResult> RunAsync(string configPath, string name)
	{
		string output = await ManagedProcess.RunAsync(ToolLocator.Ssh, ["-G", "-F", configPath, "--", name], TimeSpan.FromSeconds(30), acceptedExitCodes: [0, 255]).ConfigureAwait(false);
		Dictionary<string, List<string>> lines = new(StringComparer.Ordinal);

		// A refusal exits with 255 and prints no settings. Only the loop of a jump host is expected; any other refusal means the file was not a configuration that ssh takes.
		if (!output.Contains("\nhostname ", StringComparison.Ordinal) && !output.StartsWith("hostname ", StringComparison.Ordinal))
		{
			return output.Contains("jumphost loop via", StringComparison.Ordinal)
				? new SshGResult(lines) { Error = output }
				: throw new InvalidOperationException($"ssh refused the configuration: {output}");
		}

		foreach (string line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
		{
			int space = line.IndexOf(' ', StringComparison.Ordinal);
			string keyword = space < 0 ? line : line[..space];
			string value = space < 0 ? string.Empty : line[(space + 1)..];

			if (!lines.TryGetValue(keyword, out List<string>? values))
				lines[keyword] = values = [];

			values.Add(value);
		}

		return new SshGResult(lines);
	}
}
