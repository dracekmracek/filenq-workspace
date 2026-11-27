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
	{
		get
		{
			EnsureFixturesSupportedOnThisOs();
			return FindExecutable("sshd", "FILENQ_TEST_SSHD", ["/usr/sbin/sshd", "/usr/local/sbin/sshd", "/opt/homebrew/sbin/sshd"]);
		}
	}

	public static string SshKeygen
	{
		get
		{
			EnsureFixturesSupportedOnThisOs();
			return FindExecutable("ssh-keygen", "FILENQ_TEST_SSH_KEYGEN", ["/usr/bin/ssh-keygen", "/usr/local/bin/ssh-keygen", "/opt/homebrew/bin/ssh-keygen"]);
		}
	}

	public static string SshAgent
	{
		get
		{
			EnsureFixturesSupportedOnThisOs();
			return FindExecutable("ssh-agent", "FILENQ_TEST_SSH_AGENT", ["/usr/bin/ssh-agent", "/usr/local/bin/ssh-agent", "/opt/homebrew/bin/ssh-agent"]);
		}
	}

	/// <summary>The OpenSSH client, which <c>ssh -G</c> makes the oracle for what a client configuration gives a host.</summary>
	public static string Ssh
	{
		get
		{
			EnsureFixturesSupportedOnThisOs();
			return FindExecutable("ssh", "FILENQ_TEST_SSH", ["/usr/bin/ssh", "/usr/local/bin/ssh", "/opt/homebrew/bin/ssh"]);
		}
	}

	/// <summary>The <c>openssl</c> program (LibreSSL on a Mac), which reads certificates independently of .NET and is the oracle for what the TLS tools report about one.</summary>
	public static string OpenSsl
	{
		get
		{
			EnsureFixturesSupportedOnThisOs();
			return FindExecutable("openssl", "FILENQ_TEST_OPENSSL", ["/usr/bin/openssl", "/usr/local/bin/openssl", "/opt/homebrew/bin/openssl"]);
		}
	}

	/// <summary>The <c>curl</c> program, a mature HTTP client that is the oracle for what an HTTP request shows and for how redirects are followed.</summary>
	public static string Curl
	{
		get
		{
			EnsureFixturesSupportedOnThisOs();
			return FindExecutable("curl", "FILENQ_TEST_CURL", ["/usr/bin/curl", "/usr/local/bin/curl", "/opt/homebrew/bin/curl"]);
		}
	}

	/// <summary>The <c>dig</c> program of BIND, a mature DNS client that is the oracle for how a message is read (Debian and Ubuntu package it as <c>dnsutils</c> or <c>bind9-dnsutils</c>).</summary>
	public static string Dig
	{
		get
		{
			EnsureFixturesSupportedOnThisOs();
			return FindExecutable("dig", "FILENQ_TEST_DIG", ["/usr/bin/dig", "/usr/local/bin/dig", "/opt/homebrew/bin/dig"]);
		}
	}

	/// <summary>A Python 3 that runs the standard-library oracle servers (an HTTP server, for instance). It needs no packages.</summary>
	public static string Python3
	{
		get
		{
			EnsureFixturesSupportedOnThisOs();
			return FindExecutable("python3", "FILENQ_TEST_PYTHON", ["/usr/bin/python3", "/usr/local/bin/python3", "/opt/homebrew/bin/python3"]);
		}
	}

	public static string SshAdd
	{
		get
		{
			EnsureFixturesSupportedOnThisOs();
			return FindExecutable("ssh-add", "FILENQ_TEST_SSH_ADD", ["/usr/bin/ssh-add", "/usr/local/bin/ssh-add", "/opt/homebrew/bin/ssh-add"]);
		}
	}

	/// <summary>Directory containing <c>initdb</c>, <c>pg_ctl</c> and <c>postgres</c>. Override with <c>FILENQ_TEST_PG_BIN</c>.</summary>
	public static string PostgreSqlBinDirectory
	{
		get
		{
			EnsureFixturesSupportedOnThisOs();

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

	/// <summary>
	/// The sshd and PostgreSQL fixtures were written for, and verified on, Linux and macOS only: they rely on an unprivileged
	/// Unix sshd, Unix file permissions and the Unix <c>initdb</c> layout. A Windows machine may well have an <c>sshd.exe</c> on
	/// its PATH, and half-working fixtures would produce confusing failures. Until the fixtures are ported and have actually
	/// been run on Windows (see docs/NEXT_TASK.md), they say so, so Windows runs show these tests as not executed rather than
	/// green or randomly red. With <c>FILENQ_REQUIRE_INTEGRATION</c> set that becomes a failure, as for any missing prerequisite.
	/// </summary>
	private static void EnsureFixturesSupportedOnThisOs()
	{
		if (OperatingSystem.IsWindows())
			throw new IntegrationPrerequisiteMissingException("The sshd and PostgreSQL test fixtures have not been ported to Windows yet, so this integration test was not executed.");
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
