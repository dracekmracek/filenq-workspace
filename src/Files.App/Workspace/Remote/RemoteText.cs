// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace Files.App.Workspace.Remote
{
	/// <summary>
	/// Every text that the remote (SFTP and FTP) locations show: the questions of a connection and the messages about a connection that was not made. As
	/// with <see cref="Hosts.HostsText"/>, FilenQ's own texts are not in the upstream resource file, so they are English only for now; this class is
	/// the single place to move them from.
	/// </summary>
	internal static class RemoteText
	{
		public static string Cancel => "Cancel";

		public static string Continue => "Continue";

		public static string Connect => "Connect";

		public static string HostKeyTitle => "Trust this server?";

		/// <summary>A format: {0} is the server (and the name of its profile, when it has one).</summary>
		public static string HostKeyIntro => "You are connecting to {0} for the first time. Compare the fingerprint below with the one that the administrator of the server gave you before you trust it. Nothing is sent to the server until you do.";

		public static string HostKeyServerLabel => "Server";

		public static string HostKeyTypeLabel => "Key type";

		public static string HostKeyFingerprintLabel => "Fingerprint (SHA-256)";

		public static string TrustAndConnect => "Trust and connect";

		public static string UserNameTitle => "User name";

		/// <summary>A format: {0} is the server.</summary>
		public static string UserNameIntro => "Which account on {0}? To use another account, write it in the address (sftp://name@host or ftpes://name@host).";

		public static string UserNameHeader => "User name";

		public static string PasswordTitle => "Password";

		/// <summary>A format: {0} is the user name and {1} the server.</summary>
		public static string PasswordIntro => "The password of {0} on {1}. It is kept in memory while the connection is open and is not saved.";

		public static string PasswordHeader => "Password";

		public static string PasswordRefused => "The server refused the password. Try again.";

		public static string DatabasePasswordTitle => "Database password";

		/// <summary>A format: {0} is the user name and {1} the database, with its host and port.</summary>
		public static string DatabasePasswordIntro => "The password of {0} for the database {1}. It is kept in memory while the connection is open and is not saved.";

		public static string DatabasePasswordRefused => "The database refused the password. Try again.";

		public static string DatabaseSavedPasswordRefused => "The database refused the saved password. Type the right one to connect now; it is not saved. To replace the saved one, choose Edit... for this database in the Databases menu of the host.";

		/// <summary>A format: {0} is the database, {1} the name of the host, {2} the server and {3} its port.</summary>
		public static string DatabaseName => "{0} on {1} ({2}:{3})";

		public static string PassphraseTitle => "Passphrase of the key";

		/// <summary>A format: {0} is the name of the key file and {1} the server.</summary>
		public static string PassphraseIntro => "The key file {0} is protected. Enter its passphrase to connect to {1}. It is kept in memory while the connection is open and is not saved.";

		public static string PassphraseHeader => "Passphrase";

		public static string PassphraseRefused => "That passphrase does not open the key. Try again.";

		public static string QuestionsTitle => "Questions from the server";

		/// <summary>A format: {0} is the user name and {1} the server.</summary>
		public static string QuestionsIntro => "{1} asks for more than one thing to let {0} in. What you type goes to that server only and is not saved: the next connection asks again.";

		public static string QuestionsServerSays => "The server says";

		public static string QuestionsOnlyInforms => "The server has told you something and asks nothing. Continue to go on with the login.";

		/// <summary>A format: {0} is the number of the round of questions, from 2 on.</summary>
		public static string QuestionsRound => "Round {0}";

		public static string DeclinedTitle => "The connection was not made";

		public static string DeclinedMessage => "A question was cancelled, so nothing was sent to the server. Open the folder again to be asked once more.";

		public static string TrustedKeyLabel => "Trusted key";

		public static string PresentedKeyLabel => "Key that the server presents now";

		public static string ForgetKey => "Forget the saved key";

		public static string KeepRefusing => "Keep refusing";

		public static string KeyForgottenTitle => "The saved key was forgotten";

		public static string KeyForgottenMessage => "Open the folder again. You will be asked about the key that the server presents then, and you can compare its fingerprint with the one of the administrator.";

		public static string KeyNotForgottenTitle => "The saved key was not forgotten";

		public static string KeyNotForgottenMessage => "The list of trusted servers could not be changed. The server stays refused.";

		public static string CertificateTitle => "Trust this certificate?";

		/// <summary>A format: {0} is the server (and the name of its profile, when it has one).</summary>
		public static string CertificateIntro => "{0} presented a certificate that this computer cannot vouch for. Compare the fingerprint below with the one that the administrator of the server gave you before you trust it. If you do, exactly this certificate is trusted for this server, whatever it says about itself. Nothing is sent to the server, and no password, until you decide.";

		public static string CertificateSubjectLabel => "Issued to";

		public static string CertificateIssuerLabel => "Issued by";

		public static string CertificateValidityLabel => "Valid";

		/// <summary>A format: {0} is the start and {1} the end of the validity.</summary>
		public static string CertificateValidity => "{0} to {1}";

		public static string CertificateNamesLabel => "Names";

		/// <summary>A format: {0} is how many names the certificate lists that are not shown.</summary>
		public static string CertificateMoreNames => "and {0} more";

		public static string CertificateFingerprintLabel => "Fingerprint (SHA-256)";

		public static string CertificateUnknownAuthority => "It is self-signed, or signed by an authority that this computer does not know.";

		/// <summary>A format: {0} is the name that the certificate had to list.</summary>
		public static string CertificateNameMismatch => "It does not list the name of the server ({0}).";

		public static string CertificateOutsideValidity => "It has expired, or is not valid yet.";

		public static string CertificateUntrustworthy => "It has another defect that makes it untrustworthy.";

		public static string TrustedCertificateLabel => "Trusted certificate";

		public static string PresentedCertificateLabel => "Certificate that the server presents now";

		public static string ForgetCertificate => "Forget the saved certificate";

		public static string CertificateForgottenTitle => "The saved certificate was forgotten";

		public static string CertificateForgottenMessage => "Open the folder again. You will be asked about the certificate that the server presents then, and you can compare its fingerprint with the one of the administrator.";

		public static string CertificateNotForgottenTitle => "The saved certificate was not forgotten";

		public static string CertificateNotForgottenMessage => "The list of trusted certificates could not be changed. The server stays refused.";

		public static string SftpOnlyMessage => "This is only available for servers that you connect to over SSH (SFTP).";

		public static string Close => "Close";

		public static string MoveBetweenLoginsNotSupported => "A folder cannot be moved between two servers, or between a server and this computer, in one step yet. Copy it and delete the original.";

		public static string NameNotUsable => "This name cannot be used on a server. It must not be empty, contain a slash or a backslash, or be longer than 255 bytes. An FTP server also takes no control character in a name, and no space at its end.";

		public static string RootCannotBeChanged => "The top folder of a server cannot be renamed, moved or deleted.";

		public static string OtherKindIsThere => "A file and a folder cannot have the same name. Something of the other kind with this name exists already.";

		/// <summary>A format: {0} is the largest number of items that the file manager reads from one folder.</summary>
		public static string FolderTooLarge => "This folder holds more than {0:N0} items, which is more than it can handle at once.";

		public static string OpeningNotAvailableTitle => "This is not available for a file on a server";

		public static string OpeningNotAvailableMessage => "A file on a server is opened by opening it as usual: it is fetched, opened in the program for its kind of file, and what you change is sent back by itself. Running, printing and the other commands that need the file itself work on a copy: copy the file to this computer first. Nothing was sent to the server.";

		public static string ProgramNotOpenedTitle => "This file is not opened from a server";

		/// <summary>A format: {0} is the name of the file.</summary>
		public static string ProgramNotOpenedMessage => "{0} is a program, an installer or a shortcut, and opening it would run it. A file like that is not run from a server. Copy it to this computer and open it there if you trust it. Nothing was downloaded.";

		public static string EditSavedTitle => "Changes saved to the server";

		/// <summary>A format: {0} is the name of the file.</summary>
		public static string EditSavedMessage => "{0} is sent to the server whenever it is saved. You are told again only if that fails.";

		public static string EditSaveFailedTitle => "Changes could not be saved to the server";

		/// <summary>A format: {0} is the name of the file and {1} what went wrong.</summary>
		public static string EditSaveFailedMessage => "{0}: {1} The changes stay on this computer and are sent again by themselves. Do not close the application before that.";

		public static string WriteInPlaceTitle => "Write into the file on the server?";

		/// <summary>A format: {0} is the name of the file and {1} the server.</summary>
		public static string WriteInPlaceIntro => "{0} could not be saved the usual way: {1} does not let you create a file in its folder. FilenQ saves a file by sending the new content to a temporary file beside it and then replacing the original, so that a save that fails never leaves a half-written file.";

		public static string WriteInPlaceRisk => "FilenQ can write your changes straight into the file instead. The server allows that here, and the file keeps its owner, group, links and attributes. But if the connection breaks while the file is being written, the file on the server can be left incomplete. Your changes stay on this computer too. You are asked once for each file you open.";

		public static string WriteInPlaceAllow => "Write into the file";

		public static string WriteInPlaceKeep => "Not now";

		public static string WriteInPlaceFailedTitle => "The file could not be written either";

		/// <summary>A format: {0} is the name of the file.</summary>
		public static string WriteInPlaceRefusedMessage => "{0} cannot be changed on the server either: it does not let you write to the file itself. Your changes are not on the server. They stay on this computer and are sent when the server allows it. Ask the administrator for permission to write to the file or to its folder, or save the file somewhere else.";

		public static string OpenFailedTitle => "The file could not be opened";

		public static string ConflictTitle => "The file changed on the server";

		/// <summary>A format: {0} is the name of the file.</summary>
		public static string ConflictIntro => "{0} was changed on the server while you were editing it. Nothing was overwritten, and your changes are safe in the copy on this computer.";

		/// <summary>A format: {0} is the size in bytes and {1} the time of the change.</summary>
		public static string ConflictServerNow => "On the server now: {0:N0} bytes, changed {1}.";

		public static string ConflictServerGone => "The file was removed from the server.";

		public static string ConflictServerNowUnknown => "The file is on the server, but the server does not say how large it is or when it changed.";

		public static string ConflictKeepServersSaveMine => "Keep the server's file, save mine as a copy";

		public static string ConflictReplaceServers => "Replace the server's file with mine";

		public static string ConflictPutBack => "Put my file back on the server";

		public static string ConflictDecideLater => "Decide later";

		/// <summary>Part of the name of the copy that keeps the changes: <c>report (my changes).txt</c>.</summary>
		public static string ConflictCopyLabel => "my changes";

		public static string ConflictCopySavedTitle => "Your changes were saved as a copy";

		/// <summary>A format: {0} is the name of the copy on the server.</summary>
		public static string ConflictCopySavedMessage => "{0} is on the server next to the original. The copy that is open on this computer now shows the version of the server.";

		public static string ConflictDecisionFailedTitle => "The decision could not be carried out";

		public static string EditsKeptTitle => "Changes that were not sent";

		/// <summary>A format: {0} is the number of files and {1} the folder that holds them.</summary>
		public static string EditsKeptMessage => "{0} file(s) from servers have changes that could not be sent. They are kept in {1}.";

		public static string EditsMayBeKeptMessage => "Some files from servers may have changes that were not sent before the application ended. Changes that were not sent are kept in {0}.";

		public static string UnsentTitle => "Changes that were not sent";

		/// <summary>A format: {0} is the name of the file and {1} the server.</summary>
		public static string UnsentIntro => "{0} has changes that were not sent to {1} before the application ended. They are safe in a copy on this computer.";

		public static string UnsentServerLabel => "Server";

		public static string UnsentFileLabel => "File on the server";

		public static string UnsentOpenedLabel => "Opened here";

		public static string UnsentCopyLabel => "Copy on this computer";

		/// <summary>A format: {0} is the size in bytes and {1} the time of the last change.</summary>
		public static string UnsentCopyValue => "{0:N0} bytes, changed {1}";

		public static string UnsentSendNow => "Send the changes now";

		public static string UnsentDiscard => "Discard the changes";

		public static string UnsentDecideLater => "Decide later";

		public static string UnsentDiscardTitle => "Discard the changes?";

		/// <summary>A format: {0} is the name of the file.</summary>
		public static string UnsentDiscardMessage => "The changes to {0} exist only in the copy on this computer. If you discard them, they are gone for good. The file on the server is not touched.";

		public static string UnsentDiscardConfirm => "Discard the changes";

		public static string UnsentDiscardKeep => "Keep the changes";

		public static string UnsentDiscardFailedTitle => "The copy could not be removed";

		/// <summary>A format: {0} is the name of the file and {1} the folder of the copy.</summary>
		public static string UnsentDiscardFailedMessage => "The copy of {0} could not be removed completely, because a program is using it. It is in {1}.";

		public static string UnsentUnknownServerTitle => "Changes that cannot be sent";

		/// <summary>A format: {0} is the name of the file and {1} the folder of the copy.</summary>
		public static string UnsentUnknownServerMessage => "{0} has changes that were not sent, but the server that the file came from is not known any more: its host may have been removed from the saved hosts. The changes are kept in {1}.";

		public static string UnsentNotTakenUpTitle => "The changes could not be taken up";

		/// <summary>A format: {0} is the name of the file and {1} the folder of the copy.</summary>
		public static string UnsentNotTakenUpMessage => "The changes to {0} that were not sent could not be taken up now. They stay in {1}, and you are asked again the next time the application starts.";

		/// <summary>A format: {0} is the number of files and {1} the folder that holds them.</summary>
		public static string UnsentMoreMessage => "{0} more file(s) from servers have changes that were not sent. They are kept in {1}, and you are asked about them the next time the application starts.";

		public static string LeftoverUnreadableTitle => "A working folder cannot be used";

		/// <summary>A format: {0} is the number of folders, {1} the folder that holds them and {2} why the first of them cannot be used.</summary>
		public static string LeftoverUnreadableMessage => "{0} folder(s) in {1} were left by an earlier run of the application, but cannot be read or trusted. They were not changed or removed. The first: {2}";

		public static string DestinationNotSupported => "A file from a server cannot be copied to this kind of folder.";

		public static string CopyNotCreated => "The copy could not be created.";

		public static string WritingNotAvailable => "A file on a server cannot be changed in place yet. Copy it to this computer, change it there and copy it back.";
	}
}
