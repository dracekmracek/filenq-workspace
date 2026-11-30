// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Security.Cryptography;
using System.Text;
using FilenQ.Connections.HostKeys;

namespace FilenQ.TestSupport;

public sealed class SshdFixtureOptions
{
	/// <summary>Loopback ports the server permits forwarding to (<c>PermitOpen 127.0.0.1:port</c>). Everything else is refused.</summary>
	public IReadOnlyList<int> PermitOpenPorts { get; init; } = [];

	/// <summary>
	/// Also permits forwarding to the server's own port, whatever port it gets (it is chosen when the server starts): a chain of any length of jump hosts can then be
	/// built from one server, each hop reaching the server again through the one before.
	/// </summary>
	public bool PermitOpenItself { get; init; }

	/// <summary>Type of the server's only host key. Servers in FIPS mode and older servers often have no ed25519 host key at all.</summary>
	public SshKeyType HostKeyType { get; init; } = SshKeyType.Ed25519;

	/// <summary>
	/// Also generate and authorize an RSA and an ECDSA client key. Off by default: generating an RSA key takes noticeably
	/// longer than ed25519 and nearly every test starts its own server.
	/// </summary>
	public bool GenerateRsaAndEcdsaClientKeys { get; init; }

	/// <summary>
	/// Serves the SFTP subsystem (<c>internal-sftp</c>, built into sshd). The server runs as the current user without a chroot, so
	/// it sees the whole file system as that user; tests must confine themselves to a <see cref="TempDirectory"/>.
	/// </summary>
	public bool EnableSftp { get; init; }

	/// <summary>
	/// The folder that the SFTP subsystem starts in (<c>internal-sftp -d</c>): an absolute path without blanks. <see langword="null"/> keeps the home folder of the account that runs
	/// the server, which no test may write in; a test that works with the start folder of a session sets this to a <see cref="TempDirectory"/>.
	/// </summary>
	public string? SftpStartDirectory { get; init; }

	/// <summary>
	/// A script that the server runs, with a pseudo-terminal, for every shell request (<c>PermitTTY yes</c> and <c>ForceCommand /bin/sh script</c>): an absolute path without blanks.
	/// A terminal test never starts the login shell of the developer, with their startup files and history; the terminal talks to this script, and what it does is the test's
	/// business. <see langword="null"/> keeps <c>PermitTTY no</c>, a server that has no terminal for anyone. The force command also takes over the SFTP subsystem, so it cannot be
	/// combined with <see cref="EnableSftp"/>.
	/// </summary>
	public string? TerminalScript { get; init; }

	/// <summary>
	/// A second <c>authorized_keys</c> file that the server reads next to its own: an absolute path without blanks. It is where a test lets a key be installed on the server with the
	/// library. The server reads the files at every authentication, so a key that gets into this one works from the next connection on, and a file that is not there yet is no error.
	/// </summary>
	public string? ExtraAuthorizedKeysFile { get; init; }

	/// <summary>
	/// Replaces the server's default algorithm lists (<c>sshd_config</c> syntax, comma separated), to make a server that speaks only old
	/// algorithms, like an appliance or an aging switch. <see langword="null"/> keeps the server default. A server whose build or crypto
	/// policy lacks one of the algorithms cannot start; that is reported as a missing prerequisite, not as a test failure.
	/// </summary>
	public string? KexAlgorithms { get; init; }

	/// <inheritdoc cref="KexAlgorithms"/>
	public string? Ciphers { get; init; }

	/// <inheritdoc cref="KexAlgorithms"/>
	public string? Macs { get; init; }

	/// <summary>Signature algorithms the server may use with its host key, for example <c>ssh-rsa</c> (SHA-1) with an RSA host key. See <see cref="KexAlgorithms"/>.</summary>
	public string? HostKeyAlgorithms { get; init; }

	/// <summary>Signature algorithms the server accepts for user authentication, for example <c>ssh-rsa</c> only. See <see cref="KexAlgorithms"/>.</summary>
	public string? PubkeyAcceptedAlgorithms { get; init; }

	internal bool RestrictsAlgorithms
		=> KexAlgorithms is not null || Ciphers is not null || Macs is not null || HostKeyAlgorithms is not null || PubkeyAcceptedAlgorithms is not null;
}

/// <summary>
/// A real OpenSSH server running unprivileged on a loopback port with freshly generated, throwaway keys.
/// It authenticates only the current OS user, by public key only, and allows only local forwarding to
/// explicitly permitted loopback destinations. Used instead of mocks so host key negotiation, authentication
/// and channel forwarding are exercised against the actual protocol implementation.
/// </summary>
public sealed class SshdFixture : IAsyncDisposable
{
	private readonly TempDirectory _directory;
	private ManagedProcess _process;

	private SshdFixture(TempDirectory directory, ManagedProcess process)
	{
		_directory = directory;
		_process = process;
	}

	public int Port { get; private init; }

	public string UserName { get; } = Environment.UserName;

	/// <summary>Unencrypted ed25519 client key accepted by the server.</summary>
	public string AuthorizedClientKeyPath { get; private init; } = string.Empty;

	/// <summary>Unencrypted RSA client key accepted by the server. Empty unless <see cref="SshdFixtureOptions.GenerateRsaAndEcdsaClientKeys"/> was set.</summary>
	public string AuthorizedRsaClientKeyPath { get; private init; } = string.Empty;

	/// <summary>Unencrypted ECDSA (nistp256) client key accepted by the server. Empty unless <see cref="SshdFixtureOptions.GenerateRsaAndEcdsaClientKeys"/> was set.</summary>
	public string AuthorizedEcdsaClientKeyPath { get; private init; } = string.Empty;

	/// <summary>Accepted by the server, but encrypted with <see cref="Passphrase"/>.</summary>
	public string PassphraseProtectedClientKeyPath { get; private init; } = string.Empty;

	public string Passphrase { get; private init; } = string.Empty;

	/// <summary>Valid key that the server does not know. Authentication with it must fail.</summary>
	public string UnauthorizedClientKeyPath { get; private init; } = string.Empty;

	/// <summary>The type of the server's host key.</summary>
	public SshKeyType HostKeyType { get; private init; }

	/// <summary>The server's host key, read from the file generated for it.</summary>
	public HostPublicKey HostKey { get; private init; } = null!;

	/// <summary>Fingerprint of the host key as printed by <c>ssh-keygen -lf</c>, an independent implementation.</summary>
	public string HostKeyFingerprintFromSshKeygen { get; private init; } = string.Empty;

	public string Log
		=> _process.Output;

	public bool IsRunning
		=> !_process.HasExited;

	public static async Task<SshdFixture> StartAsync(SshdFixtureOptions? options = null)
	{
		options ??= new SshdFixtureOptions();

		// First, so that a Windows run shows the tests as not executed: the checks of the options below are about paths that only a Unix sshd takes, and fail on a Windows path.
		ToolLocator.EnsureFixturesSupportedOnThisOs();

		// Both go into a line of sshd_config, where a blank ends the word and a percent sign starts a token.
		ThrowIfNotUsableInConfig(options.SftpStartDirectory, nameof(options.SftpStartDirectory));
		ThrowIfNotUsableInConfig(options.ExtraAuthorizedKeysFile, nameof(options.ExtraAuthorizedKeysFile));
		ThrowIfNotUsableInConfig(options.TerminalScript, nameof(options.TerminalScript));

		if (options is { TerminalScript: not null, EnableSftp: true })
			throw new ArgumentException("A forced terminal script takes over the SFTP subsystem too; a server serves one or the other.", nameof(options));

		string sshd = ToolLocator.Sshd;
		string sshKeygen = ToolLocator.SshKeygen;

		TempDirectory directory = new("filenq-sshd");
		try
		{
			string hostKeyPath = directory.Combine("host_key");
			string authorizedKeyPath = directory.Combine("client_authorized");
			string protectedKeyPath = directory.Combine("client_protected");
			string unauthorizedKeyPath = directory.Combine("client_unauthorized");
			string passphrase = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

			await GenerateKeyAsync(sshKeygen, hostKeyPath, string.Empty, "filenq-test-host", options.HostKeyType).ConfigureAwait(false);
			await GenerateKeyAsync(sshKeygen, authorizedKeyPath, string.Empty, "filenq-test-client", SshKeyType.Ed25519).ConfigureAwait(false);
			await GenerateKeyAsync(sshKeygen, protectedKeyPath, passphrase, "filenq-test-client-protected", SshKeyType.Ed25519).ConfigureAwait(false);
			await GenerateKeyAsync(sshKeygen, unauthorizedKeyPath, string.Empty, "filenq-test-unauthorized", SshKeyType.Ed25519).ConfigureAwait(false);

			string authorizedKeysText =
				await File.ReadAllTextAsync(authorizedKeyPath + ".pub").ConfigureAwait(false) +
				await File.ReadAllTextAsync(protectedKeyPath + ".pub").ConfigureAwait(false);

			string rsaKeyPath = string.Empty;
			string ecdsaKeyPath = string.Empty;
			if (options.GenerateRsaAndEcdsaClientKeys)
			{
				rsaKeyPath = directory.Combine("client_rsa");
				ecdsaKeyPath = directory.Combine("client_ecdsa");
				await GenerateKeyAsync(sshKeygen, rsaKeyPath, string.Empty, "filenq-test-client-rsa", SshKeyType.Rsa).ConfigureAwait(false);
				await GenerateKeyAsync(sshKeygen, ecdsaKeyPath, string.Empty, "filenq-test-client-ecdsa", SshKeyType.Ecdsa).ConfigureAwait(false);
				authorizedKeysText +=
					await File.ReadAllTextAsync(rsaKeyPath + ".pub").ConfigureAwait(false) +
					await File.ReadAllTextAsync(ecdsaKeyPath + ".pub").ConfigureAwait(false);
			}

			string authorizedKeys = directory.Combine("authorized_keys");
			await File.WriteAllTextAsync(authorizedKeys, authorizedKeysText).ConfigureAwait(false);

			HostPublicKey hostKey = HostPublicKey.ParseOpenSshPublicKey(await File.ReadAllTextAsync(hostKeyPath + ".pub").ConfigureAwait(false));

			string keygenOutput = await ManagedProcess.RunAsync(sshKeygen, ["-l", "-E", "sha256", "-f", hostKeyPath + ".pub"], TimeSpan.FromSeconds(20)).ConfigureAwait(false);
			string fingerprintFromKeygen = keygenOutput.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1];

			// A listening port can be taken between reservation and bind; retry with a fresh port.
			for (int attempt = 1; ; attempt++)
			{
				int port = TestPorts.GetFreeTcpPort();
				string configPath = directory.Combine("sshd_config");
				string config = BuildConfig(directory, port, hostKeyPath, authorizedKeys, options);

				// OpenSSH 9.8+ throttles sources that connect without authenticating, which is exactly what the refusal
				// tests do on purpose. Older servers reject the unknown keyword, so only keep it when the config validates.
				string withRelaxedThrottling = config + "PerSourcePenalties no" + Environment.NewLine;
				await File.WriteAllTextAsync(configPath, withRelaxedThrottling).ConfigureAwait(false);
				try
				{
					await ManagedProcess.RunAsync(sshd, ["-t", "-f", configPath], TimeSpan.FromSeconds(20)).ConfigureAwait(false);
				}
				catch (InvalidOperationException)
				{
					await File.WriteAllTextAsync(configPath, config).ConfigureAwait(false);

					try
					{
						await ManagedProcess.RunAsync(sshd, ["-t", "-f", configPath], TimeSpan.FromSeconds(20)).ConfigureAwait(false);
					}
					catch (InvalidOperationException ex) when (options.RestrictsAlgorithms)
					{
						// Newer OpenSSH builds and distribution crypto policies remove old algorithms; the test cannot be run here.
						throw new IntegrationPrerequisiteMissingException(
							"This sshd rejects the configured algorithm lists, so it cannot play a legacy server: " + ex.Message);
					}
				}

				ManagedProcess process = ManagedProcess.Start(sshd, ["-D", "-e", "-f", configPath]);
				try
				{
					await TestPorts.WaitForListenerAsync(new IPEndPoint(IPAddress.Loopback, port), TimeSpan.FromSeconds(15), () => process.HasExited).ConfigureAwait(false);
				}
				catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
				{
					string output = process.Output;
					await process.DisposeAsync().ConfigureAwait(false);

					if (attempt < 5 && output.Contains("Address already in use", StringComparison.OrdinalIgnoreCase))
						continue;

					throw new InvalidOperationException($"sshd did not start. Output:{Environment.NewLine}{output}", ex);
				}

				return new SshdFixture(directory, process)
				{
					Port = port,
					AuthorizedClientKeyPath = authorizedKeyPath,
					AuthorizedRsaClientKeyPath = rsaKeyPath,
					AuthorizedEcdsaClientKeyPath = ecdsaKeyPath,
					PassphraseProtectedClientKeyPath = protectedKeyPath,
					Passphrase = passphrase,
					UnauthorizedClientKeyPath = unauthorizedKeyPath,
					HostKeyType = options.HostKeyType,
					HostKey = hostKey,
					HostKeyFingerprintFromSshKeygen = fingerprintFromKeygen,
				};
			}
		}
		catch
		{
			directory.Dispose();
			throw;
		}
	}

	/// <summary>
	/// Makes the server accept one more public key, given as a line of an <c>authorized_keys</c> file. The server reads the file at every authentication, so the key
	/// works from the next connection on. For keys that the test makes itself, such as the ones that the key generator under test writes.
	/// </summary>
	public Task AuthorizeAsync(string publicKeyLine)
		=> File.AppendAllTextAsync(_directory.Combine("authorized_keys"), publicKeyLine.TrimEnd('\r', '\n') + "\n");

	/// <summary>
	/// Waits until the server log contains <paramref name="text"/>. Server output is captured asynchronously, so tests
	/// wait for positive evidence that a connection ended before asserting that something never happened.
	/// </summary>
	public Task<bool> WaitForLogAsync(string text, TimeSpan timeout)
		=> WaitForLogAsync(log => log.Contains(text, StringComparison.Ordinal), timeout);

	/// <summary>Waits until the server log satisfies <paramref name="condition"/>, for what the servers of different systems word in different ways.</summary>
	public async Task<bool> WaitForLogAsync(Func<string, bool> condition, TimeSpan timeout)
	{
		using CancellationTokenSource cts = new(timeout);
		try
		{
			while (!condition(Log))
				await Task.Delay(25, cts.Token).ConfigureAwait(false);

			return true;
		}
		catch (OperationCanceledException)
		{
			return false;
		}
	}

	private static readonly string[] LsofPaths = ["/usr/sbin/lsof", "/usr/bin/lsof"];

	private bool _frozen;

	/// <summary>Stops the server abruptly, as if the machine or network disappeared.</summary>
	public Task KillServerAsync()
	{
		_process.Kill();
		return _process.WaitForExitAsync(TimeSpan.FromSeconds(10));
	}

	/// <summary>
	/// Freezes the processes that serve the open connections (SIGSTOP): the sockets stay open and nothing is ever answered, as on a network that
	/// silently drops packets. <see cref="ResumeServerAsync"/> lets them go on. Linux and macOS only, like the fixture itself.
	/// </summary>
	/// <remarks>
	/// The listening process itself is deliberately left running. It is a direct child of the test host, and the first version of this method stopped it as
	/// well: the test host then stayed at 100 % CPU in the .NET runtime's child-process bookkeeping on macOS (sampled: a loop of waitid and wait4), and because
	/// that bookkeeping holds the lock every new process start needs, the test could not even start the process that resumes the server. Stopping only the
	/// grandchildren, which the test host does not wait for, avoids it.
	/// </remarks>
	public Task FreezeServerAsync()
	{
		_frozen = true;

		return SignalConnectionProcessesAsync("-STOP", mustFindOne: true);
	}

	/// <summary>Lets the connections that <see cref="FreezeServerAsync"/> froze go on (SIGCONT). Nothing to resume is fine: a test calls this from a <c>finally</c>.</summary>
	public Task ResumeServerAsync()
		=> SignalConnectionProcessesAsync("-CONT", mustFindOne: false);

	public async ValueTask DisposeAsync()
	{
		if (_frozen)
		{
			// A frozen process would not die of the polite signal.
			try
			{
				await ResumeServerAsync().ConfigureAwait(false);
			}
			catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
			{
				// The server may be gone already.
			}
		}

		await _process.DisposeAsync().ConfigureAwait(false);
		_directory.Dispose();
	}

	private async Task SignalConnectionProcessesAsync(string signal, bool mustFindOne)
	{
		List<string> descendants = await GetConnectionProcessIdsAsync().ConfigureAwait(false);

		if (descendants.Count == 0)
		{
			if (mustFindOne)
				throw new InvalidOperationException("The server has no connection to freeze.");

			return;
		}

		// A process that ended in the meantime makes kill fail, which a resume does not mind.
		await ManagedProcess.RunAsync("/bin/kill", [signal, .. descendants], TimeSpan.FromSeconds(10), acceptedExitCodes: mustFindOne ? null : [0, 1]).ConfigureAwait(false);
	}

	/// <summary>
	/// How many processes serve connections at the moment: zero when no client is connected. One connection takes several (OpenSSH splits it into a
	/// privileged and an unprivileged part), so the number is for telling "none" from "some".
	/// </summary>
	public async Task<int> CountConnectionsAsync()
		=> (await GetConnectionProcessIdsAsync().ConfigureAwait(false)).Count;

	/// <summary>Every descendant of the listening process, but not the listening process itself: the processes that serve the open connections.</summary>
	private async Task<List<string>> GetConnectionProcessIdsAsync()
	{
		List<string> parents = [_process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)];
		List<string> descendants = [];

		for (int next = 0; next < parents.Count; next++)
		{
			// pgrep exits with 1 when nothing matches, which is not an error here.
			string output = await ManagedProcess.RunAsync("/usr/bin/pgrep", ["-P", parents[next]], TimeSpan.FromSeconds(10), acceptedExitCodes: [0, 1]).ConfigureAwait(false);
			string[] children = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

			parents.AddRange(children);
			descendants.AddRange(children);
		}

		return descendants;
	}

	/// <summary>
	/// The names of the files that the processes serving the open connections have open (what the SFTP server has open on behalf of a client), as
	/// <c>lsof</c> reports them. <see langword="null"/> when that cannot be looked at: <c>lsof</c> is not installed, or it cannot see one of the processes. The second
	/// happens on Linux, where the process that serves SFTP in OpenSSH 9.6 (Ubuntu 24.04) cannot be read by the user it runs as, and <c>lsof</c> then leaves it out
	/// without a word; a test that asserts that nothing is open would pass without having looked. <c>lsof</c> is started with <c>sudo</c> then, when the environment
	/// variable <c>FILENQ_TEST_LSOF_SUDO</c> is <c>1</c> (the CI job sets it; a person's machine is not asked for a password).
	/// </summary>
	public async Task<IReadOnlyList<string>?> GetOpenFilesOfConnectionsAsync()
	{
		string? lsof = LsofPaths.FirstOrDefault(File.Exists);

		if (lsof is null)
			return null;

		List<string> processes = await GetConnectionProcessIdsAsync().ConfigureAwait(false);

		if (processes.Count == 0)
			return [];

		string list = string.Join(',', processes);

		// Exit code 1: some of the processes are gone or have nothing open.
		string output = await ManagedProcess.RunAsync(lsof, ["-w", "-Fpn", "-p", list], TimeSpan.FromSeconds(30), acceptedExitCodes: [0, 1]).ConfigureAwait(false);

		if (OperatingSystem.IsLinux() && (await FindProcessesThatWereNotSeenAsync(processes, output).ConfigureAwait(false)).Count > 0 && Environment.GetEnvironmentVariable("FILENQ_TEST_LSOF_SUDO") == "1")
			output = await ManagedProcess.RunAsync("/usr/bin/sudo", ["-n", lsof, "-w", "-Fpn", "-p", list], TimeSpan.FromSeconds(30), acceptedExitCodes: [0, 1]).ConfigureAwait(false);

		if ((await FindProcessesThatWereNotSeenAsync(processes, output).ConfigureAwait(false)).Count > 0)
			return null;

		return [.. output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(static line => line.StartsWith('n')).Select(static line => line[1..])];
	}

	/// <summary>The processes that are alive (a zombie is not) and that <c>lsof</c> did not report at all: every process that it can read has at least its folder and its program open.</summary>
	private static async Task<List<string>> FindProcessesThatWereNotSeenAsync(List<string> processes, string lsofOutput)
	{
		HashSet<string> seen = [.. lsofOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(static line => line.StartsWith('p')).Select(static line => line[1..])];
		List<string> missing = [.. processes.Where(process => !seen.Contains(process))];

		if (missing.Count == 0)
			return missing;

		// Exit code 1: none of them is alive any more.
		string table = await ManagedProcess.RunAsync("/bin/ps", ["-o", "pid=,stat=", "-p", string.Join(',', missing)], TimeSpan.FromSeconds(10), acceptedExitCodes: [0, 1]).ConfigureAwait(false);
		List<string> alive = [];

		foreach (string line in table.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
		{
			string[] columns = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);

			if (columns.Length >= 2 && !columns[1].StartsWith('Z'))
				alive.Add(columns[0]);
		}

		return alive;
	}

	/// <summary>
	/// For a failure message: the processes that serve the connections (process, parent, owner, command line) and what each of them has open, leaving out the libraries that every
	/// process maps. Says why <see cref="GetOpenFilesOfConnectionsAsync"/> does not show a file that a test expects to see in it.
	/// </summary>
	public async Task<string> DescribeConnectionProcessesAsync()
	{
		List<string> processes = await GetConnectionProcessIdsAsync().ConfigureAwait(false);

		if (processes.Count == 0)
			return "no process serves a connection";

		string list = string.Join(',', processes);
		StringBuilder description = new();

		// Exit code 1: a process that is gone.
		string table = await ManagedProcess.RunAsync("/bin/ps", ["-o", "pid=,ppid=,user=,args=", "-p", list], TimeSpan.FromSeconds(10), acceptedExitCodes: [0, 1]).ConfigureAwait(false);

		description.AppendLine("processes (pid, parent, owner, command):");
		description.AppendLine(table.TrimEnd());

		string? lsof = LsofPaths.FirstOrDefault(File.Exists);

		if (lsof is null)
			return description.Append("lsof is not installed").ToString();

		string output = await ManagedProcess.RunAsync(lsof, ["-w", "-Fpfn", "-p", list], TimeSpan.FromSeconds(30), acceptedExitCodes: [0, 1]).ConfigureAwait(false);
		string pid = "?";
		string descriptor = "?";

		description.AppendLine("open, without libraries (pid: descriptor name):");

		foreach (string line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
		{
			switch (line[0])
			{
				case 'p':
					pid = line[1..];
					break;
				case 'f':
					descriptor = line[1..];
					break;
				case 'n' when !line.Contains(".so", StringComparison.Ordinal):
					description.AppendLine(CultureInfoInvariant($"{pid}: {descriptor} {line[1..]}"));
					break;
			}
		}

		return description.ToString().TrimEnd();
	}

	private static Task<string> GenerateKeyAsync(string sshKeygen, string path, string passphrase, string comment, SshKeyType type)
		=> ManagedProcess.RunAsync(sshKeygen, ["-q", .. type.KeygenArguments(), "-N", passphrase, "-C", comment, "-f", path], TimeSpan.FromSeconds(60));

	private static string BuildConfig(TempDirectory directory, int port, string hostKeyPath, string authorizedKeysPath, SshdFixtureOptions options)
	{
		StringBuilder config = new();
		config.AppendLine(CultureInfoInvariant($"Port {port}"));
		config.AppendLine("ListenAddress 127.0.0.1");
		config.AppendLine($"HostKey {hostKeyPath}");
		config.AppendLine($"PidFile {directory.Combine("sshd.pid")}");
		config.AppendLine($"AuthorizedKeysFile {authorizedKeysPath}{(options.ExtraAuthorizedKeysFile is { } extra ? " " + extra : string.Empty)}");
		config.AppendLine($"AllowUsers {Environment.UserName}");
		config.AppendLine("PubkeyAuthentication yes");
		config.AppendLine("PasswordAuthentication no");
		config.AppendLine("KbdInteractiveAuthentication no");
		config.AppendLine("UsePAM no");
		config.AppendLine("StrictModes no");
		config.AppendLine("PermitRootLogin no");
		config.AppendLine(options.TerminalScript is null ? "PermitTTY no" : "PermitTTY yes");
		config.AppendLine("PermitTunnel no");
		config.AppendLine("X11Forwarding no");
		config.AppendLine("AllowAgentForwarding no");
		config.AppendLine("GatewayPorts no");
		config.AppendLine("AllowTcpForwarding local");
		config.AppendLine("MaxAuthTries 3");
		config.AppendLine("LoginGraceTime 15");
		config.AppendLine("LogLevel VERBOSE");

		int[] permitted = [.. options.PermitOpenPorts, .. options.PermitOpenItself ? [port] : Array.Empty<int>()];
		string permitOpen = permitted.Length is 0
			? "none"
			: string.Join(' ', permitted.Select(static p => CultureInfoInvariant($"127.0.0.1:{p}")));
		config.AppendLine($"PermitOpen {permitOpen}");

		if (options.EnableSftp)
			config.AppendLine(options.SftpStartDirectory is { } start ? $"Subsystem sftp internal-sftp -d {start}" : "Subsystem sftp internal-sftp");

		if (options.TerminalScript is { } script)
			config.AppendLine($"ForceCommand /bin/sh {script}");

		AppendIfSet(config, "KexAlgorithms", options.KexAlgorithms);
		AppendIfSet(config, "Ciphers", options.Ciphers);
		AppendIfSet(config, "MACs", options.Macs);
		AppendIfSet(config, "HostKeyAlgorithms", options.HostKeyAlgorithms);
		AppendIfSet(config, "PubkeyAcceptedAlgorithms", options.PubkeyAcceptedAlgorithms);

		return config.ToString();
	}

	private static void ThrowIfNotUsableInConfig(string? path, string name)
	{
		if (path is null)
			return;

		if (!Path.IsPathRooted(path) || path.Any(static c => char.IsWhiteSpace(c) || c is '%' or '"' or '\'' or '\\'))
			throw new ArgumentException("An absolute path without blanks, quotes and percent signs is needed: it is written into the configuration of the server.", name);
	}

	private static void AppendIfSet(StringBuilder config, string keyword, string? value)
	{
		if (value is not null)
			config.AppendLine($"{keyword} {value}");
	}

	private static string CultureInfoInvariant(FormattableString value)
		=> value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
