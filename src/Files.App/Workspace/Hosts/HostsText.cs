// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace Files.App.Workspace.Hosts
{
	/// <summary>
	/// Every text the Hosts tab shows. FilenQ's own texts are not in the upstream resource file (that file is upstream-owned and
	/// localized by its community), so they are English only for now; this class is the single place to move them from.
	/// </summary>
	/// <remarks>
	/// The members are static properties, not constants, because the page binds to them with <c>x:Bind</c>; binding to a static property
	/// is a form that upstream XAML already uses (<c>root:App.AppModel</c>), binding to a constant is not.
	/// </remarks>
	internal static class HostsText
	{
		public static string TabHeader => "Hosts";

		public static string ActionDescription => "Open the list of saved hosts";

		public static string AddHost => "Add host";

		public static string EditHost => "Edit host";

		public static string RemoveHost => "Remove host";

		public static string FilterPlaceholder => "Filter by name, address or label";

		public static string Loading => "Loading hosts...";

		public static string NoHosts => "No hosts yet. Add one to keep its connections together.";

		public static string NoMatch => "No host matches the filter.";

		/// <summary>A format: {0} hosts are shown of {1} that match.</summary>
		public static string ShowingFirst => "Showing the first {0:N0} of {1:N0} hosts. Type in the filter to find the others.";

		/// <summary>A format: {0} hosts match the filter of {1} hosts.</summary>
		public static string MatchCount => "{0:N0} of {1:N0} hosts match.";

		public static string NoConnections => "No connections yet";

		public static string Production => "PRODUCTION";

		public static string Save => "Save";

		public static string Cancel => "Cancel";

		public static string Remove => "Remove";

		public static string RemoveTitle => "Remove host?";

		public static string RemoveMessage => "\"{0}\" and its saved connections are removed from the list. Nothing on the server changes.";

		public static string RemoveFailedTitle => "The host was not removed";

		public static string RestoreBackup => "Restore the previous version";

		public static string RestoreBackupTitle => "Restore the previous version?";

		public static string RestoreBackupMessage => "The host list is replaced by the version that was saved before the last change. The current file is kept under another name.";

		public static string StartFresh => "Start with an empty list";

		public static string StartFreshTitle => "Start with an empty list?";

		public static string StartFreshMessage => "The current host list file is kept under another name and is not used any more. You can add your hosts again.";

		public static string ActionFailedTitle => "The host list was not changed";

		public static string UnreadableTitle => "The host list cannot be used";

		public static string NewerVersionTitle => "The host list was saved by a newer version";

		public static string NewerVersionMessage => "Update the application to use it. Starting with an empty list keeps the newer file under another name.";

		public static string ReadFailedTitle => "The host list could not be read";

		public static string ReadFailedMessage => "The file could not be opened. Check that you have access to the application data folder, then reopen this tab.";

		public static string ChangedElsewhere => "This host was changed in another window after it was opened here. Close this dialog and open the host again.";

		public static string Missing => "This host no longer exists. Close this dialog; the list shows what is saved.";

		public static string Busy => "The host list is in use by another window. Try again in a moment.";

		public static string SaveFailed => "The host list could not be saved. Check that you have access to the application data folder.";

		public static string UsedByOthers => "Other hosts connect through this one: {0}. Change those first.";

		public static string NameHeader => "Name";

		public static string NamePlaceholder => "For example web-01";

		public static string AddressHeader => "Address";

		public static string AddressPlaceholder => "DNS name or IP address, without port";

		public static string EnvironmentHeader => "Environment";

		public static string LabelsHeader => "Labels";

		public static string LabelsPlaceholder => "Separated by commas, for example web, europe";

		public static string FolderHeader => "Local folder to open";

		public static string FolderPlaceholder => "Optional";

		public static string NotesHeader => "Notes";

		public static string EnvironmentUnspecified => "Not specified";

		public static string EnvironmentDevelopment => "Development";

		public static string EnvironmentTest => "Test";

		public static string EnvironmentProduction => "Production";

		// ---- SSH logins of a host ----

		public static string OpenFiles => "Open files";

		public static string OpenFilesTip => "Browse the files of this host over SFTP or FTP";

		public static string OpenTerminal => "Open terminal";

		public static string OpenTerminalTip => "Open a terminal on this host over SSH";

		public static string LocalTerminal => "Local terminal";

		public static string LocalTerminalTip => "Open a shell of this computer (PowerShell, Command Prompt, WSL) in a terminal tab";

		public static string NoLocalShellTitle => "No shell was found";

		public static string NoLocalShellMessage => "Neither PowerShell, Command Prompt, WSL nor Git Bash was found in its usual place on this computer.";

		public static string Logins => "Logins (SSH and FTP)";

		public static string AddLogin => "Add SSH login...";

		public static string EditLogin => "Edit...";

		public static string RemoveLogin => "Remove...";

		public static string AddLoginTitle => "Add SSH login";

		public static string EditLoginTitle => "Edit SSH login";

		public static string LoginNameHeader => "Name";

		public static string LoginNamePlaceholder => "Optional while the host has one login";

		public static string LoginAddressHeader => "Address";

		/// <summary>A format: {0} is the address of the host.</summary>
		public static string LoginAddressPlaceholder => "Same as the host ({0})";

		public static string LoginPortHeader => "Port";

		public static string LoginUserHeader => "User name";

		public static string LoginUserPlaceholder => "Empty: asked for at every connection";

		public static string LoginMethodHeader => "Sign in with";

		public static string LoginMethodPassword => "Password";

		public static string LoginMethodKey => "Private key file";

		public static string MethodAgent => "SSH agent";

		public static string AgentNote => "The private key stays in the SSH agent that runs on this computer, for example the OpenSSH agent of Windows or the agent of a password manager. This app saves no secret for this sign-in and never reads the key.";

		public static string AgentKeyHeader => "Key to use (optional)";

		public static string AgentKeyPlaceholder => "Empty: the keys of the agent are tried one after the other";

		public static string AgentKeyNote => "Name the key by its public key file (.pub), or by the private key file when its .pub file is next to it. A server hangs up after a few refused keys, so name the key when the agent holds many.";

		public static string MethodKeyboardInteractive => "Questions from the server (keyboard-interactive)";

		public static string QuestionsNote => "The server asks its questions when you connect: a password that the server checks itself, a code from an app or a token, or several of them one after the other. This app saves nothing for this sign-in; every connection asks again.";

		public static string ThenQuestions => "Then the questions of the server (a code from an app or a token)";

		public static string ThenQuestionsNote => "For a server that wants the password, the key or the agent first and then a code. The code is asked for when you connect and is never saved. A server that asks for no code is not answered.";

		public static string SecretAsk => "Ask every time";

		public static string SecretSave => "Save in the Windows Credential Manager";

		public static string PasswordHeader => "Password";

		public static string PasswordPlaceholder => "Type the password";

		public static string PasswordSavedPlaceholder => "A password is saved. Type a new one to replace it.";

		public static string PassphraseHeader => "Passphrase of the key";

		public static string PassphrasePlaceholder => "Type the passphrase";

		public static string PassphraseSavedPlaceholder => "A passphrase is saved. Type a new one to replace it.";

		public static string KeyFileHeader => "Private key file";

		public static string KeyFilePlaceholder => "For example C:\\Users\\you\\.ssh\\id_ed25519";

		public static string Browse => "Browse...";

		public static string AllFiles => "All files";

		public static string StartFolderHeader => "Start in folder";

		public static string StartFolderPlaceholder => "On the server, such as /var/www. Empty: where the server starts";

		public static string LoginJumpHostHeader => "Connect through";

		public static string LoginJumpHostDirect => "Directly, without a jump host";

		/// <summary>A format: {0} is the login that the connection goes through now and that cannot be chosen from the list.</summary>
		public static string LoginJumpHostKept => "{0} (cannot be chosen now, kept as it is)";

		public static string LoginJumpHostUnsaved => "A login that is not saved";

		public static string LoginJumpHostNote => "The login that you choose is connected first, and this server is reached from it, so the address above is the one that login sees. Only logins that sign in with a password or a key file are listed.";

		public static string LoginJumpHostNoChoice => "No other login can be chosen yet. Save the login of the jump host first: it has to sign in with a password or a key file.";

		public static string LegacyHeader => "Old servers";

		public static string LegacyWarning => "Each of these makes the connection weaker. Turn on only what this server cannot do without.";

		public static string LegacyKeyExchange => "Diffie-Hellman key exchange with SHA-1";

		public static string LegacyCbc => "AES ciphers in CBC mode";

		public static string LegacyTripleDes => "3DES cipher";

		public static string LegacyHmacSha1 => "HMAC-SHA1 integrity check";

		public static string LegacyRsaSha1 => "Host keys of type ssh-rsa (signed with SHA-1)";

		public static string RemoveLoginTitle => "Remove login?";

		/// <summary>A format: {0} is the login.</summary>
		public static string RemoveLoginMessage => "\"{0}\" is removed from this host, together with the password or passphrase that is saved for it. Nothing on the server changes.";

		public static string RemoveLoginFailedTitle => "The login was not removed";

		/// <summary>A format: {0} is the names of the hosts that connect through the login.</summary>
		public static string LoginUsedByOthers => "Other hosts connect through this login: {0}. Change those first.";

		public static string OpenFailedTitle => "The files could not be opened";

		public static string OpenFailedAddress => "The address, the port or the user name of this login cannot be written as an address (such as sftp:// or ftpes://). Edit the login.";

		/// <summary>A format: {0} is the host that is being connected to.</summary>
		public static string Opening => "Opening the files of {0}...";

		/// <summary>A format: {0} is the problem that the Windows Credential Manager reported.</summary>
		public static string SecretNotSaved => "The password or passphrase could not be saved in the Windows Credential Manager: {0}";

		// ---- FTP logins of a host ----

		public static string AddFtpLogin => "Add FTP login...";

		/// <summary>The choice of a host that has no login yet, when its files are to be opened: the login of the kind that is chosen is made first.</summary>
		public static string AddSshLoginAndOpen => "Add an SSH login and open its files (SFTP)...";

		public static string AddFtpLoginAndOpen => "Add an FTP login and open its files...";

		public static string AddFtpLoginTitle => "Add FTP login";

		public static string EditFtpLoginTitle => "Edit FTP login";

		public static string FtpSecurityHeader => "Protection";

		public static string FtpSecurityExplicit => "TLS, started on the usual port (FTPS, explicit)";

		public static string FtpSecurityImplicit => "TLS from the first byte (FTPS, implicit)";

		public static string FtpSecurityNone => "None: plain FTP, nothing is encrypted";

		public static string FtpSecurityNote => "With TLS the certificate of the server is checked. When Windows does not trust it, you are shown its fingerprint and asked before it is saved as trusted.";

		public static string FtpNoEncryptionWarning => "Plain FTP sends the password and every file across the network as they are, so anyone on the way can read and change them. Use it only on a network that you control.";

		public static string FtpNoEncryptionConfirm => "I understand that nothing is encrypted";

		public static string FtpUserPlaceholder => "Empty: asked for at every connection. anonymous: a public server";

		public static string FtpStartFolderPlaceholder => "On the server, such as /pub. Empty: where the server starts";

		public static string FtpCertificateHeader => "Certificate";

		public static string FtpCertificateNote => "Fill in the name only when the certificate carries another name than the server address. Pin the fingerprint to trust one certificate only, whoever signed it. Choose an authority file only for a private authority.";

		public static string FtpServerNameHeader => "Name in the certificate";

		public static string FtpServerNamePlaceholder => "Empty: the server address";

		public static string FtpRootCertificateHeader => "Certificate authority file";

		public static string FtpRootCertificatePlaceholder => "Empty: the authorities of Windows";

		public static string FtpPinHeader => "Certificate fingerprint";

		public static string FtpPinPlaceholder => "Empty: any certificate that is trusted. Otherwise SHA256:...";

		public static string RemoveFtpLoginTitle => "Remove FTP login?";

		/// <summary>A format: {0} is the login.</summary>
		public static string RemoveFtpLoginMessage => "\"{0}\" is removed from this host, together with the password that is saved for it. Nothing on the server changes.";

		public static string RemoveFtpLoginFailedTitle => "The FTP login was not removed";

		/// <summary>A format: {0} is a login and {1} is how it connects, one of the <c>Kind...</c> texts.</summary>
		public static string LoginOfKind => "{0}  \u00B7  {1}";

		public static string KindSftp => "SFTP";

		public static string KindFtpExplicit => "FTP with TLS";

		public static string KindFtpImplicit => "FTP with implicit TLS";

		public static string KindFtpPlain => "FTP, not encrypted";

		public static string OpenSql => "SQL";

		public static string OpenSqlTip => "Open a SQL window on a PostgreSQL database of this host";

		public static string OpenWorkspace => "Workspace";

		public static string OpenWorkspaceTip => "Open a workspace on this host: files, a terminal, the hosts and a database on one screen";

		public static string Databases => "Databases";

		public static string AddDatabase => "Add PostgreSQL database...";

		public static string AddDatabaseTitle => "Add PostgreSQL database";

		public static string EditDatabase => "Edit...";

		public static string EditDatabaseTitle => "Edit PostgreSQL database";

		public static string RemoveDatabase => "Remove...";

		public static string RemoveDatabaseTitle => "Remove database?";

		/// <summary>A format: {0} is the database, as the list shows it.</summary>
		public static string RemoveDatabaseMessage => "\"{0}\" is removed from this host. The database itself is not touched.";

		public static string RemoveDatabaseFailedTitle => "The database was not removed";

		public static string DatabaseNameHeader => "Name";

		public static string DatabaseNamePlaceholder => "Optional while the host has one database";

		public static string DatabaseHeader => "Database";

		public static string DatabasePlaceholder => "For example appdb";

		public static string DatabaseUserHeader => "User name";

		public static string DatabaseUserPlaceholder => "The account to log in as";

		public static string DatabaseServerHeader => "Server address";

		/// <summary>A format: {0} is the address of the host.</summary>
		public static string DatabaseServerPlaceholder => "Same as the host ({0})";

		public static string DatabasePortHeader => "Port";

		public static string DatabaseTunnelHeader => "Connect";

		public static string DatabaseDirect => "Directly";

		/// <summary>A format: {0} is the SSH login, as the list shows it.</summary>
		public static string DatabaseThrough => "Through the SSH login {0}";

		public static string DatabaseThroughKept => "Through a login of another host (unchanged)";

		public static string DatabaseTunnelNote => "Through an SSH login, the server address is the one that the SSH server sees, often 127.0.0.1.";

		public static string DatabaseCertificateHeader => "Certificate";

		public static string DatabaseCertificateNote => "The connection is always encrypted and the certificate of the server is always checked. Fill in the name only when the certificate carries another name than the server address, and choose a file only when your own authority signed it.";

		public static string DatabaseServerNameHeader => "Name in the certificate";

		public static string DatabaseServerNamePlaceholder => "Empty: the server address";

		public static string DatabaseRootCertificateHeader => "Certificate authority file";

		public static string DatabaseRootCertificatePlaceholder => "Empty: the authorities of Windows";

		public static string ImportHosts => "Import...";

		public static string ImportHostsTip => "Add hosts from an OpenSSH configuration, PuTTY or WinSCP";

		public static string ImportTitle => "Import hosts";

		public static string ImportSourceHeader => "Import from";

		public static string ImportSourceOpenSsh => "OpenSSH configuration (ssh_config)";

		public static string ImportSourcePuttyRegistry => "PuTTY sessions of this Windows account";

		public static string ImportSourcePuttyFile => "PuTTY export (.reg file)";

		public static string ImportSourceWinScpIni => "WinSCP settings file (WinSCP.ini)";

		public static string ImportSourceWinScpRegistry => "WinSCP sites of this Windows account";

		public static string ImportSourceWinScpFile => "WinSCP export (.reg file)";

		public static string ImportFileHeader => "File";

		/// <summary>A format: {0} is the file that is read when none is named.</summary>
		public static string ImportFileDefault => "Empty: {0}";

		public static string ImportFilePlaceholder => "Path of the file";

		public static string ImportSourceNote => "Nothing is changed before you have seen the hosts that would be added. Passwords and key files are never read: a password is asked for when a host is connected, and a key file stays where it is.";

		public static string ImportRead => "Read hosts";

		public static string ImportBack => "Back";

		public static string ImportReview => "Review";

		public static string ImportDoneButton => "Done";

		public static string ImportFileNeeded => "Name the file to read.";

		public static string ImportCanceled => "The import was stopped.";

		public static string ImportReadFailed => "The hosts could not be read. Check that the file exists and that you can open it.";

		public static string ImportFailed => "The import failed unexpectedly. The host list was not changed by this step.";

		/// <summary>A format: {0} hosts can be imported.</summary>
		public static string ImportFound => "{0:N0} hosts can be imported. Choose the ones to add.";

		public static string ImportNoneFound => "No host that can be imported was found.";

		/// <summary>A format: {0} hosts are chosen of {1}.</summary>
		public static string ImportChosen => "{0:N0} of {1:N0} chosen";

		public static string ImportSelectAll => "Select all";

		public static string ImportSelectNone => "Select none";

		public static string ImportSourceRemarks => "About the source";

		public static string ImportKindSsh => "SSH";

		public static string ImportRemarkWarning => "Check";

		public static string ImportRemarkInformation => "Note";

		/// <summary>A format: {0} hosts will be added.</summary>
		public static string ImportWillAdd => "To be added ({0:N0}):";

		public static string ImportPulledIn => "added because a chosen host goes through it";

		/// <summary>A format: {0} hosts will not be added.</summary>
		public static string ImportWillSkip => "Not added ({0:N0}):";

		public static string ImportProblems => "These problems keep the hosts from being added. Go back and choose other hosts:";

		public static string ImportNothingToAdd => "None of the chosen hosts would be added.";

		public static string ImportPlainFtpWarning => "Some of these hosts would be added as FTP logins without encryption. Plain FTP sends the password and every file across the network as they are, so anyone on the way can read and change them. Use it only on a network that you control.";

		/// <summary>A format: {0} more hosts are not named.</summary>
		public static string ImportPlainFtpMore => "... and {0:N0} more";

		public static string ImportConsentMissing => "Nothing was added: the logins without encryption were not confirmed.";

		/// <summary>A format: {0} lines are not shown.</summary>
		public static string ImportMoreLines => "... and {0:N0} more lines";

		/// <summary>A format: {0} hosts will be added.</summary>
		public static string ImportApply => "Add {0:N0} hosts";

		/// <summary>A format: {0} hosts were added.</summary>
		public static string ImportAdded => "{0:N0} hosts were added.";

		/// <summary>A format: {0} hosts were added of {1}; {2} is why it stopped.</summary>
		public static string ImportStopped => "{0:N0} of {1:N0} hosts were added, then the host list refused a change: {2} What was added stays. Importing again adds the others.";

		public static string ImportKeysIntro => "The hosts that were added have SSH logins. The OpenSSH file of known hosts may already know their keys. FilenQ can trust those keys, so that the first connection does not ask about them. Nothing is trusted before you have seen every key and its fingerprint.";

		public static string ImportKeysFileHeader => "known_hosts file";

		public static string ImportKeysFind => "Find host keys";

		public static string ImportKeysUnreadable => "The file could not be read. It is missing, you cannot open it, or it is larger than a file of known hosts is.";

		public static string ImportKeysNone => "The file has no key for these hosts.";

		/// <summary>A format: {0} keys will be trusted.</summary>
		public static string ImportKeysTrust => "Trust {0:N0} keys";

		public static string ImportKeysToTrust => "will be trusted:";

		public static string ImportKeysAlready => "trusted already:";

		/// <summary>A format: {0} is the key type, for example ssh-ed25519.</summary>
		public static string ImportKeysConflict => "not trusted, the file and FilenQ disagree about the {0} key (or the file has two): it is asked about at the first connection";

		public static string ImportKeysRevoked => "revoked in the file, never trusted:";

		public static string ImportKeysAuthority => "the file names a certificate authority for this host; its key is still asked about at the first connection";

		/// <summary>A format: {0} hosts are not in the file.</summary>
		public static string ImportKeysNotInFile => "{0:N0} hosts are not in the file; their keys are asked about at the first connection.";

		/// <summary>A format: {0} lines were not understood.</summary>
		public static string ImportKeysUnreadableLines => "{0:N0} lines of the file were not understood and are left out.";

		/// <summary>A format: {0} keys were trusted.</summary>
		public static string ImportKeysDone => "{0:N0} host keys are trusted.";

		/// <summary>A format: {0} keys were not trusted.</summary>
		public static string ImportKeysDoneConflicts => "{0:N0} keys were not trusted, because a different key of their type was trusted in the meantime.";

		public static string ImportKeysFailed => "The host keys could not be read or saved. Check that you have access to the application data folder.";
	}
}
