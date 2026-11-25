// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Secrets;

namespace FilenQ.Remote;

/// <summary>
/// The entries of the form in which an FTP login of a host is added or changed. Text is as it was typed: the profile store trims it and writes an address in its canonical form.
/// Every entry that the form shows is here, so an entry that is empty is an entry that was cleared, unlike the entries of an SSH login that the form does not show.
/// </summary>
public sealed record FtpLoginInput
{
	/// <summary>Tells the logins of one host apart. Optional as long as the host has one login.</summary>
	public string? Name { get; init; }

	/// <summary>The address of the server when it is not the address of the host. Empty uses the address of the host.</summary>
	public string? Host { get; init; }

	/// <summary>The port. <see cref="FtpLoginEditor.DefaultPortOf"/> is the usual one for the protection that was chosen.</summary>
	public int Port { get; init; } = FtpLoginEditor.DefaultPort;

	/// <summary>The account. Empty asks for it at every connection; <c>anonymous</c> is an anonymous login.</summary>
	public string? UserName { get; init; }

	/// <summary>How the connection is protected. <see langword="null"/> keeps what the login has already (a new login uses explicit TLS).</summary>
	public FtpSecurity? Security { get; init; }

	/// <summary>
	/// True when the person confirmed that this login sends its password and every file without encryption. Choosing <see cref="FtpSecurity.None"/> for a login that did not use it needs this; a login
	/// that uses no encryption already does not need it again to be changed in another way. It is never stored: it answers a question that is asked each time.
	/// </summary>
	public bool NoEncryptionConfirmed { get; init; }

	public SecretInput Password { get; init; }

	/// <summary>The name that the server's certificate must list, when it is not the address. Not kept for a login without encryption.</summary>
	public string? ServerName { get; init; }

	/// <summary>The file (PEM) with the certificate of the authority that signed the server's certificate. Not kept for a login without encryption.</summary>
	public string? RootCertificatePath { get; init; }

	/// <summary>The fingerprint of the server's certificate, <c>SHA256:</c> and 43 characters. Not kept for a login without encryption.</summary>
	public string? CertificatePin { get; init; }

	/// <summary>The folder that opening the login shows first. Empty is the folder the server starts in.</summary>
	public string? DefaultRemoteFolder { get; init; }

	/// <summary>The entries that describe a login as it is, for an editor to start from.</summary>
	public static FtpLoginInput From(FtpEndpoint login)
	{
		ArgumentNullException.ThrowIfNull(login);

		return new()
		{
			Name = login.Name,
			Host = login.Host,
			Port = login.Port,
			UserName = login.UserName,
			Security = login.Security,
			Password = new(login.Password is not null),
			ServerName = login.ServerName,
			RootCertificatePath = login.RootCertificatePath,
			CertificatePin = login.CertificatePin,
			DefaultRemoteFolder = login.DefaultRemoteFolder,
		};
	}
}
