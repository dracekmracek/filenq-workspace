// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Profiles.Endpoints;

namespace FilenQ.Profiles.Import;

/// <summary>Where a list of hosts to import comes from.</summary>
public enum ImportSource
{
	/// <summary>The client configuration of OpenSSH (<c>~/.ssh/config</c>).</summary>
	OpenSshConfig = 0,

	/// <summary>The saved sessions of PuTTY.</summary>
	PuTTY = 1,

	/// <summary>The saved sites of WinSCP.</summary>
	WinScp = 2,
}

/// <summary>The kind of login that a host of another program becomes.</summary>
public enum ImportProtocol
{
	/// <summary>An SSH login (it serves the terminal, SFTP and tunnels).</summary>
	Ssh = 0,

	/// <summary>An FTP or FTPS login.</summary>
	Ftp = 1,
}

/// <summary>What a person has to agree to before a plan is written, besides having seen it.</summary>
[Flags]
public enum ImportConsent
{
	/// <summary>The plan needs nothing beyond having been shown.</summary>
	None = 0,

	/// <summary>The plan adds FTP logins without encryption: their passwords and every file would cross the network as they are.</summary>
	PlainFtp = 1,
}

/// <summary>How much a remark about an imported host matters.</summary>
public enum ImportNoteKind
{
	/// <summary>Something that the person may want to know and that needs no action.</summary>
	Information = 0,

	/// <summary>Something of the other program's settings that FilenQ does not do the same way; the host works differently or not at all until it is looked at.</summary>
	Warning = 1,
}

/// <summary>A remark about a host that is about to be imported, or about the file that it comes from.</summary>
public sealed record ImportNote(ImportNoteKind Kind, string Message);

/// <summary>
/// One host as another program saved it, ready to become a profile: nothing in it has been looked up, tried or written anywhere, and no secret is in it (a password stays where it is and is
/// asked for at connection time).
/// </summary>
public sealed record ImportCandidate
{
	public required ImportSource Source { get; init; }

	/// <summary>The name that the other program shows: the alias of an OpenSSH configuration, the name of a PuTTY session or of a WinSCP site.</summary>
	public required string Name { get; init; }

	/// <summary>The address as the other program has it. It is checked and written in canonical form when a profile is made.</summary>
	public required string Address { get; init; }

	public ImportProtocol Protocol { get; init; }

	/// <summary>The port, or <see langword="null"/> for the port that is usual for the protocol.</summary>
	public int? Port { get; init; }

	public string? UserName { get; init; }

	/// <summary>How an SSH login proves who the user is. Meaningless for an FTP login.</summary>
	public SshAuthMethod Authentication { get; init; } = SshAuthMethod.Password;

	/// <summary>The private key file of an SSH login (the profile keeps the path only); an expanded, absolute path.</summary>
	public string? PrivateKeyPath { get; init; }

	/// <summary>How an FTP login protects the connection. Meaningless for an SSH login.</summary>
	public FtpSecurity FtpSecurity { get; init; }

	/// <summary>The folder that the file view opens on the server.</summary>
	public string? RemoteFolder { get; init; }

	/// <summary>The name of another candidate of the same list that this SSH login goes through first (ProxyJump), or <see langword="null"/>.</summary>
	public string? JumpHostName { get; init; }

	public ImmutableArray<ImportNote> Notes { get; init; } = [];
}

/// <summary>What a source offers: the hosts that can be imported, and what could not be.</summary>
/// <param name="Candidates">The hosts, in the order of the source.</param>
/// <param name="Notes">Remarks about the source as a whole and about the entries that are not hosts that can be imported (a wildcard section, an address that is not one, a protocol that has no login in FilenQ).</param>
public sealed record ImportScan(ImmutableArray<ImportCandidate> Candidates, ImmutableArray<ImportNote> Notes)
{
	public static ImportScan Empty { get; } = new([], []);
}
