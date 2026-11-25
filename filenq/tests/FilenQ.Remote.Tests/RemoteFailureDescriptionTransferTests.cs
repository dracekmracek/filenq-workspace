// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.RemoteFiles;
using FilenQ.Sftp;

namespace FilenQ.Remote.Tests;

/// <summary>What a person is told when a transfer failed. Pure logic: no server, no clock.</summary>
[TestClass]
public sealed class RemoteFailureDescriptionTransferTests
{
	private static readonly HostEndpoint Server = new("files.example.test", 2222);

	[TestMethod]
	public void Every_reason_of_a_failure_on_the_server_is_told_in_the_words_of_a_transfer_with_the_message_of_the_failure()
	{
		const string message = "The details of this failure.";

		foreach (RemoteFailureReason reason in Enum.GetValues<RemoteFailureReason>())
		{
			RemoteFailureDescription description = RemoteFailureDescription.DescribeTransfer(new RemoteFileException(reason, message, "/srv/a.bin"));

			Assert.IsFalse(string.IsNullOrWhiteSpace(description.Title), $"{reason} has a title");
			Assert.AreEqual(message, description.Message, $"{reason} tells what the failure says");
			Assert.IsNull(description.Endpoint, reason.ToString());
			Assert.IsFalse(description.CanForgetHostKey || description.CanForgetCertificate, reason.ToString());
		}

		foreach (SftpFailureReason reason in Enum.GetValues<SftpFailureReason>())
		{
			RemoteFailureDescription description = RemoteFailureDescription.DescribeTransfer(new SftpOperationException(reason, message, "/srv/a.bin"));

			Assert.IsFalse(string.IsNullOrWhiteSpace(description.Title), $"{reason} has a title");
			Assert.AreEqual(message, description.Message, $"{reason} tells what the failure says");
			Assert.AreEqual(
				RemoteFailureDescription.DescribeTransfer(new RemoteFileException(SftpFailures.Neutral(reason), message)),
				description,
				$"{reason} is told as the reason it stands for in the neutral layer");
		}
	}

	[TestMethod]
	public void The_reasons_that_a_person_can_act_on_are_told_apart()
	{
		Dictionary<RemoteFailureReason, string> titles = new()
		{
			[RemoteFailureReason.NotFound] = "The item was not found",
			[RemoteFailureReason.PermissionDenied] = "Access denied",
			[RemoteFailureReason.AlreadyExists] = "An item with this name exists already",
			[RemoteFailureReason.Conflict] = "The file changed on the server",
			[RemoteFailureReason.ConnectionLost] = "The connection was lost",
			[RemoteFailureReason.ConnectionFailed] = "The server cannot be reached",
			[RemoteFailureReason.LoginFailed] = "The server refused the login",
			[RemoteFailureReason.OperationTimedOut] = "The server did not answer in time",
			[RemoteFailureReason.ServiceUnavailable] = "The server cannot take the request now",
			[RemoteFailureReason.Unsupported] = "The server does not support this",
			[RemoteFailureReason.InsufficientStorage] = "The server has no room for the data",
			[RemoteFailureReason.FolderTooLarge] = "The folder is too big for one transfer",
			[RemoteFailureReason.NotAFile] = "This is not a file that can be transferred",
			[RemoteFailureReason.NotADirectory] = "A file is where a folder was expected",
		};

		foreach ((RemoteFailureReason reason, string title) in titles)
			Assert.AreEqual(title, RemoteFailureDescription.DescribeTransfer(new RemoteFileException(reason, "x")).Title, reason.ToString());

		Assert.AreEqual(titles.Count, titles.Values.Distinct().Count(), "no two reasons share a title");

		string other = RemoteFailureDescription.DescribeTransfer(new RemoteFileException(RemoteFailureReason.Failure, "x")).Title;

		Assert.AreEqual("The server could not do this", other);
		Assert.IsFalse(titles.ContainsValue(other));
	}

	[TestMethod]
	public void A_failure_to_connect_is_told_like_a_folder_that_cannot_be_reached_in_every_case_but_a_declined_key_or_certificate()
	{
		foreach (RemoteConnectionFailure reason in Enum.GetValues<RemoteConnectionFailure>())
		{
			if (reason is RemoteConnectionFailure.HostKeyDeclined or RemoteConnectionFailure.CertificateDeclined)
				continue;

			RemoteConnectionException failure = new(reason, "The details of this failure.", Server);

			Assert.AreEqual(RemoteFailureDescription.Describe(failure), RemoteFailureDescription.DescribeTransfer(failure), reason.ToString());
		}
	}

	[TestMethod]
	public void A_server_that_was_not_trusted_is_asked_about_again_by_trying_the_transfer_again_and_keeps_what_the_key_says()
	{
		foreach (RemoteConnectionFailure reason in new[] { RemoteConnectionFailure.HostKeyDeclined, RemoteConnectionFailure.CertificateDeclined })
		{
			RemoteConnectionException failure = new(reason, "The key was not accepted.", Server);
			RemoteFailureDescription folder = RemoteFailureDescription.Describe(failure);
			RemoteFailureDescription transfer = RemoteFailureDescription.DescribeTransfer(failure);

			Assert.AreEqual(folder.Title, transfer.Title, reason.ToString());
			Assert.AreEqual("The key was not accepted. Try the transfer again to be asked once more.", transfer.Message, reason.ToString());
			Assert.AreEqual(folder.Endpoint, transfer.Endpoint, reason.ToString());
			Assert.IsFalse(transfer.Message.Contains("folder", StringComparison.OrdinalIgnoreCase), reason.ToString());
		}
	}

	[TestMethod]
	public void A_failure_on_the_side_of_this_computer_is_told_in_general_terms_and_never_with_its_own_words()
	{
		const string secret = "C:\\Users\\alice\\secret-plans.docx";

		Exception[] failures =
		[
			new UnauthorizedAccessException("Access to the path '" + secret + "' is denied."),
			new FileNotFoundException("Could not find file '" + secret + "'.", secret),
			new DirectoryNotFoundException("Could not find a part of the path '" + secret + "'."),
			new IOException("There is not enough space on the disk. : '" + secret + "'"),
			new InvalidOperationException("internal state of " + secret + " is odd"),
		];
		HashSet<string> titles = [];

		foreach (Exception failure in failures)
		{
			RemoteFailureDescription description = RemoteFailureDescription.DescribeTransfer(failure);

			Assert.IsFalse(string.IsNullOrWhiteSpace(description.Title), failure.GetType().Name);
			Assert.IsFalse(string.IsNullOrWhiteSpace(description.Message), failure.GetType().Name);
			Assert.IsFalse((description.Title + description.Message).Contains("alice", StringComparison.Ordinal), $"{failure.GetType().Name} does not show what the system wrote");

			_ = titles.Add(description.Title);
		}

		Assert.HasCount(4, titles, "access, an item that is not there (a file or a folder), any other trouble with a file, and the rest");
		Assert.AreEqual("This computer refused access", RemoteFailureDescription.DescribeTransfer(failures[0]).Title);
		Assert.AreEqual("The item on this computer was not found", RemoteFailureDescription.DescribeTransfer(failures[1]).Title);
		Assert.AreEqual(RemoteFailureDescription.DescribeTransfer(failures[1]), RemoteFailureDescription.DescribeTransfer(failures[2]), "a file and a folder that are not there are told alike");
		Assert.AreEqual("The transfer failed", RemoteFailureDescription.DescribeTransfer(failures[4]).Title);
	}

	[TestMethod]
	public void Nothing_is_described_without_a_failure()
		=> Assert.Throws<ArgumentNullException>(() => RemoteFailureDescription.DescribeTransfer(null!));
}
