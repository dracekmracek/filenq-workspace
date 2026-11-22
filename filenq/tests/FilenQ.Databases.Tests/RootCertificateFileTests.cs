// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.TestSupport;

namespace FilenQ.Databases.Tests;

/// <summary>
/// The file with the certificate authority that an endpoint names. What a loaded file trusts is shown in <c>DatabaseConnectorServerTests</c>, against a real
/// server: the trust object does not reveal its certificates, and a test that could read them would test a copy of the code.
/// </summary>
[TestClass]
public sealed class RootCertificateFileTests
{
	private const string Home = "/home/synthetic";

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	public void A_tilde_stands_for_the_home_folder_in_every_form_that_a_person_writes_it()
	{
		Assert.AreEqual(Home, RootCertificateFile.Expand("~", Home));
		Assert.AreEqual(Path.Combine(Home, "ca/root.pem"), RootCertificateFile.Expand("~/ca/root.pem", Home));
		Assert.AreEqual(Path.Combine(Home, "ca\\root.pem"), RootCertificateFile.Expand("~\\ca\\root.pem", Home));
		Assert.AreEqual("~someone/ca.pem", RootCertificateFile.Expand("~someone/ca.pem", Home), "the home folder of another user is not guessed");
		Assert.AreEqual("/etc/ca~/root.pem", RootCertificateFile.Expand("/etc/ca~/root.pem", Home), "a tilde that is not the first character is a character of the name");
	}

	[TestMethod]
	public void Blanks_around_a_path_and_variables_in_it_are_dealt_with_before_it_is_used()
	{
		string name = "FILENQ_TEST_AUTHORITY_" + Guid.NewGuid().ToString("N");
		Environment.SetEnvironmentVariable(name, "/opt/authorities");

		try
		{
			Assert.AreEqual("/opt/authorities/root.pem", RootCertificateFile.Expand($"  %{name}%/root.pem \t", Home));
		}
		finally
		{
			Environment.SetEnvironmentVariable(name, null);
		}
	}

	[TestMethod]
	public async Task A_file_with_one_certificate_can_be_used_and_nothing_is_changed_in_it()
	{
		using TestPki pki = TestPki.Create("Synthetic CA", "db.filenq.test");
		using AuthorityFile file = new(pki.RootCertificatePem);
		byte[] before = await File.ReadAllBytesAsync(file.Path, Token);

		Assert.IsNotNull(await RootCertificateFile.LoadAsync(file.Path, Token));

		CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(file.Path, Token));
	}

	[TestMethod]
	public async Task A_file_that_another_program_has_open_for_writing_can_still_be_read()
	{
		using TestPki pki = TestPki.Create("Synthetic CA", "db.filenq.test");
		using AuthorityFile file = new(pki.RootCertificatePem);
		await using FileStream writer = new(file.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);

		Assert.IsNotNull(await RootCertificateFile.LoadAsync(file.Path, Token));
	}

	[TestMethod]
	public async Task A_bundle_with_text_between_the_certificates_a_byte_order_mark_and_windows_line_ends_can_be_used()
	{
		using TestPki first = TestPki.Create("First synthetic CA", "db.filenq.test");
		using TestPki second = TestPki.Create("Second synthetic CA", "db.filenq.test");
		string bundle = "\uFEFF# the authorities of the synthetic company\r\n" + first.RootCertificatePem.ReplaceLineEndings("\r\n") + "\r\nsome notes between them\r\n" + second.RootCertificatePem.ReplaceLineEndings("\r\n");
		using AuthorityFile file = new(bundle);

		Assert.IsNotNull(await RootCertificateFile.LoadAsync(file.Path, Token));
	}

	[TestMethod]
	public async Task A_file_that_does_not_exist_is_said_to_be_missing_and_only_its_name_is_in_the_message()
	{
		using TempDirectory folder = new("filenq-db-missing-folder");
		string path = folder.Combine("no-such-authority.pem");

		DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => RootCertificateFile.LoadAsync(path, Token));

		Assert.AreEqual(DatabaseFailureReason.RootCertificateUnusable, failure.Reason);
		Assert.Contains("'no-such-authority.pem'", failure.Message, StringComparison.Ordinal);
		Assert.Contains("does not exist", failure.Message, StringComparison.Ordinal);
		Assert.DoesNotContain(folder.Path, failure.Message, StringComparison.Ordinal, "the folder of a person's files is not for a message that may be logged or copied");
		Assert.IsNotNull(failure.InnerException);
	}

	[TestMethod]
	public async Task A_folder_that_does_not_exist_is_said_so()
	{
		using TempDirectory folder = new("filenq-db-missing-folder");
		string path = Path.Combine(folder.Path, "gone", "root.pem");

		DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => RootCertificateFile.LoadAsync(path, Token));

		Assert.AreEqual(DatabaseFailureReason.RootCertificateUnusable, failure.Reason);
		Assert.Contains("folder of the file does not exist", failure.Message, StringComparison.Ordinal);
		Assert.DoesNotContain(folder.Path, failure.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task A_folder_given_in_place_of_a_file_cannot_be_read()
	{
		using TempDirectory folder = new("filenq-db-folder-as-file");

		DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => RootCertificateFile.LoadAsync(folder.Path, Token));

		Assert.AreEqual(DatabaseFailureReason.RootCertificateUnusable, failure.Reason);
		Assert.Contains("cannot be read", failure.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task A_path_that_is_not_complete_is_asked_to_be_complete_and_the_working_folder_is_never_searched()
	{
		using TestPki pki = TestPki.Create("Synthetic CA", "db.filenq.test");
		string name = "relative-" + Guid.NewGuid().ToString("N") + ".pem";
		string inWorkingFolder = Path.Combine(Directory.GetCurrentDirectory(), name);
		await File.WriteAllTextAsync(inWorkingFolder, pki.RootCertificatePem, Token);

		try
		{
			DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => RootCertificateFile.LoadAsync(name, Token));

			Assert.AreEqual(DatabaseFailureReason.RootCertificateUnusable, failure.Reason);
			Assert.Contains("full path", failure.Message, StringComparison.Ordinal);
		}
		finally
		{
			File.Delete(inWorkingFolder);
		}
	}

	[TestMethod]
	public async Task A_file_without_a_certificate_is_not_a_file_of_authorities()
	{
		foreach (string content in new[] { string.Empty, "   \r\n", "just some notes about the database\n", "-----BEGIN NOTHING-----\nAAAA\n-----END NOTHING-----\n" })
		{
			using AuthorityFile file = new(content);

			DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => RootCertificateFile.LoadAsync(file.Path, Token));

			Assert.AreEqual(DatabaseFailureReason.RootCertificateUnusable, failure.Reason, content);
			Assert.Contains("holds no certificate", failure.Message, StringComparison.Ordinal, content);
		}
	}

	[TestMethod]
	public async Task A_private_key_is_never_read_and_never_repeated_in_a_message()
	{
		using TestPki pki = TestPki.Create("Synthetic CA", "db.filenq.test");
		string keyOnly = pki.ServerPrivateKeyPem;
		string keyBody = keyOnly.Split('\n')[1];
		using AuthorityFile file = new(keyOnly);

		DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => RootCertificateFile.LoadAsync(file.Path, Token));

		Assert.AreEqual(DatabaseFailureReason.RootCertificateUnusable, failure.Reason);
		Assert.Contains("holds no certificate", failure.Message, StringComparison.Ordinal);
		Assert.DoesNotContain(keyBody, failure.Message, StringComparison.Ordinal);
		Assert.DoesNotContain(keyBody, failure.ToString(), StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task A_certificate_block_that_is_not_a_certificate_is_not_pem_text_with_certificates()
	{
		using AuthorityFile file = new("-----BEGIN CERTIFICATE-----\nAAAAAAAA\n-----END CERTIFICATE-----\n");

		DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => RootCertificateFile.LoadAsync(file.Path, Token));

		Assert.AreEqual(DatabaseFailureReason.RootCertificateUnusable, failure.Reason);
		Assert.Contains("not PEM text with certificates", failure.Message, StringComparison.Ordinal);
		Assert.IsNotNull(failure.InnerException);
	}

	[TestMethod]
	public async Task A_file_that_is_not_text_is_said_not_to_be_text()
	{
		string path;
		using TempDirectory folder = new("filenq-db-binary");

		path = folder.Combine("binary.pem");
		await File.WriteAllBytesAsync(path, [0x30, 0x82, 0xFF, 0xFE, 0x01, 0x80, 0xC3, 0x28], Token);

		DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => RootCertificateFile.LoadAsync(path, Token));

		Assert.AreEqual(DatabaseFailureReason.RootCertificateUnusable, failure.Reason);
		Assert.Contains("not text", failure.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task A_file_larger_than_any_file_of_authorities_is_refused_without_being_read_to_the_end()
	{
		using TempDirectory folder = new("filenq-db-large");
		string path = folder.Combine("large.pem");

		await File.WriteAllBytesAsync(path, new byte[RootCertificateFile.MaxBytes + 1], Token);

		DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => RootCertificateFile.LoadAsync(path, Token));

		Assert.AreEqual(DatabaseFailureReason.RootCertificateUnusable, failure.Reason);
		Assert.Contains("larger", failure.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task A_file_of_exactly_the_largest_size_is_read_and_judged_by_what_it_holds()
	{
		using TempDirectory folder = new("filenq-db-largest");
		string path = folder.Combine("largest.pem");

		await File.WriteAllBytesAsync(path, Encoding.ASCII.GetBytes(new string(' ', RootCertificateFile.MaxBytes)), Token);

		DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => RootCertificateFile.LoadAsync(path, Token));

		Assert.Contains("holds no certificate", failure.Message, StringComparison.Ordinal, "the size is no reason to refuse it, only what it holds");
	}

	[TestMethod]
	public async Task A_bundle_of_as_many_certificates_as_allowed_can_be_used_and_one_more_cannot()
	{
		using TestPki pki = TestPki.Create("Synthetic CA", "db.filenq.test");
		string one = pki.RootCertificatePem;

		using (AuthorityFile allowed = new(string.Join('\n', Enumerable.Repeat(one, RootCertificateFile.MaxCertificates))))
			Assert.IsNotNull(await RootCertificateFile.LoadAsync(allowed.Path, Token));

		using AuthorityFile tooMany = new(string.Join('\n', Enumerable.Repeat(one, RootCertificateFile.MaxCertificates + 1)));

		DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => RootCertificateFile.LoadAsync(tooMany.Path, Token));

		Assert.AreEqual(DatabaseFailureReason.RootCertificateUnusable, failure.Reason);
		Assert.Contains($"more than {RootCertificateFile.MaxCertificates} certificates", failure.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task A_canceled_token_stops_the_reading_and_is_not_a_failure_of_the_file()
	{
		using TestPki pki = TestPki.Create("Synthetic CA", "db.filenq.test");
		using AuthorityFile file = new(pki.RootCertificatePem);
		using CancellationTokenSource canceled = new();

		await canceled.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(() => RootCertificateFile.LoadAsync(file.Path, canceled.Token));
	}
}
