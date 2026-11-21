// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Sftp;

/// <summary>What <see cref="SftpSession.InstallPublicKeyAsync"/> found on the server, and did.</summary>
public enum SftpKeyInstallOutcome
{
	/// <summary>The key was added to the file.</summary>
	Installed,

	/// <summary>A line of the file lets the key in without options already. Nothing was changed.</summary>
	AlreadyInstalled,

	/// <summary>
	/// The key is in the file, but only on lines with options (<c>command=</c>, <c>from=</c>, <c>restrict</c> and the like), which may limit what the key can do. Nothing was changed:
	/// a plain line of the same key would take the limits away, which is for somebody who knows why they are there to decide.
	/// </summary>
	AlreadyInstalledWithOptions,
}

/// <summary>The result of installing a public key on a server.</summary>
/// <param name="Outcome">What was found and done.</param>
/// <param name="AuthorizedKeysPath">The file on the server that the key was looked for in and added to.</param>
/// <param name="CreatedSshFolder">The <c>.ssh</c> folder did not exist and was created (with the permissions that sshd wants).</param>
/// <param name="CreatedFile">The file did not exist and was created (with the permissions that sshd wants).</param>
/// <param name="ModesTooOpen">
/// The home folder, the <c>.ssh</c> folder or the file can be written by the group or by everybody. A server with the usual settings (<c>StrictModes</c>) then ignores the file, and
/// the key does not work until the permissions are tightened. Who owns the items is not looked at: the protocol of the library gives numbers, not names.
/// </param>
public sealed record SftpKeyInstallResult(
	SftpKeyInstallOutcome Outcome,
	string AuthorizedKeysPath,
	bool CreatedSshFolder,
	bool CreatedFile,
	bool ModesTooOpen);
