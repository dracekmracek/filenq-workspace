// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;

namespace FilenQ.TestSupport;

/// <summary>How a throwaway FTP server talks.</summary>
public enum FtpServerMode
{
	/// <summary>No encryption.</summary>
	Plain,

	/// <summary>Plain connection that is upgraded with <c>AUTH TLS</c> (FTPES).</summary>
	Explicit,

	/// <summary>The TLS handshake comes first, on its own port (FTPS).</summary>
	Implicit,
}

/// <summary>What a throwaway FTP server is asked to be.</summary>
public sealed record FtpServerOptions
{
	public FtpServerMode Mode { get; init; } = FtpServerMode.Explicit;

	/// <summary>Refuses <c>USER</c> and <c>PASS</c> until the control connection is encrypted.</summary>
	public bool RequireTlsControl { get; init; }

	/// <summary>Refuses to open a data connection that is not encrypted (<c>PROT P</c>).</summary>
	public bool RequireTlsData { get; init; }

	/// <summary>Commands that the server does not know, for example <c>MLSD</c>, <c>MLST</c> or <c>MFMT</c>; they also leave the answer to <c>FEAT</c>.</summary>
	public IReadOnlyList<string> DisabledCommands { get; init; } = [];

	/// <summary>Answers a rename onto a path that exists with a refusal, like the servers that do not replace a file by renaming over it.</summary>
	public bool RenameRefusesExisting { get; init; }

	/// <summary>Names (of single entries, not paths) that no listing shows though the entries are there and can be asked for: a server that keeps some of its content out of its listings.</summary>
	public IReadOnlyList<string> HiddenFromListings { get; init; } = [];

	/// <summary>The address that the server announces in its reply to <c>PASV</c> instead of its own.</summary>
	public string? MasqueradeAddress { get; init; }

	/// <summary>Limits the speed of every data connection to this many bytes per second (plain mode only; 0: no limit), so that a transfer lasts long enough for a test to cancel it.</summary>
	public int BytesPerSecond { get; init; }

	/// <summary>The permissions of the account, in the letters of pyftpdlib (<c>elradfmwMT</c> is everything).</summary>
	public string Permissions { get; init; } = "elradfmwMT";

	/// <summary>The DNS names of the server certificate. The certificate never has an address, so a client that dials <c>127.0.0.1</c> must name the server to verify it.</summary>
	public IReadOnlyList<string> CertificateNames { get; init; } = ["ftp.test.local"];
}

/// <summary>
/// A throwaway FTP or FTPS server on the loopback address (pyftpdlib, driven by <c>Oracles/ftp_oracle.py</c>), with a private certificate authority, one account, a
/// root directory of its own and a log of every command it received. pyftpdlib is a separate implementation of the protocol, so what a client does against it is evidence about the
/// client. Everything is generated per run and removed afterwards.
/// </summary>
/// <remarks>
/// Needs Python 3 with <c>pyftpdlib</c> and <c>pyOpenSSL</c>: found in <c>FILENQ_TEST_FTP_PYTHON</c>, in <c>.tools/ftp-venv</c> of the repository, or as <c>python3</c> on the path. A missing prerequisite
/// is an <see cref="IntegrationPrerequisiteMissingException"/> (inconclusive, or a failure when <see cref="ToolLocator.RequireIntegration"/> is set).
/// </remarks>
public sealed class FtpServerFixture : IAsyncDisposable
{
	public const string UserName = "tester";

	private const string ScriptResource = "ftp_oracle.py";

	private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(30);

	private static string? s_checkedPython;

	private readonly ManagedProcess _process;
	private readonly TempDirectory _directory;
	private readonly string _logPath;

	private FtpServerFixture(ManagedProcess process, TempDirectory directory, TestPki? pki, int port, string password, string root, string logPath, FtpServerOptions options)
	{
		_process = process;
		_directory = directory;
		_logPath = logPath;
		Pki = pki;
		Port = port;
		Password = password;
		RootDirectory = root;
		Options = options;
	}

	public const string Host = "127.0.0.1";

	public int Port { get; }

	public string Password { get; }

	/// <summary>The directory that the server serves; tests put files there and look at what the client did.</summary>
	public string RootDirectory { get; }

	public FtpServerOptions Options { get; }

	/// <summary>The certificate authority and the server certificate, or <see langword="null"/> for a server without TLS.</summary>
	public TestPki? Pki { get; }

	/// <summary>The name that the server certificate carries (the first one).</summary>
	public string CertificateName
		=> Options.CertificateNames[0];

	public bool HasExited
		=> _process.HasExited;

	public static async Task<FtpServerFixture> StartAsync(FtpServerOptions? options = null)
	{
		options ??= new FtpServerOptions();

		// Written for Linux and macOS and run there only; a half-working fixture on Windows would give confusing failures (see ToolLocator).
		if (OperatingSystem.IsWindows())
			throw new IntegrationPrerequisiteMissingException("The FTP test server fixture has not been run on Windows yet, so this integration test was not executed.");

		string python = await FindPythonAsync().ConfigureAwait(false);
		TempDirectory directory = new("filenq-ftp");

		try
		{
			string root = directory.Combine("root");
			Directory.CreateDirectory(root);

			string script = directory.Combine(ScriptResource);
			await File.WriteAllTextAsync(script, ReadScript()).ConfigureAwait(false);

			string logPath = directory.Combine("commands.log");
			await File.WriteAllTextAsync(logPath, string.Empty).ConfigureAwait(false);

			string password = RandomNumberGenerator.GetString("abcdefghijklmnopqrstuvwxyz0123456789", 24);
			List<string> arguments = [script, "--root", root, "--mode", options.Mode.ToString().ToLowerInvariant(), "--user", UserName, "--perm", options.Permissions, "--log", logPath];

			TestPki? pki = null;

			if (options.Mode is not FtpServerMode.Plain)
			{
				pki = TestPki.Create("FilenQ FTP test authority", [.. options.CertificateNames]);

				string certificate = directory.Combine("server.pem");
				string key = directory.Combine("server.key");

				await File.WriteAllTextAsync(certificate, pki.ServerCertificatePem).ConfigureAwait(false);
				await File.WriteAllTextAsync(key, pki.ServerPrivateKeyPem).ConfigureAwait(false);

				if (!OperatingSystem.IsWindows())
					File.SetUnixFileMode(key, UnixFileMode.UserRead | UnixFileMode.UserWrite);

				arguments.AddRange(["--cert", certificate, "--key", key]);
			}

			if (options.RequireTlsControl)
				arguments.Add("--require-tls-control");

			if (options.RequireTlsData)
				arguments.Add("--require-tls-data");

			if (options.DisabledCommands.Count > 0)
				arguments.AddRange(["--disable", string.Join(',', options.DisabledCommands)]);

			if (options.MasqueradeAddress is not null)
				arguments.AddRange(["--masquerade-address", options.MasqueradeAddress]);

			if (options.RenameRefusesExisting)
				arguments.Add("--rnto-refuses-existing");

			if (options.HiddenFromListings.Count > 0)
				arguments.AddRange(["--hide-from-listing", string.Join(',', options.HiddenFromListings)]);

			if (options.BytesPerSecond > 0)
			{
				if (options.Mode is not FtpServerMode.Plain)
					throw new ArgumentException("The speed limit of the test server works without encryption only.", nameof(options));

				arguments.AddRange(["--bytes-per-second", options.BytesPerSecond.ToString(CultureInfo.InvariantCulture)]);
			}

			ManagedProcess process = ManagedProcess.Start(python, arguments, environment: new Dictionary<string, string> { ["FILENQ_FTP_PASSWORD"] = password });

			try
			{
				int port = await WaitForReadyAsync(process).ConfigureAwait(false);

				return new FtpServerFixture(process, directory, pki, port, password, root, logPath, options);
			}
			catch
			{
				await process.DisposeAsync().ConfigureAwait(false);
				pki?.Dispose();
				throw;
			}
		}
		catch
		{
			directory.Dispose();
			throw;
		}
	}

	/// <summary>Every line that the server logged so far: <c>CMD &lt;command&gt; [argument]</c> for a command line it received (the password of <c>PASS</c> is <c>***</c>), <c>DATA secure=&lt;0|1&gt;</c> for a data connection.</summary>
	public IReadOnlyList<string> ReadLog()
	{
		using FileStream stream = new(_logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
		using StreamReader reader = new(stream);

		List<string> lines = [];

		while (reader.ReadLine() is { } line)
			lines.Add(line);

		return lines;
	}

	/// <summary>The commands that the server received, without the data connection lines.</summary>
	public IReadOnlyList<string> ReadCommands()
		=> [.. ReadLog().Where(static line => line.StartsWith("CMD ", StringComparison.Ordinal)).Select(static line => line[4..])];

	/// <summary>Kills the server the way a crash would end it: the connections are cut without a farewell.</summary>
	public void KillServer()
		=> _process.Kill();

	public async ValueTask DisposeAsync()
	{
		await _process.DisposeAsync().ConfigureAwait(false);
		Pki?.Dispose();
		_directory.Dispose();
	}

	private static async Task<int> WaitForReadyAsync(ManagedProcess process)
	{
		bool ready = await TestWait.UntilAsync(() => process.HasExited || process.Output.Contains("READY ", StringComparison.Ordinal), StartTimeout).ConfigureAwait(false);

		if (process.HasExited || !ready)
			throw new InvalidOperationException($"The FTP test server did not start. Output:{Environment.NewLine}{process.Output}");

		foreach (string line in process.Output.Split('\n'))
		{
			string trimmed = line.Trim();

			if (trimmed.StartsWith("READY ", StringComparison.Ordinal) && int.TryParse(trimmed.AsSpan(6), NumberStyles.None, CultureInfo.InvariantCulture, out int port))
				return port;
		}

		throw new InvalidOperationException($"The FTP test server did not say which port it listens on. Output:{Environment.NewLine}{process.Output}");
	}

	private static string ReadScript()
	{
		using Stream stream = typeof(FtpServerFixture).Assembly.GetManifestResourceStream(ScriptResource)
			?? throw new InvalidOperationException($"The resource {ScriptResource} is not part of {Assembly.GetExecutingAssembly().GetName().Name}.");
		using StreamReader reader = new(stream);

		return reader.ReadToEnd();
	}

	/// <summary>Finds a Python that has pyftpdlib and pyOpenSSL, and remembers it for the run.</summary>
	private static async Task<string> FindPythonAsync()
	{
		if (s_checkedPython is { } known)
			return known;

		List<string> candidates = [];

		if (Environment.GetEnvironmentVariable("FILENQ_TEST_FTP_PYTHON") is { Length: > 0 } configured)
		{
			if (!File.Exists(configured))
				throw new IntegrationPrerequisiteMissingException($"FILENQ_TEST_FTP_PYTHON='{configured}' does not exist.");

			candidates.Add(configured);
		}
		else
		{
			if (FindRepositoryRoot() is { } root)
				candidates.Add(Path.Combine(root, ".tools", "ftp-venv", OperatingSystem.IsWindows() ? "Scripts" : "bin", OperatingSystem.IsWindows() ? "python.exe" : "python"));

			foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
				candidates.Add(Path.Combine(directory, OperatingSystem.IsWindows() ? "python.exe" : "python3"));
		}

		foreach (string candidate in candidates)
		{
			if (!File.Exists(candidate))
				continue;

			if (await HasModulesAsync(candidate).ConfigureAwait(false))
			{
				s_checkedPython = candidate;

				return candidate;
			}
		}

		throw new IntegrationPrerequisiteMissingException(
			"No Python with pyftpdlib and pyOpenSSL was found for the FTP test server. Install them in .tools/ftp-venv (python3 -m venv .tools/ftp-venv; .tools/ftp-venv/bin/pip install pyftpdlib pyOpenSSL) or set FILENQ_TEST_FTP_PYTHON.");
	}

	private static async Task<bool> HasModulesAsync(string python)
	{
		try
		{
			// Short and bounded: a candidate that hangs or fails is simply not the one.
			await ManagedProcess.RunAsync(python, ["-c", "import pyftpdlib, OpenSSL"], TimeSpan.FromSeconds(30)).ConfigureAwait(false);

			return true;
		}
		catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
		{
			return false;
		}
	}

	private static string? FindRepositoryRoot()
	{
		for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
		{
			if (Directory.Exists(Path.Combine(directory.FullName, ".tools")) && Directory.Exists(Path.Combine(directory.FullName, "filenq")))
				return directory.FullName;
		}

		return null;
	}
}
