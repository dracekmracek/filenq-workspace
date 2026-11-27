// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using Microsoft.Extensions.Logging;

namespace FilenQ.Connections.Ssh;

/// <summary>
/// What every component needs to connect to an SSH server: where it is, who connects and how, which host keys to trust, and which
/// old algorithms to tolerate. Tunnels, file transfers and terminals extend it with their own settings.
/// </summary>
public class SshConnectionOptions
{
	/// <summary>The most jump hosts a connection goes through.</summary>
	public const int MaxJumpHosts = 5;

	/// <summary>SSH server host name or IP literal.</summary>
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

	/// <summary>
	/// Old algorithms that this connection may use in addition to the modern ones. <see cref="SshLegacyAlgorithms.None"/> by default.
	/// A server that needs one fails with <see cref="SshConnectionFailureReason.NoCommonAlgorithm"/>; enabling the flag is the user's decision.
	/// </summary>
	public SshLegacyAlgorithms LegacyAlgorithms { get; init; }

	/// <summary>
	/// The open connection to a jump host to go through to reach this server (<c>ssh -J</c>), or <see langword="null"/> to connect directly. The connection
	/// to this server is a forward through the jump host, so the jump host must allow forwarding to it; this server is verified, authenticated and
	/// told apart exactly as when it is reached directly (its host key is the key of <see cref="Host"/> and <see cref="Port"/>, not of the jump host), and
	/// every setting of these options is about this server only. The route is borrowed: it stays the caller's and must be kept open until the connection has been
	/// made; the connection holds on to it for as long as it lives, so the caller may dispose its own handle then.
	/// </summary>
	public SshJumpRoute? JumpRoute { get; init; }

	/// <summary>
	/// How long connecting may take (the socket, the key exchange and, unless <see cref="LoginTimeout"/> says otherwise, the login), and how long the connection waits for an answer to what it asks of the
	/// server afterwards. 15 seconds by default.
	/// </summary>
	public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(15);

	/// <summary>
	/// How long the login may take, from the moment the host key of the server has arrived until the login is accepted, when that is longer than <see cref="ConnectTimeout"/>: a person who answers the
	/// questions of the server (<see cref="KeyboardInteractiveAuthentication"/>) needs more than 15 seconds, and the time of the person counts. <see langword="null"/> (the default) keeps
	/// <see cref="ConnectTimeout"/> for the whole login. The socket and the key exchange are always bound by <see cref="ConnectTimeout"/>, so that a server that does not answer is given up on as soon
	/// as it would be without questions, and once the login is accepted <see cref="ConnectTimeout"/> is the timeout of the connection again.
	/// </summary>
	public TimeSpan? LoginTimeout { get; init; }

	/// <summary>SSH keep-alive period used to detect a dead connection. <see cref="TimeSpan.Zero"/> disables keep-alives.</summary>
	public TimeSpan KeepAliveInterval { get; init; } = TimeSpan.FromSeconds(30);

	public ILogger? Logger { get; init; }

	internal virtual void Validate()
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(Host);
		ArgumentException.ThrowIfNullOrWhiteSpace(UserName);
		ArgumentNullException.ThrowIfNull(Authentication);
		ArgumentNullException.ThrowIfNull(HostKeys);

		ArgumentOutOfRangeException.ThrowIfLessThan(Port, 1);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(Port, 65535);

		if (ConnectTimeout <= TimeSpan.Zero || ConnectTimeout > TimeSpan.FromMinutes(5))
			throw new ArgumentOutOfRangeException(nameof(ConnectTimeout), "The connect timeout must be between 0 and 5 minutes.");

		if (LoginTimeout is { } loginTimeout && (loginTimeout < ConnectTimeout || loginTimeout > TimeSpan.FromMinutes(5)))
			throw new ArgumentOutOfRangeException(nameof(LoginTimeout), "The login timeout must be at least the connect timeout and at most 5 minutes.");

		if (KeepAliveInterval < TimeSpan.Zero || (KeepAliveInterval > TimeSpan.Zero && KeepAliveInterval < TimeSpan.FromMilliseconds(500)))
			throw new ArgumentOutOfRangeException(nameof(KeepAliveInterval), "The keep-alive interval must be zero (disabled) or at least 500 ms.");

		if ((LegacyAlgorithms & ~SshAlgorithmPolicy.AllFlags) is not SshLegacyAlgorithms.None)
			throw new ArgumentOutOfRangeException(nameof(LegacyAlgorithms), "The value contains a flag that is not defined.");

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
