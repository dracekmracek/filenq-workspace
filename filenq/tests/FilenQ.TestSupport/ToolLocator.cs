// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.TestSupport;

/// <summary>Finds the external tools the integration tests drive. Override locations with environment variables.</summary>
public static class ToolLocator
{
	/// <summary>
	/// When <c>FILENQ_REQUIRE_INTEGRATION</c> is <c>1</c> or <c>true</c> (set by CI), missing prerequisites fail the run
	/// instead of marking tests inconclusive.
	/// </summary>
	public static bool RequireIntegration
		=> Environment.GetEnvironmentVariable("FILENQ_REQUIRE_INTEGRATION") is "1" or "true";

	public static string Sshd
		=> FindExecutable("sshd", "FILENQ_TEST_SSHD", ["/usr/sbin/sshd", "/usr/local/sbin/sshd", "/opt/homebrew/sbin/sshd"]);

	public static string SshKeygen
		=> FindExecutable("ssh-keygen", "FILENQ_TEST_SSH_KEYGEN", ["/usr/bin/ssh-keygen", "/usr/local/bin/ssh-keygen", "/opt/homebrew/bin/ssh-keygen"]);

	/// <summary>Directory containing <c>initdb</c>, <c>pg_ctl</c> and <c>postgres</c>. Override with <c>FILENQ_TEST_PG_BIN</c>.</summary>
	public static string PostgreSqlBinDirectory
	{
		get
		{
			string? configured = Environment.GetEnvironmentVariable("FILENQ_TEST_PG_BIN");
			if (!string.IsNullOrWhiteSpace(configured))
			{
				return File.Exists(Path.Combine(configured, ExecutableName("initdb")))
					? configured
					: throw new IntegrationPrerequisiteMissingException($"FILENQ_TEST_PG_BIN='{configured}' does not contain initdb.");
			}

			List<string> candidates =
			[
				"/opt/homebrew/opt/postgresql@17/bin",
				"/opt/homebrew/opt/postgresql@16/bin",
				"/usr/local/opt/postgresql@17/bin",
				"/usr/local/opt/postgresql@16/bin",
			];

			// Debian/Ubuntu keep one directory per major version, e.g. /usr/lib/postgresql/16/bin.
			string debianRoot = "/usr/lib/postgresql";
			if (Directory.Exists(debianRoot))
			{
				candidates.AddRange(Directory.EnumerateDirectories(debianRoot)
					.OrderByDescending(static d => d, StringComparer.Ordinal)
					.Select(static d => Path.Combine(d, "bin")));
			}

			foreach (string candidate in candidates)
			{
				if (File.Exists(Path.Combine(candidate, ExecutableName("initdb"))))
					return candidate;
			}

			throw new IntegrationPrerequisiteMissingException(
				"PostgreSQL server binaries (initdb, pg_ctl, postgres) were not found. Install PostgreSQL or set FILENQ_TEST_PG_BIN.");
		}
	}

	private static string FindExecutable(string name, string environmentVariable, string[] candidates)
	{
		string? configured = Environment.GetEnvironmentVariable(environmentVariable);
		if (!string.IsNullOrWhiteSpace(configured))
		{
			return File.Exists(configured)
				? configured
				: throw new IntegrationPrerequisiteMissingException($"{environmentVariable}='{configured}' does not exist.");
		}

		foreach (string candidate in candidates)
		{
			if (File.Exists(candidate))
				return candidate;
		}

		foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
		{
			string path = Path.Combine(directory, ExecutableName(name));
			if (File.Exists(path))
				return path;
		}

		throw new IntegrationPrerequisiteMissingException($"'{name}' was not found. Install it or set {environmentVariable}.");
	}

	private static string ExecutableName(string name)
		=> OperatingSystem.IsWindows() ? name + ".exe" : name;
}
