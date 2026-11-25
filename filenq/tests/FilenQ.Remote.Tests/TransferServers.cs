// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.RemoteFiles;
using FilenQ.Remote.Transfers;
using FilenQ.TestSupport;
using Microsoft.Extensions.Logging;

namespace FilenQ.Remote.Tests;

/// <summary>
/// A real server of one protocol on loopback, running unprivileged as the current user, with a folder that it serves and a registry of sessions (<see cref="RemoteSessions"/>) that reaches it as a saved login would.
/// A test prepares what a transfer is to find and checks what it did with ordinary file APIs, an independent witness, and reaches the server through the queue only.
/// </summary>
public abstract class TransferServer : IAsyncDisposable
{
	private protected TransferServer()
	{
	}

	internal Harness Harness { get; } = new();

	public RemoteSessions Sessions { get; private set; } = null!;

	public RemoteTarget Target { get; private protected set; } = null!;

	public abstract RemoteProtocol Protocol { get; }

	/// <summary>Absolute local path of the served folder.</summary>
	public abstract string LocalRoot { get; }

	/// <summary>The served folder as the sessions address it.</summary>
	public abstract string RemoteRoot { get; }

	/// <summary>Whether a slow server sends steadily, so that a transfer is seen to move in small steps, or in bursts with silence between them.</summary>
	public abstract bool SendsSteadily { get; }

	/// <summary>How many logins the server has seen so far (it logs a moment after the client sees the login succeed, so this waits a moment first).</summary>
	public abstract Task<int> LoginsAsync();

	public string Local(string relative)
		=> Path.Combine(LocalRoot, relative);

	public string Remote(string relative)
		=> relative.Length is 0 ? RemoteRoot : RemoteRoot.TrimEnd('/') + "/" + relative.Replace('\\', '/');

	public TransferManager CreateManager(TransferManagerOptions? options = null, TimeProvider? time = null, ILogger? logger = null)
		=> new(Sessions, options, time, logger);

	private protected void OpenSessions()
		=> Sessions = new RemoteSessions(Harness.Connector, logger: Harness.Logger);

	public virtual async ValueTask DisposeAsync()
	{
		GC.SuppressFinalize(this);

		if (Sessions is not null)
			await Sessions.DisposeAsync().ConfigureAwait(false);
	}
}

public sealed class SftpTransferServer : TransferServer
{
	private readonly SshdFixture _sshd;
	private readonly LinkSimulator? _link;
	private readonly TempDirectory _root = new("filenq-transfer-sftp");

	private SftpTransferServer(SshdFixture sshd, LinkSimulator? link)
	{
		_sshd = sshd;
		_link = link;
	}

	public override RemoteProtocol Protocol
		=> RemoteProtocol.Sftp;

	public override string LocalRoot
		=> _root.Path;

	public override string RemoteRoot
		=> _root.Path.Replace('\\', '/').TrimEnd('/');

	/// <summary>The link simulator paces every byte.</summary>
	public override bool SendsSteadily
		=> true;

	/// <param name="bytesPerSecond">The speed of the link in each direction; zero for no limit. A link is also what a test cuts to lose a connection.</param>
	public static async Task<SftpTransferServer> StartAsync(long bytesPerSecond = 0)
	{
		SshdFixture sshd = await Integration.StartSftpServerAsync().ConfigureAwait(false);
		LinkSimulator? link = bytesPerSecond > 0 ? LinkSimulator.Start(sshd.Port, bytesPerSecond) : null;
		SftpTransferServer server = new(sshd, link);

		await server.PrepareAsync().ConfigureAwait(false);

		return server;
	}

	/// <summary>Ends every connection of the link now, the way a pulled cable does. Only a server that was started with a link has one.</summary>
	public void CutConnections()
		=> (_link ?? throw new InvalidOperationException("This server was started without a link.")).CutConnections();

	public override async Task<int> LoginsAsync()
	{
		await Task.Delay(400).ConfigureAwait(false);

		return _sshd.Log.Split("Accepted publickey", StringSplitOptions.None).Length - 1;
	}

	private async Task PrepareAsync()
	{
		int port = _link?.Port ?? _sshd.Port;

		await Harness.HostKeys.AddAsync(new TrustedHostKey(new HostEndpoint("127.0.0.1", port), _sshd.HostKey, Harness.Now), CancellationToken.None).ConfigureAwait(false);

		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(_sshd, context => context.Base with { Port = port });

		Target = RemoteTarget.ForProfile(profile, endpoint);
		OpenSessions();
	}

	public override async ValueTask DisposeAsync()
	{
		await base.DisposeAsync().ConfigureAwait(false);

		if (_link is not null)
			await _link.DisposeAsync().ConfigureAwait(false);

		await _sshd.DisposeAsync().ConfigureAwait(false);
		_root.Dispose();
	}
}

public sealed class FtpTransferServer : TransferServer
{
	private readonly FtpServerFixture _server;

	private FtpTransferServer(FtpServerFixture server)
	{
		_server = server;
	}

	public override RemoteProtocol Protocol
		=> RemoteProtocol.Ftp;

	public override string LocalRoot
		=> _server.RootDirectory;

	/// <summary>The account is confined to the served folder, which is its root.</summary>
	public override string RemoteRoot
		=> "/";

	/// <summary>The limit of the FTP server (pyftpdlib) lets two seconds' worth of data through at once, then keeps quiet for two seconds.</summary>
	public override bool SendsSteadily
		=> false;

	/// <summary>The data connections of the server are limited only in plain mode, so a slow server is a plain one.</summary>
	/// <param name="bytesPerSecond">The speed of every data connection; zero for no limit (and explicit TLS).</param>
	public static async Task<FtpTransferServer> StartAsync(int bytesPerSecond = 0)
	{
		FtpServerFixture fixture = await FtpTestProfiles.StartAsync(bytesPerSecond > 0 ? new FtpServerOptions { Mode = FtpServerMode.Plain, BytesPerSecond = bytesPerSecond } : null).ConfigureAwait(false);
		FtpTransferServer server = new(fixture);

		server.Harness.Interaction.OnCertificate = _ => true;

		(HostProfile profile, FtpEndpoint endpoint) = await FtpTestProfiles.MakeWithSavedPasswordAsync(fixture, server.Harness).ConfigureAwait(false);

		server.Target = RemoteTarget.ForProfile(profile, endpoint);
		server.OpenSessions();

		return server;
	}

	public override Task<int> LoginsAsync()
		=> Task.FromResult(_server.ReadCommands().Count(static command => command.StartsWith("USER", StringComparison.Ordinal)));

	/// <summary>The commands that the server received.</summary>
	public IReadOnlyList<string> Commands
		=> _server.ReadCommands();

	public override async ValueTask DisposeAsync()
	{
		await base.DisposeAsync().ConfigureAwait(false);
		await _server.DisposeAsync().ConfigureAwait(false);
	}
}
