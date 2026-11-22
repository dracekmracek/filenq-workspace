// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net.Sockets;

namespace FilenQ.TestSupport;

/// <summary>
/// A real OpenSSH <c>ssh-agent</c> that the test starts, on a socket of its own in a private folder, and kills at the end. It is never the agent of the person who runs the tests:
/// the address is always passed on explicitly, the variable that names the real agent is overwritten for every tool that is started here, and the fixture refuses to go on
/// when its agent already holds keys (which would mean that the tools talk to somebody else's agent).
/// </summary>
public sealed class SshAgentFixture : IAsyncDisposable
{
	private const string Variable = "SSH_AUTH_SOCK";

	private readonly TempDirectory _directory;
	private readonly ManagedProcess _process;

	private SshAgentFixture(TempDirectory directory, ManagedProcess process, string socketPath)
	{
		_directory = directory;
		_process = process;
		SocketPath = socketPath;
	}

	/// <summary>The path of the socket that the agent listens on.</summary>
	public string SocketPath { get; }

	/// <summary>A folder that is the test's own, for the keys and scripts that it makes; deleted with the agent.</summary>
	public string Folder
		=> _directory.Path;

	public bool IsRunning
		=> !_process.HasExited;

	/// <summary>Starts an agent.</summary>
	/// <param name="askPassScript">
	/// An absolute path of a script that the agent runs when it must ask the person (a key that was added with a confirmation). The script's exit code is the answer: zero approves, anything else
	/// declines. <see langword="null"/> leaves the agent without a program to ask, which declines.
	/// </param>
	public static async Task<SshAgentFixture> StartAsync(string? askPassScript = null)
	{
		string agent = ToolLocator.SshAgent;
		_ = ToolLocator.SshAdd;

		TempDirectory directory = TempDirectory.CreateShort("fqa");

		try
		{
			string socketPath = directory.Combine("a");

			// The agent asks through the program in SSH_ASKPASS, and only runs it when there is a display or the use of it is forced.
			Dictionary<string, string> environment = new() { ["SSH_ASKPASS"] = askPassScript ?? "false", ["SSH_ASKPASS_REQUIRE"] = "force" };

			ManagedProcess process = ManagedProcess.Start(agent, ["-D", "-a", socketPath], directory.Path, environment);

			try
			{
				await WaitForSocketAsync(socketPath, process).ConfigureAwait(false);

				SshAgentFixture fixture = new(directory, process, socketPath);

				// Whoever answers on this socket must be the agent that was just started, which holds nothing yet.
				string listing = await fixture.RunAddAsync(["-l"], acceptedExitCodes: [1]).ConfigureAwait(false);

				if (!listing.Contains("no identities", StringComparison.OrdinalIgnoreCase))
					throw new InvalidOperationException("The agent that was just started already holds keys. Output:" + Environment.NewLine + listing);

				return fixture;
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

	/// <summary>Adds an unencrypted private key file to the agent, as <c>ssh-add</c> does.</summary>
	/// <param name="privateKeyPath">The key file.</param>
	/// <param name="confirmEachUse">Adds it with <c>-c</c>: the agent asks (with the script given at the start) before every signature.</param>
	public Task AddAsync(string privateKeyPath, bool confirmEachUse = false)
		=> RunAddAsync(confirmEachUse ? ["-c", privateKeyPath] : [privateKeyPath]);

	/// <summary>The fingerprints of the keys that the agent holds, as <c>ssh-add -l -E sha256</c> prints them (<c>SHA256:...</c>), in the order the agent lists them.</summary>
	public async Task<IReadOnlyList<string>> ListFingerprintsAsync()
	{
		string output = await RunAddAsync(["-l", "-E", "sha256"], acceptedExitCodes: [0, 1]).ConfigureAwait(false);

		return [.. output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
			.Select(static line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
			.Where(static parts => parts.Length >= 2 && parts[1].StartsWith("SHA256:", StringComparison.Ordinal))
			.Select(static parts => parts[1])];
	}

	/// <summary>Locks the agent with a password (<c>ssh-add -x</c>): it then lists no key and signs nothing until it is unlocked.</summary>
	public Task LockAsync(string password)
		=> RunAddWithPasswordAsync("-x", password);

	/// <summary>Unlocks the agent (<c>ssh-add -X</c>).</summary>
	public Task UnlockAsync(string password)
		=> RunAddWithPasswordAsync("-X", password);

	/// <summary>Ends the agent the way a crash does, without letting it clean up: the file of its socket stays, and nobody listens on it any longer.</summary>
	public Task CrashAsync()
	{
		_process.Kill();

		return _process.WaitForExitAsync(TimeSpan.FromSeconds(10));
	}

	/// <summary>Writes a script that is the test's own, in the agent's folder, and makes it executable.</summary>
	public async Task<string> WriteScriptAsync(string name, string body)
	{
		string path = _directory.Combine(name);
		await File.WriteAllTextAsync(path, "#!/bin/sh\n" + body + "\n").ConfigureAwait(false);

		if (!OperatingSystem.IsWindows())
			File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

		return path;
	}

	public async ValueTask DisposeAsync()
	{
		await _process.DisposeAsync().ConfigureAwait(false);
		_directory.Dispose();
	}

	private async Task RunAddWithPasswordAsync(string option, string password)
	{
		string script = await WriteScriptAsync("password.sh", $"echo '{password}'").ConfigureAwait(false);
		await RunAddAsync([option], environment: new Dictionary<string, string> { ["SSH_ASKPASS"] = script, ["SSH_ASKPASS_REQUIRE"] = "force" }).ConfigureAwait(false);
	}

	private Task<string> RunAddAsync(IEnumerable<string> arguments, IReadOnlyCollection<int>? acceptedExitCodes = null, Dictionary<string, string>? environment = null)
	{
		Dictionary<string, string> all = new() { [Variable] = SocketPath };

		if (environment is not null)
		{
			foreach ((string key, string value) in environment)
				all[key] = value;
		}

		return ManagedProcess.RunAsync(ToolLocator.SshAdd, arguments, TimeSpan.FromSeconds(30), _directory.Path, all, acceptedExitCodes);
	}

	private static async Task WaitForSocketAsync(string socketPath, ManagedProcess process)
	{
		using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));

		while (true)
		{
			if (process.HasExited)
				throw new InvalidOperationException("ssh-agent ended before it listened. Output:" + Environment.NewLine + process.Output);

			if (File.Exists(socketPath))
			{
				try
				{
					using Socket probe = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
					await probe.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), timeout.Token).ConfigureAwait(false);

					return;
				}
				catch (SocketException)
				{
					// Created, but not listening yet.
				}
			}

			await Task.Delay(25, timeout.Token).ConfigureAwait(false);
		}
	}
}
