// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using FilenQ.Ftp;
using FilenQ.Sftp;
using FilenQ.TestSupport;

namespace FilenQ.RemoteFiles.Tests;

/// <summary>
/// A real server of one protocol, running unprivileged as the current user on the local file system, with a private folder that it serves. A test prepares what an operation is to find and checks
/// what it did with ordinary file APIs (an independent witness), and reaches the server through <see cref="IRemoteFileSession"/> only.
/// </summary>
public abstract class ContractServer : IAsyncDisposable
{
	public abstract RemoteProtocol Protocol { get; }

	/// <summary>Absolute local path of the served folder.</summary>
	public abstract string LocalRoot { get; }

	/// <summary>The path of the served folder as the session addresses it.</summary>
	public abstract string RemoteRoot { get; }

	/// <summary>The part of the endpoint that identifies the server, which the session says in <see cref="IRemoteFileSession.Endpoint"/>.</summary>
	public abstract string ExpectedEndpoint { get; }

	public abstract Task<IRemoteFileSession> ConnectAsync(CancellationToken cancellationToken);

	/// <summary>Takes the server away, so that a session that is open loses its connection.</summary>
	public abstract Task StopAsync();

	/// <summary>The local path of <paramref name="relative"/> inside the served folder.</summary>
	public string Local(string relative)
		=> Path.Combine(LocalRoot, relative);

	/// <summary>The path of <paramref name="relative"/> inside the served folder as the session addresses it (always with <c>/</c>).</summary>
	public string Remote(string relative)
		=> relative.Length is 0 ? RemoteRoot : RemoteRoot.TrimEnd('/') + "/" + relative.Replace('\\', '/');

	public abstract ValueTask DisposeAsync();
}

public sealed class SftpContractServer : ContractServer
{
	private readonly TempDirectory _root = new("filenq-contract-sftp");
	private readonly SshdFixture _sshd;
	private readonly InMemoryHostKeyStore _hostKeys = new();
	private bool _stopped;

	private SftpContractServer(SshdFixture sshd)
	{
		_sshd = sshd;
	}

	public override RemoteProtocol Protocol
		=> RemoteProtocol.Sftp;

	public override string LocalRoot
		=> _root.Path;

	public override string RemoteRoot
		=> _root.Path.Replace('\\', '/').TrimEnd('/');

	public override string ExpectedEndpoint
		=> $"127.0.0.1:{_sshd.Port}";

	public static async Task<SftpContractServer> StartAsync()
	{
		SftpContractServer server = new(await SshdFixture.StartAsync(new SshdFixtureOptions { EnableSftp = true }).ConfigureAwait(false));
		await server._hostKeys.AddAsync(new TrustedHostKey(new HostEndpoint("127.0.0.1", server._sshd.Port), server._sshd.HostKey, DateTimeOffset.UtcNow), CancellationToken.None).ConfigureAwait(false);

		return server;
	}

	public override async Task<IRemoteFileSession> ConnectAsync(CancellationToken cancellationToken)
	{
		SshConnectionOptions connection = new()
		{
			Host = "127.0.0.1",
			Port = _sshd.Port,
			UserName = _sshd.UserName,
			Authentication = new PrivateKeyAuthentication(_sshd.AuthorizedClientKeyPath),
			HostKeys = _hostKeys,
			ConnectTimeout = TimeSpan.FromSeconds(10),
			KeepAliveInterval = TimeSpan.FromSeconds(30),
		};

		return await SftpSession.ConnectAsync(connection, new SftpOptions { OperationTimeout = TimeSpan.FromSeconds(30) }, cancellationToken).ConfigureAwait(false);
	}

	public override async Task StopAsync()
	{
		if (_stopped)
			return;

		_stopped = true;
		await _sshd.DisposeAsync().ConfigureAwait(false);
	}

	public override async ValueTask DisposeAsync()
	{
		await StopAsync().ConfigureAwait(false);
		_root.Dispose();
	}
}

public sealed class FtpContractServer : ContractServer
{
	private readonly FtpServerFixture _fixture;
	private readonly FtpOptions _session;
	private bool _stopped;

	private FtpContractServer(FtpServerFixture fixture, FtpOptions session)
	{
		_fixture = fixture;
		_session = session;
	}

	public override RemoteProtocol Protocol
		=> RemoteProtocol.Ftp;

	public override string LocalRoot
		=> _fixture.RootDirectory;

	/// <summary>The account is confined to the served folder, which is its root.</summary>
	public override string RemoteRoot
		=> "/";

	public override string ExpectedEndpoint
		=> $"{FtpServerFixture.Host}:{_fixture.Port}";

	public static async Task<FtpContractServer> StartAsync(FtpServerOptions? options = null, FtpOptions? session = null)
		=> new(await FtpServerFixture.StartAsync(options ?? new FtpServerOptions()).ConfigureAwait(false), session ?? new FtpOptions { KeepAliveInterval = TimeSpan.Zero, OperationTimeout = TimeSpan.FromSeconds(5) });

	public override async Task<IRemoteFileSession> ConnectAsync(CancellationToken cancellationToken)
	{
		FtpConnectionOptions connection = new()
		{
			Host = FtpServerFixture.Host,
			Port = _fixture.Port,
			UserName = FtpServerFixture.UserName,
			Password = _fixture.Password,
			Encryption = FtpEncryption.Explicit,
			ServerName = _fixture.CertificateName,
			RootCertificates = [_fixture.Pki!.CreateRootCertificate()],
			ConnectTimeout = TimeSpan.FromSeconds(15),
		};

		return await FtpSession.ConnectAsync(connection, _session, cancellationToken).ConfigureAwait(false);
	}

	public override Task StopAsync()
	{
		if (!_stopped)
		{
			_stopped = true;
			_fixture.KillServer();
		}

		return Task.CompletedTask;
	}

	public override ValueTask DisposeAsync()
		=> _fixture.DisposeAsync();
}
