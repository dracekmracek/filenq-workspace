// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net.Sockets;
using FilenQ.Connections.Agent;
using FilenQ.Connections.HostKeys;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Messages.Transport;

namespace FilenQ.Connections.Ssh;

/// <summary>An established SSH connection. Owns the SSH.NET client, the credential material and, when it was made through a jump host, the forward that carries it, until disposed.</summary>
internal sealed class SshConnection<TClient> : IDisposable
	where TClient : BaseClient
{
	private readonly PreparedAuthentication _authentication;
	private readonly SshRouteForward? _forward;
	private int _disposed;

	internal SshConnection(TClient client, PreparedAuthentication authentication, HostEndpoint endpoint, SshNegotiatedAlgorithms negotiated, SshRouteForward? forward)
	{
		Client = client;
		_authentication = authentication;
		_forward = forward;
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

		// After the client: closing the forward waits for the connections that still go through it, and the client was one of them.
		_forward?.Dispose();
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

		try
		{
			return await ConnectCoreAsync(options, endpoint, createClient, connectionLost, cancellationToken).ConfigureAwait(false);
		}
		catch (SshConnectionFailedException ex)
		{
			// A failure that was raised without knowing the server (a key that cannot be loaded, a missing password) is about this one.
			ex.Locate(endpoint);

			throw;
		}
	}

	private static async Task<SshConnection<TClient>> ConnectCoreAsync<TClient>(
		SshConnectionOptions options,
		HostEndpoint endpoint,
		Func<ConnectionInfo, TClient> createClient,
		Action<Exception> connectionLost,
		CancellationToken cancellationToken)
		where TClient : BaseClient
	{
		ILogger logger = options.Logger ?? NullLogger.Instance;

		SshConnectionLog.Connecting(logger, endpoint, options.UserName);

		IReadOnlyList<HostPublicKey> storedKeys = options.PinnedHostKeyFingerprints is { Count: > 0 }
			? []
			: await options.HostKeys.GetKeysAsync(endpoint, cancellationToken).ConfigureAwait(false);

		PreparedAuthentication authentication = await options.Authentication.PrepareAsync(options.UserName, cancellationToken).ConfigureAwait(false);

		TClient? client = null;
		SshRouteForward? forward = null;
		try
		{
			// Through a jump host the server is reached over a forward on this computer, but it stays the server at its own address: the host key below is
			// looked up for the endpoint, never for the forward.
			if (options.JumpRoute is { } route)
			{
				forward = route.OpenForward(endpoint);
				SshConnectionLog.ThroughJumpHost(logger, endpoint, route.Endpoint);
			}

			ConnectionInfo info = new(forward?.Host ?? endpoint.Host, forward?.Port ?? endpoint.Port, options.UserName, [.. authentication.Methods])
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

					// The socket and the key exchange were bound by the connect timeout; the login that follows may take longer, a person may be answering it.
					if (decision.IsTrusted && options.LoginTimeout is { } loginTimeout)
						info.Timeout = loginTimeout;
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
				throw ClassifyConnectFailure(ex, endpoint, options.UserName, verdict, logger, options.JumpRoute?.Endpoint);
			}

			// The login is over: what the connection asks of the server from now on (a channel, a subsystem) waits as long as every other connection does.
			if (options.LoginTimeout is not null)
				info.Timeout = options.ConnectTimeout;

			if (verdict is not { IsTrusted: true })
			{
				// Defense in depth: a connection must never proceed without a positive trust decision.
				SshConnectionLog.Failed(logger, endpoint, SshConnectionFailureReason.HostKeyRejected);

				throw verdict is null
					? new SshConnectionFailedException(SshConnectionFailureReason.HostKeyRejected, $"No host key decision was made for {endpoint}; the connection was refused.", server: endpoint)
					: new SshHostKeyVerificationException(endpoint, verdict);
			}

			SshNegotiatedAlgorithms negotiated = Describe(client.ConnectionInfo);
			LogEstablished(logger, endpoint, negotiated);

			SshConnection<TClient> established = new(client, authentication, endpoint, negotiated, forward);

			// Ownership of the forward passed to the connection.
			forward = null;

			return established;
		}
		catch
		{
			// SSH.NET teardown blocks on socket and channel shutdown; keep it off the caller's context.
			TClient? failed = client;
			SshRouteForward? abandoned = forward;
			await Task.Run(
				() =>
				{
					Release(failed, authentication);
					abandoned?.Dispose();
				},
				CancellationToken.None).ConfigureAwait(false);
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

	/// <param name="exception">What the connection attempt threw.</param>
	/// <param name="endpoint">The server that was to be reached.</param>
	/// <param name="userName">The user it was to log in as.</param>
	/// <param name="verdict">The decision about the host key, or <see langword="null"/> when none was received.</param>
	/// <param name="logger">Receives the failure.</param>
	/// <param name="jumpHost">The jump host the connection went through, if it did.</param>
	internal static SshConnectionFailedException ClassifyConnectFailure(Exception exception, HostEndpoint endpoint, string userName, HostKeyVerdict? verdict, ILogger logger, HostEndpoint? jumpHost = null)
	{
		SshConnectionFailedException result = exception switch
		{
			// A declined host key surfaces as an SSH.NET key exchange failure; report the real cause.
			_ when verdict is { IsTrusted: false } => new SshHostKeyVerificationException(endpoint, verdict, exception),

			// The login stopped the connection and said why: a person who gave no answer to the questions of the server, or a server that asked more than a client accepts.
			SshConnectionFailedException stopped => stopped,
			SshAuthenticationException => new SshConnectionFailedException(SshConnectionFailureReason.AuthenticationFailed, $"The SSH server {endpoint} rejected the credentials for user '{userName}'.", exception, endpoint),

			// The agent that signs for the login failed while the server was waiting; it says why in words of its own, which are safe to show (no address, no key material).
			SshAgentException => new SshConnectionFailedException(SshConnectionFailureReason.AgentUnavailable, exception.Message, exception, endpoint),

			// A server counts the credentials that it refuses and hangs up when the count is used up. It says so in words that differ from server to server, and a server that words it
			// differently is an ordinary failed connection here: the words only decide how the failure is named.
			SshConnectionException when verdict is { IsTrusted: true } && SaysTooManyAttempts(exception.Message) =>
				new SshConnectionFailedException(
					SshConnectionFailureReason.TooManyAttempts,
					$"The SSH server {endpoint} closed the connection after too many credentials were refused for user '{userName}'. Every key that it does not know counts as one, so an SSH agent that holds many keys can use them all up before the right key is tried.",
					exception,
					endpoint),
			SshOperationTimeoutException or TimeoutException => new SshConnectionFailedException(SshConnectionFailureReason.ConnectTimeout, $"Connecting to SSH server {endpoint} timed out.", exception, endpoint),

			// Without a host key the negotiation never got as far as the server's identity: the two sides share no algorithm.
			SshConnectionException { DisconnectReason: DisconnectReason.KeyExchangeFailed } when verdict is null =>
				new SshConnectionFailedException(SshConnectionFailureReason.NoCommonAlgorithm, $"SSH server {endpoint} and this client share no key exchange, cipher, MAC or host key algorithm.", exception, endpoint),

			// Over a forward, a connection that ends before the server said anything is a jump host that did not connect on: SSH.NET sees an ordinary closed socket.
			_ when verdict is null && jumpHost is not null && IsClosedBeforeAnyAnswer(exception) =>
				new SshConnectionFailedException(
					SshConnectionFailureReason.ForwardFailed,
					$"The jump host {jumpHost} did not connect on to {endpoint}: it may not allow forwarding to it, or {endpoint} cannot be reached from it.",
					exception,
					endpoint),
			_ => new SshConnectionFailedException(SshConnectionFailureReason.ConnectionFailed, $"Could not establish an SSH connection to {endpoint}: {exception.GetType().Name}.", exception, endpoint),
		};

		SshConnectionLog.Failed(logger, endpoint, result.Reason);
		return result;
	}

	/// <summary>Whether a server says in its goodbye that it gave up on the credentials: OpenSSH ("Too many authentication failures"), Dropbear ("Max auth tries reached") and the like.</summary>
	private static bool SaysTooManyAttempts(string message)
		=> message.Contains("too many auth", StringComparison.OrdinalIgnoreCase)
			|| message.Contains("max auth tries", StringComparison.OrdinalIgnoreCase)
			|| message.Contains("maximum authentication", StringComparison.OrdinalIgnoreCase);

	/// <summary>
	/// Whether the socket was closed before the server said anything. It surfaces as an orderly end (SSH.NET: the connection was lost before an identification
	/// string arrived) or as a reset, depending on whether bytes of the client were still unread when the forward closed it.
	/// </summary>
	private static bool IsClosedBeforeAnyAnswer(Exception exception)
		=> exception is SshConnectionException { DisconnectReason: DisconnectReason.ConnectionLost }
			or SocketException { SocketErrorCode: SocketError.ConnectionReset or SocketError.ConnectionAborted }
			or IOException { InnerException: SocketException { SocketErrorCode: SocketError.ConnectionReset or SocketError.ConnectionAborted } };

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
