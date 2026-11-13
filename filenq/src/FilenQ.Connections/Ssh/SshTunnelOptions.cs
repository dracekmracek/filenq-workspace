// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using FilenQ.Connections.HostKeys;
using Microsoft.Extensions.Logging;

namespace FilenQ.Connections.Ssh;

/// <summary>Configuration of a local-port-forwarding SSH tunnel (equivalent to <c>ssh -L</c>).</summary>
public sealed class SshTunnelOptions
{
	/// <summary>SSH server (bastion) host name or IP literal.</summary>
	public required string Host { get; init; }

	public int Port { get; init; } = 22;

	public required string UserName { get; init; }

	public required SshAuthentication Authentication { get; init; }

	/// <summary>Trusted host keys. Unknown or changed keys fail the connection; see <see cref="SshHostKeyVerificationException"/>.</summary>
	public required IHostKeyStore HostKeys { get; init; }

	/// <summary>
	/// Optional <c>SHA256:...</c> fingerprints. When set, only a pinned key is trusted and <see cref="HostKeys"/>
	/// is not consulted (for hosts whose fingerprint was obtained out of band).
	/// </summary>
	public IReadOnlyCollection<string>? PinnedHostKeyFingerprints { get; init; }

	/// <summary>Destination as seen from the SSH server, e.g. the database host and port.</summary>
	public required string RemoteHost { get; init; }

	public required int RemotePort { get; init; }

	/// <summary>Local listen address. Defaults to loopback; anything else needs <see cref="AllowNonLoopbackLocalAddress"/>.</summary>
	public IPAddress LocalAddress { get; init; } = IPAddress.Loopback;

	/// <summary>Local listen port. 0 selects a free ephemeral port, reported by <see cref="SshTunnel.LocalEndPoint"/>.</summary>
	public int LocalPort { get; init; }

	/// <summary>Exposing the forwarded service beyond this machine is a deliberate, explicit opt-in.</summary>
	public bool AllowNonLoopbackLocalAddress { get; init; }

	/// <summary>Allows servers that only offer the SHA-1 based <c>ssh-rsa</c> host key signature. Off by default.</summary>
	public bool AllowLegacySha1HostKeys { get; init; }

	public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(15);

	/// <summary>SSH keep-alive period used to detect a dead connection. <see cref="TimeSpan.Zero"/> disables keep-alives.</summary>
	public TimeSpan KeepAliveInterval { get; init; } = TimeSpan.FromSeconds(30);

	public ILogger? Logger { get; init; }

	internal void Validate()
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(Host);
		ArgumentException.ThrowIfNullOrWhiteSpace(UserName);
		ArgumentException.ThrowIfNullOrWhiteSpace(RemoteHost);
		ArgumentNullException.ThrowIfNull(Authentication);
		ArgumentNullException.ThrowIfNull(HostKeys);
		ArgumentNullException.ThrowIfNull(LocalAddress);

		ArgumentOutOfRangeException.ThrowIfLessThan(Port, 1);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(Port, 65535);
		ArgumentOutOfRangeException.ThrowIfLessThan(RemotePort, 1);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(RemotePort, 65535);
		ArgumentOutOfRangeException.ThrowIfLessThan(LocalPort, 0);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(LocalPort, 65535);

		if (ConnectTimeout <= TimeSpan.Zero || ConnectTimeout > TimeSpan.FromMinutes(5))
			throw new ArgumentOutOfRangeException(nameof(ConnectTimeout), "The connect timeout must be between 0 and 5 minutes.");

		if (KeepAliveInterval < TimeSpan.Zero || (KeepAliveInterval > TimeSpan.Zero && KeepAliveInterval < TimeSpan.FromMilliseconds(500)))
			throw new ArgumentOutOfRangeException(nameof(KeepAliveInterval), "The keep-alive interval must be zero (disabled) or at least 500 ms.");

		if (!AllowNonLoopbackLocalAddress && !IPAddress.IsLoopback(LocalAddress))
			throw new ArgumentException("Binding the tunnel to a non-loopback address exposes the forwarded service to the network and must be enabled explicitly.", nameof(LocalAddress));

		if (PinnedHostKeyFingerprints is not null)
		{
			foreach (string pin in PinnedHostKeyFingerprints)
			{
				if (!HostKeyPolicy.IsValidFingerprint(pin))
					throw new ArgumentException("Pinned host key fingerprints must use the 'SHA256:<base64>' format.", nameof(PinnedHostKeyFingerprints));
			}
		}
	}
}
