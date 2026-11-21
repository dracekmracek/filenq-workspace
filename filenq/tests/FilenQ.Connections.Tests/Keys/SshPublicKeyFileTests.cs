// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.Connections.Keys;
using FilenQ.TestSupport;

namespace FilenQ.Connections.Tests.Keys;

/// <summary>Reading a public key file from disk: what it takes, what it refuses and how little of a large file is read. Only temporary folders are used, never the real <c>~/.ssh</c>.</summary>
[TestClass]
public sealed class SshPublicKeyFileTests
{
	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	public async Task The_public_file_that_a_saved_key_has_is_read_as_the_key_that_was_saved()
	{
		using TempDirectory directory = new("filenq-pubfile");
		GeneratedSshKey key = SshKeyGeneratorTests.SharedKey(SshKeyKind.Ed25519);
		SavedSshKey saved = await SshKeyFiles.SaveAsync(key, directory.Path, "id_test", cancellationToken: TestContext.CancellationToken);

		SshPublicKeyFileContent content = await SshPublicKeyFile.ReadAsync(saved.PublicKeyPath, TestContext.CancellationToken);

		Assert.IsNull(content.Problem);
		Assert.IsNotNull(content.Key);
		Assert.AreEqual(key.PublicKeyLine, content.Key.PublicKeyLine);
		Assert.AreEqual(key.FingerprintSha256, content.Key.FingerprintSha256);
	}

	[TestMethod]
	[DataRow("", "no line break at all")]
	[DataRow("\n", "a line break")]
	[DataRow("\r\n", "a Windows line break")]
	[DataRow("  \n\n", "blanks and empty lines behind the key")]
	public async Task A_key_is_read_with_or_without_the_line_break_behind_it(string ending, string name)
	{
		using TempDirectory directory = new("filenq-pubfile");
		string line = SshKeyGeneratorTests.SharedKey(SshKeyKind.EcdsaP256).PublicKeyLine;
		string path = directory.Combine("key.pub");
		await File.WriteAllTextAsync(path, line + ending, new UTF8Encoding(false), TestContext.CancellationToken);

		SshPublicKeyFileContent content = await SshPublicKeyFile.ReadAsync(path, TestContext.CancellationToken);

		Assert.IsNull(content.Problem, name);
		Assert.AreEqual(line, content.Key?.PublicKeyLine, name);
	}

	[TestMethod]
	public async Task A_byte_order_mark_of_UTF8_is_ignored_and_the_line_that_comes_out_has_none()
	{
		using TempDirectory directory = new("filenq-pubfile");
		string line = SshKeyGeneratorTests.SharedKey(SshKeyKind.Ed25519).PublicKeyLine;
		string path = directory.Combine("key.pub");
		await File.WriteAllBytesAsync(path, [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(line + "\n")], TestContext.CancellationToken);

		SshPublicKeyFileContent content = await SshPublicKeyFile.ReadAsync(path, TestContext.CancellationToken);

		Assert.IsNull(content.Problem);
		Assert.AreEqual(line, content.Key?.PublicKeyLine);
		Assert.IsFalse(content.Key!.PublicKeyLine.Contains('\uFEFF'));
	}

	[TestMethod]
	public async Task A_comment_with_letters_of_any_script_survives_the_trip_through_a_file()
	{
		using TempDirectory directory = new("filenq-pubfile");
		using GeneratedSshKey key = SshKeyGenerator.Generate(SshKeyKind.Ed25519, "ýžčř 日本語@laptop");
		SavedSshKey saved = await SshKeyFiles.SaveAsync(key, directory.Path, "id_test", cancellationToken: TestContext.CancellationToken);

		SshPublicKeyFileContent content = await SshPublicKeyFile.ReadAsync(saved.PublicKeyPath, TestContext.CancellationToken);

		Assert.AreEqual("ýžčř 日本語@laptop", content.Key?.Comment);
		Assert.AreEqual(key.PublicKeyLine, content.Key?.PublicKeyLine);
	}

	[TestMethod]
	[DataRow(new byte[] { 0xFF, 0xFE })]
	[DataRow(new byte[] { 0xFE, 0xFF })]
	public async Task A_file_that_is_saved_as_UTF16_is_refused_with_the_reason_and_how_to_save_it(byte[] byteOrderMark)
	{
		using TempDirectory directory = new("filenq-pubfile");
		string path = directory.Combine("key.pub");
		await File.WriteAllBytesAsync(path, [.. byteOrderMark, .. Encoding.Unicode.GetBytes(SshKeyGeneratorTests.SharedKey(SshKeyKind.Ed25519).PublicKeyLine)], TestContext.CancellationToken);

		SshPublicKeyFileContent content = await SshPublicKeyFile.ReadAsync(path, TestContext.CancellationToken);

		Assert.IsNull(content.Key);
		Assert.IsNotNull(content.Problem);
		Assert.Contains("UTF-16", content.Problem, StringComparison.Ordinal);
		Assert.Contains("UTF-8", content.Problem, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task A_file_that_is_empty_or_blank_has_no_key()
	{
		using TempDirectory directory = new("filenq-pubfile");

		foreach (string content in new[] { string.Empty, "\n", "   \r\n  " })
		{
			string path = directory.Combine("blank.pub");
			await File.WriteAllTextAsync(path, content, TestContext.CancellationToken);

			SshPublicKeyFileContent read = await SshPublicKeyFile.ReadAsync(path, TestContext.CancellationToken);

			Assert.IsNull(read.Key);
			Assert.AreEqual("There is no key.", read.Problem);
		}
	}

	[TestMethod]
	public async Task A_file_with_the_private_key_or_with_two_keys_or_with_text_is_refused_with_the_reason_of_the_parser()
	{
		using TempDirectory directory = new("filenq-pubfile");
		string line = SshKeyGeneratorTests.SharedKey(SshKeyKind.Ed25519).PublicKeyLine;

		(string Name, string Text, string Expected)[] cases =
		[
			("a private key", "-----BEGIN OPENSSH PRIVATE KEY-----\nAAAA\n-----END OPENSSH PRIVATE KEY-----\n", "private key"),
			("two keys", line + "\n" + line + "\n", "more than one line"),
			("text", "this is not a key\n", "kind of key is not supported"),
		];

		foreach ((string name, string text, string expected) in cases)
		{
			string path = directory.Combine("other.pub");
			await File.WriteAllTextAsync(path, text, TestContext.CancellationToken);

			SshPublicKeyFileContent content = await SshPublicKeyFile.ReadAsync(path, TestContext.CancellationToken);

			Assert.IsNull(content.Key, name);
			Assert.IsNotNull(content.Problem, name);
			Assert.Contains(expected, content.Problem, StringComparison.OrdinalIgnoreCase, name);
			Assert.DoesNotContain("AAAA", content.Problem, StringComparison.Ordinal, $"{name}: the problem does not repeat what was in the file");
		}
	}

	[TestMethod]
	public async Task A_file_that_is_longer_than_a_key_can_be_is_refused_by_its_length_and_the_limit_is_exact()
	{
		using TempDirectory directory = new("filenq-pubfile");
		string path = directory.Combine("big.pub");
		int limit = 16 * 1024;

		await File.WriteAllBytesAsync(path, new byte[limit + 1], TestContext.CancellationToken);
		SshPublicKeyFileContent tooLong = await SshPublicKeyFile.ReadAsync(path, TestContext.CancellationToken);

		Assert.IsNull(tooLong.Key);
		Assert.AreEqual(SshPublicKey.TooLongProblem, tooLong.Problem);

		await File.WriteAllBytesAsync(path, Encoding.ASCII.GetBytes(new string('x', limit)), TestContext.CancellationToken);
		SshPublicKeyFileContent atTheLimit = await SshPublicKeyFile.ReadAsync(path, TestContext.CancellationToken);

		Assert.IsNull(atTheLimit.Key);
		Assert.AreNotEqual(SshPublicKey.TooLongProblem, atTheLimit.Problem, "a file of the limit itself is judged by what it says");
		Assert.IsNotNull(atTheLimit.Problem);

		// Far more than the limit: refused all the same, and by the same words.
		await File.WriteAllBytesAsync(path, new byte[4 * 1024 * 1024], TestContext.CancellationToken);
		SshPublicKeyFileContent huge = await SshPublicKeyFile.ReadAsync(path, TestContext.CancellationToken);

		Assert.AreEqual(tooLong.Problem, huge.Problem);

		// The limit is on bytes and is judged before the text is decoded: a file of two-byte letters that is longer than the limit is too long although it holds fewer characters.
		await File.WriteAllBytesAsync(path, Encoding.UTF8.GetBytes(new string('\u00e9', (limit / 2) + 1)), TestContext.CancellationToken);
		SshPublicKeyFileContent wide = await SshPublicKeyFile.ReadAsync(path, TestContext.CancellationToken);

		Assert.AreEqual(tooLong.Problem, wide.Problem);
	}

	[TestMethod]
	public void The_words_for_a_text_that_is_too_long_are_the_ones_of_the_parser()
	{
		Assert.IsFalse(SshPublicKey.TryParse(new string('x', SshPublicKey.MaxTextLength + 1), out _, out string? problem));
		Assert.AreEqual(SshPublicKey.TooLongProblem, problem);
	}

	[TestMethod]
	public async Task A_file_that_is_being_written_by_another_program_can_still_be_read()
	{
		using TempDirectory directory = new("filenq-pubfile");
		string line = SshKeyGeneratorTests.SharedKey(SshKeyKind.Ed25519).PublicKeyLine;
		string path = directory.Combine("key.pub");

		await using FileStream writer = new(path, FileMode.Create, FileAccess.Write, FileShare.Read);
		await writer.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), TestContext.CancellationToken);
		await writer.FlushAsync(TestContext.CancellationToken);

		SshPublicKeyFileContent content = await SshPublicKeyFile.ReadAsync(path, TestContext.CancellationToken);

		Assert.AreEqual(line, content.Key?.PublicKeyLine);
	}

	[TestMethod]
	public async Task A_file_that_is_missing_or_a_folder_cannot_be_read_and_says_so_with_an_exception()
	{
		using TempDirectory directory = new("filenq-pubfile");

		_ = await Assert.ThrowsAsync<FileNotFoundException>(async () => await SshPublicKeyFile.ReadAsync(directory.Combine("missing.pub"), TestContext.CancellationToken));

		Exception failure = await Assert.ThrowsAsync<Exception>(async () => await SshPublicKeyFile.ReadAsync(directory.Path, TestContext.CancellationToken));

		Assert.IsTrue(failure is UnauthorizedAccessException or IOException, failure.GetType().Name);
	}

	[TestMethod]
	public async Task A_path_that_is_empty_and_a_read_that_was_canceled_are_refused()
	{
		_ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await SshPublicKeyFile.ReadAsync(null!, TestContext.CancellationToken));
		_ = await Assert.ThrowsAsync<ArgumentException>(async () => await SshPublicKeyFile.ReadAsync("  ", TestContext.CancellationToken));

		using TempDirectory directory = new("filenq-pubfile");
		string path = directory.Combine("key.pub");
		await File.WriteAllTextAsync(path, SshKeyGeneratorTests.SharedKey(SshKeyKind.Ed25519).PublicKeyLine, TestContext.CancellationToken);
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await SshPublicKeyFile.ReadAsync(path, canceled.Token));
	}
}
