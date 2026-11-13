// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Sockets;
using FilenQ.Connections.HostKeys;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace FilenQ.Connections.Ssh;

public enum SshTunnelState
{
	Starting,
	Running,

	/// <summary>The SSH connection was lost. The local listener is closed; create a new tunnel to continue.</summary>
	Faulted,

	Stopped,
}

public sealed class SshTunnelFaultedEventArgs(SshTunnelException exception) : EventArgs
{
	public SshTunnelException Exception { get; } = exception;
}

/// <summary>
/// A local port forward through an SSH server (<c>ssh -L</c>). The host key is verified before any credential is
/// sent: an unknown, changed or unpinned key fails with <see cref="SshHostKeyVerificationException"/>. The tunnel
/// never adds a key to <see cref="SshTunnelOptions.HostKeys"/>; trusting a new key is the caller's explicit decision.
/// </summary>
/// <remarks>
/// <para>
/// Known SSH.NET limitation (verified in its source and by test): when the SSH server refuses a forwarded channel
/// (destination refused the connection, or <c>PermitOpen</c> forbids it) no error is reported. The local connection is
/// simply closed. Code that talks through the tunnel must therefore treat an immediate end of stream during its own
/// protocol handshake as "the destination was unreachable through the tunnel".
/// </para>
/// <para>
/// Known SSH.NET limitation (read in its source, measured on macOS only; <c>docs/KNOWN_LIMITATIONS.md</c>, D5): the local
/// listener's backlog is five, and every open forwarded connection occupies one thread-pool thread for as long as it lives.
/// Once the open connections outnumber the pool's minimum thread count, each further one waits for the pool to add a thread
/// (about half a second each in the measurement), and a burst larger than the backlog can have connections reset. This library
/// does not change process-wide settings; a host that expects many connections should raise the pool's minimum thread count.
/// </para>
/// </remarks>
public sealed class SshTunnel : IAsyncDisposable
{
	private readonly SshTunnelOptions _options;
	private readonly HostEndpoint _endpoint;
	private readonly ILogger _logger;

	private SshClient? _client;
	private ForwardedPortLocal? _forward;
	private PreparedAuthentication? _authentication;
	private IPEndPoint? _localEndPoint;

	private int _state = (int)SshTunnelState.Starting;
	private int _disposed;
	private int _faultRaised;

	private SshTunnel(SshTunnelOptions options)
	{
		_options = options;
		_endpoint = new HostEndpoint(options.Host, options.Port);
		_logger = options.Logger ?? NullLogger.Instance;
	}

	/// <summary>Address the forwarded service is reachable on. Valid once <see cref="StartAsync"/> has completed.</summary>
	public IPEndPoint LocalEndPoint
		=> _localEndPoint ?? throw new InvalidOperationException("The tunnel is not running.");

	public SshTunnelState State
		=> (SshTunnelState)Volatile.Read(ref _state);

	/// <summary>Raised at most once when an established tunnel loses its SSH connection.</summary>
	public event EventHandler<SshTunnelFaultedEventArgs>? Faulted;

	/// <summary>Connects, verifies the host key, authenticates and starts listening locally.</summary>
	/// <exception cref="SshHostKeyVerificationException">The host key is unknown, changed or not pinned. No credential was sent.</exception>
	/// <exception cref="SshTunnelException">The tunnel could not be established.</exception>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled. All resources are released.</exception>
	public static async Task<SshTunnel> StartAsync(SshTunnelOptions options, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(options);
		options.Validate();

		SshTunnel tunnel = new(options);
		try
		{
			await tunnel.ConnectAsync(cancellationToken).ConfigureAwait(false);
			return tunnel;
		}
		catch
		{
			await tunnel.DisposeAsync().ConfigureAwait(false);
			throw;
		}
	}

	public async ValueTask DisposeAsync()
	{
		if (Interlocked.Exchange(ref _disposed, 1) is 1)
			return;

		// SSH.NET teardown blocks on socket and channel shutdown; keep it off the caller's context.
		await Task.Run(Teardown).ConfigureAwait(false);

		Volatile.Write(ref _state, (int)SshTunnelState.Stopped);
		SshTunnelLog.Closed(_logger, _endpoint);
	}

	private async Task ConnectAsync(CancellationToken cancellationToken)
	{
		// A token that is already canceled must not cause any I/O.
		cancellationToken.ThrowIfCancellationRequested();

		SshTunnelLog.Connecting(_logger, _endpoint, _options.UserName, _options.RemoteHost, _options.RemotePort);

		IReadOnlyList<HostPublicKey> storedKeys = _options.PinnedHostKeyFingerprints is { Count: > 0 }
			? []
			: await _options.HostKeys.GetKeysAsync(_endpoint, cancellationToken).ConfigureAwait(false);

		_authentication = await _options.Authentication.PrepareAsync(_options.UserName, cancellationToken).ConfigureAwait(false);

		ConnectionInfo info = new(_endpoint.Host, _endpoint.Port, _options.UserName, _authentication.Method)
		{
			Timeout = _options.ConnectTimeout,
		};

		RestrictHostKeyAlgorithms(info);

		SshClient client = new(info)
		{
			KeepAliveInterval = _options.KeepAliveInterval > TimeSpan.Zero ? _options.KeepAliveInterval : Timeout.InfiniteTimeSpan,
		};

		_client = client;

		// The host key arrives during key exchange, before user authentication. Declining it here aborts the
		// handshake without sending any credential.
		HostKeyVerdict? verdict = null;
		client.HostKeyReceived += (_, e) =>
		{
			// SSH.NET trusts the key by default; fail closed and only opt in on an explicit "trusted" verdict.
			e.CanTrust = false;

			try
			{
				HostPublicKey presented = new(e.HostKey);
				HostKeyVerdict decision = HostKeyPolicy.Evaluate(presented, storedKeys, _options.PinnedHostKeyFingerprints);

				verdict = decision;
				SshTunnelLog.HostKeyDecision(_logger, _endpoint, decision.Trust, presented.KeyType, presented.FingerprintSha256);

				e.CanTrust = decision.IsTrusted;
			}
			catch (ArgumentException)
			{
				// Malformed key blob from the server: stays untrusted.
				e.CanTrust = false;
			}
		};

		client.ErrorOccurred += (_, e) => OnConnectionLost(e.Exception);

		Task connect = client.ConnectAsync(cancellationToken);
		try
		{
			// WaitAsync guarantees prompt cancellation even if a handshake phase does not observe the token.
			await connect.WaitAsync(cancellationToken).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			ObserveAbandoned(connect);
			throw;
		}
		catch (Exception ex)
		{
			throw ClassifyConnectFailure(ex, verdict);
		}

		if (verdict is not { IsTrusted: true })
		{
			// Defense in depth: a connection must never proceed without a positive trust decision.
			throw verdict is null
				? new SshTunnelException(SshTunnelFailureReason.HostKeyRejected, $"No host key decision was made for {_endpoint}; the connection was refused.")
				: new SshHostKeyVerificationException(_endpoint, verdict);
		}

		StartForwarding(client);

		Volatile.Write(ref _state, (int)SshTunnelState.Running);
		SshTunnelLog.Running(_logger, _endpoint, _localEndPoint!);
	}

	private void StartForwarding(SshClient client)
	{
		ForwardedPortLocal forward = new(_options.LocalAddress.ToString(), (uint)_options.LocalPort, _options.RemoteHost, (uint)_options.RemotePort);
		_forward = forward;

		forward.Exception += (_, e) =>
		{
			Type errorType = e.Exception.GetType();
			SshTunnelLog.ForwardedConnectionFailed(_logger, _endpoint, errorType);
		};

		try
		{
			client.AddForwardedPort(forward);
			forward.Start();
		}
		catch (Exception ex) when (ex is SocketException or SshException or InvalidOperationException)
		{
			throw new SshTunnelException(SshTunnelFailureReason.ForwardingFailed, $"The local listener on {_options.LocalAddress}:{_options.LocalPort} could not be started: {ex.GetType().Name}.", ex);
		}

		_localEndPoint = new IPEndPoint(IPAddress.Parse(forward.BoundHost), (int)forward.BoundPort);
	}

	private void RestrictHostKeyAlgorithms(ConnectionInfo info)
	{
		// DSA is obsolete. SHA-1 RSA signatures are only offered when the caller explicitly opts in.
		info.HostKeyAlgorithms.Remove("ssh-dss");

		if (!_options.AllowLegacySha1HostKeys)
			info.HostKeyAlgorithms.Remove("ssh-rsa");
	}

	private SshTunnelException ClassifyConnectFailure(Exception exception, HostKeyVerdict? verdict)
	{
		SshTunnelException result = exception switch
		{
			// A declined host key surfaces as an SSH.NET key exchange failure; report the real cause.
			_ when verdict is { IsTrusted: false } => new SshHostKeyVerificationException(_endpoint, verdict, exception),
			SshAuthenticationException => new SshTunnelException(SshTunnelFailureReason.AuthenticationFailed, $"The SSH server {_endpoint} rejected the credentials for user '{_options.UserName}'.", exception),
			SshOperationTimeoutException or TimeoutException => new SshTunnelException(SshTunnelFailureReason.ConnectTimeout, $"Connecting to SSH server {_endpoint} timed out.", exception),
			_ => new SshTunnelException(SshTunnelFailureReason.ConnectionFailed, $"Could not establish an SSH connection to {_endpoint}: {exception.GetType().Name}.", exception),
		};

		SshTunnelLog.Failed(_logger, _endpoint, result.Reason);
		return result;
	}

	private void OnConnectionLost(Exception exception)
	{
		if (Volatile.Read(ref _disposed) is 1 || State is not SshTunnelState.Running)
			return;

		if (Interlocked.Exchange(ref _faultRaised, 1) is 1)
			return;

		Volatile.Write(ref _state, (int)SshTunnelState.Faulted);
		SshTunnelLog.Faulted(_logger, _endpoint, exception.GetType());

		SshTunnelException fault = new(SshTunnelFailureReason.ConnectionLost, $"The SSH connection to {_endpoint} was lost.", exception);

		// Close the local listener so clients fail fast instead of hanging on a dead tunnel. Off the SSH.NET event thread.
		_ = Task.Run(() =>
		{
			try
			{
				_forward?.Stop();
			}
			catch (Exception ex) when (ex is SshException or ObjectDisposedException or InvalidOperationException)
			{
				// Already torn down.
			}
		});

		Faulted?.Invoke(this, new SshTunnelFaultedEventArgs(fault));
	}

	private void Teardown()
	{
		try
		{
			_forward?.Stop();
		}
		catch (Exception ex) when (ex is SshException or ObjectDisposedException or InvalidOperationException)
		{
			// The session may already be gone.
		}

		try
		{
			_client?.Disconnect();
		}
		catch (Exception ex) when (ex is SshException or ObjectDisposedException or SocketException)
		{
			// Best-effort disconnect.
		}

		_forward?.Dispose();
		_client?.Dispose();
		_authentication?.Dispose();
	}

	private static void ObserveAbandoned(Task task)
	{
		// The handshake is abandoned when the caller cancels; make sure its eventual failure is observed.
		_ = task.ContinueWith(
			static t => _ = t.Exception,
			CancellationToken.None,
			TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
			TaskScheduler.Default);
	}
}
