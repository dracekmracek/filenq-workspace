// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Sftp;

namespace FilenQ.Remote;

/// <summary>How a person should take the outcome of putting a public key on a server.</summary>
public enum KeyInstallSeverity
{
	/// <summary>The key was added as asked.</summary>
	Success,

	/// <summary>Nothing needed to be done: the key was there.</summary>
	Informational,

	/// <summary>The key is on the server, or was added, and something may keep it from working.</summary>
	Warning,
}

/// <summary>
/// What a person is told after a public key was put on a server (<see cref="SftpSession.InstallPublicKeyAsync"/>): a title and a message that name the file, say what was
/// done and what was not, and warn about what can keep the key from working. The texts hold no key material and no secret; the path is the one of the file on the server.
/// </summary>
/// <param name="Severity">How to show it.</param>
/// <param name="Title">A short statement of the outcome.</param>
/// <param name="Message">What happened and what, if anything, to look at.</param>
public sealed record KeyInstallReport(KeyInstallSeverity Severity, string Title, string Message)
{
	private const string OpenModesWarning =
		"The home folder, the .ssh folder or the file lets the group or everybody write, and the SSH server then ignores the keys of the file (StrictModes). Take the write permission away from the group and the others.";

	/// <summary>Tells the outcome of an install. A warning about the permissions comes with every outcome when the server may ignore the file for them.</summary>
	/// <exception cref="ArgumentOutOfRangeException">The outcome is not one that exists.</exception>
	public static KeyInstallReport Describe(SftpKeyInstallResult result)
	{
		ArgumentNullException.ThrowIfNull(result);

		(KeyInstallSeverity severity, string title, string message) = result.Outcome switch
		{
			SftpKeyInstallOutcome.Installed => (KeyInstallSeverity.Success, "The key was installed", Installed(result)),
			SftpKeyInstallOutcome.AlreadyInstalled => (KeyInstallSeverity.Informational, "The key is on the server already", $"{result.AuthorizedKeysPath} has this key on a line of its own already, so nothing was changed."),
			SftpKeyInstallOutcome.AlreadyInstalledWithOptions => (KeyInstallSeverity.Warning, "The key is on the server, with options", WithOptions(result)),
			_ => throw new ArgumentOutOfRangeException(nameof(result), result.Outcome, "This outcome is not known."),
		};

		if (!result.ModesTooOpen)
			return new KeyInstallReport(severity, title, message);

		return new KeyInstallReport(KeyInstallSeverity.Warning, title, message + " " + OpenModesWarning);
	}

	private static string Installed(SftpKeyInstallResult result)
	{
		string text = $"The key was added as the last line of {result.AuthorizedKeysPath}.";

		if (result.CreatedSshFolder)
			text += " The folder .ssh did not exist and was made, for its owner only (0700).";

		if (result.CreatedFile)
			text += " The file did not exist and was made, for its owner only (0600).";

		return text + " A login with the private key that belongs to it should work now.";
	}

	private static string WithOptions(SftpKeyInstallResult result)
		=> $"{result.AuthorizedKeysPath} has this key, but only on a line that starts with options (such as command=, from= or restrict). Options can limit what a key may do, so a login with it may not work the way you expect. Nothing was changed: look at that line on the server.";
}
