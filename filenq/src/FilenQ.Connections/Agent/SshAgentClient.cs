// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.Keys;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilenQ.Connections.Agent;

/// <summary>
/// A client of an SSH agent: a program that holds private keys and signs with them, so that the key never leaves it and is not needed in a file (OpenSSH's
/// <c>ssh-agent</c>, the OpenSSH agent service of Windows, the agents of password managers). It asks for the keys the agent holds and for a signature with one of them. Each request is
/// one exchange through the <see cref="ISshAgentTransport"/>; nothing is kept between two, so an agent that is restarted is found again at the next request.
/// </summary>
/// <remarks>
/// What the agent says is checked, not believed: the list is read strictly (<see cref="SshAgentProtocol"/>), and a signature must be of the kind that was asked for. The client
/// never writes to the agent anything but these two requests, so it cannot add, remove or lock keys.
/// </remarks>
public sealed class SshAgentClient
{
	/// <summary>The time an agent has to list its keys, unless the caller says another. Listing asks for no decision of a person.</summary>
	public static readonly TimeSpan DefaultListTimeout = TimeSpan.FromSeconds(10);

	/// <summary>
	/// The time an agent has to sign, unless the caller says another. It is long on purpose: an agent may ask the person to confirm the use of the key, to unlock a store, or to touch a
	/// security key, and the person is not quick.
	/// </summary>
	public static readonly TimeSpan DefaultSignTimeout = TimeSpan.FromSeconds(120);

	private readonly ISshAgentTransport _transport;
	private readonly ILogger _logger;
	private readonly TimeSpan _listTimeout;
	private readonly TimeSpan _signTimeout;

	/// <param name="transport">How the agent is reached.</param>
	/// <param name="logger">Receives counts, key types, fingerprints and failure reasons; never an address, a signature or what was signed.</param>
	/// <param name="listTimeout">The time the agent has to list its keys; <see cref="DefaultListTimeout"/> when null.</param>
	/// <param name="signTimeout">The time the agent has to sign; <see cref="DefaultSignTimeout"/> when null.</param>
	public SshAgentClient(ISshAgentTransport transport, ILogger? logger = null, TimeSpan? listTimeout = null, TimeSpan? signTimeout = null)
	{
		ArgumentNullException.ThrowIfNull(transport);

		_transport = transport;
		_logger = logger ?? NullLogger.Instance;
		_listTimeout = ValidateTimeout(listTimeout ?? DefaultListTimeout, nameof(listTimeout));
		_signTimeout = ValidateTimeout(signTimeout ?? DefaultSignTimeout, nameof(signTimeout));
	}

	/// <summary>Asks the agent for the keys it holds.</summary>
	/// <exception cref="SshAgentException">The agent cannot be reached, did not answer in time, refused, or answered with something that is not a list of keys.</exception>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
	public async Task<SshAgentIdentities> ListIdentitiesAsync(CancellationToken cancellationToken = default)
	{
		try
		{
			byte[] answer = await _transport.ExchangeAsync(SshAgentProtocol.RequestIdentities(), _listTimeout, cancellationToken).ConfigureAwait(false);
			SshAgentIdentities identities = SshAgentProtocol.ParseIdentities(answer);

			SshAgentLog.Listed(_logger, identities.Keys.Count, identities.Skipped);

			foreach (SshPublicKey key in identities.Keys)
				SshAgentLog.Holds(_logger, key.Algorithm, key.FingerprintSha256);

			return identities;
		}
		catch (SshAgentException ex)
		{
			SshAgentLog.Failed(_logger, ex.Reason);
			throw;
		}
	}

	/// <summary>Asks the agent to sign data with one of its keys.</summary>
	/// <param name="key">The key to sign with, as the agent lists it. A key in a security key (<c>sk-</c>) is not taken: asking for a touch cannot be tested here.</param>
	/// <param name="data">What to sign.</param>
	/// <param name="hash">Which hash an RSA key signs with; the default for every other key.</param>
	/// <param name="cancellationToken">Cancels the request.</param>
	/// <returns>The signature in the form that a login request carries: the name of the algorithm and the signature, each as an SSH string.</returns>
	/// <exception cref="ArgumentException"><paramref name="key"/> is not a key that is taken, <paramref name="hash"/> does not belong to it, or <paramref name="data"/> is empty or too long.</exception>
	/// <exception cref="SshAgentException">The agent cannot be reached, did not answer in time, refused, or answered with something that is not a signature of the kind that was asked for.</exception>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
	public async Task<byte[]> SignAsync(SshPublicKey key, ReadOnlyMemory<byte> data, SshAgentSignatureHash hash, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(key);

		if (key.Algorithm.StartsWith("sk-", StringComparison.Ordinal))
			throw new ArgumentException("A key that lives in a security key is not signed with here.", nameof(key));

		if (data.IsEmpty || data.Length > SshAgentProtocol.MaxSignedDataLength)
			throw new ArgumentException("There is nothing to sign, or it is too long.", nameof(data));

		string signatureAlgorithm = SshAgentProtocol.SignatureAlgorithm(key, hash);

		try
		{
			SshAgentLog.Signing(_logger, key.Algorithm, key.FingerprintSha256, signatureAlgorithm);

			byte[] request = SshAgentProtocol.SignRequest(key.AsSpan(), data.Span, hash);
			byte[] answer = await _transport.ExchangeAsync(request, _signTimeout, cancellationToken).ConfigureAwait(false);

			return SshAgentProtocol.ParseSignature(answer, key, hash);
		}
		catch (SshAgentException ex)
		{
			SshAgentLog.Failed(_logger, ex.Reason);
			throw;
		}
	}

	private static TimeSpan ValidateTimeout(TimeSpan timeout, string name)
		=> timeout > TimeSpan.Zero && timeout <= TimeSpan.FromHours(1)
			? timeout
			: throw new ArgumentOutOfRangeException(name, timeout, "The time must be positive, and no longer than an hour.");
}
