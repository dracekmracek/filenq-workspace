// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles.Secrets;

namespace FilenQ.Profiles.Endpoints;

/// <summary>
/// A PostgreSQL database. The connection always verifies the server certificate and the server name (<c>FilenQ.Sql.PostgreSql</c> has no
/// option to weaken that), so this record has no TLS switch.
/// </summary>
public sealed record PostgreSqlEndpoint : ProfileEndpoint
{
	public PostgreSqlEndpoint()
	{
		Port = 5432;
	}

	private protected override string KindName
		=> "postgresql";

	/// <summary>The database to open.</summary>
	public required string Database { get; init; }

	/// <summary>The password of <see cref="ProfileEndpoint.UserName"/>. Empty: ask at connection time.</summary>
	public SecretRef? Password { get; init; }

	/// <summary>An SSH endpoint to forward the connection through. <see cref="ProfileEndpoint.Host"/> is then the address as seen from the SSH server.</summary>
	public EndpointRef? Tunnel { get; init; }

	/// <summary>Path of a PEM file with the certificate authority that signed the server certificate, for servers that use a private authority.</summary>
	public string? RootCertificatePath { get; init; }

	/// <summary>
	/// The name that the server certificate must carry, when it is not <see cref="ProfileEndpoint.Host"/>: a server that is reached by its address, or by a name that its
	/// certificate does not list. <see langword="null"/> means the host. The certificate is always checked against this name; there is no way to skip the check.
	/// </summary>
	public string? ServerName { get; init; }

	public override IReadOnlyList<SecretRef> GetSecretReferences()
		=> Password is { } password ? [password] : [];
}

/// <summary>How a SQL Server endpoint signs in.</summary>
public enum SqlServerAuthentication
{
	/// <summary>A SQL Server login with a password.</summary>
	SqlPassword = 0,

	/// <summary>The Windows account of the user who runs FilenQ; no account name and no secret are stored.</summary>
	WindowsIntegrated = 1,
}

/// <summary>
/// A SQL Server database. Encryption is mandatory and the server certificate is validated; there is no switch that trusts any certificate.
/// </summary>
public sealed record SqlServerEndpoint : ProfileEndpoint
{
	public SqlServerEndpoint()
	{
		Port = 1433;
	}

	private protected override string KindName
		=> "sqlserver";

	public SqlServerAuthentication Authentication { get; init; } = SqlServerAuthentication.SqlPassword;

	/// <summary>The named instance, when the server runs one.</summary>
	public string? Instance { get; init; }

	/// <summary>The database to open. <see langword="null"/> means the login's default database.</summary>
	public string? Database { get; init; }

	/// <summary>The password, for <see cref="SqlServerAuthentication.SqlPassword"/>. Empty: ask at connection time.</summary>
	public SecretRef? Password { get; init; }

	/// <summary>An SSH endpoint to forward the connection through.</summary>
	public EndpointRef? Tunnel { get; init; }

	public override IReadOnlyList<SecretRef> GetSecretReferences()
		=> Password is { } password ? [password] : [];
}
