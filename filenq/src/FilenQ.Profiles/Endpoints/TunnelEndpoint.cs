// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles.Secrets;

namespace FilenQ.Profiles.Endpoints;

/// <summary>
/// A local port forward through an SSH login (<c>ssh -L</c>): a port of this computer that leads to a service that only the SSH server can reach, such as a remote desktop, a database
/// or the web page of a device. <see cref="ProfileEndpoint.Host"/> and <see cref="ProfileEndpoint.Port"/> name that service as the SSH server sees it; <see langword="null"/> for the host is the
/// address of the profile that holds the tunnel.
/// </summary>
/// <remarks>
/// The port listens on the loopback address of this computer only. There is no setting that exposes the forwarded service to the network: whatever can reach the port of a tunnel can use the
/// login that the tunnel goes through, so a person who needs that has to ask for it in a form that says so, and this version has none. A tunnel has no account and no secret of its own: the
/// login that it goes through has them.
/// </remarks>
public sealed record TunnelEndpoint : ProfileEndpoint
{
	private protected override string KindName
		=> "tunnel";

	/// <summary>The SSH login to go through. It may belong to another host (a bastion); the store checks that it exists and is an SSH login.</summary>
	public required EndpointRef Via { get; init; }

	/// <summary>The port of this computer that listens. 0 takes a free port every time the tunnel is started.</summary>
	public int LocalPort { get; init; }

	public override IReadOnlyList<SecretRef> GetSecretReferences()
		=> [];
}
