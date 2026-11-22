// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.Agent;
using FilenQ.Connections.Keys;
using Renci.SshNet;
using Renci.SshNet.Security;

namespace FilenQ.Connections.Ssh;

/// <summary>
/// One key of an SSH agent, for SSH.NET to log in with: the public key goes to the server as it is, and every signature that the login needs is asked of the agent, which holds the
/// private key. The private key is never here.
/// </summary>
/// <remarks>
/// An RSA key can sign with two hashes and a server accepts one or the other, so it is offered with both, SHA-512 first (the SHA-1 signature of old <c>ssh-rsa</c> is not offered).
/// The server counts the key that it refuses once for each, which is why an agent with many RSA keys is better told which one to use.
/// </remarks>
internal sealed class AgentKeySource : IPrivateKeySource, IDisposable
{
	private volatile bool _disposed;

	/// <param name="client">The agent that holds the key.</param>
	/// <param name="key">The key, as the agent lists it. It is not a key of a security key (<c>sk-</c>).</param>
	/// <param name="cancellationToken">Ends a signature that is waited for when the connection is canceled.</param>
	public AgentKeySource(SshAgentClient client, SshPublicKey key, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(client);
		ArgumentNullException.ThrowIfNull(key);

		SshAgentSignatureHash[] hashes = key.Algorithm is "ssh-rsa"
			? [SshAgentSignatureHash.Sha512, SshAgentSignatureHash.Sha256]
			: [SshAgentSignatureHash.Default];

		Key = key;
		HostKeyAlgorithms = [.. hashes.Select(hash => new AgentHostAlgorithm(this, client, key, hash, cancellationToken))];
	}

	public SshPublicKey Key { get; }

	public IReadOnlyCollection<HostAlgorithm> HostKeyAlgorithms { get; }

	internal bool IsDisposed
		=> _disposed;

	public void Dispose()
		=> _disposed = true;
}

/// <summary>The way a key of an agent is offered to a server: the public key, and the signature that the agent makes.</summary>
internal sealed class AgentHostAlgorithm : HostAlgorithm
{
	private readonly AgentKeySource _owner;
	private readonly SshAgentClient _client;
	private readonly SshPublicKey _key;
	private readonly SshAgentSignatureHash _hash;
	private readonly CancellationToken _cancellationToken;
	private readonly byte[] _data;

	internal AgentHostAlgorithm(AgentKeySource owner, SshAgentClient client, SshPublicKey key, SshAgentSignatureHash hash, CancellationToken cancellationToken)
		: base(SshAgentProtocol.SignatureAlgorithm(key, hash))
	{
		_owner = owner;
		_client = client;
		_key = key;
		_hash = hash;
		_cancellationToken = cancellationToken;
		_data = key.AsSpan().ToArray();
	}

	/// <summary>The public key as the server expects it in a login request: the key type and the key, in the SSH wire form.</summary>
	public override byte[] Data
		=> _data;

	/// <summary>
	/// Has the agent sign. SSH.NET asks for the signature from the thread that logs in and waits for it there, so this waits as well; the agent's answer arrives on the
	/// threads of the pool and does not need the waiting one. A signature that is not made throws <see cref="SshAgentException"/>.
	/// </summary>
	public override byte[] Sign(byte[] data)
	{
		ArgumentNullException.ThrowIfNull(data);
		ObjectDisposedException.ThrowIf(_owner.IsDisposed, _owner);

		return _client.SignAsync(_key, data, _hash, _cancellationToken).GetAwaiter().GetResult();
	}

	/// <summary>An agent signs; it does not check anybody's signature. SSH.NET checks the signature of a server with the host key of the server, never with this.</summary>
	public override bool VerifySignature(byte[] data, byte[] signature)
		=> throw new NotSupportedException("A key of an SSH agent signs; it does not verify.");
}
