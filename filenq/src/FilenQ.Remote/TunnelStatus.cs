// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using FilenQ.Profiles.Endpoints;

namespace FilenQ.Remote;

/// <summary>Where a tunnel that the <see cref="TunnelManager"/> knows stands. A tunnel that is not started, or was stopped, is not known to it at all.</summary>
public enum TunnelState
{
	/// <summary>The connection to the SSH server is being made. A question about the key of the server or about a password may be waiting for the person.</summary>
	Starting = 0,

	/// <summary>The port listens, and what reaches it is forwarded to the service.</summary>
	Running,

	/// <summary>
	/// The tunnel could not be started, or lost its connection. Nothing listens. <see cref="TunnelStatus.Problem"/> says why. It stays in the list until it is started again or stopped,
	/// so that a failure that nobody was looking at is still there to be read.
	/// </summary>
	Faulted,
}

/// <summary>What the tunnel manager knows of one tunnel at one moment. Nothing in it is a secret: a tunnel has none.</summary>
/// <param name="Tunnel">The identity of the tunnel: the host that holds it and its endpoint.</param>
/// <param name="HostName">The name of the host that holds the tunnel.</param>
/// <param name="Name">The name of the tunnel, when it has one.</param>
/// <param name="Target">The service as the SSH server connects to it, <c>host:port</c> (an IPv6 address in brackets).</param>
/// <param name="Through">The SSH login that the tunnel goes through, as <see cref="SshLogins.Label"/> writes it; <see langword="null"/> when the login could not be found.</param>
/// <param name="State">Where the tunnel stands.</param>
/// <param name="Local">The address of this computer that listens, always a loopback address; <see langword="null"/> unless <paramref name="State"/> is <see cref="TunnelState.Running"/>.</param>
/// <param name="Problem">Why the tunnel is faulted, in words that are safe to show; <see langword="null"/> unless <paramref name="State"/> is <see cref="TunnelState.Faulted"/>.</param>
/// <param name="Reason">Why the tunnel could not be started; <see langword="null"/> when it is not faulted, and when it was lost after it had been started (<paramref name="Problem"/> says so).</param>
public sealed record TunnelStatus(
	EndpointRef Tunnel,
	string HostName,
	string? Name,
	string Target,
	string? Through,
	TunnelState State,
	IPEndPoint? Local,
	string? Problem,
	RemoteConnectionFailure? Reason);

/// <summary>A tunnel started, changed its state or stopped.</summary>
/// <param name="Tunnel">The identity of the tunnel.</param>
/// <param name="Status">What the tunnel is now; <see langword="null"/> when it was stopped and is no longer known.</param>
public sealed class TunnelChangedEventArgs(EndpointRef tunnel, TunnelStatus? status) : EventArgs
{
	public EndpointRef Tunnel { get; } = tunnel;

	public TunnelStatus? Status { get; } = status;
}
