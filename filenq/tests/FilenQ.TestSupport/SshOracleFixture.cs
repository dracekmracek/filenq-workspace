// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FilenQ.TestSupport;

/// <summary>A question that the throwaway SSH server asks in a round of keyboard-interactive login, and the one answer that it accepts.</summary>
public sealed record SshOraclePrompt(string Text, bool Echo, string Answer);

/// <summary>One round of keyboard-interactive login: a title, an instruction and the questions.</summary>
public sealed record SshOracleRound(string Name, string Instruction, IReadOnlyList<SshOraclePrompt> Prompts);

/// <summary>What a throwaway SSH server is asked to be.</summary>
public sealed record SshOracleOptions
{
	/// <summary>
	/// The logins that the client has to complete one after the other. The methods of one step are alternatives:
	/// <c>[["password"]]</c> wants a password, <c>[["publickey"], ["keyboard-interactive"]]</c> wants a key and then answers.
	/// </summary>
	public IReadOnlyList<IReadOnlyList<string>> Steps { get; init; } = [["password"]];

	/// <summary>The rounds of questions of the method <c>keyboard-interactive</c>. No round: the method succeeds without a question.</summary>
	public IReadOnlyList<SshOracleRound> KeyboardInteractive { get; init; } = [];

	/// <summary>Public keys that the method <c>publickey</c> accepts, as lines of an <c>authorized_keys</c> file.</summary>
	public IReadOnlyList<string> AuthorizedKeys { get; init; } = [];

	/// <summary>The password of the account; random when not set.</summary>
	public string? Password { get; init; }

	/// <summary>An RSA host key instead of the ECDSA key.</summary>
	public bool RsaHostKey { get; init; }

	/// <summary>How long the server waits before it answers an attempt to log in, so that a client can be seen to wait.</summary>
	public TimeSpan AuthenticationDelay { get; init; }

	/// <summary>How long the server waits after a client has connected before it says anything.</summary>
	public TimeSpan StartupDelay { get; init; }

	/// <summary>
	/// The server opens connections to a loopback address on behalf of a client (<c>direct-tcpip</c>, what a tunnel and a jump host use) and relays the data. Any other destination is refused. Off by default:
	/// a server that does not allow forwarding is the usual one.
	/// </summary>
	public bool Forwarding { get; init; }
}

/// <summary>One line of the log of the throwaway SSH server (<c>Oracles/ssh_oracle.py</c> describes the events). A password or an answer is never in it, only whether it was right.</summary>
public sealed record SshOracleEvent
{
	public required string Event { get; init; }

	public string? Method { get; init; }

	public string? User { get; init; }

	public bool? Accepted { get; init; }

	public int? Length { get; init; }

	public string? KeyType { get; init; }

	public string? Fingerprint { get; init; }

	public int? Round { get; init; }

	public int? Prompts { get; init; }

	public int? Count { get; init; }

	public string? Command { get; init; }

	/// <summary>The destination of a <c>forward</c> event.</summary>
	public string? Host { get; init; }

	/// <summary>The port of the destination of a <c>forward</c> event.</summary>
	public int? Port { get; init; }
}

/// <summary>
/// A throwaway SSH server on the loopback address (paramiko, driven by <c>Oracles/ssh_oracle.py</c>) that checks a password, asks questions (keyboard-interactive)
/// and requires several logins in a row. The OpenSSH server of <see cref="SshdFixture"/> runs without privileges and can do none of that. paramiko is a separate
/// implementation of the protocol, so what a client does against it is evidence about the client. The host key, the password and the log are generated per run and removed afterwards.
/// </summary>
/// <remarks>
/// Needs Python 3 with <c>paramiko</c>: found in <c>FILENQ_TEST_SSH_PYTHON</c>, in <c>.tools/ssh-venv</c> of the repository, or as <c>python3</c> on the path. A missing prerequisite
/// is an <see cref="IntegrationPrerequisiteMissingException"/> (inconclusive, or a failure when <see cref="ToolLocator.RequireIntegration"/> is set).
/// </remarks>
public sealed class SshOracleFixture : IAsyncDisposable
{
	public const string UserName = "tester";

	public const string Host = "127.0.0.1";

	private const string ScriptResource = "ssh_oracle.py";

	private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(30);

	private static readonly JsonSerializerOptions EventOptions = new() { PropertyNameCaseInsensitive = true };

	private static string? s_checkedPython;

	private readonly ManagedProcess _process;
	private readonly TempDirectory _directory;
	private readonly string _logPath;

	private SshOracleFixture(ManagedProcess process, TempDirectory directory, int port, string fingerprint, string hostKeyType, string password, string logPath, SshOracleOptions options)
	{
		_process = process;
		_directory = directory;
		_logPath = logPath;
		Port = port;
		HostKeyFingerprint = fingerprint;
		HostKeyType = hostKeyType;
		Password = password;
		Options = options;
	}

	public int Port { get; }

	/// <summary>The SHA256 fingerprint of the host key in the form of OpenSSH (<c>SHA256:</c> and base64 without padding), as <c>SshConnectionOptions.PinnedHostKeyFingerprints</c> takes it.</summary>
	public string HostKeyFingerprint { get; }

	/// <summary>The algorithm of the host key, for example <c>ecdsa-sha2-nistp256</c>.</summary>
	public string HostKeyType { get; }

	public string Password { get; }

	public SshOracleOptions Options { get; }

	public bool HasExited
		=> _process.HasExited;

	public static async Task<SshOracleFixture> StartAsync(SshOracleOptions? options = null)
	{
		options ??= new SshOracleOptions();

		// Written for Linux and macOS and run there only; a half-working fixture on Windows would give confusing failures (see ToolLocator).
		if (OperatingSystem.IsWindows())
			throw new IntegrationPrerequisiteMissingException("The SSH test server fixture has not been run on Windows yet, so this integration test was not executed.");

		string python = await FindPythonAsync().ConfigureAwait(false);
		TempDirectory directory = new("filenq-ssh");

		try
		{
			string script = directory.Combine(ScriptResource);
			await File.WriteAllTextAsync(script, ReadScript()).ConfigureAwait(false);

			string logPath = directory.Combine("events.log");
			await File.WriteAllTextAsync(logPath, string.Empty).ConfigureAwait(false);

			string password = options.Password ?? RandomNumberGenerator.GetString("abcdefghijklmnopqrstuvwxyz0123456789", 24);
			string config = directory.Combine("config.json");
			await File.WriteAllTextAsync(config, BuildConfig(options).ToJsonString()).ConfigureAwait(false);

			Dictionary<string, string> environment = new() { ["FILENQ_SSH_SECRETS"] = BuildSecrets(options, password).ToJsonString() };
			ManagedProcess process = ManagedProcess.Start(python, [script, "--config", config, "--log", logPath], environment: environment);

			try
			{
				(int port, string fingerprint, string hostKeyType) = await WaitForReadyAsync(process).ConfigureAwait(false);

				return new SshOracleFixture(process, directory, port, fingerprint, hostKeyType, password, logPath, options);
			}
			catch
			{
				await process.DisposeAsync().ConfigureAwait(false);
				throw;
			}
		}
		catch
		{
			directory.Dispose();
			throw;
		}
	}

	/// <summary>Every event that the server logged so far.</summary>
	public IReadOnlyList<SshOracleEvent> ReadEvents()
	{
		using FileStream stream = new(_logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
		using StreamReader reader = new(stream);

		List<SshOracleEvent> events = [];

		while (reader.ReadLine() is { Length: > 0 } line)
			events.Add(JsonSerializer.Deserialize<SshOracleEvent>(line, EventOptions) ?? throw new InvalidOperationException($"The log of the SSH test server has a line that is not an event: {line}"));

		return events;
	}

	/// <summary>The attempts to log in that the server saw, in order (the event <c>auth</c>).</summary>
	public IReadOnlyList<SshOracleEvent> ReadAttempts()
		=> [.. ReadEvents().Where(static e => e.Event == "auth")];

	/// <summary>Waits until the server has logged <paramref name="count"/> ends of connections, so that a following claim that something never happened is about the whole connection.</summary>
	public async Task<bool> WaitForDisconnectsAsync(int count, TimeSpan timeout)
		=> await TestWait.UntilAsync(() => ReadEvents().Count(static e => e.Event == "disconnect") >= count, timeout).ConfigureAwait(false);

	/// <summary>Kills the server the way a crash would end it: the connections are cut without a farewell.</summary>
	public void KillServer()
		=> _process.Kill();

	public async ValueTask DisposeAsync()
	{
		await _process.DisposeAsync().ConfigureAwait(false);
		_directory.Dispose();
	}

	private static JsonObject BuildConfig(SshOracleOptions options)
	{
		JsonArray steps = [];

		foreach (IReadOnlyList<string> step in options.Steps)
			steps.Add(new JsonArray([.. step.Select(static method => JsonValue.Create(method))]));

		JsonArray rounds = [];

		foreach (SshOracleRound round in options.KeyboardInteractive)
		{
			JsonArray prompts = [];

			foreach (SshOraclePrompt prompt in round.Prompts)
				prompts.Add(new JsonObject { ["text"] = prompt.Text, ["echo"] = prompt.Echo });

			rounds.Add(new JsonObject { ["name"] = round.Name, ["instruction"] = round.Instruction, ["prompts"] = prompts });
		}

		return new JsonObject
		{
			["user"] = UserName,
			["steps"] = steps,
			["keyboardInteractive"] = rounds,
			["authorizedKeys"] = new JsonArray([.. options.AuthorizedKeys.Select(static key => JsonValue.Create(key))]),
			["hostKey"] = options.RsaHostKey ? "rsa" : "ecdsa",
			["delayMs"] = (int)options.AuthenticationDelay.TotalMilliseconds,
			["startupDelayMs"] = (int)options.StartupDelay.TotalMilliseconds,
			["forward"] = options.Forwarding,
		};
	}

	private static JsonObject BuildSecrets(SshOracleOptions options, string password)
	{
		JsonArray answers = [];

		foreach (SshOracleRound round in options.KeyboardInteractive)
			answers.Add(new JsonArray([.. round.Prompts.Select(static prompt => JsonValue.Create(prompt.Answer))]));

		return new JsonObject { ["password"] = password, ["answers"] = answers };
	}

	private static async Task<(int Port, string Fingerprint, string HostKeyType)> WaitForReadyAsync(ManagedProcess process)
	{
		bool ready = await TestWait.UntilAsync(() => process.HasExited || process.Output.Contains("READY ", StringComparison.Ordinal), StartTimeout).ConfigureAwait(false);

		if (process.HasExited || !ready)
			throw new InvalidOperationException($"The SSH test server did not start. Output:{Environment.NewLine}{process.Output}");

		foreach (string line in process.Output.Split('\n'))
		{
			string[] parts = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);

			if (parts is ["READY", { } port, { } fingerprint, { } type] && int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out int number))
				return (number, fingerprint, type);
		}

		throw new InvalidOperationException($"The SSH test server did not say which port it listens on. Output:{Environment.NewLine}{process.Output}");
	}

	private static string ReadScript()
	{
		using Stream stream = typeof(SshOracleFixture).Assembly.GetManifestResourceStream(ScriptResource)
			?? throw new InvalidOperationException($"The resource {ScriptResource} is not part of {Assembly.GetExecutingAssembly().GetName().Name}.");
		using StreamReader reader = new(stream);

		return reader.ReadToEnd();
	}

	/// <summary>Finds a Python that has paramiko, and remembers it for the run.</summary>
	private static async Task<string> FindPythonAsync()
	{
		if (s_checkedPython is { } known)
			return known;

		List<string> candidates = [];

		if (Environment.GetEnvironmentVariable("FILENQ_TEST_SSH_PYTHON") is { Length: > 0 } configured)
		{
			if (!File.Exists(configured))
				throw new IntegrationPrerequisiteMissingException($"FILENQ_TEST_SSH_PYTHON='{configured}' does not exist.");

			candidates.Add(configured);
		}
		else
		{
			if (FindRepositoryRoot() is { } root)
				candidates.Add(Path.Combine(root, ".tools", "ssh-venv", OperatingSystem.IsWindows() ? "Scripts" : "bin", OperatingSystem.IsWindows() ? "python.exe" : "python"));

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
			"No Python with paramiko was found for the SSH test server. Install it with scripts/dev/bootstrap-tools.sh ssh (into .tools/ssh-venv) or set FILENQ_TEST_SSH_PYTHON to a Python that has it.");
	}

	private static async Task<bool> HasModulesAsync(string python)
	{
		try
		{
			// Short and bounded: a candidate that hangs or fails is simply not the one.
			await ManagedProcess.RunAsync(python, ["-c", "import paramiko"], TimeSpan.FromSeconds(30)).ConfigureAwait(false);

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
