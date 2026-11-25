// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FilenQ.TestSupport;
using Microsoft.Extensions.Logging;

namespace FilenQ.Ftp.Tests;

/// <summary>
/// A real FTP server (pyftpdlib, started by <see cref="FtpServerFixture"/>) with a private folder that it serves, and the connection options that reach it. The server runs as the
/// current user on the local file system, so a test can check what an operation did with ordinary file APIs (an independent witness) and prepare what the operation is to find in the same way.
/// The server's log of commands says what the client sent and when, which is how the tests prove that nothing secret went out in the clear.
/// </summary>
internal sealed class FtpTestServer : IAsyncDisposable
{
	/// <summary>Sessions of the tests have no keep-alive unless a test asks for it, so that the command log holds only what the test did.</summary>
	public static readonly FtpOptions QuietOptions = new() { KeepAliveInterval = TimeSpan.Zero, OperationTimeout = TimeSpan.FromSeconds(30) };

	private FtpTestServer(FtpServerFixture fixture)
	{
		Fixture = fixture;
	}

	public FtpServerFixture Fixture { get; }

	/// <summary>Absolute local path of the served folder. On the server it is <c>/</c>: the account is confined to it.</summary>
	public string Root
		=> Fixture.RootDirectory;

	public static async Task<FtpTestServer> StartAsync(FtpServerOptions? options = null)
		=> new(await FtpServerFixture.StartAsync(options).ConfigureAwait(false));

	/// <summary>The local path of <paramref name="relative"/> inside the served folder.</summary>
	public string Path(string relative)
		=> System.IO.Path.Combine(Root, relative);

	/// <summary>The path of <paramref name="relative"/> as the session addresses it.</summary>
	public static string Remote(string relative)
		=> "/" + relative.Replace('\\', '/').TrimStart('/');

	/// <summary>The fingerprint of the server's certificate in the format of the library (<c>SHA256:...</c>).</summary>
	public string ServerFingerprint
	{
		get
		{
			using X509Certificate2 certificate = X509Certificate2.CreateFromPem(Fixture.Pki!.ServerCertificatePem);

			return FtpCertificateFingerprint.Compute(certificate);
		}
	}

	/// <summary>
	/// The options that reach the server the way an application would: the encryption that the server was started for, its certificate authority as the only trusted one and the name
	/// the certificate carries (it has no address, so a client that dials <c>127.0.0.1</c> has to name the server).
	/// </summary>
	/// <param name="trustAuthority">False leaves the authorities of the operating system as the trusted ones, which do not know the test authority.</param>
	/// <param name="nameTheServer">False leaves the name to be verified as the host that is dialed.</param>
	public FtpConnectionOptions Connection(
		FtpEncryption? encryption = null,
		bool trustAuthority = true,
		bool nameTheServer = true,
		IReadOnlyCollection<string>? pins = null,
		string? password = null,
		int? port = null,
		ILogger? logger = null,
		TimeSpan? connectTimeout = null,
		bool requirePinned = false)
	{
		FtpEncryption chosen = encryption ?? Fixture.Options.Mode switch
		{
			FtpServerMode.Plain => FtpEncryption.None,
			FtpServerMode.Implicit => FtpEncryption.Implicit,
			_ => FtpEncryption.Explicit,
		};

		return new FtpConnectionOptions
		{
			Host = FtpServerFixture.Host,
			Port = port ?? Fixture.Port,
			UserName = FtpServerFixture.UserName,
			Password = password ?? Fixture.Password,
			Encryption = chosen,
			ServerName = nameTheServer && Fixture.Pki is not null ? Fixture.CertificateName : null,
			RootCertificates = trustAuthority && Fixture.Pki is not null ? [Fixture.Pki.CreateRootCertificate()] : null,
			TrustedCertificateFingerprints = pins,
			RequirePinnedCertificate = requirePinned,
			ConnectTimeout = connectTimeout ?? TimeSpan.FromSeconds(15),
			Logger = logger,
		};
	}

	public Task<FtpSession> ConnectAsync(CancellationToken cancellationToken, FtpOptions? options = null, ILogger? logger = null)
		=> FtpSession.ConnectAsync(Connection(logger: logger), options ?? QuietOptions, cancellationToken);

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

	public static long Length(string path)
		=> new FileInfo(path).Length;

	public static byte[] Sha256(string path)
	{
		using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

		return SHA256.HashData(stream);
	}

	public ValueTask DisposeAsync()
		=> Fixture.DisposeAsync();
}
