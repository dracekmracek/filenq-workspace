// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net.Sockets;
using FilenQ.Connections.HostKeys;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Messages.Transport;

namespace FilenQ.Connections.Ssh;

/// <summary>An established SSH connection. Owns the SSH.NET client and the credential material until disposed.</summary>
internal sealed class SshConnection<TClient> : IDisposable
	where TClient : BaseClient
{
	private readonly PreparedAuthentication _authentication;
	private int _disposed;

	internal SshConnection(TClient client, PreparedAuthentication authentication, HostEndpoint endpoint, SshNegotiatedAlgorithms negotiated)
	{
		Client = client;
		_authentication = authentication;
		Endpoint = endpoint;
		Negotiated = negotiated;
	}

	public TClient Client { get; }

	public HostEndpoint Endpoint { get; }

	public SshNegotiatedAlgorithms Negotiated { get; }

	/// <summary>Disconnects and releases everything. Blocks on socket and channel shutdown: call it off the UI thread.</summary>
	public void Dispose()
	{
		if (Interlocked.Exchange(ref _disposed, 1) is 1)
			return;

		SshConnector.Release(Client, _authentication);
	}
}

/// <summary>
/// The one place that connects to an SSH server. The host key is verified before any credential is sent: it is trusted only when
/// <see cref="HostKeyPolicy"/> says so, and this class never adds a key to the store (trusting a new key is the caller's explicit decision).
/// Tunnels, file transfers and terminals all connect here, so they cannot differ in how they treat the server's identity.
/// </summary>
internal static class SshConnector
{
	/// <summary>Connects, verifies the host key and authenticates.</summary>
	/// <param name="options">Validated by the caller.</param>
	/// <param name="createClient">Creates the SSH.NET client for the prepared connection info (<c>new SshClient(info)</c>, <c>new SftpClient(info)</c>).</param>
	/// <param name="connectionLost">Called when the established connection fails; may be called on an SSH.NET thread, also before this method returns.</param>
	/// <exception cref="SshHostKeyVerificationException">The host key is unknown, changed or not pinned. No credential was sent.</exception>
	/// <exception cref="SshConnectionFailedException">The connection could not be established.</exception>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled. All resources are released.</exception>
	internal static async Task<SshConnection<TClient>> ConnectAsync<TClient>(
		SshConnectionOptions options,
		Func<ConnectionInfo, TClient> createClient,
		Action<Exception> connectionLost,
		CancellationToken cancellationToken)
		where TClient : BaseClient
	{
		// A token that is already canceled must not cause any I/O.
		cancellationToken.ThrowIfCancellationRequested();

		HostEndpoint endpoint = new(options.Host, options.Port);
		ILogger logger = options.Logger ?? NullLogger.Instance;

		SshConnectionLog.Connecting(logger, endpoint, options.UserName);

		IReadOnlyList<HostPublicKey> storedKeys = options.PinnedHostKeyFingerprints is { Count: > 0 }
			? []
			: await options.HostKeys.GetKeysAsync(endpoint, cancellationToken).ConfigureAwait(false);

		PreparedAuthentication authentication = await options.Authentication.PrepareAsync(options.UserName, cancellationToken).ConfigureAwait(false);

		TClient? client = null;
		try
		{
			ConnectionInfo info = new(endpoint.Host, endpoint.Port, options.UserName, authentication.Method)
			{
				Timeout = options.ConnectTimeout,
			};

			SshAlgorithmPolicy.Apply(info, options.LegacyAlgorithms);

			client = createClient(info);
			client.KeepAliveInterval = options.KeepAliveInterval > TimeSpan.Zero ? options.KeepAliveInterval : Timeout.InfiniteTimeSpan;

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
					HostKeyVerdict decision = HostKeyPolicy.Evaluate(presented, storedKeys, options.PinnedHostKeyFingerprints);

					verdict = decision;
					SshConnectionLog.HostKeyDecision(logger, endpoint, decision.Trust, presented.KeyType, presented.FingerprintSha256);

					e.CanTrust = decision.IsTrusted;
				}
				catch (ArgumentException)
				{
					// Malformed key blob from the server: stays untrusted.
					e.CanTrust = false;
				}
			};

			client.ErrorOccurred += (_, e) => connectionLost(e.Exception);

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
				throw ClassifyConnectFailure(ex, endpoint, options.UserName, verdict, logger);
			}

			if (verdict is not { IsTrusted: true })
			{
				// Defense in depth: a connection must never proceed without a positive trust decision.
				SshConnectionLog.Failed(logger, endpoint, SshConnectionFailureReason.HostKeyRejected);

				throw verdict is null
					? new SshConnectionFailedException(SshConnectionFailureReason.HostKeyRejected, $"No host key decision was made for {endpoint}; the connection was refused.")
					: new SshHostKeyVerificationException(endpoint, verdict);
			}

			SshNegotiatedAlgorithms negotiated = Describe(client.ConnectionInfo);
			LogEstablished(logger, endpoint, negotiated);

			return new SshConnection<TClient>(client, authentication, endpoint, negotiated);
		}
		catch
		{
			// SSH.NET teardown blocks on socket and channel shutdown; keep it off the caller's context.
			TClient? failed = client;
			await Task.Run(() => Release(failed, authentication), CancellationToken.None).ConfigureAwait(false);
			throw;
		}
	}

	/// <summary>Disconnects (best effort) and disposes. Blocking.</summary>
	internal static void Release(BaseClient? client, PreparedAuthentication? authentication)
	{
		try
		{
			client?.Disconnect();
		}
		catch (Exception ex) when (ex is SshException or ObjectDisposedException or SocketException)
		{
			// The session may already be gone.
		}

		client?.Dispose();
		authentication?.Dispose();
	}

	private static SshNegotiatedAlgorithms Describe(ConnectionInfo info)
	{
		return new SshNegotiatedAlgorithms(
			KeyExchange: info.CurrentKeyExchangeAlgorithm ?? string.Empty,
			HostKey: info.CurrentHostKeyAlgorithm ?? string.Empty,
			ClientCipher: info.CurrentClientEncryption ?? string.Empty,
			ServerCipher: info.CurrentServerEncryption ?? string.Empty,
			ClientMac: info.CurrentClientHmacAlgorithm ?? string.Empty,
			ServerMac: info.CurrentServerHmacAlgorithm ?? string.Empty);
	}

	private static void LogEstablished(ILogger logger, HostEndpoint endpoint, SshNegotiatedAlgorithms negotiated)
	{
		SshConnectionLog.Connected(
			logger,
			endpoint,
			negotiated.KeyExchange,
			negotiated.ClientCipher,
			negotiated.ServerCipher,
			negotiated.ClientMac,
			negotiated.ServerMac,
			negotiated.HostKey);

		if (negotiated.LegacyInUse is { Count: > 0 } legacy)
			SshConnectionLog.LegacyAlgorithmsInUse(logger, endpoint, string.Join(", ", legacy));
	}

	internal static SshConnectionFailedException ClassifyConnectFailure(Exception exception, HostEndpoint endpoint, string userName, HostKeyVerdict? verdict, ILogger logger)
	{
		SshConnectionFailedException result = exception switch
		{
			// A declined host key surfaces as an SSH.NET key exchange failure; report the real cause.
			_ when verdict is { IsTrusted: false } => new SshHostKeyVerificationException(endpoint, verdict, exception),
			SshAuthenticationException => new SshConnectionFailedException(SshConnectionFailureReason.AuthenticationFailed, $"The SSH server {endpoint} rejected the credentials for user '{userName}'.", exception),
			SshOperationTimeoutException or TimeoutException => new SshConnectionFailedException(SshConnectionFailureReason.ConnectTimeout, $"Connecting to SSH server {endpoint} timed out.", exception),

			// Without a host key the negotiation never got as far as the server's identity: the two sides share no algorithm.
			SshConnectionException { DisconnectReason: DisconnectReason.KeyExchangeFailed } when verdict is null =>
				new SshConnectionFailedException(SshConnectionFailureReason.NoCommonAlgorithm, $"SSH server {endpoint} and this client share no key exchange, cipher, MAC or host key algorithm.", exception),
			_ => new SshConnectionFailedException(SshConnectionFailureReason.ConnectionFailed, $"Could not establish an SSH connection to {endpoint}: {exception.GetType().Name}.", exception),
		};

		SshConnectionLog.Failed(logger, endpoint, result.Reason);
		return result;
	}

	internal static void ObserveAbandoned(Task task)
	{
		// The handshake is abandoned when the caller cancels; make sure its eventual failure is observed.
		_ = task.ContinueWith(
			static t => _ = t.Exception,
			CancellationToken.None,
			TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
			TaskScheduler.Default);
	}
}
