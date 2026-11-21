// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Security.Cryptography;
using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using FilenQ.TestSupport;
using Microsoft.Extensions.Logging;

namespace FilenQ.Sftp.Tests;

/// <summary>
/// A real OpenSSH server with the SFTP subsystem, running unprivileged, and a private folder that it serves. The server runs as the current user
/// on the local file system, so a test can check what the SFTP operation did with ordinary file APIs (an independent witness) and prepare
/// what the operation is to find in the same way.
/// </summary>
internal sealed class SftpServer : IAsyncDisposable
{
	private readonly TempDirectory _root = new("filenq-sftp");

	private SftpServer(SshdFixture sshd)
	{
		Sshd = sshd;
		HostKeys = new InMemoryHostKeyStore();
	}

	public SshdFixture Sshd { get; }

	public InMemoryHostKeyStore HostKeys { get; }

	/// <summary>Absolute local path of the served folder; also its path on the server.</summary>
	public string Root => _root.Path;

	public static async Task<SftpServer> StartAsync(SshdFixtureOptions? options = null, bool trustHostKey = true)
	{
		options ??= new SshdFixtureOptions { EnableSftp = true };

		SftpServer server = new(await SshdFixture.StartAsync(options).ConfigureAwait(false));

		if (trustHostKey)
			await server.TrustHostKeyAsync(CancellationToken.None).ConfigureAwait(false);

		return server;
	}

	/// <summary>Records the user's approval of the server's host key, as an application does after showing the fingerprint.</summary>
	public ValueTask TrustHostKeyAsync(CancellationToken cancellationToken)
		=> HostKeys.AddAsync(new TrustedHostKey(new HostEndpoint("127.0.0.1", Sshd.Port), Sshd.HostKey, DateTimeOffset.UtcNow), cancellationToken);

	/// <param name="privateKeyPath">The key to log in with; <see langword="null"/> for the client key that the server accepted from the start.</param>
	public SshConnectionOptions Connection(SshLegacyAlgorithms legacy = SshLegacyAlgorithms.None, ILogger? logger = null, TimeSpan? keepAlive = null, int? port = null, string? privateKeyPath = null)
	{
		return new SshConnectionOptions
		{
			Host = "127.0.0.1",
			Port = port ?? Sshd.Port,
			UserName = Sshd.UserName,
			Authentication = new PrivateKeyAuthentication(privateKeyPath ?? Sshd.AuthorizedClientKeyPath),
			HostKeys = HostKeys,
			LegacyAlgorithms = legacy,
			ConnectTimeout = TimeSpan.FromSeconds(10),
			KeepAliveInterval = keepAlive ?? TimeSpan.FromSeconds(30),
			Logger = logger,
		};
	}

	/// <summary>Opens a session. Progress is reported at every block unless <paramref name="progressInterval"/> says otherwise, so that a test can act at an exact point.</summary>
	public async Task<SftpSession> ConnectAsync(
		CancellationToken cancellationToken,
		SftpOptions? options = null,
		ILogger? logger = null,
		TimeSpan? keepAlive = null,
		SshLegacyAlgorithms legacy = SshLegacyAlgorithms.None,
		TimeSpan? progressInterval = null)
	{
		SftpSession session = await SftpSession.ConnectAsync(Connection(legacy, logger, keepAlive), options, cancellationToken).ConfigureAwait(false);
		session.ProgressInterval = progressInterval ?? TimeSpan.Zero;

		return session;
	}

	/// <summary>Opens a session through a simulated link, whose address is trusted with the server's host key (the user approved it, as in <see cref="TrustHostKeyAsync"/>).</summary>
	public async Task<SftpSession> ConnectThroughAsync(
		LinkSimulator link,
		CancellationToken cancellationToken,
		SftpOptions? options = null,
		ILogger? logger = null,
		TimeSpan? keepAlive = null,
		TimeSpan? progressInterval = null)
	{
		await HostKeys.AddAsync(new TrustedHostKey(new HostEndpoint("127.0.0.1", link.Port), Sshd.HostKey, DateTimeOffset.UtcNow), cancellationToken).ConfigureAwait(false);

		SftpSession session = await SftpSession.ConnectAsync(Connection(SshLegacyAlgorithms.None, logger, keepAlive, link.Port), options, cancellationToken).ConfigureAwait(false);
		session.ProgressInterval = progressInterval ?? TimeSpan.Zero;

		return session;
	}

	/// <summary>The local path of <paramref name="relative"/> inside the served folder.</summary>
	public string Path(string relative)
		=> System.IO.Path.Combine(Root, relative);

	/// <summary>The path of <paramref name="relative"/> as the SFTP session addresses it (always with <c>/</c>; empty for the served folder itself).</summary>
	public string Remote(string relative)
		=> relative.Length is 0 ? Root : Root.Replace('\\', '/').TrimEnd('/') + "/" + relative.Replace('\\', '/');

	/// <summary>Writes a file of pseudo-random bytes (the same bytes for the same seed) and returns its SHA-256, the witness of what an operation must preserve.</summary>
	public static byte[] WriteRandomFile(string path, long length, int seed)
	{
		Random random = new(seed);
		byte[] block = new byte[64 * 1024];

		using FileStream stream = new(path, FileMode.Create, FileAccess.Write, FileShare.None);
		using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

		for (long written = 0; written < length;)
		{
			int count = (int)Math.Min(block.Length, length - written);
			random.NextBytes(block.AsSpan(0, count));
			stream.Write(block, 0, count);
			hash.AppendData(block, 0, count);
			written += count;
		}

		return hash.GetHashAndReset();
	}

	public static byte[] Sha256(string path)
	{
		using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

		return SHA256.HashData(stream);
	}

	public async ValueTask DisposeAsync()
	{
		await Sshd.DisposeAsync().ConfigureAwait(false);
		_root.Dispose();
	}
}
