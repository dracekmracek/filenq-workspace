// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles.Secrets;

namespace FilenQ.Profiles.Endpoints;

/// <summary>How an FTP endpoint protects the connection. The same three choices as the FTP library offers; there is no mode that tries encryption and goes on without it.</summary>
public enum FtpSecurity
{
	/// <summary>FTPS with explicit TLS (RFC 4217), usually on port 21: TLS is requested before the user name and the password are sent. A server that does not offer it is refused.</summary>
	ExplicitTls = 0,

	/// <summary>FTPS that is encrypted from the first byte, usually on port 990.</summary>
	ImplicitTls = 1,

	/// <summary>
	/// No encryption at all: the password, every name and every byte of every file cross the network where anyone on the way can read and change them. A deliberate decision per
	/// endpoint that the user interface must show, because it weakens the connection; nothing chooses it on its own.
	/// </summary>
	None = 2,
}

/// <summary>An FTP or FTPS login: a server that offers files only. The account is its own, as with every endpoint: an SSH login of the same host is not assumed to work.</summary>
public sealed record FtpEndpoint : ProfileEndpoint
{
	public FtpEndpoint()
	{
		Port = 21;
	}

	private protected override string KindName
		=> "ftp";

	/// <summary>How the connection is protected. <see cref="FtpSecurity.ExplicitTls"/> unless the user decided otherwise.</summary>
	public FtpSecurity Security { get; init; } = FtpSecurity.ExplicitTls;

	/// <summary>The password of the account. Empty: ask at connection time. An anonymous login is the user name <c>anonymous</c> with whatever password the server asks for.</summary>
	public SecretRef? Password { get; init; }

	/// <summary>The name that the server's certificate must list, when it is not the address: a server that is reached by its IP address, or by a name that its certificate does not list.</summary>
	public string? ServerName { get; init; }

	/// <summary>
	/// Path of a file (PEM) with the certificate of the authority that signed the server's certificate, for a server of a private authority. The file stays where the user keeps it; the profile
	/// stores the path only. When it is set, only that authority is trusted for this endpoint.
	/// </summary>
	public string? RootCertificatePath { get; init; }

	/// <summary>Pinned fingerprint of the server's certificate in the form <c>SHA256:&lt;base64&gt;</c>; a connection to another certificate is refused. It takes the place of the checks of the chain and of the names.</summary>
	public string? CertificatePin { get; init; }

	/// <summary>The folder that the file view opens on the server.</summary>
	public string? DefaultRemoteFolder { get; init; }

	public override IReadOnlyList<SecretRef> GetSecretReferences()
		=> Password is { } password ? [password] : [];
}
