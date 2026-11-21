// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Sftp;

namespace FilenQ.Remote.Tests;

/// <summary>What a person is told after a public key was put on a server. Pure logic: no server, no clock.</summary>
[TestClass]
public sealed class KeyInstallReportTests
{
	private const string KeysFile = "/home/alice/.ssh/authorized_keys";

	[TestMethod]
	public void A_key_that_was_added_is_a_success_that_names_the_file_and_says_where_the_key_went()
	{
		KeyInstallReport report = KeyInstallReport.Describe(Result(SftpKeyInstallOutcome.Installed));

		Assert.AreEqual(KeyInstallSeverity.Success, report.Severity);
		Assert.AreEqual("The key was installed", report.Title);
		Assert.Contains(KeysFile, report.Message, StringComparison.Ordinal);
		Assert.Contains("last line", report.Message, StringComparison.Ordinal);
		Assert.Contains("should work now", report.Message, StringComparison.Ordinal, "it says should: it did not try a login");
		Assert.DoesNotContain("did not exist", report.Message, StringComparison.Ordinal, "the file and the folder were there");
	}

	[TestMethod]
	public void A_file_that_had_to_be_made_is_said_and_so_is_a_folder_and_both_are_private()
	{
		string file = KeyInstallReport.Describe(Result(SftpKeyInstallOutcome.Installed, createdFile: true)).Message;

		Assert.Contains("The file did not exist", file, StringComparison.Ordinal);
		Assert.Contains("0600", file, StringComparison.Ordinal);
		Assert.DoesNotContain("folder .ssh", file, StringComparison.Ordinal);

		string both = KeyInstallReport.Describe(Result(SftpKeyInstallOutcome.Installed, createdSshFolder: true, createdFile: true)).Message;

		Assert.Contains("The folder .ssh did not exist", both, StringComparison.Ordinal);
		Assert.Contains("0700", both, StringComparison.Ordinal);
		Assert.Contains("The file did not exist", both, StringComparison.Ordinal);
		Assert.Contains("0600", both, StringComparison.Ordinal);
	}

	[TestMethod]
	public void A_key_that_was_there_already_is_information_and_says_that_nothing_was_changed()
	{
		KeyInstallReport report = KeyInstallReport.Describe(Result(SftpKeyInstallOutcome.AlreadyInstalled));

		Assert.AreEqual(KeyInstallSeverity.Informational, report.Severity);
		Assert.AreEqual("The key is on the server already", report.Title);
		Assert.Contains(KeysFile, report.Message, StringComparison.Ordinal);
		Assert.Contains("nothing was changed", report.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void A_key_that_is_there_only_with_options_is_a_warning_that_says_to_look_at_the_line()
	{
		KeyInstallReport report = KeyInstallReport.Describe(Result(SftpKeyInstallOutcome.AlreadyInstalledWithOptions));

		Assert.AreEqual(KeyInstallSeverity.Warning, report.Severity);
		Assert.AreEqual("The key is on the server, with options", report.Title);
		Assert.Contains(KeysFile, report.Message, StringComparison.Ordinal);
		Assert.Contains("options", report.Message, StringComparison.Ordinal);
		Assert.Contains("Nothing was changed", report.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void Permissions_that_let_the_server_ignore_the_file_turn_every_outcome_into_a_warning_with_the_reason()
	{
		foreach (SftpKeyInstallOutcome outcome in Enum.GetValues<SftpKeyInstallOutcome>())
		{
			KeyInstallReport plain = KeyInstallReport.Describe(Result(outcome));
			KeyInstallReport open = KeyInstallReport.Describe(Result(outcome, modesTooOpen: true));

			Assert.AreEqual(KeyInstallSeverity.Warning, open.Severity, outcome.ToString());
			Assert.AreEqual(plain.Title, open.Title, $"{outcome} keeps its title");
			Assert.StartsWith(plain.Message, open.Message, StringComparison.Ordinal, $"{outcome} keeps its message");
			Assert.Contains("StrictModes", open.Message, StringComparison.Ordinal, outcome.ToString());
			Assert.DoesNotContain("StrictModes", plain.Message, StringComparison.Ordinal, outcome.ToString());
		}
	}

	[TestMethod]
	public void Every_outcome_has_a_title_of_its_own_and_a_message()
	{
		HashSet<string> titles = [];

		foreach (SftpKeyInstallOutcome outcome in Enum.GetValues<SftpKeyInstallOutcome>())
		{
			KeyInstallReport report = KeyInstallReport.Describe(Result(outcome));

			Assert.IsFalse(string.IsNullOrWhiteSpace(report.Title), $"{outcome} has a title");
			Assert.IsFalse(string.IsNullOrWhiteSpace(report.Message), $"{outcome} has a message");
			Assert.IsTrue(titles.Add(report.Title), $"{outcome} has a title that another outcome has");
		}
	}

	[TestMethod]
	public void An_outcome_that_does_not_exist_and_a_missing_result_are_refused()
	{
		_ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => KeyInstallReport.Describe(Result((SftpKeyInstallOutcome)99)));
		_ = Assert.ThrowsExactly<ArgumentNullException>(() => KeyInstallReport.Describe(null!));
	}

	private static SftpKeyInstallResult Result(SftpKeyInstallOutcome outcome, bool createdSshFolder = false, bool createdFile = false, bool modesTooOpen = false)
		=> new(outcome, KeysFile, createdSshFolder, createdFile, modesTooOpen);
}
