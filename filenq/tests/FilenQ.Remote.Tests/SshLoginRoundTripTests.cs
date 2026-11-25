// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Secrets;
using FilenQ.Profiles.Storage;
using FilenQ.Sftp;
using FilenQ.TestSupport;

namespace FilenQ.Remote.Tests;

/// <summary>
/// What the login dialog saves is what the connection reads, against a real OpenSSH server: a login that the editor saved, with the passphrase of its key
/// kept in the secret store, is found again by its address, connects without a question and starts in the folder that was chosen.
/// </summary>
[TestClass]
public sealed class SshLoginRoundTripTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_login_saved_with_the_passphrase_of_its_key_is_found_by_its_address_and_connects_without_a_question()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		using TempDirectory work = new("filenq-round-trip");
		string start = work.Combine("start").Replace('\\', '/');
		Directory.CreateDirectory(start);

		CountingSecretStore secrets = new();
		Harness harness = new(secrets: secrets);
		await harness.TrustAsync(sshd, Token);
		using ProfileStore store = new(work.Combine(ProfileStore.DefaultFileName), secrets);
		HostProfile host = await store.AddAsync(new HostProfile { Id = Guid.NewGuid(), Name = "Round trip", Address = "127.0.0.1" }, Token);

		SshLoginSaved saved = await SshLoginEditor.SaveAsync(
			store,
			secrets,
			host,
			null,
			new SshLoginInput
			{
				UserName = sshd.UserName,
				Port = sshd.Port,
				Method = SshAuthMethod.PrivateKey,
				PrivateKeyPath = sshd.PassphraseProtectedClientKeyPath,
				KeyPassphrase = new SecretInput(true, sshd.Passphrase),
				DefaultRemoteFolder = start,
			},
			cancellationToken: Token);

		// "Open files" goes through the address of the login, so the address has to lead back to the login that was saved.
		RemoteUrl address = RemoteTargets.ToUrl(saved.Profile, saved.Login);

		if (!RemoteTargets.TryFind(address, [saved.Profile], out HostProfile? found, out SshEndpoint? login))
		{
			Assert.Fail("The address of the login that was saved leads to no saved login.");

			return;
		}

		Assert.AreEqual(saved.Login, login);
		Assert.AreEqual(saved.Profile.Id, found.Id);

		string file = await File.ReadAllTextAsync(work.Combine(ProfileStore.DefaultFileName), Token);

		Assert.DoesNotContain(sshd.Passphrase, file, StringComparison.Ordinal);

		int readsBefore = secrets.Reads;
		await using SftpSession session = (await harness.Connector.ConnectSftpAsync(found, login, cancellationToken: Token)).Session;

		Assert.AreEqual(0, harness.Interaction.Questions, "the passphrase that was saved is used, and nobody is asked");
		Assert.AreEqual(1, secrets.Reads - readsBefore, "the connection reads the passphrase once");

		RemoteStartFolder folder = await RemoteStart.ResolveAsync(session, login.DefaultRemoteFolder, Token);

		Assert.IsFalse(folder.FellBack);
		Assert.AreEqual(start, folder.Path);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_login_that_was_saved_to_be_asked_for_the_passphrase_asks_for_it_and_stores_nothing()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		using TempDirectory work = new("filenq-round-trip");

		CountingSecretStore secrets = new();
		Harness harness = new(secrets: secrets);
		await harness.TrustAsync(sshd, Token);
		harness.Interaction.OnPassphrase = _ => sshd.Passphrase;
		using ProfileStore store = new(work.Combine(ProfileStore.DefaultFileName), secrets);
		HostProfile host = await store.AddAsync(new HostProfile { Id = Guid.NewGuid(), Name = "Round trip", Address = "127.0.0.1" }, Token);

		SshLoginSaved saved = await SshLoginEditor.SaveAsync(
			store,
			secrets,
			host,
			null,
			new SshLoginInput
			{
				UserName = sshd.UserName,
				Port = sshd.Port,
				Method = SshAuthMethod.PrivateKey,
				PrivateKeyPath = sshd.PassphraseProtectedClientKeyPath,
				KeyPassphrase = new SecretInput(false),
			},
			cancellationToken: Token);

		Assert.IsNull(saved.Login.KeyPassphrase);

		await using SftpSession session = (await harness.Connector.ConnectSftpAsync(saved.Profile, saved.Login, cancellationToken: Token)).Session;

		Assert.HasCount(1, harness.Interaction.PassphrasePrompts, "the passphrase was not saved, so the person is asked once");
		Assert.AreEqual(0, secrets.Reads, "no reference, so nothing is read");

		string file = await File.ReadAllTextAsync(work.Combine(ProfileStore.DefaultFileName), Token);

		Assert.DoesNotContain(sshd.Passphrase, file, StringComparison.Ordinal);
		Assert.IsNull(await secrets.GetAsync(new SecretRef(saved.Profile.Id, saved.Login.Id, SecretPurpose.KeyPassphrase), Token), "nothing was kept");
	}
}
