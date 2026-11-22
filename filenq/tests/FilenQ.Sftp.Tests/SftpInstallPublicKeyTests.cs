// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.Connections.Keys;
using FilenQ.Connections.Ssh;
using FilenQ.TestSupport;

namespace FilenQ.Sftp.Tests;

/// <summary>
/// Installing a public key on a real SFTP server: the file that is changed is the witness (read with ordinary file APIs), and a real <c>sshd</c> that reads it decides whether
/// the key works. Every test has a home folder of its own, which the server starts in and reads keys from; the real home of the user who runs the tests is never touched.
/// </summary>
[TestClass]
public sealed class SftpInstallPublicKeyTests
{
	public TestContext TestContext { get; set; } = null!;

	/// <summary>A home folder, and a server that starts in it and lets in the keys that are in its <c>.ssh/authorized_keys</c> (as well as the key that the harness logs in with).</summary>
	private sealed class Setup(TempDirectory home, SftpServer server) : IAsyncDisposable
	{
		public SftpServer Server { get; } = server;

		public string Home { get; } = home.Path;

		public string Ssh { get; } = home.Combine(".ssh");

		public string Keys { get; } = Path.Combine(home.Path, ".ssh", "authorized_keys");

		public async ValueTask DisposeAsync()
		{
			await Server.DisposeAsync().ConfigureAwait(false);

			// A test may have made a folder that nobody can enter, and that cannot be deleted.
			if (Directory.Exists(Home))
			{
				foreach (string folder in Directory.EnumerateDirectories(Home, "*", SearchOption.AllDirectories))
					File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

				File.SetUnixFileMode(Home, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			}

			home.Dispose();
		}
	}

	private static async Task<Setup> StartAsync()
	{
		TempDirectory home = new("filenq-home");

		try
		{
			SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync(new SshdFixtureOptions
			{
				EnableSftp = true,
				SftpStartDirectory = home.Path,
				ExtraAuthorizedKeysFile = home.Combine(".ssh/authorized_keys"),
			}));

			return new Setup(home, server);
		}
		catch
		{
			home.Dispose();
			throw;
		}
	}

	/// <summary>A test that needs a folder that its owner cannot write in means nothing for an account that file modes do not bind (root): it says so, and the gate that wants every test to run then fails, as it should.</summary>
	private static void RequireAccountBoundByFileModes()
	{
		if (Environment.IsPrivilegedProcess)
			Assert.Inconclusive("The account that runs the tests is not bound by file modes (it is root), and this test needs a folder that it cannot write in.");
	}

	private static UnixFileMode Mode(string octal)
		=> (UnixFileMode)Convert.ToInt32(octal, 8);

	private static SshPublicKey NewKey(string comment = "installed@test", SshKeyKind kind = SshKeyKind.Ed25519)
	{
		using GeneratedSshKey generated = SshKeyGenerator.Generate(kind, comment);

		return SshPublicKey.Parse(generated.PublicKeyLine);
	}

	/// <summary>A <c>.ssh</c> folder with an <c>authorized_keys</c> file of this content and these modes, made with ordinary file APIs.</summary>
	private static async Task WriteKeysAsync(Setup setup, byte[] content, CancellationToken cancellationToken, string fileMode = "600", string folderMode = "700")
	{
		_ = Directory.CreateDirectory(setup.Ssh);
		await File.WriteAllBytesAsync(setup.Keys, content, cancellationToken);
		File.SetUnixFileMode(setup.Keys, Mode(fileMode));
		File.SetUnixFileMode(setup.Ssh, Mode(folderMode));
	}

	private static Task WriteKeysAsync(Setup setup, string content, CancellationToken cancellationToken, string fileMode = "600", string folderMode = "700")
		=> WriteKeysAsync(setup, Encoding.UTF8.GetBytes(content), cancellationToken, fileMode, folderMode);

	private static string[] Names(string folder)
		=> [.. Directory.EnumerateFileSystemEntries(folder).Select(static path => Path.GetFileName(path)).Order(StringComparer.Ordinal)];

	// ---------------------------------------------------------------------------------------------------- what an install does

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_key_that_the_server_turns_away_logs_in_once_it_is_installed()
	{
		await using Setup setup = await StartAsync();
		using TempDirectory keys = new("filenq-installkey");
		using GeneratedSshKey generated = SshKeyGenerator.Generate(SshKeyKind.Ed25519, "installed@test");
		SavedSshKey saved = await SshKeyFiles.SaveAsync(generated, keys.Path, "id_new", cancellationToken: TestContext.CancellationToken);
		SshPublicKey key = SshPublicKey.Parse(generated.PublicKeyLine);

		// Nobody has told the server about the key, so it must refuse it: the login below proves something.
		SshConnectionFailedException refused = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => SftpSession.ConnectAsync(setup.Server.Connection(privateKeyPath: saved.PrivateKeyPath), cancellationToken: TestContext.CancellationToken));

		Assert.IsTrue(
			refused.Reason is SshConnectionFailureReason.AuthenticationFailed or SshConnectionFailureReason.TooManyAttempts or SshConnectionFailureReason.ConnectionFailed,
			$"The key was refused for the wrong reason: {refused.Reason}.");
		Assert.IsTrue(await setup.Server.Sshd.WaitForLogAsync("[preauth]", TimeSpan.FromSeconds(10)), "the server never logged the end of the connection. Log:" + Environment.NewLine + setup.Server.Sshd.Log);
		Assert.DoesNotContain("Accepted publickey", setup.Server.Sshd.Log, StringComparison.Ordinal);

		await using (SftpSession admin = await setup.Server.ConnectAsync(TestContext.CancellationToken))
		{
			SftpKeyInstallResult result = await admin.InstallPublicKeyAsync(key, setup.Home, TestContext.CancellationToken);

			Assert.AreEqual(SftpKeyInstallOutcome.Installed, result.Outcome);
			Assert.AreEqual(setup.Home + "/.ssh/authorized_keys", result.AuthorizedKeysPath);
			Assert.IsTrue(result.CreatedSshFolder, "the folder was not there");
			Assert.IsTrue(result.CreatedFile, "and neither was the file");
			Assert.IsFalse(result.ModesTooOpen);
		}

		Assert.AreEqual(generated.PublicKeyLine + "\n", await File.ReadAllTextAsync(setup.Keys, TestContext.CancellationToken));
		Assert.AreEqual(Mode("700"), File.GetUnixFileMode(setup.Ssh) & Mode("777"), "the folder is for its owner only");
		Assert.AreEqual(Mode("600"), File.GetUnixFileMode(setup.Keys) & Mode("777"), "and so is the file");
		CollectionAssert.AreEqual(new[] { "authorized_keys" }, Names(setup.Ssh), "nothing else is left in the folder");

		await using SftpSession installed = await SftpSession.ConnectAsync(setup.Server.Connection(privateKeyPath: saved.PrivateKeyPath), cancellationToken: TestContext.CancellationToken);
		SftpEntry folder = await installed.StatAsync(setup.Home + "/.ssh", TestContext.CancellationToken);

		Assert.AreEqual(SftpEntryKind.Directory, folder.Kind, "the server let the installed key in, and the session works");
		Assert.IsTrue(await setup.Server.Sshd.WaitForLogAsync("Accepted publickey for " + setup.Server.Sshd.UserName, TimeSpan.FromSeconds(10)), "the server did not log a public key login. Log:" + Environment.NewLine + setup.Server.Sshd.Log);
		Assert.Contains(key.FingerprintSha256, setup.Server.Sshd.Log, $"the server must have named the installed key. Log:{Environment.NewLine}{setup.Server.Sshd.Log}");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_key_that_is_in_the_file_is_not_added_again_and_the_file_is_not_written()
	{
		await using Setup setup = await StartAsync();
		SshPublicKey key = NewKey();
		await using SftpSession session = await setup.Server.ConnectAsync(TestContext.CancellationToken);
		_ = await session.InstallPublicKeyAsync(key, setup.Home, TestContext.CancellationToken);

		byte[] before = await File.ReadAllBytesAsync(setup.Keys, TestContext.CancellationToken);
		DateTime old = new(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
		File.SetLastWriteTimeUtc(setup.Keys, old);

		// The same key with another comment is the same key.
		SshPublicKey sameKey = SshPublicKey.Parse($"{key.Algorithm} {Convert.ToBase64String(key.AsSpan())} another comment");
		SftpKeyInstallResult again = await session.InstallPublicKeyAsync(sameKey, setup.Home, TestContext.CancellationToken);

		Assert.AreEqual(SftpKeyInstallOutcome.AlreadyInstalled, again.Outcome);
		Assert.AreEqual(setup.Home + "/.ssh/authorized_keys", again.AuthorizedKeysPath);
		Assert.IsFalse(again.CreatedSshFolder);
		Assert.IsFalse(again.CreatedFile);
		CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(setup.Keys, TestContext.CancellationToken));
		Assert.AreEqual(old, File.GetLastWriteTimeUtc(setup.Keys), "the file was not written at all");
		CollectionAssert.AreEqual(new[] { "authorized_keys" }, Names(setup.Ssh));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_key_is_added_below_what_the_file_has_and_what_it_has_stays_byte_for_byte_with_its_mode()
	{
		await using Setup setup = await StartAsync();
		SshPublicKey key = NewKey("Žluťoučký kůň");

		// Comments, a line break of Windows, a byte that is no text, a line that is nearly a key, and a last line without a line break.
		byte[] existing = [.. "# team keys\r\n"u8, 0xFF, 0x00, .. "\nssh-ed25519 AAAA broken line\n"u8, .. "not a key at all"u8];
		await WriteKeysAsync(setup, existing, TestContext.CancellationToken, fileMode: "640");
		await using SftpSession session = await setup.Server.ConnectAsync(TestContext.CancellationToken);

		SftpKeyInstallResult result = await session.InstallPublicKeyAsync(key, setup.Home, TestContext.CancellationToken);

		Assert.AreEqual(SftpKeyInstallOutcome.Installed, result.Outcome);
		Assert.IsFalse(result.CreatedSshFolder);
		Assert.IsFalse(result.CreatedFile);
		byte[] expected = [.. existing, (byte)'\n', .. Encoding.UTF8.GetBytes(key.PublicKeyLine), (byte)'\n'];
		CollectionAssert.AreEqual(expected, await File.ReadAllBytesAsync(setup.Keys, TestContext.CancellationToken), "the line is written in UTF-8 below the old content");
		Assert.AreEqual(Mode("640"), File.GetUnixFileMode(setup.Keys) & Mode("777"), "a file that is replaced keeps its permissions");
		CollectionAssert.AreEqual(new[] { "authorized_keys" }, Names(setup.Ssh), "no temporary file is left");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_second_key_goes_below_the_first_and_both_stay()
	{
		await using Setup setup = await StartAsync();
		SshPublicKey first = NewKey("first@test");
		SshPublicKey second = NewKey("second@test", SshKeyKind.EcdsaP256);
		await using SftpSession session = await setup.Server.ConnectAsync(TestContext.CancellationToken);

		_ = await session.InstallPublicKeyAsync(first, setup.Home, TestContext.CancellationToken);
		SftpKeyInstallResult result = await session.InstallPublicKeyAsync(second, setup.Home, TestContext.CancellationToken);

		Assert.AreEqual(SftpKeyInstallOutcome.Installed, result.Outcome);
		Assert.IsFalse(result.CreatedFile, "the second key goes into the file that the first one made");
		Assert.AreEqual($"{first.PublicKeyLine}\n{second.PublicKeyLine}\n", await File.ReadAllTextAsync(setup.Keys, TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_key_that_is_in_the_file_only_with_options_is_left_alone_and_a_certificate_authority_is_not_the_key()
	{
		await using Setup setup = await StartAsync();
		SshPublicKey key = NewKey();
		await using SftpSession session = await setup.Server.ConnectAsync(TestContext.CancellationToken);

		string restricted = $"no-pty,command=\"/bin/true\" {key.PublicKeyLine}\n";
		await WriteKeysAsync(setup, restricted, TestContext.CancellationToken);

		SftpKeyInstallResult result = await session.InstallPublicKeyAsync(key, setup.Home, TestContext.CancellationToken);

		Assert.AreEqual(SftpKeyInstallOutcome.AlreadyInstalledWithOptions, result.Outcome);
		Assert.IsFalse(result.CreatedFile);
		Assert.AreEqual(restricted, await File.ReadAllTextAsync(setup.Keys, TestContext.CancellationToken), "a plain line would take the limits away");

		// A key that signs other keys does not let in the key itself.
		string authority = $"cert-authority {key.PublicKeyLine}\n";
		await File.WriteAllTextAsync(setup.Keys, authority, TestContext.CancellationToken);

		SftpKeyInstallResult added = await session.InstallPublicKeyAsync(key, setup.Home, TestContext.CancellationToken);

		Assert.AreEqual(SftpKeyInstallOutcome.Installed, added.Outcome);
		Assert.AreEqual(authority + key.PublicKeyLine + "\n", await File.ReadAllTextAsync(setup.Keys, TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_key_is_written_through_a_link_and_the_link_stays_a_link()
	{
		await using Setup setup = await StartAsync();
		SshPublicKey key = NewKey();
		await WriteKeysAsync(setup, "# the real list\n", TestContext.CancellationToken);
		string real = Path.Combine(setup.Ssh, "keys_real");
		File.Move(setup.Keys, real);
		File.SetUnixFileMode(real, Mode("640"));
		_ = File.CreateSymbolicLink(setup.Keys, "keys_real");
		await using SftpSession session = await setup.Server.ConnectAsync(TestContext.CancellationToken);

		SftpKeyInstallResult result = await session.InstallPublicKeyAsync(key, setup.Home, TestContext.CancellationToken);

		Assert.AreEqual(SftpKeyInstallOutcome.Installed, result.Outcome);
		Assert.IsFalse(result.CreatedFile);
		Assert.AreEqual("keys_real", new FileInfo(setup.Keys).LinkTarget, "the link is still the link");
		Assert.AreEqual("# the real list\n" + key.PublicKeyLine + "\n", await File.ReadAllTextAsync(real, TestContext.CancellationToken));
		Assert.AreEqual(Mode("640"), File.GetUnixFileMode(real) & Mode("777"));
		CollectionAssert.AreEqual(new[] { "authorized_keys", "keys_real" }, Names(setup.Ssh), "no temporary file is left");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_home_folder_that_is_a_link_to_a_folder_is_followed()
	{
		await using Setup setup = await StartAsync();
		SshPublicKey key = NewKey();
		using TempDirectory links = new("filenq-homelink");
		string link = links.Combine("home");
		_ = Directory.CreateSymbolicLink(link, setup.Home);
		await using SftpSession session = await setup.Server.ConnectAsync(TestContext.CancellationToken);

		SftpKeyInstallResult result = await session.InstallPublicKeyAsync(key, link, TestContext.CancellationToken);

		Assert.AreEqual(SftpKeyInstallOutcome.Installed, result.Outcome);
		Assert.IsTrue(result.CreatedSshFolder);
		Assert.AreEqual(link + "/.ssh/authorized_keys", result.AuthorizedKeysPath, "the path that is shown is the one that was asked for, not the one behind the link");
		Assert.AreEqual(key.PublicKeyLine + "\n", await File.ReadAllTextAsync(setup.Keys, TestContext.CancellationToken), "the file is in the folder that the link points to");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task By_default_the_home_folder_is_the_folder_that_the_server_starts_in()
	{
		await using Setup setup = await StartAsync();
		SshPublicKey key = NewKey();
		await using SftpSession session = await setup.Server.ConnectAsync(TestContext.CancellationToken);

		SftpKeyInstallResult result = await session.InstallPublicKeyAsync(key, cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(SftpKeyInstallOutcome.Installed, result.Outcome);
		Assert.AreEqual(key.PublicKeyLine + "\n", await File.ReadAllTextAsync(setup.Keys, TestContext.CancellationToken), "the file is in the folder that the server was told to start in");
		Assert.AreEqual(session.GetAuthorizedKeysPath(), result.AuthorizedKeysPath, "the path that a person is shown before they agree is the path that is used");
		Assert.AreEqual(session.InitialDirectory + "/.ssh/authorized_keys", session.GetAuthorizedKeysPath());
		Assert.AreEqual("/somewhere/else/.ssh/authorized_keys", session.GetAuthorizedKeysPath("/somewhere/else"));
		Assert.AreEqual("/home/x/.ssh/authorized_keys", session.GetAuthorizedKeysPath("/home/x/"));
		Assert.AreEqual("/.ssh/authorized_keys", session.GetAuthorizedKeysPath("/"));
		Assert.AreEqual("/home/x/.ssh/authorized_keys", session.GetAuthorizedKeysPath("/home//x/./"), "repeated separators and . segments are collapsed");
		Assert.AreEqual("/.ssh/authorized_keys", session.GetAuthorizedKeysPath("//"));
	}

	// ---------------------------------------------------------------------------------------------------- what stands in the way

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_home_folder_that_is_missing_or_is_a_file_is_refused_before_anything_is_made()
	{
		await using Setup setup = await StartAsync();
		SshPublicKey key = NewKey();
		await using SftpSession session = await setup.Server.ConnectAsync(TestContext.CancellationToken);
		string missing = Path.Combine(setup.Home, "nowhere");
		string file = Path.Combine(setup.Home, "a_file");
		await File.WriteAllTextAsync(file, "x", TestContext.CancellationToken);

		SftpOperationException notFound = await Assert.ThrowsExactlyAsync<SftpOperationException>(() => session.InstallPublicKeyAsync(key, missing, TestContext.CancellationToken));
		SftpOperationException notAFolder = await Assert.ThrowsExactlyAsync<SftpOperationException>(() => session.InstallPublicKeyAsync(key, file, TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.NotFound, notFound.Reason);
		Assert.AreEqual(missing, notFound.Path);
		Assert.AreEqual(SftpFailureReason.NotADirectory, notAFolder.Reason);
		Assert.AreEqual(file, notAFolder.Path);
		Assert.IsFalse(Directory.Exists(missing), "nothing was made up out of a path that does not exist");
		Assert.IsFalse(Directory.Exists(setup.Ssh));
		CollectionAssert.AreEqual(new[] { "a_file" }, Names(setup.Home));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Something_that_is_not_a_folder_at_ssh_ends_the_install_and_is_left_alone()
	{
		await using Setup setup = await StartAsync();
		await File.WriteAllTextAsync(setup.Ssh, "mine", TestContext.CancellationToken);
		await using SftpSession session = await setup.Server.ConnectAsync(TestContext.CancellationToken);

		SftpOperationException failure = await Assert.ThrowsExactlyAsync<SftpOperationException>(() => session.InstallPublicKeyAsync(NewKey(), setup.Home, TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.NotADirectory, failure.Reason);
		Assert.AreEqual(setup.Home + "/.ssh", failure.Path);
		Assert.AreEqual("mine", await File.ReadAllTextAsync(setup.Ssh, TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_at_authorized_keys_ends_the_install_and_is_left_alone()
	{
		await using Setup setup = await StartAsync();
		_ = Directory.CreateDirectory(setup.Keys);
		await using SftpSession session = await setup.Server.ConnectAsync(TestContext.CancellationToken);

		SftpOperationException failure = await Assert.ThrowsExactlyAsync<SftpOperationException>(() => session.InstallPublicKeyAsync(NewKey(), setup.Home, TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.NotAFile, failure.Reason);
		Assert.AreEqual(setup.Home + "/.ssh/authorized_keys", failure.Path);
		Assert.IsEmpty(Directory.EnumerateFileSystemEntries(setup.Keys));
		CollectionAssert.AreEqual(new[] { "authorized_keys" }, Names(setup.Ssh));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_where_the_user_may_not_write_is_refused_and_nothing_is_left_behind()
	{
		RequireAccountBoundByFileModes();
		await using Setup setup = await StartAsync();
		await WriteKeysAsync(setup, "# mine\n", TestContext.CancellationToken, folderMode: "500");
		await using SftpSession session = await setup.Server.ConnectAsync(TestContext.CancellationToken);
		List<int> attempts = [];

		session.AfterReadingAuthorizedKeys = attempt =>
		{
			attempts.Add(attempt);

			return Task.CompletedTask;
		};

		SftpOperationException failure = await Assert.ThrowsExactlyAsync<SftpOperationException>(() => session.InstallPublicKeyAsync(NewKey(), setup.Home, TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.PermissionDenied, failure.Reason);
		Assert.AreEqual("# mine\n", await File.ReadAllTextAsync(setup.Keys, TestContext.CancellationToken));
		CollectionAssert.AreEqual(new[] { "authorized_keys" }, Names(setup.Ssh), "no temporary file is left");
		CollectionAssert.AreEqual(new[] { 1 }, attempts, "a refusal is not a change under the install: it ends the install at once, it is not tried again");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_home_folder_must_be_an_absolute_path_and_the_key_is_needed()
	{
		await using Setup setup = await StartAsync();
		await using SftpSession session = await setup.Server.ConnectAsync(TestContext.CancellationToken);
		SshPublicKey key = NewKey();

		_ = await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => session.InstallPublicKeyAsync(null!, setup.Home, TestContext.CancellationToken));

		foreach (string wrong in new[] { "relative/home", "home", string.Empty, "/home/a\0b", "/" + new string('a', SftpPath.MaxPathBytes) })
		{
			_ = await Assert.ThrowsAsync<ArgumentException>(() => session.InstallPublicKeyAsync(key, wrong, TestContext.CancellationToken));
			_ = Assert.Throws<ArgumentException>(() => session.GetAuthorizedKeysPath(wrong));
		}

		Assert.IsFalse(Directory.Exists(setup.Ssh), "nothing was made");
	}

	// ---------------------------------------------------------------------------------------------------- how much of the file is read

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_of_the_longest_size_is_read_and_a_file_of_one_byte_more_is_refused()
	{
		await using Setup setup = await StartAsync();
		SshPublicKey key = NewKey();
		await using SftpSession session = await setup.Server.ConnectAsync(TestContext.CancellationToken);

		byte[] longest = [.. Enumerable.Repeat((byte)'#', SftpSession.MaxAuthorizedKeysBytes - 1), (byte)'\n'];
		await WriteKeysAsync(setup, longest, TestContext.CancellationToken);

		SftpKeyInstallResult result = await session.InstallPublicKeyAsync(key, setup.Home, TestContext.CancellationToken);

		Assert.AreEqual(SftpKeyInstallOutcome.Installed, result.Outcome);
		byte[] after = await File.ReadAllBytesAsync(setup.Keys, TestContext.CancellationToken);
		Assert.IsTrue(after.AsSpan(0, longest.Length).SequenceEqual(longest), "what was in the file is kept");
		Assert.AreEqual(key.PublicKeyLine + "\n", Encoding.UTF8.GetString(after.AsSpan(longest.Length)));

		byte[] tooLong = [.. Enumerable.Repeat((byte)'#', SftpSession.MaxAuthorizedKeysBytes), (byte)'\n'];
		await File.WriteAllBytesAsync(setup.Keys, tooLong, TestContext.CancellationToken);

		SftpOperationException failure = await Assert.ThrowsExactlyAsync<SftpOperationException>(() => session.InstallPublicKeyAsync(NewKey(), setup.Home, TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.Failure, failure.Reason);
		Assert.Contains("too large to be changed", failure.Message, StringComparison.Ordinal, "the size that the server reports is checked before anything is read");
		Assert.AreEqual(setup.Home + "/.ssh/authorized_keys", failure.Path);
		CollectionAssert.AreEqual(tooLong, await File.ReadAllBytesAsync(setup.Keys, TestContext.CancellationToken), "the file is as it was");
	}

	[TestMethod]
	[DataRow(1, DisplayName = "to one byte more than the longest size")]
	[DataRow(10, DisplayName = "to ten bytes more than the longest size")]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_grows_beyond_the_longest_size_while_it_is_read_is_refused(int bytesOver)
	{
		await using Setup setup = await StartAsync();
		await WriteKeysAsync(setup, "# small\n", TestContext.CancellationToken);
		await using SftpSession session = await setup.Server.ConnectAsync(TestContext.CancellationToken);
		int grown = SftpSession.MaxAuthorizedKeysBytes + bytesOver;

		// The server said "8 bytes" and then the file grows: the memory that the read may take is bounded all the same. The read says so; the install that would start again
		// after a read that had gone through would find the size too large by the check that comes first, and say it in other words.
		session.AfterStatOfAuthorizedKeys = async _ => await File.AppendAllTextAsync(setup.Keys, new string('#', grown - 8), TestContext.CancellationToken);

		SftpOperationException failure = await Assert.ThrowsExactlyAsync<SftpOperationException>(() => session.InstallPublicKeyAsync(NewKey(), setup.Home, TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.Failure, failure.Reason);
		Assert.Contains("too large to be read", failure.Message, StringComparison.Ordinal);
		Assert.AreEqual(grown, new FileInfo(setup.Keys).Length, "what the file got meanwhile is not touched");
	}

	// ---------------------------------------------------------------------------------------------------- a file that changes under the install

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_change_between_the_stat_and_the_read_is_caught_and_the_install_starts_again()
	{
		await using Setup setup = await StartAsync();
		SshPublicKey key = NewKey();
		await WriteKeysAsync(setup, "# one\n", TestContext.CancellationToken);
		await using SftpSession session = await setup.Server.ConnectAsync(TestContext.CancellationToken);
		List<int> attempts = [];

		session.AfterStatOfAuthorizedKeys = async attempt =>
		{
			attempts.Add(attempt);

			if (attempt is 1)
				await File.AppendAllTextAsync(setup.Keys, "# two\n", TestContext.CancellationToken);
		};

		SftpKeyInstallResult result = await session.InstallPublicKeyAsync(key, setup.Home, TestContext.CancellationToken);

		// What is read is never older than the version it is compared with: the version is taken before the read, so this change is noticed (and costs a second attempt)
		// instead of being written over with a copy that was made before it.
		Assert.AreEqual(SftpKeyInstallOutcome.Installed, result.Outcome);
		CollectionAssert.AreEqual(new[] { 1, 2 }, attempts);
		Assert.AreEqual("# one\n# two\n" + key.PublicKeyLine + "\n", await File.ReadAllTextAsync(setup.Keys, TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_change_between_the_read_and_the_write_loses_nobodys_line()
	{
		await using Setup setup = await StartAsync();
		SshPublicKey key = NewKey();
		SshPublicKey other = NewKey("somebody@else");
		await WriteKeysAsync(setup, "# one\n", TestContext.CancellationToken);
		await using SftpSession session = await setup.Server.ConnectAsync(TestContext.CancellationToken);
		List<int> attempts = [];

		session.AfterReadingAuthorizedKeys = async attempt =>
		{
			attempts.Add(attempt);

			if (attempt is 1)
				await File.AppendAllTextAsync(setup.Keys, other.PublicKeyLine + "\n", TestContext.CancellationToken);
		};

		SftpKeyInstallResult result = await session.InstallPublicKeyAsync(key, setup.Home, TestContext.CancellationToken);

		Assert.AreEqual(SftpKeyInstallOutcome.Installed, result.Outcome);
		CollectionAssert.AreEqual(new[] { 1, 2 }, attempts, "the install started again from reading the file");
		Assert.AreEqual($"# one\n{other.PublicKeyLine}\n{key.PublicKeyLine}\n", await File.ReadAllTextAsync(setup.Keys, TestContext.CancellationToken));
		CollectionAssert.AreEqual(new[] { "authorized_keys" }, Names(setup.Ssh), "the temporary file of the first attempt is gone");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_permissions_that_are_reported_are_those_of_the_file_after_the_install_also_when_they_changed_meanwhile()
	{
		await using Setup setup = await StartAsync();
		SshPublicKey key = NewKey();
		await WriteKeysAsync(setup, "# one\n", TestContext.CancellationToken);
		await using SftpSession session = await setup.Server.ConnectAsync(TestContext.CancellationToken);

		// A change of the permissions is no change of the version (size and modification time), so the install goes on and keeps the permissions that the file has by then.
		session.AfterReadingAuthorizedKeys = _ =>
		{
			File.SetUnixFileMode(setup.Keys, Mode("666"));

			return Task.CompletedTask;
		};

		SftpKeyInstallResult result = await session.InstallPublicKeyAsync(key, setup.Home, TestContext.CancellationToken);

		Assert.AreEqual(SftpKeyInstallOutcome.Installed, result.Outcome);
		Assert.AreEqual(Mode("666"), File.GetUnixFileMode(setup.Keys), "the file keeps the permissions it has");
		Assert.IsTrue(result.ModesTooOpen, "the warning is about the file as it is now, not as it was when it was read");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_keeps_changing_ends_in_a_conflict_after_four_attempts_and_nothing_is_lost()
	{
		await using Setup setup = await StartAsync();
		await WriteKeysAsync(setup, "# one\n", TestContext.CancellationToken);
		await using SftpSession session = await setup.Server.ConnectAsync(TestContext.CancellationToken);
		int attempts = 0;

		session.AfterReadingAuthorizedKeys = async attempt =>
		{
			attempts = attempt;
			await File.AppendAllTextAsync(setup.Keys, $"# change {attempt}\n", TestContext.CancellationToken);
		};

		SftpOperationException failure = await Assert.ThrowsExactlyAsync<SftpOperationException>(() => session.InstallPublicKeyAsync(NewKey(), setup.Home, TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.Conflict, failure.Reason);
		Assert.AreEqual(4, attempts);
		Assert.AreEqual("# one\n# change 1\n# change 2\n# change 3\n# change 4\n", await File.ReadAllTextAsync(setup.Keys, TestContext.CancellationToken), "every change that was made meanwhile is still there");
		CollectionAssert.AreEqual(new[] { "authorized_keys" }, Names(setup.Ssh), "no temporary file is left");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_appears_between_the_read_and_the_write_is_never_replaced()
	{
		await using Setup setup = await StartAsync();
		SshPublicKey key = NewKey();
		await using SftpSession session = await setup.Server.ConnectAsync(TestContext.CancellationToken);
		List<int> attempts = [];

		session.AfterReadingAuthorizedKeys = async attempt =>
		{
			attempts.Add(attempt);

			if (attempt is 1)
				await File.WriteAllTextAsync(setup.Keys, "# made meanwhile\n", TestContext.CancellationToken);
		};

		SftpKeyInstallResult result = await session.InstallPublicKeyAsync(key, setup.Home, TestContext.CancellationToken);

		Assert.AreEqual(SftpKeyInstallOutcome.Installed, result.Outcome);
		Assert.IsTrue(result.CreatedSshFolder);
		Assert.IsFalse(result.CreatedFile, "it was somebody else who made the file");
		CollectionAssert.AreEqual(new[] { 1, 2 }, attempts);
		Assert.AreEqual("# made meanwhile\n" + key.PublicKeyLine + "\n", await File.ReadAllTextAsync(setup.Keys, TestContext.CancellationToken));
		CollectionAssert.AreEqual(new[] { "authorized_keys" }, Names(setup.Ssh));
	}

	// ---------------------------------------------------------------------------------------------------- what sshd would say about the permissions

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Permissions_that_make_sshd_ignore_the_file_are_reported_wherever_they_are()
	{
		await using Setup setup = await StartAsync();
		await using SftpSession session = await setup.Server.ConnectAsync(TestContext.CancellationToken);

		// The home folder, the folder of the key and the file: sshd refuses a file when the group or everybody can write to any of them.
		(string Name, string HomeMode, string FolderMode, string FileMode, bool TooOpen)[] cases =
		[
			("as it should be", "700", "700", "600", false),
			("readable by all", "755", "755", "644", false),
			("the folder is writable by its group", "700", "770", "600", true),
			("the folder is writable by everybody", "700", "702", "600", true),
			("the file is writable by its group", "700", "700", "660", true),
			("the file is writable by everybody", "700", "700", "606", true),
			("the home folder is writable by its group", "770", "700", "600", true),
			("the home folder is writable by everybody", "707", "700", "600", true),
		];

		foreach (bool installed in new[] { true, false })
		{
			foreach ((string name, string homeMode, string folderMode, string fileMode, bool tooOpen) in cases)
			{
				SshPublicKey key = NewKey();
				string existing = installed ? key.PublicKeyLine + "\n" : "# nothing yet\n";
				await WriteKeysAsync(setup, existing, TestContext.CancellationToken, fileMode: fileMode, folderMode: folderMode);
				File.SetUnixFileMode(setup.Home, Mode(homeMode));

				SftpKeyInstallResult result = await session.InstallPublicKeyAsync(key, setup.Home, TestContext.CancellationToken);

				string label = $"{name} ({(installed ? "the key is there" : "the key is added")})";
				Assert.AreEqual(installed ? SftpKeyInstallOutcome.AlreadyInstalled : SftpKeyInstallOutcome.Installed, result.Outcome, label);
				Assert.AreEqual(tooOpen, result.ModesTooOpen, label);

				File.SetUnixFileMode(setup.Home, Mode("700"));
			}
		}
	}

	// ---------------------------------------------------------------------------------------------------- what is said and what is stopped

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Only_the_server_and_the_outcome_are_logged_and_nothing_of_the_key_or_the_path()
	{
		await using Setup setup = await StartAsync();
		SshPublicKey key = NewKey("private-comment@laptop");
		CapturingLogger logger = new();
		await using SftpSession session = await setup.Server.ConnectAsync(TestContext.CancellationToken, logger: logger);

		_ = await session.InstallPublicKeyAsync(key, setup.Home, TestContext.CancellationToken);
		_ = await session.InstallPublicKeyAsync(key, setup.Home, TestContext.CancellationToken);

		string all = string.Join('\n', logger.Messages);
		Assert.Contains("Installing a public key on [127.0.0.1]:", all, StringComparison.Ordinal);
		Assert.Contains("Installed", all, StringComparison.Ordinal);
		Assert.Contains("AlreadyInstalled", all, StringComparison.Ordinal);

		foreach (string secret in new[] { setup.Home, ".ssh", "authorized_keys", "private-comment", "laptop", key.FingerprintSha256, Convert.ToBase64String(key.AsSpan()) })
			Assert.DoesNotContain(secret, all, StringComparison.Ordinal, "the log must not tell: " + secret);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_install_that_is_canceled_after_the_read_leaves_the_file_as_it_was()
	{
		await using Setup setup = await StartAsync();
		await WriteKeysAsync(setup, "# mine\n", TestContext.CancellationToken);
		await using SftpSession session = await setup.Server.ConnectAsync(TestContext.CancellationToken);

		using CancellationTokenSource late = new();
		session.AfterReadingAuthorizedKeys = async _ => await late.CancelAsync();
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => session.InstallPublicKeyAsync(NewKey(), setup.Home, late.Token));

		Assert.AreEqual("# mine\n", await File.ReadAllTextAsync(setup.Keys, TestContext.CancellationToken));
		CollectionAssert.AreEqual(new[] { "authorized_keys" }, Names(setup.Ssh), "no temporary file is left");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_install_that_is_canceled_before_it_starts_makes_nothing()
	{
		await using Setup setup = await StartAsync();
		await using SftpSession session = await setup.Server.ConnectAsync(TestContext.CancellationToken);

		using CancellationTokenSource early = new();
		await early.CancelAsync();
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => session.InstallPublicKeyAsync(NewKey(), setup.Home, early.Token));

		Assert.IsFalse(Directory.Exists(setup.Ssh));
	}
}
