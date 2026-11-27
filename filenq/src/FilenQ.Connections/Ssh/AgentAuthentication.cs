// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.Agent;
using FilenQ.Connections.Keys;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Renci.SshNet;

namespace FilenQ.Connections.Ssh;

/// <summary>
/// Public-key authentication with the keys of an SSH agent: the private key stays in the agent (a program that holds it, perhaps behind a passphrase or a password manager's vault) and
/// the agent signs for the connection. No key file is read, and no passphrase is asked for here; whatever the agent wants to know of the person, it asks itself.
/// </summary>
/// <remarks>
/// <para>
/// The agent is asked for its keys when the connection is prepared, before anything is sent to the server, so that no agent, a locked agent or an agent without a usable key fails at
/// once and says so (<see cref="SshConnectionFailureReason.AgentUnavailable"/>). The keys are then offered to the server one after the other, in the order the agent lists them, and
/// the agent signs only for the key that the server accepts. A key that lives in a security key (<c>sk-</c>) and a certificate are not offered.
/// </para>
/// <para>
/// A server allows only a few refused keys before it closes the connection (OpenSSH: six), and an RSA key is refused once for each of the two hashes it is offered with. An agent that holds
/// many keys therefore needs to be told which one to use (<c>onlyKeys</c> or <c>keyFile</c>), as OpenSSH's <c>IdentitiesOnly</c> does; a server that gave up before it reached the right
/// key is reported as <see cref="SshConnectionFailureReason.TooManyAttempts"/>.
/// </para>
/// </remarks>
public sealed class AgentAuthentication : SshAuthentication
{
	private readonly ISshAgentTransport? _transport;
	private readonly IReadOnlyList<SshPublicKey>? _onlyKeys;
	private readonly string? _keyFile;
	private readonly ILogger _logger;
	private readonly TimeSpan? _signTimeout;

	/// <param name="transport">How the agent is reached; the agent of this session (<see cref="SshAgentLocator.Locate"/>), found when the connection is prepared, when null.</param>
	/// <param name="onlyKeys">The keys to offer; every key of the agent that can be offered when null. A key that is not in the agent is not an error as long as another one is.</param>
	/// <param name="logger">Receives counts, key types, fingerprints and failure reasons of the agent; never an address, a signature or the data that was signed.</param>
	/// <param name="signTimeout">The time the agent has to sign; <see cref="SshAgentClient.DefaultSignTimeout"/> when null.</param>
	/// <param name="keyFile">
	/// A file that names the one key to use, read when the connection is prepared: a public key file (<c>.pub</c>), or a file that is not one and has a <c>.pub</c> file next to it,
	/// as the file of a private key has. Instead of <paramref name="onlyKeys"/>. A file that cannot be used fails the connection (<see cref="SshConnectionFailureReason.AgentUnavailable"/>)
	/// before anything is sent to the server.
	/// </param>
	/// <exception cref="ArgumentException"><paramref name="onlyKeys"/> is given and empty, <paramref name="keyFile"/> is given and blank, or both are given.</exception>
	public AgentAuthentication(ISshAgentTransport? transport = null, IReadOnlyCollection<SshPublicKey>? onlyKeys = null, ILogger? logger = null, TimeSpan? signTimeout = null, string? keyFile = null)
	{
		if (onlyKeys is { Count: 0 })
			throw new ArgumentException("A choice of keys names at least one key; pass null to offer every key of the agent.", nameof(onlyKeys));

		if (keyFile is not null)
			ArgumentException.ThrowIfNullOrWhiteSpace(keyFile);

		if (onlyKeys is not null && keyFile is not null)
			throw new ArgumentException("The keys to use are chosen by keys or by a file, not by both.", nameof(keyFile));

		_transport = transport;
		_onlyKeys = onlyKeys?.ToArray();
		_keyFile = keyFile;
		_logger = logger ?? NullLogger.Instance;
		_signTimeout = signTimeout;
	}

	/// <summary>
	/// Finds out, without contacting a server and without asking the agent to sign, whether this login can be tried at all: the agent can be reached, the file that names the key can be used, and
	/// the agent holds a key to offer. The answer does not depend on the server, so a caller can give it before the person is asked about a server that they have not seen.
	/// </summary>
	/// <exception cref="SshConnectionFailedException"><see cref="SshConnectionFailureReason.AgentUnavailable"/>: what is wrong is in the message, which never names a folder.</exception>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
	public async Task CheckAsync(CancellationToken cancellationToken = default)
		=> _ = await ResolveAsync(logOffer: false, cancellationToken).ConfigureAwait(false);

	internal override string WireName
		=> "publickey";

	internal override async ValueTask<PreparedAuthentication> PrepareAsync(string userName, CancellationToken cancellationToken)
	{
		(SshAgentClient client, IReadOnlyList<SshPublicKey> offered) = await ResolveAsync(logOffer: true, cancellationToken).ConfigureAwait(false);
		AgentKeySource[] sources = [.. offered.Select(key => new AgentKeySource(client, key, cancellationToken))];

		return new PreparedAuthentication(new PrivateKeyAuthenticationMethod(userName, sources), sources);
	}

	/// <summary>The agent and the keys to offer to the server, in the order of the agent; when there are none, the login cannot be tried and the exception says why.</summary>
	private async Task<(SshAgentClient Client, IReadOnlyList<SshPublicKey> Offered)> ResolveAsync(bool logOffer, CancellationToken cancellationToken)
	{
		// The choice comes first: a file that cannot be used is found out before the agent is bothered.
		IReadOnlyList<SshPublicKey>? chosen = _onlyKeys;

		if (chosen is null && _keyFile is not null)
			chosen = [await ReadChosenKeyAsync(_keyFile, cancellationToken).ConfigureAwait(false)];

		SshAgentClient client;
		SshAgentIdentities identities;

		try
		{
			client = new SshAgentClient(_transport ?? SshAgentLocator.Locate(), _logger, signTimeout: _signTimeout);
			identities = await client.ListIdentitiesAsync(cancellationToken).ConfigureAwait(false);
		}
		catch (SshAgentException ex)
		{
			throw new SshConnectionFailedException(SshConnectionFailureReason.AgentUnavailable, ex.Message, ex);
		}

		IReadOnlyList<SshPublicKey> offered = Choose(identities, chosen, out string? problem);

		if (logOffer)
		{
			SshAgentLog.Offering(
				_logger,
				offered.Count,
				identities.Keys.Count + identities.Skipped - offered.Count,
				chosen is null ? "certificates, keys in security keys and key types that are not taken" : "only the chosen key is offered");
		}

		if (offered.Count is 0)
			throw new SshConnectionFailedException(SshConnectionFailureReason.AgentUnavailable, problem ?? "The SSH agent has no key to offer.");

		return (client, offered);
	}

	/// <summary>The key that a file names: the key that the file holds, or, when it holds none, the key of the <c>.pub</c> file next to it (the file of a private key has one).</summary>
	/// <exception cref="SshConnectionFailedException">The file cannot be read, or neither it nor the file next to it holds a public key. The message names the file and never its folder.</exception>
	private static async Task<SshPublicKey> ReadChosenKeyAsync(string path, CancellationToken cancellationToken)
	{
		string name = Path.GetFileName(path);

		try
		{
			SshPublicKeyFileContent content = await SshPublicKeyFile.ReadAsync(path, cancellationToken).ConfigureAwait(false);

			if (content.Key is { } key)
				return key;

			string next = path + ".pub";

			if (!File.Exists(next))
				throw Unusable($"it is not a public key file ({content.Problem}) and there is no '{name}.pub' next to it.", name);

			SshPublicKeyFileContent beside = await SshPublicKeyFile.ReadAsync(next, cancellationToken).ConfigureAwait(false);

			return beside.Key ?? throw Unusable($"it is not a public key file ({beside.Problem}).", name + ".pub");
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
		{
			throw new SshConnectionFailedException(SshConnectionFailureReason.AgentUnavailable, $"The file '{name}' that names the key of the SSH agent to use cannot be read.", ex);
		}
	}

	private static SshConnectionFailedException Unusable(string why, string fileName)
		=> new(SshConnectionFailureReason.AgentUnavailable, $"The file '{fileName}' that names the key of the SSH agent to use cannot be used: {why}");

	/// <summary>The keys to offer, in the order of the agent, and when there are none, why.</summary>
	/// <param name="identities">What the agent lists.</param>
	/// <param name="onlyKeys">The keys that were chosen; <see langword="null"/> for any.</param>
	/// <param name="problem">When no key is left: what to tell the person. Never holds more than public key fingerprints.</param>
	internal static IReadOnlyList<SshPublicKey> Choose(SshAgentIdentities identities, IReadOnlyList<SshPublicKey>? onlyKeys, out string? problem)
	{
		problem = null;

		// A key in a security key asks for a touch, which cannot be tried here; it is left out, as is a certificate (the agent lists those too, and they are not in Keys).
		List<SshPublicKey> usable = [.. identities.Keys.Where(static key => !key.Algorithm.StartsWith("sk-", StringComparison.Ordinal))];
		int securityKeys = identities.Keys.Count - usable.Count;

		if (onlyKeys is not null)
		{
			List<SshPublicKey> chosen = [.. usable.Where(onlyKeys.Contains)];

			if (chosen.Count is 0)
			{
				problem = onlyKeys.Count is 1
					? $"The SSH agent does not hold the key that was chosen for this login ({onlyKeys[0].FingerprintSha256})."
					: "The SSH agent does not hold any of the keys that were chosen for this login.";
			}

			return chosen;
		}

		if (usable.Count is 0)
		{
			problem = (identities.Keys.Count, identities.Skipped) switch
			{
				(0, 0) => "The SSH agent holds no key. It may be locked, or no key was added to it.",
				(_, 0) when securityKeys > 0 => "The SSH agent holds only keys that live in a security key, which this version cannot use.",
				_ => "The SSH agent holds no key that this version can use: it can use Ed25519, ECDSA and RSA keys, but not certificates and keys in security keys.",
			};
		}

		return usable;
	}
}
