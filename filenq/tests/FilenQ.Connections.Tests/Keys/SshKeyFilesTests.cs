// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using FilenQ.Connections.Keys;
using FilenQ.TestSupport;

namespace FilenQ.Connections.Tests.Keys;

/// <summary>Saving a generated key: what the two files hold, who can read them, and that nothing is ever replaced or left half written. Only temporary folders are used, never the real <c>~/.ssh</c>.</summary>
[TestClass]
public sealed class SshKeyFilesTests
{
	/// <summary>The category of the tests that can only run on Windows: <c>dotnet test ... -- --filter "TestCategory!=WindowsOnly"</c> leaves them out.</summary>
	private const string WindowsOnly = "WindowsOnly";

	private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[DataRow("id_ed25519")]
	[DataRow("id_rsa_work-2026")]
	[DataRow("klíč")]
	[DataRow("my key")]
	[DataRow(".hidden")]
	[DataRow("a.b.c")]
	[DataRow("console")]
	[DataRow("com10")]
	[DataRow("nullable")]
	[DataRow("pub")]
	public void Ordinary_names_are_accepted(string name)
		=> Assert.IsNull(SshKeyFiles.CheckFileName(name));

	[TestMethod]
	[DataRow(null, SshKeyFileNameProblem.Empty)]
	[DataRow("", SshKeyFileNameProblem.Empty)]
	[DataRow("   ", SshKeyFileNameProblem.Empty)]
	[DataRow(".", SshKeyFileNameProblem.NotAPlainName)]
	[DataRow("..", SshKeyFileNameProblem.NotAPlainName)]
	[DataRow("a/b", SshKeyFileNameProblem.NotAPlainName)]
	[DataRow("a\\b", SshKeyFileNameProblem.NotAPlainName)]
	[DataRow("/etc/passwd", SshKeyFileNameProblem.NotAPlainName)]
	[DataRow("..\\x", SshKeyFileNameProblem.NotAPlainName)]
	[DataRow("a:b", SshKeyFileNameProblem.InvalidCharacter)]
	[DataRow("a*b", SshKeyFileNameProblem.InvalidCharacter)]
	[DataRow("a?b", SshKeyFileNameProblem.InvalidCharacter)]
	[DataRow("a\"b", SshKeyFileNameProblem.InvalidCharacter)]
	[DataRow("a<b", SshKeyFileNameProblem.InvalidCharacter)]
	[DataRow("a>b", SshKeyFileNameProblem.InvalidCharacter)]
	[DataRow("a|b", SshKeyFileNameProblem.InvalidCharacter)]
	[DataRow("tab\there", SshKeyFileNameProblem.InvalidCharacter)]
	[DataRow("nul\0inside", SshKeyFileNameProblem.InvalidCharacter)]
	[DataRow("line\nbreak", SshKeyFileNameProblem.InvalidCharacter)]
	[DataRow("name ", SshKeyFileNameProblem.InvalidCharacter)]
	[DataRow("name.", SshKeyFileNameProblem.InvalidCharacter)]
	[DataRow("id_rsa.pub", SshKeyFileNameProblem.LooksLikePublicKey)]
	[DataRow("ID_RSA.PUB", SshKeyFileNameProblem.LooksLikePublicKey)]
	[DataRow(".pub", SshKeyFileNameProblem.LooksLikePublicKey)]
	[DataRow("CON", SshKeyFileNameProblem.ReservedName)]
	[DataRow("con", SshKeyFileNameProblem.ReservedName)]
	[DataRow("PRN", SshKeyFileNameProblem.ReservedName)]
	[DataRow("Aux", SshKeyFileNameProblem.ReservedName)]
	[DataRow("NUL", SshKeyFileNameProblem.ReservedName)]
	[DataRow("COM1", SshKeyFileNameProblem.ReservedName)]
	[DataRow("com9", SshKeyFileNameProblem.ReservedName)]
	[DataRow("LPT1", SshKeyFileNameProblem.ReservedName)]
	[DataRow("lpt9", SshKeyFileNameProblem.ReservedName)]
	[DataRow("nul.txt", SshKeyFileNameProblem.ReservedName)]
	[DataRow("COM1.key", SshKeyFileNameProblem.ReservedName)]
	[DataRow("nul.tar.gz", SshKeyFileNameProblem.ReservedName)]
	[DataRow("AUX.a.b.c", SshKeyFileNameProblem.ReservedName)]
	[DataRow("CON .txt", SshKeyFileNameProblem.ReservedName)]
	[DataRow("com1  .key", SshKeyFileNameProblem.ReservedName)]
	[DataRow("prn .a.b", SshKeyFileNameProblem.ReservedName)]
	public void A_name_with_a_problem_is_named_by_it(string? name, SshKeyFileNameProblem expected)
		=> Assert.AreEqual(expected, SshKeyFiles.CheckFileName(name));

	[TestMethod]
	public void A_name_may_be_as_long_as_leaves_room_for_the_suffix_of_the_public_key()
	{
		Assert.IsNull(SshKeyFiles.CheckFileName(new string('a', 251)), "251 characters and .pub are 255");
		Assert.AreEqual(SshKeyFileNameProblem.TooLong, SshKeyFiles.CheckFileName(new string('a', 252)));
	}

	[TestMethod]
	public async Task The_two_files_hold_the_private_key_and_the_public_line()
	{
		using TempDirectory directory = new("filenq-keyfiles");
		using GeneratedSshKey key = SshKeyGenerator.Generate(SshKeyKind.Ed25519, "me@here");

		SavedSshKey saved = await SshKeyFiles.SaveAsync(key, directory.Path, "id_test", cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(directory.Combine("id_test"), saved.PrivateKeyPath);
		Assert.AreEqual(directory.Combine("id_test.pub"), saved.PublicKeyPath);
		Assert.AreEqual(key.PublicKeyLine + "\n", await File.ReadAllTextAsync(saved.PublicKeyPath, TestContext.CancellationToken), "one line and one line break");

		OpenSshKeyContainer file = OpenSshKeyContainer.Parse(await File.ReadAllBytesAsync(saved.PrivateKeyPath, TestContext.CancellationToken));
		Assert.AreEqual("none", file.CipherName);
		CollectionAssert.AreEqual(key.PublicBlob.ToArray(), file.PublicBlob);
		CollectionAssert.AreEquivalent(new[] { "id_test", "id_test.pub" }, Directory.GetFileSystemEntries(directory.Path).Select(Path.GetFileName).ToArray(), "nothing else is left behind");
	}

	[TestMethod]
	public async Task With_a_passphrase_the_private_file_is_encrypted_and_the_passphrase_is_nowhere()
	{
		using TempDirectory directory = new("filenq-keyfiles");
		using GeneratedSshKey key = SshKeyGenerator.Generate(SshKeyKind.Ed25519, "me@here");
		const string Passphrase = "an unusual passphrase 7731";

		SavedSshKey saved = await SshKeyFiles.SaveAsync(key, directory.Path, "id_test", Passphrase, kdfRounds: 2, TestContext.CancellationToken);
		byte[] bytes = await File.ReadAllBytesAsync(saved.PrivateKeyPath, TestContext.CancellationToken);

		OpenSshKeyContainer file = OpenSshKeyContainer.Parse(bytes);
		Assert.AreEqual("aes256-ctr", file.CipherName);
		OpenSshKeyContainer.ReadSection(file.DecryptSection(Passphrase), 16, key.KeyType, "me@here", reader =>
		{
			_ = reader.ReadString();
			_ = reader.ReadString();
		});

		foreach (string path in new[] { saved.PrivateKeyPath, saved.PublicKeyPath })
			Assert.DoesNotContain(Passphrase, await File.ReadAllTextAsync(path, TestContext.CancellationToken), "no passphrase in either file");
	}

	[TestMethod]
	public async Task On_Unix_the_private_file_is_for_its_owner_alone_and_the_public_file_cannot_be_run()
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("Unix file modes do not exist on Windows; see the test of the access list.");

			return;
		}

		using TempDirectory directory = new("filenq-keyfiles");
		using GeneratedSshKey key = SshKeyGenerator.Generate(SshKeyKind.Ed25519);

		SavedSshKey saved = await SshKeyFiles.SaveAsync(key, directory.Path, "id_test", cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(OwnerOnly, File.GetUnixFileMode(saved.PrivateKeyPath), "0600, as ssh-keygen demands of a private key");

		UnixFileMode publicMode = File.GetUnixFileMode(saved.PublicKeyPath);
		Assert.AreEqual(OwnerOnly, publicMode & OwnerOnly, "the owner reads and writes it");
		Assert.AreEqual(UnixFileMode.None, publicMode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute), "nobody runs it");

		// What others may do with it is up to the umask of the user, as for any file that a program makes: it is a public key, and it is not made secret.
		string ordinary = directory.Combine("ordinary");
		await File.WriteAllTextAsync(ordinary, "x", TestContext.CancellationToken);
		Assert.AreEqual(File.GetUnixFileMode(ordinary), publicMode, "the public file is made like any other file");
	}

	[TestMethod]
	public async Task A_token_that_is_canceled_wins_over_a_file_that_exists()
	{
		using TempDirectory directory = new("filenq-keyfiles");
		using GeneratedSshKey key = SshKeyGenerator.Generate(SshKeyKind.Ed25519);
		await File.WriteAllTextAsync(directory.Combine("id_test"), "the only copy", TestContext.CancellationToken);

		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		_ = await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => SshKeyFiles.SaveAsync(key, directory.Path, "id_test", cancellationToken: canceled.Token));

		Assert.AreEqual("the only copy", await File.ReadAllTextAsync(directory.Combine("id_test"), TestContext.CancellationToken));
	}

	[TestMethod]
	public async Task A_token_that_is_canceled_while_the_private_key_is_encrypted_leaves_nothing_behind_not_even_the_folder()
	{
		using TempDirectory directory = new("filenq-keyfiles");
		using GeneratedSshKey key = SshKeyGenerator.Generate(SshKeyKind.Ed25519);
		string folder = directory.Combine("keys");

		// A hundred rounds of the key derivation keep the call busy for far longer than the millisecond after which the token is canceled, and the derivation cannot be stopped.
		using CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		source.CancelAfter(1);

		_ = await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => SshKeyFiles.SaveAsync(key, folder, "id_test", "a long passphrase", 100, source.Token));

		Assert.IsFalse(Directory.Exists(folder), "the folder is made only when the files are, and a call that was canceled before that makes nothing");
	}

	[TestMethod]
	[DataRow("id_test")]
	[DataRow("id_test.pub")]
	public async Task When_one_of_the_two_files_exists_neither_is_opened(string existingName)
	{
		using TempDirectory directory = new("filenq-keyfiles");
		using GeneratedSshKey key = SshKeyGenerator.Generate(SshKeyKind.Ed25519);
		await File.WriteAllTextAsync(directory.Combine(existingName), "the only copy", TestContext.CancellationToken);
		List<string> opened = [];

		_ = await Assert.ThrowsExactlyAsync<SshKeyFileExistsException>(() => SshKeyFiles.SaveAsync(
			key,
			directory.Path,
			"id_test",
			passphrase: null,
			kdfRounds: 1,
			(path, _) =>
			{
				opened.Add(path);
				return CreateNew(path);
			},
			TestContext.CancellationToken));

		// The check comes first, so that a private key is not written to a disk only to be taken away again.
		Assert.IsEmpty(opened);
		Assert.AreEqual("the only copy", await File.ReadAllTextAsync(directory.Combine(existingName), TestContext.CancellationToken));
	}

	[TestMethod]
	public async Task A_missing_folder_is_made_for_its_owner_alone_and_an_existing_one_is_left_as_it_is()
	{
		using TempDirectory directory = new("filenq-keyfiles");
		using GeneratedSshKey key = SshKeyGenerator.Generate(SshKeyKind.Ed25519);

		string made = Path.Combine(directory.Path, "home", "user", ".ssh");
		SavedSshKey first = await SshKeyFiles.SaveAsync(key, made, "id_test", cancellationToken: TestContext.CancellationToken);
		Assert.IsTrue(File.Exists(first.PrivateKeyPath));

		string existing = directory.Combine("existing");
		_ = Directory.CreateDirectory(existing);

		if (!OperatingSystem.IsWindows())
		{
			Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(made), "the folder that was made is 0700, as ssh-keygen makes ~/.ssh");

			UnixFileMode shared = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
			File.SetUnixFileMode(existing, shared);
			_ = await SshKeyFiles.SaveAsync(key, existing, "id_test", cancellationToken: TestContext.CancellationToken);

			Assert.AreEqual(shared, File.GetUnixFileMode(existing), "a folder that exists is not changed");
		}
	}

	[TestMethod]
	public async Task A_private_key_that_exists_is_never_replaced_and_nothing_else_is_written()
	{
		using TempDirectory directory = new("filenq-keyfiles");
		using GeneratedSshKey key = SshKeyGenerator.Generate(SshKeyKind.Ed25519);
		string path = directory.Combine("id_test");
		await File.WriteAllTextAsync(path, "the only copy", TestContext.CancellationToken);

		SshKeyFileExistsException exists = await Assert.ThrowsExactlyAsync<SshKeyFileExistsException>(
			() => SshKeyFiles.SaveAsync(key, directory.Path, "id_test", cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(path, exists.Path);
		Assert.AreEqual("the only copy", await File.ReadAllTextAsync(path, TestContext.CancellationToken));
		Assert.IsFalse(File.Exists(path + ".pub"), "the public file is not written either");
	}

	[TestMethod]
	public async Task A_public_file_that_exists_stops_the_save_before_a_private_key_is_written()
	{
		using TempDirectory directory = new("filenq-keyfiles");
		using GeneratedSshKey key = SshKeyGenerator.Generate(SshKeyKind.Ed25519);
		string publicPath = directory.Combine("id_test.pub");
		await File.WriteAllTextAsync(publicPath, "ssh-ed25519 AAAA old@key", TestContext.CancellationToken);

		SshKeyFileExistsException exists = await Assert.ThrowsExactlyAsync<SshKeyFileExistsException>(
			() => SshKeyFiles.SaveAsync(key, directory.Path, "id_test", cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(publicPath, exists.Path);
		Assert.AreEqual("ssh-ed25519 AAAA old@key", await File.ReadAllTextAsync(publicPath, TestContext.CancellationToken));
		Assert.IsFalse(File.Exists(directory.Combine("id_test")), "no private key was written next to a public key that is not its own");
	}

	[TestMethod]
	public async Task A_folder_of_that_name_is_not_replaced()
	{
		using TempDirectory directory = new("filenq-keyfiles");
		using GeneratedSshKey key = SshKeyGenerator.Generate(SshKeyKind.Ed25519);
		string path = directory.Combine("id_test");
		_ = Directory.CreateDirectory(path);

		_ = await Assert.ThrowsExactlyAsync<SshKeyFileExistsException>(() => SshKeyFiles.SaveAsync(key, directory.Path, "id_test", cancellationToken: TestContext.CancellationToken));

		Assert.IsTrue(Directory.Exists(path));
	}

	[TestMethod]
	[DataRow("id_test")]
	[DataRow("id_test.pub")]
	public async Task A_link_in_the_way_is_never_followed_even_when_it_leads_nowhere(string linkName)
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("Making a link needs a privilege on Windows.");

			return;
		}

		using TempDirectory directory = new("filenq-keyfiles");
		using GeneratedSshKey key = SshKeyGenerator.Generate(SshKeyKind.Ed25519);

		// Where a key must not end up: a file that the link leads to, which does not exist yet.
		string target = directory.Combine("authorized_keys");
		File.CreateSymbolicLink(directory.Combine(linkName), target);

		SshKeyFileExistsException exists = await Assert.ThrowsExactlyAsync<SshKeyFileExistsException>(
			() => SshKeyFiles.SaveAsync(key, directory.Path, "id_test", cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(directory.Combine(linkName), exists.Path);
		Assert.IsFalse(File.Exists(target), "nothing was written through the link");
		CollectionAssert.AreEqual(new[] { linkName }, Directory.GetFileSystemEntries(directory.Path).Select(Path.GetFileName).ToArray(), "the link is all that is there: no other file was made");
	}

	[TestMethod]
	public async Task When_the_public_file_cannot_be_made_the_private_file_is_removed_again()
	{
		using TempDirectory directory = new("filenq-keyfiles");
		using GeneratedSshKey key = SshKeyGenerator.Generate(SshKeyKind.Ed25519);

		// A disk that has room for the private key and is full when the public file comes.
		IOException failure = await Assert.ThrowsExactlyAsync<IOException>(() => SshKeyFiles.SaveAsync(
			key,
			directory.Path,
			"id_test",
			passphrase: null,
			kdfRounds: 1,
			(path, secret) => secret ? CreateNew(path) : throw new IOException("There is not enough space on the disk."),
			TestContext.CancellationToken));

		Assert.AreEqual("There is not enough space on the disk.", failure.Message);
		Assert.IsEmpty(Directory.GetFileSystemEntries(directory.Path), "the private key that was written first is gone again");
	}

	[TestMethod]
	public async Task When_writing_fails_in_the_middle_the_file_that_was_started_is_removed()
	{
		using TempDirectory directory = new("filenq-keyfiles");
		using GeneratedSshKey key = SshKeyGenerator.Generate(SshKeyKind.Ed25519);

		// The file is made and the stream given back cannot be written to, so the write fails after the file exists.
		_ = await Assert.ThrowsExactlyAsync<NotSupportedException>(() => SshKeyFiles.SaveAsync(
			key,
			directory.Path,
			"id_test",
			passphrase: null,
			kdfRounds: 1,
			(path, _) =>
			{
				File.WriteAllBytes(path, []);
				return new FileStream(path, FileMode.Open, FileAccess.Read);
			},
			TestContext.CancellationToken));

		Assert.IsEmpty(Directory.GetFileSystemEntries(directory.Path), "no empty or half written key file is left");
	}

	[TestMethod]
	public async Task A_file_that_appears_between_the_check_and_the_creation_is_reported_as_existing_and_is_not_removed()
	{
		using TempDirectory directory = new("filenq-keyfiles");
		using GeneratedSshKey key = SshKeyGenerator.Generate(SshKeyKind.Ed25519);
		string publicPath = directory.Combine("id_test.pub");

		SshKeyFileExistsException exists = await Assert.ThrowsExactlyAsync<SshKeyFileExistsException>(() => SshKeyFiles.SaveAsync(
			key,
			directory.Path,
			"id_test",
			passphrase: null,
			kdfRounds: 1,
			(path, secret) =>
			{
				if (secret)
					return CreateNew(path);

				// Somebody else made the public file in the meantime; the creation then fails as it does when the name is taken.
				File.WriteAllText(publicPath, "somebody else's file");
				throw new IOException("The file exists.");
			},
			TestContext.CancellationToken));

		Assert.AreEqual(publicPath, exists.Path);
		Assert.AreEqual("somebody else's file", await File.ReadAllTextAsync(publicPath, TestContext.CancellationToken), "the file of somebody else is theirs and stays");
		Assert.IsFalse(File.Exists(directory.Combine("id_test")), "the private key that this call made is removed");
	}

	[TestMethod]
	[DataRow(true)]
	[DataRow(false)]
	public void A_file_is_only_ever_created_never_opened_over_an_existing_one(bool secret)
	{
		using TempDirectory directory = new("filenq-keyfiles");
		string path = directory.Combine("exists");
		File.WriteAllText(path, "precious");

		_ = Assert.ThrowsExactly<IOException>(() => SshKeyFiles.OpenNew(path, secret));

		Assert.AreEqual("precious", File.ReadAllText(path), "the file is untouched");
	}

	[TestMethod]
	public async Task A_new_file_is_exclusive_while_it_is_written_and_is_empty_until_then()
	{
		using TempDirectory directory = new("filenq-keyfiles");
		string path = directory.Combine("new");

		await using (FileStream stream = SshKeyFiles.OpenNew(path, secret: true))
		{
			Assert.IsTrue(stream.CanWrite);

			if (OperatingSystem.IsWindows())
			{
				// The handle is opened with the right to write and none to read, but the stream that wraps it is not told so and says that it can read; the system refuses the read
				// (seen on a Windows runner, 2026-11-30).
				bool refused = false;

				try
				{
					_ = stream.ReadByte();
				}
				catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or NotSupportedException)
				{
					refused = true;
				}

				Assert.IsTrue(refused, "A file that is created to be written cannot be read through the same handle.");
			}
			else
			{
				Assert.IsFalse(stream.CanRead);
			}

			Assert.AreEqual(0, stream.Length);

			if (!OperatingSystem.IsWindows())
			{
				// Another opener is kept out for as long as the file is held: nobody reads half a key.
				_ = Assert.ThrowsExactly<IOException>(() => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite).Dispose());
			}
		}

		await File.WriteAllTextAsync(path + "2", "free again", TestContext.CancellationToken);
		Assert.AreEqual(0, new FileInfo(path).Length);
	}

	[TestMethod]
	public async Task Arguments_that_cannot_work_are_refused_before_anything_is_made()
	{
		using TempDirectory directory = new("filenq-keyfiles");
		using GeneratedSshKey key = SshKeyGenerator.Generate(SshKeyKind.Ed25519);
		string missing = directory.Combine("not-made");
		CancellationToken ct = TestContext.CancellationToken;

		_ = await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => SshKeyFiles.SaveAsync(null!, missing, "id", cancellationToken: ct));
		_ = await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => SshKeyFiles.SaveAsync(key, null!, "id", cancellationToken: ct));
		_ = await Assert.ThrowsExactlyAsync<ArgumentException>(() => SshKeyFiles.SaveAsync(key, " ", "id", cancellationToken: ct), "a blank folder");
		_ = await Assert.ThrowsExactlyAsync<ArgumentException>(() => SshKeyFiles.SaveAsync(key, Path.Combine("relative", "folder"), "id", cancellationToken: ct), "a folder that is not a full path");
		_ = await Assert.ThrowsExactlyAsync<ArgumentException>(() => SshKeyFiles.SaveAsync(key, missing, "a/b", cancellationToken: ct), "a name with a path in it");
		_ = await Assert.ThrowsExactlyAsync<ArgumentException>(() => SshKeyFiles.SaveAsync(key, missing, "id.pub", cancellationToken: ct), "the name of a public key");
		_ = await Assert.ThrowsExactlyAsync<ArgumentException>(() => SshKeyFiles.SaveAsync(key, missing, "id", "1234", cancellationToken: ct), "a passphrase that is too short");
		_ = await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => SshKeyFiles.SaveAsync(key, missing, "id", "12345", kdfRounds: 0, ct), "rounds out of range");

		Assert.IsFalse(Directory.Exists(missing), "a refused call does not even make the folder");
	}

	[TestMethod]
	public async Task A_canceled_call_makes_nothing()
	{
		using TempDirectory directory = new("filenq-keyfiles");
		using GeneratedSshKey key = SshKeyGenerator.Generate(SshKeyKind.Ed25519);
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();
		string missing = directory.Combine("not-made");

		_ = await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => SshKeyFiles.SaveAsync(key, missing, "id", cancellationToken: canceled.Token));

		Assert.IsFalse(Directory.Exists(missing));
	}

	[TestMethod]
	public async Task A_disposed_key_is_not_written()
	{
		using TempDirectory directory = new("filenq-keyfiles");
		GeneratedSshKey key = SshKeyGenerator.Generate(SshKeyKind.Ed25519);
		key.Dispose();

		_ = await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => SshKeyFiles.SaveAsync(key, directory.Path, "id_test", cancellationToken: TestContext.CancellationToken));

		Assert.IsEmpty(Directory.GetFileSystemEntries(directory.Path));
	}

	// The Linux job leaves this category out (it requires that no test is skipped), and the Windows job runs it.
	[TestMethod]
	[TestCategory(WindowsOnly)]
	public async Task On_Windows_the_private_file_has_a_protected_access_list_that_names_its_owner_alone()
	{
		if (!OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The access list exists on Windows only; the Windows job of filenq-ci.yml runs this test.");

			return;
		}

		using TempDirectory directory = new("filenq-keyfiles");
		using GeneratedSshKey key = SshKeyGenerator.Generate(SshKeyKind.Ed25519);

		SavedSshKey saved = await SshKeyFiles.SaveAsync(key, directory.Path, "id_test", cancellationToken: TestContext.CancellationToken);

		AssertOwnerOnly(saved.PrivateKeyPath);
	}

	[SupportedOSPlatform("windows")]
	private static void AssertOwnerOnly(string path)
	{
		FileSecurity security = new FileInfo(path).GetAccessControl();
		using WindowsIdentity identity = WindowsIdentity.GetCurrent();

		Assert.IsTrue(security.AreAccessRulesProtected, "the list does not inherit from the folder");
		Assert.AreEqual(0, security.GetAccessRules(includeExplicit: false, includeInherited: true, typeof(SecurityIdentifier)).Count, "no inherited entry");

		AuthorizationRuleCollection rules = security.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier));
		Assert.AreEqual(1, rules.Count, "one entry");

		FileSystemAccessRule rule = Assert.IsInstanceOfType<FileSystemAccessRule>(rules[0]);
		Assert.AreEqual(identity.User, rule.IdentityReference);
		Assert.AreEqual(AccessControlType.Allow, rule.AccessControlType);
		Assert.AreEqual(FileSystemRights.FullControl, rule.FileSystemRights);
	}

	private static FileStream CreateNew(string path)
		=> new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
}
