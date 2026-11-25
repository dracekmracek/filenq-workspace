// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FilenQ.Connections.Certificates;
using FilenQ.Connections.HostKeys;
using FilenQ.Ftp;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Secrets;
using FilenQ.RemoteFiles;
using FilenQ.TestSupport;

namespace FilenQ.Remote.Tests;

internal sealed record FtpProfileContext(Guid ProfileId, Guid EndpointId, FtpEndpoint Base)
{
	public SecretRef Secret(SecretPurpose purpose)
		=> new(ProfileId, EndpointId, purpose);
}

/// <summary>Profiles with an FTP endpoint that reaches a test server (pyftpdlib, started by <see cref="FtpServerFixture"/>), and what a test needs to know about the server's certificate.</summary>
internal static class FtpTestProfiles
{
	public static Task<FtpServerFixture> StartAsync(FtpServerOptions? options = null)
		=> Integration.RequireAsync(() => FtpServerFixture.StartAsync(options));

	public static HostEndpoint EndpointOf(FtpServerFixture server)
		=> new(FtpServerFixture.Host, server.Port);

	/// <summary>
	/// A profile with one FTP endpoint that reaches <paramref name="server"/> the way the server was started for (explicit TLS, implicit TLS, or none), names the certificate the server carries
	/// (it has no address, so the endpoint names the server) and trusts no authority: the test authority is not known to the computer, which is how a certificate becomes a question.
	/// <paramref name="customize"/> changes the endpoint.
	/// </summary>
	public static (HostProfile Profile, FtpEndpoint Endpoint) Make(FtpServerFixture server, Func<FtpProfileContext, FtpEndpoint>? customize = null)
		=> MakeFor(
			server.Port,
			server.Options.Mode switch
			{
				FtpServerMode.Plain => FtpSecurity.None,
				FtpServerMode.Implicit => FtpSecurity.ImplicitTls,
				_ => FtpSecurity.ExplicitTls,
			},
			server.Pki is null ? null : server.CertificateName,
			customize);

	/// <summary>A profile with one FTP endpoint at the given port, for a test that needs no server (or one that is not there).</summary>
	public static (HostProfile Profile, FtpEndpoint Endpoint) MakeFor(int port, FtpSecurity security = FtpSecurity.ExplicitTls, string? serverName = null, Func<FtpProfileContext, FtpEndpoint>? customize = null)
	{
		Guid profileId = Guid.NewGuid();
		Guid endpointId = Guid.NewGuid();

		FtpEndpoint baseEndpoint = new()
		{
			Id = endpointId,
			Name = "files",
			Host = FtpServerFixture.Host,
			Port = port,
			UserName = FtpServerFixture.UserName,
			Security = security,
			ServerName = serverName,
		};

		FtpEndpoint endpoint = customize?.Invoke(new FtpProfileContext(profileId, endpointId, baseEndpoint)) ?? baseEndpoint;

		HostProfile profile = new()
		{
			Id = profileId,
			Name = TestProfiles.ProfileName,
			Address = FtpServerFixture.Host,
			Endpoints = [endpoint],
		};

		return (profile, endpoint);
	}

	/// <summary>The profile of <paramref name="server"/> with its password saved in the harness's vault, so that nobody is asked for it.</summary>
	public static async Task<(HostProfile Profile, FtpEndpoint Endpoint)> MakeWithSavedPasswordAsync(FtpServerFixture server, Harness harness, Func<FtpProfileContext, FtpEndpoint>? customize = null, string? password = null)
	{
		(HostProfile profile, FtpEndpoint endpoint) = Make(server, context =>
		{
			FtpEndpoint saved = context.Base with { Password = context.Secret(SecretPurpose.Password) };

			return customize?.Invoke(new FtpProfileContext(context.ProfileId, context.EndpointId, saved)) ?? saved;
		});

		await harness.Secrets.SetAsync(endpoint.Password!.Value, password ?? server.Password, CancellationToken.None);

		return (profile, endpoint);
	}

	/// <summary>Writes the certificate of the server's authority where a login can name it, and returns the path.</summary>
	public static string WriteAuthority(FtpServerFixture server, TempDirectory directory, string name = "authority.pem")
	{
		string path = directory.Combine(name);
		File.WriteAllText(path, server.Pki!.RootCertificatePem);

		return path;
	}

	/// <summary>
	/// Proves that a session works on the wire: a file is put into the folder of the server and the session lists it. The listing needs the login, the encryption that was asked for and a
	/// data connection, which a session that merely reports that it is connected does not prove (and the root folder is known without asking the server).
	/// </summary>
	public static async Task AssertWorksAsync(FtpServerFixture server, IRemoteFileSession session, CancellationToken cancellationToken)
	{
		string marker = $"works-{Guid.NewGuid():N}.txt";
		await File.WriteAllTextAsync(Path.Combine(server.RootDirectory, marker), "x", cancellationToken);

		List<string> names = [];

		await foreach (RemoteEntry entry in session.ListAsync("/", cancellationToken))
			names.Add(entry.Name);

		CollectionAssert.Contains(names, marker, "the session lists the folder of the server");
	}

	/// <summary>Asks the server something that needs the connection (a listing), which is how a session finds out that its connection is gone.</summary>
	public static async Task ListRootAsync(IRemoteFileSession session, CancellationToken cancellationToken)
	{
		await foreach (RemoteEntry unused in session.ListAsync("/", cancellationToken))
			_ = unused;
	}

	/// <summary>The fingerprint of the certificate of <paramref name="server"/>, as the stores and the pins write it.</summary>
	public static string Fingerprint(FtpServerFixture server)
	{
		using X509Certificate2 certificate = X509Certificate2.CreateFromPem(server.Pki!.ServerCertificatePem);

		return FtpCertificateFingerprint.Compute(certificate);
	}

	/// <summary>The fingerprint of a certificate that no server presents.</summary>
	public static string OtherFingerprint()
		=> FtpCertificateFingerprint.Compute(RandomNumberGenerator.GetBytes(64));

	/// <summary>True when the server was sent a user name or a password: what must never reach a server whose certificate was not trusted.</summary>
	public static bool LoggedIn(FtpServerFixture server)
		=> server.ReadCommands().Any(static command => command.StartsWith("USER", StringComparison.Ordinal) || command.StartsWith("PASS", StringComparison.Ordinal));

	public static TrustedCertificate Trusted(HostEndpoint host, string fingerprint)
		=> new(host, fingerprint, "CN=somebody else", Harness.Now.AddYears(1), Harness.Now.AddDays(-30));
}

/// <summary>A store of trusted certificates that cannot be used, like a file that is damaged.</summary>
internal sealed class BrokenCertificateStore : ICertificateStore
{
	private static CertificateStoreCorruptException Damaged()
		=> new("/test/trusted-certificates.json", "the test says so");

	public ValueTask<TrustedCertificate?> FindAsync(HostEndpoint host, CancellationToken cancellationToken)
		=> throw Damaged();

	public ValueTask<IReadOnlyList<TrustedCertificate>> ListAsync(CancellationToken cancellationToken)
		=> throw Damaged();

	public ValueTask AddAsync(TrustedCertificate certificate, CancellationToken cancellationToken)
		=> throw Damaged();

	public ValueTask<bool> RemoveHostAsync(HostEndpoint host, CancellationToken cancellationToken)
		=> throw Damaged();
}
