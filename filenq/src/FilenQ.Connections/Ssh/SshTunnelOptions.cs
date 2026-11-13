// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;

namespace FilenQ.Connections.Ssh;

/// <summary>
/// Configuration of a local-port-forwarding SSH tunnel (equivalent to <c>ssh -L</c>): the connection to the SSH server (<see cref="SshConnectionOptions"/>)
/// and the forwarded port.
/// </summary>
public sealed class SshTunnelOptions : SshConnectionOptions
{
	/// <summary>Destination as seen from the SSH server, e.g. the database host and port.</summary>
	public required string RemoteHost { get; init; }

	public required int RemotePort { get; init; }

	/// <summary>Local listen address. Defaults to loopback; anything else needs <see cref="AllowNonLoopbackLocalAddress"/>.</summary>
	public IPAddress LocalAddress { get; init; } = IPAddress.Loopback;

	/// <summary>Local listen port. 0 selects a free ephemeral port, reported by <see cref="SshTunnel.LocalEndPoint"/>.</summary>
	public int LocalPort { get; init; }

	/// <summary>Exposing the forwarded service beyond this machine is a deliberate, explicit opt-in.</summary>
	public bool AllowNonLoopbackLocalAddress { get; init; }

	internal override void Validate()
	{
		base.Validate();

		ArgumentException.ThrowIfNullOrWhiteSpace(RemoteHost);
		ArgumentNullException.ThrowIfNull(LocalAddress);

		ArgumentOutOfRangeException.ThrowIfLessThan(RemotePort, 1);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(RemotePort, 65535);
		ArgumentOutOfRangeException.ThrowIfLessThan(LocalPort, 0);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(LocalPort, 65535);

		if (!AllowNonLoopbackLocalAddress && !IPAddress.IsLoopback(LocalAddress))
			throw new ArgumentException("Binding the tunnel to a non-loopback address exposes the forwarded service to the network and must be enabled explicitly.", nameof(LocalAddress));
	}
}
