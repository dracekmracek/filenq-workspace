// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.Keys;
using FilenQ.Remote;
using System.Globalization;

namespace Files.App.Workspace.Remote
{
	/// <summary>
	/// The texts of the SSH key section of the details pane. As with <see cref="RemoteText"/>, FilenQ's own texts are not in the upstream resource file, so they are English
	/// only for now; this class is the single place to move them from.
	/// </summary>
	internal static class SshKeyText
	{
		public static string Title => "SSH keys";

		public static string CreateHeader => "Create a key";

		public static string KindHeader => "Type";

		public static string CommentHeader => "Comment";

		public static string PassphraseHeader => "Passphrase (optional)";

		public static string PassphraseRepeatHeader => "Repeat the passphrase";

		public static string FolderHeader => "Folder";

		public static string Browse => "Browse…";

		public static string FileNameHeader => "File name";

		public static string Generate => "Generate and save";

		public static string Generating => "Making the key…";

		public static string Stop => "Stop";

		public static string KindName(SshKeyKind kind)
			=> kind switch
			{
				SshKeyKind.Ed25519 => "Ed25519 (recommended)",
				SshKeyKind.Rsa3072 => "RSA, 3072 bits",
				SshKeyKind.Rsa4096 => "RSA, 4096 bits (takes a while)",
				SshKeyKind.EcdsaP256 => "ECDSA, P-256",
				SshKeyKind.EcdsaP384 => "ECDSA, P-384",
				SshKeyKind.EcdsaP521 => "ECDSA, P-521",
				_ => kind.ToString(),
			};

		public static string Problem(SshKeyFormProblem problem, SshKeyFileNameProblem? fileName)
			=> problem switch
			{
				SshKeyFormProblem.NoFolder => "Choose the folder to save the key in, as a full path.",
				SshKeyFormProblem.FileName => FileNameProblem(fileName),
				SshKeyFormProblem.CommentTooLong => string.Format(CultureInfo.CurrentCulture, "The comment has more than {0} characters.", SshKeyGenerator.MaxCommentLength),
				SshKeyFormProblem.CommentHasControlCharacter => "The comment has a line break or another control character in it.",
				SshKeyFormProblem.PassphraseTooShort => string.Format(CultureInfo.CurrentCulture, "A passphrase has at least {0} characters, as OpenSSH asks. Leave it empty for a key without one.", GeneratedSshKey.MinimumPassphraseLength),
				SshKeyFormProblem.PassphraseDiffers => "The two passphrases are not the same.",
				_ => string.Empty,
			};

		private static string FileNameProblem(SshKeyFileNameProblem? problem)
			=> problem switch
			{
				SshKeyFileNameProblem.Empty => "Type a name for the key file.",
				SshKeyFileNameProblem.NotAPlainName => "The name is a file name, without a folder: it has no slash or backslash and is not . or ..",
				SshKeyFileNameProblem.InvalidCharacter => "The name has a character that a file name cannot have on Windows (for example : * ? \" < > |), or it ends in a space or a dot.",
				SshKeyFileNameProblem.ReservedName => "Windows reserves this name for a device (CON, NUL, COM1 and so on). Choose another.",
				SshKeyFileNameProblem.LooksLikePublicKey => "The file of a private key does not end in .pub: that is the name of the public key, which is made next to it.",
				SshKeyFileNameProblem.TooLong => "The name is too long.",
				_ => "The name will not do.",
			};

		public static string FileExists(string fileName)
			=> string.Format(CultureInfo.CurrentCulture, "A file named {0} (or {0}.pub) is in this folder already. Nothing was replaced; choose another name.", fileName);

		public static string SaveFailed => "The key could not be saved. Nothing was left behind; check that the folder can be written to and has room.";

		public static string MakeFailed => "The key could not be made.";

		public static string SavedTitle => "The key was saved";

		public static string PublicKeyTitle(string fileName)
			=> string.Format(CultureInfo.CurrentCulture, "Public key {0}", fileName);

		public static string PrivateFileLabel => "Private key";

		public static string PublicFileLabel => "Public key";

		public static string NoPassphraseWarning => "The private key is saved without a passphrase: anybody who can read the file can use the key.";

		public static string PrivateStaysHere => "The private key stays on this computer. Only the public key goes to a server.";

		public static string CopyPublicKey => "Copy the public key";

		public static string Copied => "The public key is on the clipboard.";

		public static string CopyFailed => "The public key could not be put on the clipboard.";

		public static string InstallOnServer => "Install on a server…";

		public static string ShowFolder => "Show in folder";

		public static string PublicKeyProblem(string fileName, string problem)
			=> string.Format(CultureInfo.CurrentCulture, "{0} is not a public key. {1}", fileName, problem);

		public static string PublicKeyUnreadable(string fileName)
			=> string.Format(CultureInfo.CurrentCulture, "{0} could not be read.", fileName);

		public static string NoServerTitle => "No server to install the key on";

		public static string NoServerMessage => "Add a host with an SSH login in the Hosts tab first. A login that signs in with an agent, with keyboard-interactive authentication or through a jump host cannot be used yet.";

		public static string Connecting(string login)
			=> string.Format(CultureInfo.CurrentCulture, "Connecting to {0}…", login);

		public static string Installing => "Adding the key…";

		public static string ConfirmTitle(string login)
			=> string.Format(CultureInfo.CurrentCulture, "Install the key on {0}?", login);

		public static string ConfirmMessage(string fingerprint, string path)
			=> string.Format(
				CultureInfo.CurrentCulture,
				"The key {0} will be added as the last line of {1} on the server. What is in the file stays as it is, and the file and its folder are made, for their owner only, when they are missing.{2}{2}Only this usual place is used: a server that looks for keys somewhere else does not read it.",
				fingerprint,
				path,
				Environment.NewLine);

		public static string ConfirmButton => "Install";

		public static string InstallFailedAddress => "The address of this login is not valid.";

		public static string Declined => "Nothing was installed: the connection was not made.";

		public static string InstallStopped => "The install was stopped. The file of keys on the server is either as it was or has the key in it: look at it before you try again.";
	}
}
