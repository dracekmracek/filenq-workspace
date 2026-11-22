// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using FilenQ.TestSupport;
using Microsoft.Extensions.Logging;

namespace FilenQ.Terminal.Tests;

/// <summary>
/// A real OpenSSH server, running unprivileged, whose only program is <see cref="FixtureProgram"/> (or another script of the test). It is the same server
/// as for every other integration test, so the SSH side of the terminal (host key, authentication, channel, window) is the real protocol.
/// </summary>
internal sealed class TerminalServer : IAsyncDisposable
{
	private readonly TempDirectory _scriptDirectory;

	private TerminalServer(SshdFixture sshd, TempDirectory scriptDirectory)
	{
		Sshd = sshd;
		_scriptDirectory = scriptDirectory;
		HostKeys = new InMemoryHostKeyStore();
	}

	public SshdFixture Sshd { get; }

	public InMemoryHostKeyStore HostKeys { get; }

	/// <summary>
	/// Starts the server. <paramref name="program"/> is the script that runs for a terminal; <see langword="null"/> starts a server that has no terminal for
	/// anyone (<c>PermitTTY no</c>).
	/// </summary>
	public static async Task<TerminalServer> StartAsync(string? program = FixtureProgram.Default, bool trustHostKey = true)
	{
		TempDirectory scriptDirectory = new("filenq-terminal-script");

		try
		{
			string? script = null;

			if (program is not null)
			{
				script = scriptDirectory.Combine("program.sh");

				// LF, as the shell wants, whatever the checkout did to this source file.
				await File.WriteAllTextAsync(script, program.ReplaceLineEndings("\n") + "\n").ConfigureAwait(false);
			}

			TerminalServer server = new(await SshdFixture.StartAsync(new SshdFixtureOptions { TerminalScript = script }).ConfigureAwait(false), scriptDirectory);

			if (trustHostKey)
				await server.TrustHostKeyAsync(CancellationToken.None).ConfigureAwait(false);

			return server;
		}
		catch
		{
			scriptDirectory.Dispose();
			throw;
		}
	}

	/// <summary>Records the user's approval of the server's host key, as an application does after showing the fingerprint.</summary>
	public ValueTask TrustHostKeyAsync(CancellationToken cancellationToken)
		=> HostKeys.AddAsync(new TrustedHostKey(new HostEndpoint("127.0.0.1", Sshd.Port), Sshd.HostKey, DateTimeOffset.UtcNow), cancellationToken);

	/// <param name="privateKeyPath">The key to log in with; <see langword="null"/> for the client key that the server accepted from the start.</param>
	public SshConnectionOptions Connection(ILogger? logger = null, TimeSpan? keepAlive = null, string? privateKeyPath = null)
	{
		return new SshConnectionOptions
		{
			Host = "127.0.0.1",
			Port = Sshd.Port,
			UserName = Sshd.UserName,
			Authentication = new PrivateKeyAuthentication(privateKeyPath ?? Sshd.AuthorizedClientKeyPath),
			HostKeys = HostKeys,
			ConnectTimeout = TimeSpan.FromSeconds(10),
			KeepAliveInterval = keepAlive ?? TimeSpan.FromSeconds(30),
			Logger = logger,
		};
	}

	/// <summary>Opens a terminal of 80 columns and 24 rows unless told otherwise.</summary>
	public Task<SshTerminalSession> ConnectAsync(CancellationToken cancellationToken, TerminalSize? size = null, SshTerminalOptions? options = null, ILogger? logger = null, TimeSpan? keepAlive = null)
		=> SshTerminalSession.ConnectAsync(Connection(logger, keepAlive), size ?? TerminalSize.Default, options, cancellationToken);

	public async ValueTask DisposeAsync()
	{
		await Sshd.DisposeAsync().ConfigureAwait(false);
		_scriptDirectory.Dispose();
	}
}
