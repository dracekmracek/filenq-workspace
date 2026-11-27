// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text.Json.Serialization;
using FilenQ.Profiles.Secrets;

namespace FilenQ.Profiles.Endpoints;

/// <summary>How an SSH endpoint proves who the user is.</summary>
public enum SshAuthMethod
{
	/// <summary>A password. The reference may be empty: the password is then asked for at connection time.</summary>
	Password = 0,

	/// <summary>A private key file, with an optional passphrase kept in the secret store.</summary>
	PrivateKey = 1,

	/// <summary>
	/// An SSH agent that speaks the protocol of the OpenSSH agent: the OpenSSH agent of Windows (its named pipe), the one of a Unix session (<c>SSH_AUTH_SOCK</c>) and password managers that
	/// offer the same. The private key stays in the agent and nothing secret is stored. Pageant, which has its own protocol, is not supported.
	/// </summary>
	Agent = 2,

	/// <summary>Keyboard-interactive prompts, answered at connection time; nothing is stored.</summary>
	KeyboardInteractive = 3,
}

/// <summary>
/// Old SSH algorithms that a server may still require. The default is <see cref="None"/>: a connection offers modern algorithms
/// only. Each flag is a deliberate, per-endpoint decision that the user interface must show, because it weakens the connection.
/// </summary>
[Flags]
public enum LegacySshAlgorithms
{
	None = 0,

	/// <summary>Diffie-Hellman key exchange with SHA-1 (<c>diffie-hellman-group1-sha1</c>, <c>-group14-sha1</c>, <c>-group-exchange-sha1</c>).</summary>
	DiffieHellmanSha1 = 1,

	/// <summary>The CBC ciphers <c>aes128-cbc</c>, <c>aes192-cbc</c> and <c>aes256-cbc</c>.</summary>
	CbcCiphers = 2,

	/// <summary>The cipher <c>3des-cbc</c>.</summary>
	TripleDesCbc = 4,

	/// <summary>The MAC <c>hmac-sha1</c> (also its <c>-etm</c> variant).</summary>
	HmacSha1 = 8,

	/// <summary>Host keys of type <c>ssh-rsa</c>, which are signed with SHA-1.</summary>
	RsaSha1HostKey = 16,
}

/// <summary>An SSH login. One endpoint serves the terminal, SFTP and tunnels to that host.</summary>
public sealed record SshEndpoint : ProfileEndpoint
{
	public SshEndpoint()
	{
		Port = 22;
	}

	private protected override string KindName
		=> "ssh";

	public SshAuthMethod Authentication { get; init; } = SshAuthMethod.Password;

	/// <summary>The password, when <see cref="Authentication"/> is <see cref="SshAuthMethod.Password"/>. Empty: ask at connection time.</summary>
	public SecretRef? Password { get; init; }

	/// <summary>
	/// Path of the private key file. The key stays where the user keeps it; the profile stores the path only. For <see cref="SshAuthMethod.Agent"/> it is optional and names the one key of
	/// the agent to use, by a public key file (<c>.pub</c>) or by a private key file that has one next to it: an agent that holds many keys would otherwise use up the tries that a server
	/// allows before the right key is reached. Empty offers every key of the agent.
	/// </summary>
	public string? PrivateKeyPath { get; init; }

	/// <summary>The passphrase of the private key, when it has one and the user chose to keep it.</summary>
	public SecretRef? KeyPassphrase { get; init; }

	/// <summary>
	/// The server asks questions after <see cref="Authentication"/> was accepted: the code of a second factor, for a server that requires a password, a key or an agent and then these (OpenSSH
	/// <c>AuthenticationMethods publickey,keyboard-interactive</c>). The questions are put to the person at connection time and nothing of the answers is kept. A server that does not ask
	/// them after the login is not asked for them. Not for <see cref="SshAuthMethod.KeyboardInteractive"/>, whose whole login is questions. The file has the property only when it is
	/// true, so the file of a person who has no such login is the one that an earlier build wrote.
	/// </summary>
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public bool ThenQuestions { get; init; }

	/// <summary>Old algorithms that this endpoint may use in addition to the modern ones. <see cref="LegacySshAlgorithms.None"/> unless the user decided otherwise.</summary>
	public LegacySshAlgorithms LegacyAlgorithms { get; init; }

	/// <summary>Pinned host key fingerprint in the form <c>SHA256:&lt;base64&gt;</c>; a connection to another key is refused.</summary>
	public string? HostKeyPin { get; init; }

	/// <summary>The folder that the file view opens on the server.</summary>
	public string? DefaultRemoteFolder { get; init; }

	/// <summary>An SSH endpoint to connect through first (ProxyJump). The chain is checked for cycles and for a maximum depth.</summary>
	public EndpointRef? JumpHost { get; init; }

	public override IReadOnlyList<SecretRef> GetSecretReferences()
	{
		List<SecretRef> references = [];

		if (Password is { } password)
			references.Add(password);

		if (KeyPassphrase is { } passphrase)
			references.Add(passphrase);

		return references;
	}
}
