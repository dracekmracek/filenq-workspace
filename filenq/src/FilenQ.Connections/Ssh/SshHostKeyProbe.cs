// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Renci.SshNet;

namespace FilenQ.Connections.Ssh;

/// <summary>
/// Asks an SSH server for its host key and nothing else: the connection is cut at the key, before a user name or any credential is sent. It lets an
/// application show the fingerprint of a server that is not trusted yet <i>before</i> it asks the person for a password, and lets a profile pin a key
/// that the person checked. The key is whatever the server presents; nothing about it is verified or stored here, and a key that was read this way is
/// not trusted until the person says so.
/// </summary>
public static class SshHostKeyProbe
{
	/// <summary>The time the server has to answer when the caller does not say.</summary>
	public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

	private const string ProbeUserName = "filenq-probe";

	/// <summary>Reads the host key of the server at <paramref name="endpoint"/>.</summary>
	/// <param name="endpoint">The server.</param>
	/// <param name="legacyAlgorithms">Old algorithms the server may need in order to get as far as presenting its key; the same opt-in as for a connection.</param>
	/// <param name="timeout">How long the server has to answer; <see cref="DefaultTimeout"/> when <see langword="null"/>.</param>
	/// <param name="logger">Receives the endpoint, the key type and the fingerprint.</param>
	/// <exception cref="SshConnectionFailedException">The server could not be reached, did not answer in time, shares no algorithm with this client, or presented no usable key.</exception>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled. Everything is released.</exception>
	public static Task<HostPublicKey> FetchAsync(
		HostEndpoint endpoint,
		SshLegacyAlgorithms legacyAlgorithms = SshLegacyAlgorithms.None,
		TimeSpan? timeout = null,
		ILogger? logger = null,
		CancellationToken cancellationToken = default)
		=> FetchAsync(endpoint, null, legacyAlgorithms, timeout, logger, cancellationToken);

	/// <summary>Reads the host key of the server at <paramref name="endpoint"/> as <see cref="FetchAsync(HostEndpoint, SshLegacyAlgorithms, TimeSpan?, ILogger?, CancellationToken)"/> does, over a connection through a jump host.</summary>
	/// <param name="endpoint">The server, as the jump host reaches it.</param>
	/// <param name="via">The jump host to go through; the server is reached directly when <see langword="null"/>.</param>
	/// <param name="legacyAlgorithms">Old algorithms the server may need in order to get as far as presenting its key; the same opt-in as for a connection.</param>
	/// <param name="timeout">How long the server has to answer; <see cref="DefaultTimeout"/> when <see langword="null"/>.</param>
	/// <param name="logger">Receives the endpoint, the key type and the fingerprint.</param>
	/// <exception cref="SshConnectionFailedException">The server could not be reached (or the jump host could not reach it), did not answer in time, shares no algorithm with this client, or presented no usable key.</exception>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled. Everything is released.</exception>
	public static async Task<HostPublicKey> FetchAsync(
		HostEndpoint endpoint,
		SshJumpRoute? via,
		SshLegacyAlgorithms legacyAlgorithms = SshLegacyAlgorithms.None,
		TimeSpan? timeout = null,
		ILogger? logger = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(endpoint);

		TimeSpan limit = timeout ?? DefaultTimeout;
		ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(limit, TimeSpan.Zero, nameof(timeout));

		// A token that is already canceled must not cause any I/O.
		cancellationToken.ThrowIfCancellationRequested();

		ILogger log = logger ?? NullLogger.Instance;
		SshConnectionLog.ProbingHostKey(log, endpoint);

		// The method is never used: the connection ends at the host key, before authentication starts.
		PasswordAuthenticationMethod method = new(ProbeUserName, string.Empty);
		SshRouteForward? forward = null;
		SshClient? client = null;

		try
		{
			forward = via?.OpenForward(endpoint);

			ConnectionInfo info = new(forward?.Host ?? endpoint.Host, forward?.Port ?? endpoint.Port, ProbeUserName, method) { Timeout = limit };
			SshAlgorithmPolicy.Apply(info, legacyAlgorithms);

			HostPublicKey? presented = null;
			client = new SshClient(info);

			client.HostKeyReceived += (_, e) =>
			{
				// Never trusted: the connection must end here, whatever the key is.
				e.CanTrust = false;

				try
				{
					presented = new HostPublicKey(e.HostKey);
				}
				catch (ArgumentException)
				{
					// A malformed key blob is no key.
				}
			};

			Task connect = client.ConnectAsync(cancellationToken);

			try
			{
				// WaitAsync guarantees prompt cancellation even if a handshake phase does not observe the token.
				await connect.WaitAsync(cancellationToken).ConfigureAwait(false);
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				SshConnector.ObserveAbandoned(connect);
				throw;
			}
			catch (Exception ex) when (presented is null)
			{
				throw SshConnector.ClassifyConnectFailure(ex, endpoint, ProbeUserName, verdict: null, log, via?.Endpoint);
			}
			catch (Exception) when (presented is not null)
			{
				// The expected end: the client refused the key, and that is all that was wanted.
			}

			if (presented is not { } key)
				throw new SshConnectionFailedException(SshConnectionFailureReason.ConnectionFailed, $"SSH server {endpoint} presented no usable host key.", server: endpoint);

			SshConnectionLog.HostKeyRead(log, endpoint, key.KeyType, key.FingerprintSha256);

			return key;
		}
		finally
		{
			// SSH.NET teardown blocks on socket shutdown; keep it off the caller's context.
			await Task.Run(
				() =>
				{
					SshConnector.Release(client, null);
					forward?.Dispose();
				},
				CancellationToken.None).ConfigureAwait(false);
			method.Dispose();
		}
	}
}
