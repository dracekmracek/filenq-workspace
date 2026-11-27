// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text.Json.Serialization;
using FilenQ.Profiles.Secrets;

namespace FilenQ.Profiles.Endpoints;

/// <summary>
/// One way to reach a host: an SSH login, an FTP login, a Remote Desktop session, a database or a tunnel to a service. A host profile holds any number of them, and
/// each carries its own account and its own secret reference: the login of one service is never assumed to work for another.
/// </summary>
/// <remarks>
/// Endpoints are immutable. They are written to JSON with a <c>kind</c> discriminator; the value types of two endpoints compare
/// by reference as far as their collections go, so tests compare the JSON text.
/// </remarks>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind", UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FailSerialization)]
[JsonDerivedType(typeof(SshEndpoint), "ssh")]
[JsonDerivedType(typeof(FtpEndpoint), "ftp")]
[JsonDerivedType(typeof(RdpEndpoint), "rdp")]
[JsonDerivedType(typeof(PostgreSqlEndpoint), "postgresql")]
[JsonDerivedType(typeof(SqlServerEndpoint), "sqlserver")]
[JsonDerivedType(typeof(TunnelEndpoint), "tunnel")]
public abstract record ProfileEndpoint
{
	/// <summary>Identity of the endpoint inside its profile. Secret references and jump host references are built from it, so it never changes.</summary>
	public required Guid Id { get; init; }

	/// <summary>Optional name that tells several endpoints of one kind apart (for example <c>admin</c> and <c>deploy</c>).</summary>
	public string? Name { get; init; }

	/// <summary>
	/// Address of the service when it differs from the profile's address, for example a database server that is only visible from the
	/// SSH host. <see langword="null"/> means the profile's address.
	/// </summary>
	public string? Host { get; init; }

	/// <summary>TCP port. A new endpoint starts with the port that is usual for its kind.</summary>
	public int Port { get; init; }

	/// <summary>The account name. Account names are not secrets.</summary>
	public string? UserName { get; init; }

	/// <summary>Short kind name for messages (<c>ssh</c>, <c>ftp</c>, <c>rdp</c>, <c>postgresql</c>, <c>sqlserver</c>, <c>tunnel</c>). It is not a JSON property: the file's <c>kind</c> is the type discriminator.</summary>
	[JsonIgnore]
	public string Kind
		=> KindName;

	/// <summary>Private to this assembly on purpose: the set of endpoint kinds is closed, because the file format names each one.</summary>
	private protected abstract string KindName { get; }

	/// <summary>Every secret that this endpoint refers to. Used to check ownership and to clean up when an endpoint goes away.</summary>
	public abstract IReadOnlyList<SecretRef> GetSecretReferences();
}
