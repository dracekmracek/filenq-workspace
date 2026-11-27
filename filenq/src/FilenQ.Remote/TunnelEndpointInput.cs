// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles.Endpoints;

namespace FilenQ.Remote;

/// <summary>
/// The entries of the form in which a tunnel of a host is added or changed. Text is as it was typed: the profile store trims it and writes an address in its canonical form. A tunnel has no
/// account and no secret, so there is nothing else to enter: the login that it goes through has them.
/// </summary>
public sealed record TunnelEndpointInput
{
	/// <summary>Tells the tunnels of one host apart. Optional as long as the host has one tunnel.</summary>
	public string? Name { get; init; }

	/// <summary>The service as the SSH server sees it, when it is not the host that holds the tunnel. Empty uses the address of that host.</summary>
	public string? Host { get; init; }

	/// <summary>The port of the service, 1 to 65535. There is no usual one: what a tunnel leads to is the person's to say.</summary>
	public int Port { get; init; }

	/// <summary>The port of this computer that listens, 1 to 65535; 0 takes a free port every time the tunnel is started. The tunnel listens on the loopback address only.</summary>
	public int LocalPort { get; init; }

	/// <summary>The SSH login to go through; one of <see cref="TunnelEndpointEditor.ViaChoices"/>.</summary>
	public EndpointRef Via { get; init; }

	/// <summary>The entries that describe a tunnel as it is, for an editor to start from.</summary>
	public static TunnelEndpointInput From(TunnelEndpoint tunnel)
	{
		ArgumentNullException.ThrowIfNull(tunnel);

		return new()
		{
			Name = tunnel.Name,
			Host = tunnel.Host,
			Port = tunnel.Port,
			LocalPort = tunnel.LocalPort,
			Via = tunnel.Via,
		};
	}
}
