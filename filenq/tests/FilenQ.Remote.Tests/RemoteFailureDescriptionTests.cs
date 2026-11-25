// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.Certificates;
using FilenQ.Connections.HostKeys;
using FilenQ.RemoteFiles;
using FilenQ.Sftp;

namespace FilenQ.Remote.Tests;

/// <summary>What a person is told when a remote folder cannot be shown. Pure logic: no server, no clock.</summary>
[TestClass]
public sealed class RemoteFailureDescriptionTests
{
	private static readonly HostEndpoint Server = new("files.example.test", 2222);

	private static ServerCertificate Presented(char seed)
		=> new("CN=files.example.test", "CN=Example CA", "SHA256:" + new string(seed, 43), new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), ["files.example.test"]);

	private static TrustedCertificate Trusted(char seed)
		=> new(Server, "SHA256:" + new string(seed, 43), "CN=files.example.test", new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));

	[TestMethod]
	public void Every_reason_of_a_connection_failure_is_told_with_its_own_words_and_the_message_of_the_failure()
	{
		const string message = "The details of this failure.";
		Dictionary<string, RemoteConnectionFailure> titles = [];

		foreach (RemoteConnectionFailure reason in Enum.GetValues<RemoteConnectionFailure>())
		{
			RemoteFailureDescription description = RemoteFailureDescription.Describe(new RemoteConnectionException(reason, message, Server));

			Assert.IsFalse(string.IsNullOrWhiteSpace(description.Title), $"{reason} has a title");
			StringAssert.StartsWith(description.Message, message, $"{reason} tells what the failure says");
			Assert.IsTrue(titles.TryAdd(description.Title, reason), $"{reason} has the title of {(titles.TryGetValue(description.Title, out RemoteConnectionFailure other) ? other : reason)}");
		}
	}

	[TestMethod]
	public void A_private_key_that_could_not_be_used_is_told_with_the_ways_out_that_exist()
	{
		RemoteFailureDescription description = RemoteFailureDescription.Describe(new RemoteConnectionException(RemoteConnectionFailure.KeyLoadFailed, "The private key could not be used.", Server));

		Assert.AreEqual("The private key could not be used", description.Title);
		StringAssert.StartsWith(description.Message, "The private key could not be used.");
		Assert.Contains("passphrase may be wrong", description.Message);
		Assert.Contains("ECDSA key in the PEM format", description.Message);
		Assert.Contains("PKCS#8", description.Message);
		Assert.Contains("ssh-keygen -p -o -f", description.Message);
		Assert.Contains("OpenSSH format", description.Message);
		Assert.Contains("make a copy first", description.Message);
	}

	[TestMethod]
	public void An_agent_that_cannot_be_used_and_a_server_that_gave_up_on_the_keys_of_an_agent_are_told_apart_and_the_second_says_what_to_do()
	{
		const string message = "The details of this failure.";

		RemoteFailureDescription agent = RemoteFailureDescription.Describe(new RemoteConnectionException(RemoteConnectionFailure.AgentUnavailable, message, Server));
		RemoteFailureDescription tooMany = RemoteFailureDescription.Describe(new RemoteConnectionException(RemoteConnectionFailure.TooManyAttempts, message, Server));

		Assert.AreEqual("The SSH agent cannot be used", agent.Title);
		Assert.AreEqual(message, agent.Message, "what is wrong with the agent is the message, and nothing is added to it");
		Assert.AreEqual("The server stopped asking for keys", tooMany.Title);
		StringAssert.StartsWith(tooMany.Message, message);
		Assert.Contains("name the key to use", tooMany.Message, "the person is told how to stop an agent from offering every key it has");
		Assert.IsNull(agent.KeyVerdict);
		Assert.IsFalse(agent.CanForgetHostKey);
		Assert.IsFalse(tooMany.CanForgetHostKey);
	}

	[TestMethod]
	public void A_file_that_cannot_be_fetched_or_saved_is_told_in_the_words_of_a_file_with_the_message_of_the_failure()
	{
		const string message = "The details of this failure.";

		foreach (SftpFailureReason reason in Enum.GetValues<SftpFailureReason>())
		{
			RemoteFailureDescription description = RemoteFailureDescription.DescribeFile(new SftpOperationException(reason, message, "/srv/a.txt"));

			Assert.IsFalse(string.IsNullOrWhiteSpace(description.Title), $"{reason} has a title");
			Assert.AreEqual(message, description.Message, $"{reason} tells what the failure says");
			Assert.IsFalse(description.Title.Contains("folder", StringComparison.OrdinalIgnoreCase), $"{reason} speaks of a file, not of a folder");
		}

		Assert.AreEqual("The file was not found", RemoteFailureDescription.DescribeFile(new SftpOperationException(SftpFailureReason.NotFound, message)).Title);
		Assert.AreEqual("Access denied", RemoteFailureDescription.DescribeFile(new SftpOperationException(SftpFailureReason.PermissionDenied, message)).Title);
		Assert.AreEqual("The file changed on the server", RemoteFailureDescription.DescribeFile(new SftpOperationException(SftpFailureReason.Conflict, message)).Title);
		Assert.AreEqual("The connection was lost", RemoteFailureDescription.DescribeFile(new SftpOperationException(SftpFailureReason.ConnectionLost, message)).Title);
	}

	[TestMethod]
	public void The_reasons_why_a_file_was_not_opened_for_editing_are_told_apart()
	{
		const string message = "The details of this failure.";
		HashSet<string> titles = [];

		// What a reason that nobody described yet is told as: none of the reasons that exist may be left to it.
		string fallback = RemoteFailureDescription.DescribeFile(new RemoteEditException((RemoteEditFailure)int.MaxValue, message)).Title;

		foreach (RemoteEditFailure reason in Enum.GetValues<RemoteEditFailure>())
		{
			RemoteFailureDescription description = RemoteFailureDescription.DescribeFile(new RemoteEditException(reason, message));

			Assert.AreEqual(message, description.Message, $"{reason} tells what the failure says");
			Assert.IsTrue(titles.Add(description.Title), $"{reason} has a title of its own");
			Assert.AreNotEqual(fallback, description.Title, $"{reason} is told with the words of a reason that is not known");
		}
	}

	[TestMethod]
	public void Permissions_that_cannot_be_read_or_changed_are_told_in_the_words_of_permissions()
	{
		const string message = "The details of this failure.";

		foreach (SftpFailureReason reason in Enum.GetValues<SftpFailureReason>())
		{
			RemoteFailureDescription description = RemoteFailureDescription.DescribePermissions(new SftpOperationException(reason, message, "/srv/a.txt"));

			Assert.IsFalse(string.IsNullOrWhiteSpace(description.Title), $"{reason} has a title");
			Assert.IsFalse(string.IsNullOrWhiteSpace(description.Message), $"{reason} has a message");
			Assert.IsFalse(description.Title.Contains("folder", StringComparison.OrdinalIgnoreCase), $"{reason} does not speak of a folder");
			Assert.IsFalse(description.Title.Contains("file", StringComparison.OrdinalIgnoreCase), $"{reason} does not speak of a file");
			Assert.IsFalse(description.Message.Contains("/srv/a.txt", StringComparison.Ordinal), $"{reason} does not repeat the path");
		}

		Assert.AreEqual("The item was not found", RemoteFailureDescription.DescribePermissions(new SftpOperationException(SftpFailureReason.NotFound, message)).Title);
		Assert.AreEqual("Not allowed", RemoteFailureDescription.DescribePermissions(new SftpOperationException(SftpFailureReason.PermissionDenied, message)).Title);
		Assert.AreEqual("The connection was lost", RemoteFailureDescription.DescribePermissions(new SftpOperationException(SftpFailureReason.ConnectionLost, message)).Title);
		Assert.AreEqual("The server did not answer in time", RemoteFailureDescription.DescribePermissions(new SftpOperationException(SftpFailureReason.OperationTimedOut, message)).Title);
		Assert.AreEqual("The server does not support this", RemoteFailureDescription.DescribePermissions(new SftpOperationException(SftpFailureReason.Unsupported, message)).Title);
		Assert.AreEqual("The server could not do this", RemoteFailureDescription.DescribePermissions(new SftpOperationException(SftpFailureReason.Failure, message)).Title);
	}

	[TestMethod]
	public void A_refusal_to_change_permissions_says_who_can_and_the_other_failures_say_what_they_say()
	{
		const string message = "The details of this failure.";

		string refused = RemoteFailureDescription.DescribePermissions(new SftpOperationException(SftpFailureReason.PermissionDenied, message)).Message;

		StringAssert.Contains(refused, "owner");
		StringAssert.Contains(refused, "administrator");
		Assert.IsFalse(refused.Contains(message, StringComparison.Ordinal));

		foreach (SftpFailureReason reason in Enum.GetValues<SftpFailureReason>().Where(static reason => reason is not SftpFailureReason.PermissionDenied))
			Assert.AreEqual(message, RemoteFailureDescription.DescribePermissions(new SftpOperationException(reason, message)).Message, reason.ToString());
	}

	[TestMethod]
	public void Permissions_of_an_item_that_cannot_be_reached_are_told_like_a_folder_that_cannot_be_reached()
	{
		RemoteConnectionException failure = new(RemoteConnectionFailure.HostKeyChanged, "The key of the server has changed.", Server);

		Assert.AreEqual(RemoteFailureDescription.Describe(failure), RemoteFailureDescription.DescribePermissions(failure));
	}

	[TestMethod]
	public void A_failure_that_is_not_the_remote_layers_own_is_not_explained_with_its_own_words_for_permissions_either()
	{
		RemoteFailureDescription description = RemoteFailureDescription.DescribePermissions(new InvalidOperationException("secret internal state /home/user/.ssh/id_ed25519"));

		Assert.IsFalse(description.Message.Contains("secret", StringComparison.Ordinal));
		Assert.IsFalse(description.Message.Contains("id_ed25519", StringComparison.Ordinal));
		Assert.IsFalse(string.IsNullOrWhiteSpace(description.Title));
		Assert.Throws<ArgumentNullException>(() => RemoteFailureDescription.DescribePermissions(null!));
	}

	[TestMethod]
	public void A_file_that_cannot_be_reached_is_told_like_a_folder_that_cannot_be_reached()
	{
		RemoteConnectionException failure = new(RemoteConnectionFailure.AuthenticationFailed, "The server refused the login.", Server);

		Assert.AreEqual(RemoteFailureDescription.Describe(failure), RemoteFailureDescription.DescribeFile(failure));
	}

	[TestMethod]
	public void A_failure_that_is_not_the_remote_layers_own_is_not_explained_with_its_own_words_for_a_file_either()
	{
		RemoteFailureDescription description = RemoteFailureDescription.DescribeFile(new InvalidOperationException("secret internal state /home/user/.ssh/id_ed25519"));

		Assert.IsFalse(description.Message.Contains("secret", StringComparison.Ordinal));
		Assert.IsFalse(description.Message.Contains("id_ed25519", StringComparison.Ordinal));
		Assert.IsFalse(string.IsNullOrWhiteSpace(description.Title));
		Assert.Throws<ArgumentNullException>(() => RemoteFailureDescription.DescribeFile(null!));
	}

	[TestMethod]
	public void A_server_that_changed_its_key_can_have_its_old_key_forgotten_and_the_person_is_warned_first()
	{
		HostKeyVerdict verdict = new(HostKeyTrust.KeyChanged, TestKeys.Key(1), [TestKeys.Key(2)]);
		RemoteConnectionException failure = new(RemoteConnectionFailure.HostKeyChanged, "The key of the server has changed.", Server, verdict);

		RemoteFailureDescription description = RemoteFailureDescription.Describe(failure);

		Assert.IsTrue(description.CanForgetHostKey);
		Assert.AreEqual(Server, description.Endpoint);
		Assert.AreSame(verdict, description.KeyVerdict);
		StringAssert.Contains(description.Message, "fingerprint", "it says what to do before the new key is trusted");
	}

	[TestMethod]
	public void A_key_that_is_not_the_pinned_one_is_shown_but_forgetting_the_stored_key_does_not_help()
	{
		HostKeyVerdict verdict = new(HostKeyTrust.PinMismatch, TestKeys.Key(1), []);

		RemoteFailureDescription description = RemoteFailureDescription.Describe(new RemoteConnectionException(RemoteConnectionFailure.HostKeyPinMismatch, "Not the pinned key.", Server, verdict));

		Assert.IsFalse(description.CanForgetHostKey, "the pin is in the profile, not in the list of trusted keys");
		Assert.AreEqual(Server, description.Endpoint);
		Assert.AreSame(verdict, description.KeyVerdict);
	}

	[TestMethod]
	public void A_server_that_was_not_trusted_can_be_asked_about_again_by_opening_the_folder_again()
	{
		RemoteFailureDescription description = RemoteFailureDescription.Describe(new RemoteConnectionException(RemoteConnectionFailure.HostKeyDeclined, "The key was not trusted.", Server));

		Assert.IsFalse(description.CanForgetHostKey, "nothing is trusted, so there is nothing to forget");
		StringAssert.Contains(description.Message, "again");
	}

	[TestMethod]
	public void A_changed_key_without_a_known_server_cannot_be_forgotten()
	{
		RemoteFailureDescription description = RemoteFailureDescription.Describe(new RemoteConnectionException(RemoteConnectionFailure.HostKeyChanged, "The key has changed."));

		Assert.IsFalse(description.CanForgetHostKey, "there is no host to forget");
		Assert.IsNull(description.Endpoint);
	}

	[TestMethod]
	public void A_server_that_changed_its_certificate_can_have_the_old_one_forgotten_and_the_person_is_warned_first()
	{
		CertificateVerdict verdict = new(Presented('B'), Trusted('A'), null);
		RemoteConnectionException failure = new(RemoteConnectionFailure.CertificateChanged, "The certificate of the server has changed.", Server, certificateVerdict: verdict);

		RemoteFailureDescription description = RemoteFailureDescription.Describe(failure);

		Assert.IsTrue(description.CanForgetCertificate);
		Assert.IsFalse(description.CanForgetHostKey, "it is not a key");
		Assert.AreEqual(Server, description.Endpoint);
		Assert.AreSame(verdict, description.CertificateVerdict);
		Assert.IsNull(description.KeyVerdict);
		StringAssert.Contains(description.Message, "fingerprint", "it says what to do before the new certificate is trusted");
		StringAssert.Contains(description.Message, "renewed", "a certificate that was renewed is the usual reason");
	}

	[TestMethod]
	public void A_certificate_that_is_not_the_pinned_one_is_shown_but_forgetting_the_stored_certificate_does_not_help()
	{
		CertificateVerdict verdict = new(Presented('B'), null, "SHA256:" + new string('A', 43));

		RemoteFailureDescription description = RemoteFailureDescription.Describe(new RemoteConnectionException(RemoteConnectionFailure.CertificatePinMismatch, "Not the pinned certificate.", Server, certificateVerdict: verdict));

		Assert.IsFalse(description.CanForgetCertificate, "the pin is in the profile, not in the list of trusted certificates");
		Assert.AreEqual(Server, description.Endpoint);
		Assert.AreSame(verdict, description.CertificateVerdict);
		Assert.AreEqual("The server does not match the pinned certificate", description.Title);
	}

	[TestMethod]
	public void A_certificate_that_was_not_trusted_can_be_asked_about_again_by_opening_the_folder_again()
	{
		CertificateVerdict verdict = new(Presented('B'), null, null);

		RemoteConnectionException failure = new(RemoteConnectionFailure.CertificateDeclined, "The certificate was not trusted.", Server, certificateVerdict: verdict);
		RemoteFailureDescription description = RemoteFailureDescription.Describe(failure);

		Assert.IsFalse(description.CanForgetCertificate, "nothing is trusted, so there is nothing to forget");
		Assert.AreSame(verdict, description.CertificateVerdict);
		Assert.AreEqual("The certificate was not trusted. Open the folder again to be asked once more.", description.Message);
		Assert.AreEqual("The certificate was not trusted. Connect again to be asked once more.", RemoteFailureDescription.DescribeTerminal(failure).Message);
	}

	[TestMethod]
	public void A_changed_certificate_without_a_known_server_cannot_be_forgotten()
	{
		RemoteFailureDescription description = RemoteFailureDescription.Describe(new RemoteConnectionException(RemoteConnectionFailure.CertificateChanged, "The certificate has changed."));

		Assert.IsFalse(description.CanForgetCertificate, "there is no host to forget");
		Assert.IsNull(description.Endpoint);
	}

	[TestMethod]
	public void A_server_that_does_not_encrypt_is_told_what_a_login_without_encryption_would_mean()
	{
		RemoteFailureDescription description = RemoteFailureDescription.Describe(new RemoteConnectionException(RemoteConnectionFailure.EncryptionNotAvailable, "The server does not offer the encryption that the login asks for.", Server));

		Assert.AreEqual("The server does not offer encryption", description.Title);
		StringAssert.Contains(description.Message, "does not offer the encryption that the login asks for");
		StringAssert.Contains(description.Message, "anyone on the way can read and change them", "what the person may choose instead is not hidden from them");
	}

	[TestMethod]
	public void Failures_that_are_not_about_a_certificate_carry_no_certificate()
	{
		foreach (RemoteConnectionFailure reason in Enum.GetValues<RemoteConnectionFailure>().Where(static reason => reason is not (RemoteConnectionFailure.CertificateChanged or RemoteConnectionFailure.CertificatePinMismatch or RemoteConnectionFailure.CertificateDeclined)))
		{
			CertificateVerdict verdict = new(Presented('B'), Trusted('A'), null);

			RemoteFailureDescription description = RemoteFailureDescription.Describe(new RemoteConnectionException(reason, "A failure.", Server, certificateVerdict: verdict));

			Assert.IsNull(description.CertificateVerdict, reason.ToString());
			Assert.IsFalse(description.CanForgetCertificate, reason.ToString());
		}
	}

	[TestMethod]
	public void Failures_that_are_not_about_a_key_carry_no_key()
	{
		foreach (RemoteConnectionFailure reason in Enum.GetValues<RemoteConnectionFailure>().Where(reason => reason is not (RemoteConnectionFailure.HostKeyChanged or RemoteConnectionFailure.HostKeyPinMismatch or RemoteConnectionFailure.HostKeyDeclined or RemoteConnectionFailure.CertificateChanged or RemoteConnectionFailure.CertificatePinMismatch or RemoteConnectionFailure.CertificateDeclined)))
		{
			HostKeyVerdict verdict = new(HostKeyTrust.UnknownHost, TestKeys.Key(1), []);

			RemoteFailureDescription description = RemoteFailureDescription.Describe(new RemoteConnectionException(reason, "A failure.", Server, verdict));

			Assert.IsNull(description.Endpoint, reason.ToString());
			Assert.IsNull(description.KeyVerdict, reason.ToString());
			Assert.IsFalse(description.CanForgetHostKey, reason.ToString());
		}
	}

	[TestMethod]
	public void Every_reason_of_an_operation_failure_is_told_with_the_message_of_the_failure()
	{
		foreach (SftpFailureReason reason in Enum.GetValues<SftpFailureReason>())
		{
			RemoteFailureDescription description = RemoteFailureDescription.Describe(new SftpOperationException(reason, "'/srv/x' is not there.", "/srv/x"));

			Assert.IsFalse(string.IsNullOrWhiteSpace(description.Title), $"{reason} has a title");
			Assert.AreEqual("'/srv/x' is not there.", description.Message, reason.ToString());
			Assert.IsFalse(description.CanForgetHostKey, reason.ToString());
		}
	}

	[TestMethod]
	public void A_folder_that_is_missing_and_a_folder_that_is_refused_are_told_apart()
	{
		string missing = RemoteFailureDescription.Describe(new SftpOperationException(SftpFailureReason.NotFound, "Not there.")).Title;
		string notADirectory = RemoteFailureDescription.Describe(new SftpOperationException(SftpFailureReason.NotADirectory, "A file.")).Title;
		string refused = RemoteFailureDescription.Describe(new SftpOperationException(SftpFailureReason.PermissionDenied, "No.")).Title;
		string lost = RemoteFailureDescription.Describe(new SftpOperationException(SftpFailureReason.ConnectionLost, "Gone.")).Title;

		Assert.AreEqual(missing, notADirectory, "a path that leads to a file is not a folder that can be shown");
		Assert.AreNotEqual(missing, refused);
		Assert.AreNotEqual(refused, lost);
		Assert.AreNotEqual(missing, lost);
	}

	[TestMethod]
	public void A_failure_that_is_not_known_is_not_explained_with_its_own_words()
	{
		RemoteFailureDescription description = RemoteFailureDescription.Describe(new InvalidOperationException("internal state of /home/secret-user is odd"));

		Assert.IsFalse(description.Message.Contains("secret-user", StringComparison.Ordinal), "the text of an unknown failure is not shown");
		Assert.IsFalse(string.IsNullOrWhiteSpace(description.Title));
		Assert.IsFalse(description.CanForgetHostKey);
	}

	[TestMethod]
	public void Nothing_is_described_without_a_failure()
		=> Assert.Throws<ArgumentNullException>(() => RemoteFailureDescription.Describe(null!));

	[TestMethod]
	public void A_key_that_cannot_be_installed_is_told_in_the_words_of_keys_and_of_the_file_that_lists_them()
	{
		const string message = "The details of this failure.";

		(SftpFailureReason Reason, string Title)[] expected =
		[
			(SftpFailureReason.NotFound, "The home folder was not found"),
			(SftpFailureReason.NotADirectory, "The home folder or .ssh is not a folder"),
			(SftpFailureReason.NotAFile, "authorized_keys is not a file"),
			(SftpFailureReason.PermissionDenied, "Not allowed"),
			(SftpFailureReason.AlreadyExists, "The file of keys keeps changing"),
			(SftpFailureReason.Conflict, "The file of keys keeps changing"),
			(SftpFailureReason.ConnectionLost, "The connection was lost"),
			(SftpFailureReason.OperationTimedOut, "The server did not answer in time"),
			(SftpFailureReason.Unsupported, "The server does not support this"),
			(SftpFailureReason.Failure, "The server could not do this"),
		];

		Assert.AreEqual(Enum.GetValues<SftpFailureReason>().Length, expected.Length, "every reason has a row of its own");

		foreach ((SftpFailureReason reason, string title) in expected)
		{
			RemoteFailureDescription description = RemoteFailureDescription.DescribeKeyInstall(new SftpOperationException(reason, message, "/home/alice/.ssh/authorized_keys"));

			Assert.AreEqual(title, description.Title, reason.ToString());
			Assert.IsFalse(string.IsNullOrWhiteSpace(description.Message), $"{reason} has a message");
			Assert.IsFalse(description.Title.Contains("/home/alice", StringComparison.Ordinal), $"{reason} does not repeat the path in the title");
			Assert.IsFalse(description.Message.Contains("/home/alice", StringComparison.Ordinal), $"{reason} does not repeat the path in the message");
		}
	}

	[TestMethod]
	public void A_refusal_to_write_the_file_of_keys_says_what_the_account_needs_and_a_changing_file_says_that_nothing_was_lost()
	{
		const string message = "The details of this failure.";

		string refused = RemoteFailureDescription.DescribeKeyInstall(new SftpOperationException(SftpFailureReason.PermissionDenied, message)).Message;

		Assert.Contains("home folder", refused, StringComparison.Ordinal);
		Assert.Contains(".ssh", refused, StringComparison.Ordinal);
		Assert.DoesNotContain(message, refused, StringComparison.Ordinal);

		foreach (SftpFailureReason reason in new[] { SftpFailureReason.AlreadyExists, SftpFailureReason.Conflict })
		{
			string changing = RemoteFailureDescription.DescribeKeyInstall(new SftpOperationException(reason, message)).Message;

			Assert.Contains("Nothing was lost", changing, StringComparison.Ordinal, reason.ToString());
			Assert.DoesNotContain(message, changing, StringComparison.Ordinal, reason.ToString());
		}

		foreach (SftpFailureReason reason in Enum.GetValues<SftpFailureReason>().Where(static reason => reason is not (SftpFailureReason.PermissionDenied or SftpFailureReason.AlreadyExists or SftpFailureReason.Conflict)))
			Assert.AreEqual(message, RemoteFailureDescription.DescribeKeyInstall(new SftpOperationException(reason, message)).Message, reason.ToString());
	}

	[TestMethod]
	public void A_server_that_cannot_be_reached_for_a_key_is_told_like_a_folder_that_cannot_be_reached()
	{
		RemoteConnectionException failure = new(RemoteConnectionFailure.HostKeyChanged, "The key of the server has changed.", Server);

		Assert.AreEqual(RemoteFailureDescription.Describe(failure), RemoteFailureDescription.DescribeKeyInstall(failure));
	}

	[TestMethod]
	public void A_failure_that_is_not_the_remote_layers_own_is_not_explained_with_its_own_words_for_a_key_either()
	{
		RemoteFailureDescription description = RemoteFailureDescription.DescribeKeyInstall(new InvalidOperationException("secret internal state /home/user/.ssh/id_ed25519"));

		Assert.DoesNotContain("secret", description.Message, StringComparison.Ordinal);
		Assert.DoesNotContain("id_ed25519", description.Message, StringComparison.Ordinal);
		Assert.IsFalse(string.IsNullOrWhiteSpace(description.Title));
		Assert.Contains("look at it before you try again", description.Message, StringComparison.Ordinal, "what the person is left with is the state of the file of keys: they are told to look at it");
		Assert.Throws<ArgumentNullException>(() => RemoteFailureDescription.DescribeKeyInstall(null!));
	}

	[TestMethod]
	public void A_terminal_that_cannot_be_reached_is_told_like_a_folder_that_cannot_be_reached_in_every_case_but_a_declined_key_or_certificate()
	{
		foreach (RemoteConnectionFailure reason in Enum.GetValues<RemoteConnectionFailure>().Where(static reason => reason is not (RemoteConnectionFailure.HostKeyDeclined or RemoteConnectionFailure.CertificateDeclined)))
		{
			RemoteConnectionException failure = new(reason, "The details of this failure.", Server);

			Assert.AreEqual(RemoteFailureDescription.Describe(failure), RemoteFailureDescription.DescribeTerminal(failure), reason.ToString());
		}
	}

	[TestMethod]
	public void A_server_that_was_not_trusted_is_asked_about_again_by_connecting_again_and_keeps_what_the_key_says()
	{
		RemoteConnectionException failure = new(RemoteConnectionFailure.HostKeyDeclined, "The key was not trusted.", Server);

		RemoteFailureDescription terminal = RemoteFailureDescription.DescribeTerminal(failure);
		RemoteFailureDescription folder = RemoteFailureDescription.Describe(failure);

		Assert.AreEqual("The key was not trusted. Connect again to be asked once more.", terminal.Message);
		Assert.DoesNotContain("folder", terminal.Message, StringComparison.OrdinalIgnoreCase);
		Assert.AreEqual(folder with { Message = terminal.Message }, terminal, "nothing but the advice differs from the words for a folder");
	}

	[TestMethod]
	public void A_failure_that_is_not_the_remote_layers_own_is_not_explained_with_its_own_words_for_a_terminal_either()
	{
		RemoteFailureDescription description = RemoteFailureDescription.DescribeTerminal(new InvalidOperationException("secret internal state /home/user/.ssh/id_ed25519"));

		Assert.DoesNotContain("secret", description.Message, StringComparison.Ordinal);
		Assert.DoesNotContain("id_ed25519", description.Message, StringComparison.Ordinal);
		Assert.AreEqual("The terminal cannot be opened", description.Title);
		Assert.Throws<ArgumentNullException>(() => RemoteFailureDescription.DescribeTerminal(null!));
	}

	[TestMethod]
	public void A_terminal_that_a_server_refused_says_what_the_failure_says_and_what_the_account_may_lack()
	{
		RemoteConnectionException failure = new(RemoteConnectionFailure.TerminalRefused, "The server did not give a terminal.", Server);

		RemoteFailureDescription description = RemoteFailureDescription.DescribeTerminal(failure);

		Assert.AreEqual("The server did not open a terminal", description.Title);
		StringAssert.StartsWith(description.Message, "The server did not give a terminal.");
		Assert.Contains("no shell", description.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void A_connection_through_a_server_is_told_like_a_terminal_that_cannot_be_reached_in_every_case_the_failure_names()
	{
		foreach (RemoteConnectionFailure reason in Enum.GetValues<RemoteConnectionFailure>())
		{
			RemoteConnectionException failure = new(reason, "The details of this failure.", Server);

			Assert.AreEqual(RemoteFailureDescription.DescribeTerminal(failure), RemoteFailureDescription.DescribeTunnel(failure), reason.ToString());
		}
	}

	[TestMethod]
	public void A_forward_that_could_not_be_opened_after_a_good_login_says_so_and_is_not_about_the_key()
	{
		RemoteConnectionException failure = new(RemoteConnectionFailure.TunnelFailed, "The login worked, but the local port could not be opened.", Server);

		RemoteFailureDescription description = RemoteFailureDescription.DescribeTunnel(failure);

		Assert.AreEqual("The connection through the server could not be set up", description.Title);
		Assert.AreEqual("The login worked, but the local port could not be opened.", description.Message);
		Assert.IsNull(description.KeyVerdict);
		Assert.IsFalse(description.CanForgetHostKey);
	}

	[TestMethod]
	public void A_jump_host_that_did_not_connect_on_says_so_and_that_the_login_to_it_worked_and_is_not_about_the_key()
	{
		RemoteConnectionException failure = new(RemoteConnectionFailure.JumpHostFailed, "The jump host bastion.example.test:22 did not connect on to server.example.test:22.", Server);

		foreach (RemoteFailureDescription description in new[] { RemoteFailureDescription.DescribeTerminal(failure), RemoteFailureDescription.DescribeTunnel(failure) })
		{
			Assert.AreEqual("The server cannot be reached through the jump host", description.Title);
			Assert.AreEqual("The jump host bastion.example.test:22 did not connect on to server.example.test:22. The login to the jump host worked.", description.Message);
			Assert.IsNull(description.KeyVerdict);
			Assert.IsFalse(description.CanForgetHostKey);
		}
	}

	[TestMethod]
	public void A_failure_that_is_not_the_remote_layers_own_is_not_explained_with_its_own_words_for_a_forward_either()
	{
		RemoteFailureDescription description = RemoteFailureDescription.DescribeTunnel(new InvalidOperationException("secret internal state /home/user/.ssh/id_ed25519"));

		Assert.DoesNotContain("secret", description.Message, StringComparison.Ordinal);
		Assert.DoesNotContain("id_ed25519", description.Message, StringComparison.Ordinal);
		Assert.AreEqual("The connection through the server cannot be made", description.Title);
		Assert.Throws<ArgumentNullException>(() => RemoteFailureDescription.DescribeTunnel(null!));
	}

	[TestMethod]
	public void A_failure_of_the_interface_that_every_protocol_shares_is_told_as_the_failure_of_the_SFTP_library_with_the_same_reason_is()
	{
		(SftpFailureReason Sftp, RemoteFailureReason Shared)[] pairs =
		[
			(SftpFailureReason.NotFound, RemoteFailureReason.NotFound),
			(SftpFailureReason.PermissionDenied, RemoteFailureReason.PermissionDenied),
			(SftpFailureReason.AlreadyExists, RemoteFailureReason.AlreadyExists),
			(SftpFailureReason.NotAFile, RemoteFailureReason.NotAFile),
			(SftpFailureReason.NotADirectory, RemoteFailureReason.NotADirectory),
			(SftpFailureReason.ConnectionLost, RemoteFailureReason.ConnectionLost),
			(SftpFailureReason.OperationTimedOut, RemoteFailureReason.OperationTimedOut),
			(SftpFailureReason.Conflict, RemoteFailureReason.Conflict),
			(SftpFailureReason.Unsupported, RemoteFailureReason.Unsupported),
			(SftpFailureReason.Failure, RemoteFailureReason.Failure),
		];

		Assert.HasCount(Enum.GetValues<SftpFailureReason>().Length, pairs, "a new reason of the SFTP library needs its pair here");

		foreach ((SftpFailureReason sftp, RemoteFailureReason shared) in pairs)
		{
			SftpOperationException own = new(sftp, "It did not work.", "/srv/x");
			RemoteFileException other = new(shared, "It did not work.", "/srv/x");

			Assert.AreEqual(RemoteFailureDescription.Describe(own), RemoteFailureDescription.Describe(other), $"folder, {shared}");
			Assert.AreEqual(RemoteFailureDescription.DescribeFile(own), RemoteFailureDescription.DescribeFile(other), $"file, {shared}");
			Assert.AreEqual(RemoteFailureDescription.DescribePermissions(own), RemoteFailureDescription.DescribePermissions(other), $"permissions, {shared}");
			Assert.AreEqual(RemoteFailureDescription.DescribeKeyInstall(own), RemoteFailureDescription.DescribeKeyInstall(other), $"key, {shared}");
		}
	}

	[TestMethod]
	public void A_server_without_room_for_the_changes_of_a_file_is_told_so()
	{
		RemoteFailureDescription description = RemoteFailureDescription.DescribeFile(new RemoteFileException(RemoteFailureReason.InsufficientStorage, "The server has no room left.", "/srv/a.txt"));

		Assert.AreEqual("The server has no room for the file", description.Title);
		Assert.AreEqual("The server has no room left.", description.Message);
	}

	[TestMethod]
	public void A_reason_that_only_some_protocols_have_is_told_in_general_words_with_the_message_of_the_failure()
	{
		RemoteFailureReason[] onlyOfSomeProtocols =
		[
			RemoteFailureReason.EncryptionNotAvailable,
			RemoteFailureReason.CertificateNotTrusted,
			RemoteFailureReason.LoginFailed,
			RemoteFailureReason.ServiceUnavailable,
			RemoteFailureReason.ConnectionFailed,
			RemoteFailureReason.FolderTooLarge,
			RemoteFailureReason.InsufficientStorage,
		];

		foreach (RemoteFailureReason reason in onlyOfSomeProtocols)
		{
			RemoteFileException failure = new(reason, "What the server said.", "/srv/x");

			Assert.AreEqual("The folder cannot be shown", RemoteFailureDescription.Describe(failure).Title, reason.ToString());
			Assert.AreEqual("What the server said.", RemoteFailureDescription.Describe(failure).Message, reason.ToString());
			Assert.AreEqual("The server could not do this", RemoteFailureDescription.DescribePermissions(failure).Title, reason.ToString());
			Assert.AreEqual("What the server said.", RemoteFailureDescription.DescribeKeyInstall(failure).Message, reason.ToString());

			if (reason is not RemoteFailureReason.InsufficientStorage)
				Assert.AreEqual("The server could not do this", RemoteFailureDescription.DescribeFile(failure).Title, reason.ToString());
		}
	}
}
