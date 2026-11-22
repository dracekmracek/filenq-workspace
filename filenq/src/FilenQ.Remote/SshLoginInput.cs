// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles.Endpoints;

namespace FilenQ.Remote;

/// <summary>
/// What a person decided about one secret of a login, the password or the passphrase of a key file: to be asked at every connection, or to have it
/// kept in the secret store.
/// </summary>
/// <param name="Save">
/// Keep the secret. <see langword="false"/> keeps nothing, and a secret that was kept is deleted when the login is saved.
/// </param>
/// <param name="Typed">
/// The secret that was typed. Empty (or <see langword="null"/>) keeps the one that is stored; a login that has none needs one to be typed. It
/// is ignored when <paramref name="Save"/> is <see langword="false"/>, and it is never trimmed, because a space can be part of a password.
/// </param>
/// <remarks><see cref="ToString"/> does not show <paramref name="Typed"/>, so that an input that is logged or shown by a debugger does not give the secret away.</remarks>
public readonly record struct SecretInput(bool Save, string? Typed = null)
{
	public override string ToString()
		=> !Save ? "Ask each time" : string.IsNullOrEmpty(Typed) ? "Keep the saved one" : "Save the typed one";
}

/// <summary>What the form of an SSH login does with the jump host of the login.</summary>
public enum SshJumpHostKind
{
	/// <summary>Leaves the jump host as it is: none for a new login.</summary>
	Keep = 0,

	/// <summary>The connection is made directly, without a jump host.</summary>
	None,

	/// <summary>The connection goes through another SSH login of a saved host.</summary>
	Login,
}

/// <summary>Whether, and through which saved SSH login, the connection of a login goes.</summary>
/// <param name="Kind">What to do.</param>
/// <param name="Login">The SSH login of a saved host to go through, for <see cref="SshJumpHostKind.Login"/>.</param>
public readonly record struct SshJumpHostInput(SshJumpHostKind Kind, EndpointRef Login = default)
{
	/// <summary>Keeps the jump host that the login has.</summary>
	public static SshJumpHostInput Keep => default;

	/// <summary>No jump host: the connection is direct.</summary>
	public static SshJumpHostInput None => new(SshJumpHostKind.None);

	/// <summary>Goes through the SSH login with this reference.</summary>
	public static SshJumpHostInput Through(EndpointRef login)
		=> new(SshJumpHostKind.Login, login);
}

/// <summary>
/// The entries of the form in which an SSH login of a host is added or changed. Text is as it was typed: the profile store trims it and writes an
/// address in its canonical form.
/// </summary>
public sealed record SshLoginInput
{
	/// <summary>Tells the logins of one host apart. Optional as long as the host has one SSH login.</summary>
	public string? Name { get; init; }

	/// <summary>The address of the server when it is not the address of the host. Empty uses the address of the host.</summary>
	public string? Host { get; init; }

	public int Port { get; init; } = SshLoginEditor.DefaultPort;

	/// <summary>The account. Empty asks for it at every connection.</summary>
	public string? UserName { get; init; }

	/// <summary>
	/// How to sign in. <see langword="null"/> keeps what the login has already (a new login signs in with a password), which is how a method that
	/// the editor does not offer is kept as it is.
	/// </summary>
	public SshAuthMethod? Method { get; init; }

	public SecretInput Password { get; init; }

	/// <summary>
	/// The private key file of a key login. For an agent login the file that names the one key of the agent to use (a public key file, or a private key file that has one next to it); empty offers every
	/// key of the agent. A login that signs in in another way keeps no file.
	/// </summary>
	public string? PrivateKeyPath { get; init; }

	public SecretInput KeyPassphrase { get; init; }

	public LegacySshAlgorithms LegacyAlgorithms { get; init; }

	/// <summary>The folder that opening the login shows first. Empty is the folder the server starts in.</summary>
	public string? DefaultRemoteFolder { get; init; }

	/// <summary>The SSH login that the connection goes through. The default keeps what the login has already (a new login goes straight to its server).</summary>
	public SshJumpHostInput JumpHost { get; init; }

	/// <summary>The entries that describe a login as it is, for an editor to start from.</summary>
	public static SshLoginInput From(SshEndpoint login)
	{
		ArgumentNullException.ThrowIfNull(login);

		return new()
		{
			Name = login.Name,
			Host = login.Host,
			Port = login.Port,
			UserName = login.UserName,
			Method = login.Authentication,
			Password = new(login.Password is not null),
			PrivateKeyPath = login.PrivateKeyPath,
			KeyPassphrase = new(login.KeyPassphrase is not null),
			LegacyAlgorithms = login.LegacyAlgorithms,
			DefaultRemoteFolder = login.DefaultRemoteFolder,
			JumpHost = login.JumpHost switch
			{
				null => SshJumpHostInput.None,
				{ IsEmpty: false } reference => SshJumpHostInput.Through(reference),
				_ => SshJumpHostInput.Keep,
			},
		};
	}
}
