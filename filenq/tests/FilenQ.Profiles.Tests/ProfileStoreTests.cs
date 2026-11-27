// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text.Json;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Secrets;
using FilenQ.Profiles.Storage;

namespace FilenQ.Profiles.Tests;

[TestClass]
public sealed class ProfileStoreTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	// ---- Reading ----

	[TestMethod]
	public async Task A_store_without_a_file_is_empty_and_reading_creates_nothing()
	{
		using StoreFixture fx = new();

		ProfileStoreSnapshot snapshot = await fx.Store.LoadAsync(Token);

		Assert.AreEqual(ProfileStoreStatus.Missing, snapshot.Status);
		Assert.IsEmpty(snapshot.Profiles);
		Assert.AreEqual(0, snapshot.Revision);
		Assert.IsTrue(snapshot.CanWrite);
		Assert.IsFalse(snapshot.BackupAvailable);
		Assert.IsNull(snapshot.Problem);
		Assert.IsFalse(Directory.Exists(fx.FolderPath), "a read must not create the data folder");
	}

	[TestMethod]
	public void The_file_path_must_be_a_full_path()
	{
		Assert.ThrowsExactly<ArgumentException>(() => new ProfileStore("profiles.json"));
		Assert.ThrowsExactly<ArgumentException>(() => new ProfileStore("  "));
		Assert.ThrowsExactly<ArgumentNullException>(() => new ProfileStore(null!));
	}

	// ---- Add ----

	[TestMethod]
	public async Task Add_creates_the_folder_and_the_file_and_stamps_version_and_times()
	{
		using StoreFixture fx = new();
		HostProfile caller = Samples.Profile(1) with { Version = 7, CreatedUtc = new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero), ModifiedUtc = new DateTimeOffset(2002, 2, 2, 0, 0, 0, TimeSpan.Zero) };

		HostProfile added = await fx.Store.AddAsync(caller, Token);

		Assert.AreEqual(1, added.Version, "the store owns the version");
		Assert.AreEqual(StoreFixture.Start, added.CreatedUtc, "the store owns the times");
		Assert.AreEqual(StoreFixture.Start, added.ModifiedUtc);
		Assert.IsTrue(File.Exists(fx.FilePath));

		ProfileStoreSnapshot loaded = await fx.Store.LoadAsync(Token);
		Assert.AreEqual(ProfileStoreStatus.Ok, loaded.Status);
		Assert.AreEqual(1, loaded.Revision);
		Assert.HasCount(1, loaded.Profiles);
		Samples.AssertSame(added, loaded.Profiles[0]);
		Assert.IsFalse(File.Exists(fx.TempPath), "the temporary file is gone after the move");
	}

	[TestMethod]
	public async Task Add_stores_the_normalized_form()
	{
		using StoreFixture fx = new();
		HostProfile messy = Samples.Profile(1) with { Name = "  Web  ", Address = "  WWW.Example.Test.  ", Labels = ["a", " A "], Notes = "  " };

		HostProfile added = await fx.Store.AddAsync(messy, Token);

		Assert.AreEqual("Web", added.Name);
		Assert.AreEqual("www.example.test", added.Address);
		CollectionAssert.AreEqual(new[] { "a" }, added.Labels.ToArray());
		Assert.IsNull(added.Notes);
	}

	[TestMethod]
	public async Task A_profile_with_every_kind_of_endpoint_survives_a_reload_by_another_store()
	{
		using StoreFixture fx = new();
		HostProfile full = Samples.Full(1);

		HostProfile added = await fx.Store.AddAsync(full, Token);
		using ProfileStore other = new(fx.FilePath);
		ProfileStoreSnapshot loaded = await other.LoadAsync(Token);

		Assert.AreEqual(ProfileStoreStatus.Ok, loaded.Status);
		Samples.AssertSame(added, loaded.Profiles[0]);
		Assert.HasCount(6, loaded.Profiles[0].Endpoints);
		Assert.IsInstanceOfType<SshEndpoint>(loaded.Profiles[0].Endpoints[0]);
		Assert.IsInstanceOfType<RdpEndpoint>(loaded.Profiles[0].Endpoints[1]);
		Assert.IsInstanceOfType<PostgreSqlEndpoint>(loaded.Profiles[0].Endpoints[2]);
		Assert.IsInstanceOfType<SqlServerEndpoint>(loaded.Profiles[0].Endpoints[3]);
		Assert.IsInstanceOfType<FtpEndpoint>(loaded.Profiles[0].Endpoints[4]);

		TunnelEndpoint tunnel = Assert.IsInstanceOfType<TunnelEndpoint>(loaded.Profiles[0].Endpoints[5]);

		Assert.AreEqual("desktop.example.test", tunnel.Host);
		Assert.AreEqual(3389, tunnel.Port);
		Assert.AreEqual(13389, tunnel.LocalPort);
		Assert.AreEqual(new EndpointRef(full.Id, full.Endpoints[0].Id), tunnel.Via);
	}

	[TestMethod]
	public async Task The_file_holds_secret_references_in_text_and_enums_as_names_and_no_secret()
	{
		InMemorySecretStore secrets = new();
		using StoreFixture fx = new(secrets);
		HostProfile full = Samples.Full(1);
		SshEndpoint ssh = (SshEndpoint)full.Endpoints[0];
		await secrets.SetAsync(ssh.KeyPassphrase!.Value, "Synthetic-Passphrase-Value", Token);

		await fx.Store.AddAsync(full, Token);

		string text = fx.ReadText();
		Assert.DoesNotContain("Synthetic-Passphrase-Value", text, StringComparison.Ordinal);
		StringAssert.Contains(text, ssh.KeyPassphrase.Value.Key);

		using JsonDocument document = JsonDocument.Parse(text);
		JsonElement root = document.RootElement;
		Assert.AreEqual(1, root.GetProperty("schemaVersion").GetInt32());
		Assert.AreEqual(1, root.GetProperty("revision").GetInt64());

		JsonElement endpoints = root.GetProperty("profiles")[0].GetProperty("endpoints");
		Assert.AreEqual("ssh", endpoints[0].GetProperty("kind").GetString());
		Assert.AreEqual("rdp", endpoints[1].GetProperty("kind").GetString());
		Assert.AreEqual("postgresql", endpoints[2].GetProperty("kind").GetString());
		Assert.AreEqual("sqlserver", endpoints[3].GetProperty("kind").GetString());
		Assert.AreEqual("ftp", endpoints[4].GetProperty("kind").GetString());
		Assert.AreEqual("tunnel", endpoints[5].GetProperty("kind").GetString());
		Assert.AreEqual("desktop.example.test", endpoints[5].GetProperty("host").GetString());
		Assert.AreEqual(3389, endpoints[5].GetProperty("port").GetInt32());
		Assert.AreEqual(13389, endpoints[5].GetProperty("localPort").GetInt32());
		Assert.AreEqual(JsonValueKind.Object, endpoints[5].GetProperty("via").ValueKind, "the login that the tunnel goes through is a reference");
		Assert.IsFalse(endpoints[5].TryGetProperty("password", out _), "a tunnel keeps no secret");
		Assert.AreEqual("ImplicitTls", endpoints[4].GetProperty("security").GetString(), "the way an FTP connection is protected is written as its name");
		Assert.AreEqual(Samples.SyntheticPin, endpoints[4].GetProperty("certificatePin").GetString());
		Assert.AreEqual(JsonValueKind.String, endpoints[4].GetProperty("password").ValueKind, "a reference, never the password");
		Assert.AreEqual(JsonValueKind.String, endpoints[0].GetProperty("authentication").ValueKind, "enums are written as names, not numbers");
		Assert.AreEqual(JsonValueKind.String, endpoints[0].GetProperty("legacyAlgorithms").ValueKind);
		Assert.AreEqual(JsonValueKind.String, endpoints[1].GetProperty("password").ValueKind);
		Assert.IsFalse(endpoints[1].TryGetProperty("plainTextPassword", out _));
	}

	[TestMethod]
	public async Task A_login_that_asks_its_questions_afterwards_is_written_with_the_property_and_any_other_without_it_and_both_read_back()
	{
		using StoreFixture fx = new();
		SshEndpoint asks = Samples.Ssh(1) with { Authentication = SshAuthMethod.Agent, ThenQuestions = true };
		SshEndpoint plain = Samples.Ssh(2);

		await fx.Store.AddAsync(Samples.WithEndpoints(Samples.Profile(1), asks, plain), Token);

		using JsonDocument document = JsonDocument.Parse(fx.ReadText());
		JsonElement endpoints = document.RootElement.GetProperty("profiles")[0].GetProperty("endpoints");

		Assert.IsTrue(endpoints[0].GetProperty("thenQuestions").GetBoolean());
		Assert.IsFalse(endpoints[1].TryGetProperty("thenQuestions", out _), "a login that does not ask afterwards leaves the property out, so its file is the one that a build without the property wrote");

		using ProfileStore other = new(fx.FilePath);
		ProfileStoreSnapshot loaded = await other.LoadAsync(Token);

		Assert.AreEqual(ProfileStoreStatus.Ok, loaded.Status);
		Assert.IsTrue(Assert.IsInstanceOfType<SshEndpoint>(loaded.Profiles[0].Endpoints[0]).ThenQuestions);
		Assert.IsFalse(Assert.IsInstanceOfType<SshEndpoint>(loaded.Profiles[0].Endpoints[1]).ThenQuestions);
	}

	[TestMethod]
	public async Task Add_of_an_invalid_profile_throws_with_the_problems_and_writes_nothing()
	{
		using StoreFixture fx = new();

		ProfileValidationException failure = await Assert.ThrowsAsync<ProfileValidationException>(
			async () => await fx.Store.AddAsync(Samples.Profile(1) with { Address = "not an address" }, Token));

		Samples.AssertHasProblem(failure.Problems, "Address");
		Assert.IsFalse(File.Exists(fx.FilePath));
		Assert.IsFalse(Directory.Exists(fx.FolderPath) && Directory.GetFileSystemEntries(fx.FolderPath).Any(path => !path.EndsWith(".lock", StringComparison.Ordinal)), "nothing but the lock file may exist");
	}

	[TestMethod]
	public async Task Add_that_breaks_a_rule_of_the_whole_set_is_refused_and_leaves_the_file_byte_for_byte()
	{
		using StoreFixture fx = new();
		await fx.Store.AddAsync(Samples.Profile(1, "Web"), Token);
		byte[] before = fx.ReadBytes();

		ProfileValidationException failure = await Assert.ThrowsAsync<ProfileValidationException>(
			async () => await fx.Store.AddAsync(Samples.Profile(2, "web"), Token));

		Samples.AssertHasProblem(failure.Problems, "Profiles[1].Name");
		CollectionAssert.AreEqual(before, fx.ReadBytes());
	}

	[TestMethod]
	public async Task Add_with_an_identity_that_exists_is_a_conflict_and_leaves_the_file_byte_for_byte()
	{
		using StoreFixture fx = new();
		await fx.Store.AddAsync(Samples.Profile(1, "first"), Token);
		byte[] before = fx.ReadBytes();

		ProfileConflictException conflict = await Assert.ThrowsAsync<ProfileConflictException>(
			async () => await fx.Store.AddAsync(Samples.Profile(1, "second"), Token));

		Assert.AreEqual(Samples.Id(1), conflict.ProfileId);
		Assert.AreEqual(1, conflict.StoredVersion);
		Assert.AreEqual(0, conflict.AttemptedVersion);
		CollectionAssert.AreEqual(before, fx.ReadBytes());
	}

	// ---- Update ----

	[TestMethod]
	public async Task Update_raises_the_version_keeps_the_creation_time_and_stamps_the_modification_time()
	{
		using StoreFixture fx = new();
		HostProfile added = await fx.Store.AddAsync(Samples.Profile(1, "before"), Token);
		fx.Clock.Advance(TimeSpan.FromHours(1));

		HostProfile updated = await fx.Store.UpdateAsync(added with { Name = "after", CreatedUtc = DateTimeOffset.UnixEpoch }, Token);

		Assert.AreEqual("after", updated.Name);
		Assert.AreEqual(2, updated.Version);
		Assert.AreEqual(StoreFixture.Start, updated.CreatedUtc, "the creation time cannot be rewritten by the caller");
		Assert.AreEqual(StoreFixture.Start.AddHours(1), updated.ModifiedUtc);

		ProfileStoreSnapshot loaded = await fx.Store.LoadAsync(Token);
		Assert.AreEqual(2, loaded.Revision);
		Samples.AssertSame(updated, loaded.Profiles[0]);
	}

	[TestMethod]
	public async Task Update_from_an_older_copy_is_a_conflict_not_a_merge()
	{
		using StoreFixture fx = new();
		HostProfile first = await fx.Store.AddAsync(Samples.Profile(1, "one"), Token);
		await fx.Store.UpdateAsync(first with { Name = "two" }, Token);
		byte[] before = fx.ReadBytes();

		ProfileConflictException conflict = await Assert.ThrowsAsync<ProfileConflictException>(
			async () => await fx.Store.UpdateAsync(first with { Name = "three" }, Token));

		Assert.AreEqual(2, conflict.StoredVersion);
		Assert.AreEqual(1, conflict.AttemptedVersion);
		CollectionAssert.AreEqual(before, fx.ReadBytes());
		Assert.AreEqual("two", (await fx.Store.LoadAsync(Token)).Profiles[0].Name);
	}

	[TestMethod]
	public async Task Update_of_a_profile_that_does_not_exist_says_so()
	{
		using StoreFixture fx = new();
		await fx.Store.AddAsync(Samples.Profile(1), Token);

		ProfileNotFoundException failure = await Assert.ThrowsAsync<ProfileNotFoundException>(
			async () => await fx.Store.UpdateAsync(Samples.Profile(2), Token));

		Assert.AreEqual(Samples.Id(2), failure.ProfileId);
	}

	[TestMethod]
	public async Task Update_to_an_invalid_profile_is_refused_before_anything_is_locked_or_written()
	{
		using StoreFixture fx = new();
		HostProfile added = await fx.Store.AddAsync(Samples.Profile(1), Token);
		byte[] before = fx.ReadBytes();

		await Assert.ThrowsAsync<ProfileValidationException>(async () => await fx.Store.UpdateAsync(added with { Name = "" }, Token));

		CollectionAssert.AreEqual(before, fx.ReadBytes());
	}

	[TestMethod]
	public async Task Update_deletes_the_secrets_that_are_no_longer_referenced_and_keeps_the_others()
	{
		InMemorySecretStore secrets = new();
		using StoreFixture fx = new(secrets);

		HostProfile profile = Samples.Profile(1);
		SshEndpoint ssh = Samples.Ssh(1) with { Password = new SecretRef(profile.Id, Samples.Ssh(1).Id, SecretPurpose.Password) };
		RdpEndpoint rdp = new() { Id = Samples.Id(600), Name = "desktop" };
		rdp = rdp with { Password = Samples.PasswordOf(profile, rdp) };
		HostProfile added = await fx.Store.AddAsync(Samples.WithEndpoints(profile, ssh, rdp), Token);

		await secrets.SetAsync(ssh.Password!.Value, "ssh-secret", Token);
		await secrets.SetAsync(rdp.Password!.Value, "rdp-secret", Token);

		SshEndpoint nowAgent = ssh with { Authentication = SshAuthMethod.Agent, Password = null };
		await fx.Store.UpdateAsync(added with { Endpoints = [nowAgent, rdp] }, Token);

		Assert.IsNull(await secrets.GetAsync(ssh.Password.Value, Token), "the SSH password is no longer referenced");
		Assert.AreEqual("rdp-secret", await secrets.GetAsync(rdp.Password.Value, Token));
	}

	[TestMethod]
	public async Task Update_that_removes_an_endpoint_deletes_that_endpoints_secrets()
	{
		InMemorySecretStore secrets = new();
		using StoreFixture fx = new(secrets);
		HostProfile full = await fx.Store.AddAsync(Samples.Full(1), Token);
		foreach (SecretRef reference in full.Endpoints.SelectMany(e => e.GetSecretReferences()))
			await secrets.SetAsync(reference, "value", Token);

		int before = secrets.Count;
		ProfileEndpoint rdp = full.Endpoints[1];

		await fx.Store.UpdateAsync(full with { Endpoints = [.. full.Endpoints.Where(e => e.Id != rdp.Id)] }, Token);

		Assert.AreEqual(before - 1, secrets.Count);
		Assert.IsNull(await secrets.GetAsync(rdp.GetSecretReferences()[0], Token));
	}

	[TestMethod]
	public async Task Update_that_removes_an_ftp_endpoint_deletes_its_password_and_keeps_the_others()
	{
		InMemorySecretStore secrets = new();
		using StoreFixture fx = new(secrets);
		HostProfile full = await fx.Store.AddAsync(Samples.Full(1), Token);
		foreach (SecretRef reference in full.Endpoints.SelectMany(e => e.GetSecretReferences()))
			await secrets.SetAsync(reference, "value", Token);

		FtpEndpoint ftp = full.Endpoints.OfType<FtpEndpoint>().Single();
		SecretRef rdpPassword = full.Endpoints.OfType<RdpEndpoint>().Single().GetSecretReferences()[0];

		await fx.Store.UpdateAsync(full with { Endpoints = [.. full.Endpoints.Where(e => e.Id != ftp.Id)] }, Token);

		Assert.IsNull(await secrets.GetAsync(ftp.Password!.Value, Token), "the FTP password is no longer referenced");
		Assert.AreEqual("value", await secrets.GetAsync(rdpPassword, Token));
	}

	// ---- Remove ----

	[TestMethod]
	public async Task Remove_deletes_the_profile_and_its_secrets_and_reports_the_counts()
	{
		InMemorySecretStore secrets = new();
		using StoreFixture fx = new(secrets);
		HostProfile full = await fx.Store.AddAsync(Samples.Full(1), Token);
		HostProfile keep = await fx.Store.AddAsync(Samples.Profile(2, "keep"), Token);
		SecretRef[] mine = [.. full.Endpoints.SelectMany(e => e.GetSecretReferences())];
		foreach (SecretRef reference in mine)
			await secrets.SetAsync(reference, "value", Token);

		ProfileRemoval removal = await fx.Store.RemoveAsync(full.Id, Token);

		Assert.IsTrue(removal.Removed);
		Assert.AreEqual(mine.Length, removal.SecretsDeleted);
		Assert.AreEqual(0, removal.SecretsFailed);
		Assert.AreEqual(0, secrets.Count);

		ProfileStoreSnapshot loaded = await fx.Store.LoadAsync(Token);
		Assert.HasCount(1, loaded.Profiles);
		Assert.AreEqual(keep.Id, loaded.Profiles[0].Id);
	}

	[TestMethod]
	public async Task Removing_what_does_not_exist_is_not_an_error_and_writes_nothing()
	{
		using StoreFixture fx = new();
		await fx.Store.AddAsync(Samples.Profile(1), Token);
		byte[] before = fx.ReadBytes();
		int events = 0;
		fx.Store.Changed += (_, _) => events++;

		ProfileRemoval removal = await fx.Store.RemoveAsync(Samples.Id(99), Token);

		Assert.IsFalse(removal.Removed);
		Assert.AreEqual(0, events);
		CollectionAssert.AreEqual(before, fx.ReadBytes());
	}

	[TestMethod]
	public async Task A_profile_used_as_a_jump_host_cannot_be_removed_until_the_user_is_changed_first()
	{
		using StoreFixture fx = new();
		HostProfile bastion = await fx.Store.AddAsync(Samples.WithEndpoints(Samples.Profile(1, "bastion"), Samples.Ssh(1)), Token);
		SshEndpoint viaBastion = Samples.Ssh(2) with { JumpHost = new EndpointRef(bastion.Id, Samples.Ssh(1).Id) };
		HostProfile inner = await fx.Store.AddAsync(Samples.WithEndpoints(Samples.Profile(2, "inner"), viaBastion), Token);
		byte[] before = fx.ReadBytes();

		ProfileInUseException blocked = await Assert.ThrowsAsync<ProfileInUseException>(async () => await fx.Store.RemoveAsync(bastion.Id, Token));

		CollectionAssert.AreEqual(new[] { "inner" }, blocked.DependentProfileNames.ToArray());
		CollectionAssert.AreEqual(before, fx.ReadBytes());

		await fx.Store.UpdateAsync(inner with { Endpoints = [viaBastion with { JumpHost = null }] }, Token);
		ProfileRemoval removal = await fx.Store.RemoveAsync(bastion.Id, Token);

		Assert.IsTrue(removal.Removed);
	}

	[TestMethod]
	public async Task A_profile_used_as_a_database_tunnel_cannot_be_removed()
	{
		using StoreFixture fx = new();
		HostProfile gateway = await fx.Store.AddAsync(Samples.WithEndpoints(Samples.Profile(1, "gateway"), Samples.Ssh(1)), Token);
		PostgreSqlEndpoint postgres = new() { Id = Samples.Id(700), Name = "db", Database = "app", Tunnel = new EndpointRef(gateway.Id, Samples.Ssh(1).Id) };
		SqlServerEndpoint sql = new() { Id = Samples.Id(701), Name = "erp", Tunnel = new EndpointRef(gateway.Id, Samples.Ssh(1).Id) };
		TunnelEndpoint desktop = new() { Id = Samples.Id(702), Name = "desktop", Port = 3389, Via = new EndpointRef(gateway.Id, Samples.Ssh(1).Id) };
		await fx.Store.AddAsync(Samples.WithEndpoints(Samples.Profile(2, "databases"), postgres, sql, desktop), Token);

		ProfileInUseException blocked = await Assert.ThrowsAsync<ProfileInUseException>(async () => await fx.Store.RemoveAsync(gateway.Id, Token));

		CollectionAssert.AreEqual(new[] { "databases" }, blocked.DependentProfileNames.ToArray(), "a profile that uses the gateway twice is listed once");
	}

	[TestMethod]
	public async Task A_profile_whose_login_only_a_tunnel_goes_through_cannot_be_removed_either()
	{
		using StoreFixture fx = new();
		HostProfile gateway = await fx.Store.AddAsync(Samples.WithEndpoints(Samples.Profile(1, "gateway"), Samples.Ssh(1)), Token);
		TunnelEndpoint desktop = new() { Id = Samples.Id(710), Name = "desktop", Port = 3389, Via = new EndpointRef(gateway.Id, Samples.Ssh(1).Id) };
		await fx.Store.AddAsync(Samples.WithEndpoints(Samples.Profile(2, "workstation"), desktop), Token);

		ProfileInUseException blocked = await Assert.ThrowsAsync<ProfileInUseException>(async () => await fx.Store.RemoveAsync(gateway.Id, Token));

		CollectionAssert.AreEqual(new[] { "workstation" }, blocked.DependentProfileNames.ToArray());
	}

	[TestMethod]
	public async Task A_tunnel_that_goes_through_one_profile_does_not_keep_another_profile_from_being_removed()
	{
		using StoreFixture fx = new();
		HostProfile gateway = await fx.Store.AddAsync(Samples.WithEndpoints(Samples.Profile(1, "gateway"), Samples.Ssh(1)), Token);
		HostProfile unrelated = await fx.Store.AddAsync(Samples.WithEndpoints(Samples.Profile(3, "unrelated"), Samples.Ssh(3)), Token);
		TunnelEndpoint desktop = new() { Id = Samples.Id(711), Name = "desktop", Port = 3389, Via = new EndpointRef(gateway.Id, Samples.Ssh(1).Id) };
		await fx.Store.AddAsync(Samples.WithEndpoints(Samples.Profile(2, "workstation"), desktop), Token);

		ProfileRemoval removal = await fx.Store.RemoveAsync(unrelated.Id, Token);

		Assert.IsTrue(removal.Removed);
		Assert.HasCount(2, (await fx.Store.LoadAsync(Token)).Profiles, "the gateway and the workstation are still there");
	}

	[TestMethod]
	public async Task A_failing_secret_store_does_not_undo_a_removal_and_the_failures_are_counted_and_logged()
	{
		ThrowingSecretStore secrets = new();
		using StoreFixture fx = new(secrets);
		HostProfile full = await fx.Store.AddAsync(Samples.Full(1), Token);
		int references = full.Endpoints.Sum(e => e.GetSecretReferences().Count);

		ProfileRemoval removal = await fx.Store.RemoveAsync(full.Id, Token);

		Assert.IsTrue(removal.Removed);
		Assert.AreEqual(0, removal.SecretsDeleted);
		Assert.AreEqual(references, removal.SecretsFailed);
		Assert.AreEqual(references, secrets.DeleteCalls, "every secret is attempted even after one fails");
		Assert.IsEmpty((await fx.Store.LoadAsync(Token)).Profiles);
		StringAssert.Contains(fx.Logger.AllText, "could not be deleted");
	}

	[TestMethod]
	public async Task Without_a_secret_store_a_removal_leaves_secrets_alone_and_reports_zero()
	{
		using StoreFixture fx = new();
		HostProfile full = await fx.Store.AddAsync(Samples.Full(1), Token);

		ProfileRemoval removal = await fx.Store.RemoveAsync(full.Id, Token);

		Assert.AreEqual(new ProfileRemoval(true, 0, 0), removal);
	}

	// ---- Backup and restore ----

	[TestMethod]
	public async Task The_first_write_has_nothing_to_back_up_and_every_later_write_keeps_the_previous_file()
	{
		using StoreFixture fx = new();

		await fx.Store.AddAsync(Samples.Profile(1), Token);
		Assert.IsFalse(File.Exists(fx.BackupPath));
		Assert.IsFalse((await fx.Store.LoadAsync(Token)).BackupAvailable);
		byte[] afterFirst = fx.ReadBytes();

		await fx.Store.AddAsync(Samples.Profile(2), Token);
		Assert.IsTrue(File.Exists(fx.BackupPath));
		CollectionAssert.AreEqual(afterFirst, File.ReadAllBytes(fx.BackupPath), "the backup is the file as it was before the last write");
		Assert.IsTrue((await fx.Store.LoadAsync(Token)).BackupAvailable);
	}

	[TestMethod]
	public async Task The_backup_can_be_restored_and_the_current_file_is_moved_aside_not_deleted()
	{
		using StoreFixture fx = new();
		await fx.Store.AddAsync(Samples.Profile(1), Token);
		await fx.Store.AddAsync(Samples.Profile(2), Token);
		byte[] twoProfiles = fx.ReadBytes();

		ProfileStoreSnapshot restored = await fx.Store.RestoreBackupAsync(Token);

		Assert.AreEqual(ProfileStoreStatus.Ok, restored.Status);
		Assert.HasCount(1, restored.Profiles);
		Assert.AreEqual(3, restored.Revision, "the revision goes up although the content goes back, so that other windows notice");
		Assert.HasCount(1, (await fx.Store.LoadAsync(Token)).Profiles);

		string[] aside = fx.Siblings(".replaced-");
		Assert.HasCount(1, aside);
		CollectionAssert.AreEqual(twoProfiles, File.ReadAllBytes(aside[0]));
	}

	[TestMethod]
	public async Task The_backup_rescues_a_file_that_became_unreadable()
	{
		using StoreFixture fx = new();
		await fx.Store.AddAsync(Samples.Profile(1), Token);
		await fx.Store.AddAsync(Samples.Profile(2), Token);
		fx.WriteText("this is not json");
		Assert.AreEqual(ProfileStoreStatus.Unreadable, (await fx.Store.LoadAsync(Token)).Status);

		ProfileStoreSnapshot restored = await fx.Store.RestoreBackupAsync(Token);

		Assert.AreEqual(ProfileStoreStatus.Ok, restored.Status);
		Assert.HasCount(1, restored.Profiles);
		Assert.AreEqual("this is not json", File.ReadAllText(fx.Siblings(".replaced-")[0]), "the damaged file is kept for inspection");
	}

	[TestMethod]
	public async Task Restore_without_a_backup_says_so_and_changes_nothing()
	{
		using StoreFixture fx = new();
		await fx.Store.AddAsync(Samples.Profile(1), Token);
		byte[] before = fx.ReadBytes();

		await Assert.ThrowsAsync<InvalidOperationException>(async () => await fx.Store.RestoreBackupAsync(Token));

		CollectionAssert.AreEqual(before, fx.ReadBytes());
	}

	[TestMethod]
	public async Task Restore_refuses_a_backup_that_is_damaged_too_and_keeps_the_current_file()
	{
		using StoreFixture fx = new();
		await fx.Store.AddAsync(Samples.Profile(1), Token);
		await fx.Store.AddAsync(Samples.Profile(2), Token);
		File.WriteAllText(fx.BackupPath, "{ damaged");
		byte[] before = fx.ReadBytes();

		ProfileStoreUnavailableException failure = await Assert.ThrowsAsync<ProfileStoreUnavailableException>(async () => await fx.Store.RestoreBackupAsync(Token));

		Assert.AreEqual(ProfileStoreStatus.Unreadable, failure.Status);
		CollectionAssert.AreEqual(before, fx.ReadBytes());
		Assert.IsEmpty(fx.Siblings(".replaced-"));
	}

	// ---- Changed event ----

	[TestMethod]
	public async Task Every_successful_change_raises_Changed_once_with_the_new_state_and_failures_raise_nothing()
	{
		using StoreFixture fx = new();
		List<ProfileStoreSnapshot> seen = [];
		fx.Store.Changed += (_, e) => seen.Add(e.Snapshot);

		HostProfile added = await fx.Store.AddAsync(Samples.Profile(1), Token);
		Assert.HasCount(1, seen);
		Assert.AreEqual(1, seen[0].Revision);
		Assert.HasCount(1, seen[0].Profiles);

		HostProfile updated = await fx.Store.UpdateAsync(added with { Name = "renamed" }, Token);
		Assert.HasCount(2, seen);
		Assert.AreEqual("renamed", seen[1].Profiles[0].Name);

		await Assert.ThrowsAsync<ProfileConflictException>(async () => await fx.Store.UpdateAsync(added with { Name = "stale" }, Token));
		await Assert.ThrowsAsync<ProfileValidationException>(async () => await fx.Store.AddAsync(Samples.Profile(2, "renamed"), Token));
		Assert.HasCount(2, seen, "refused changes raise nothing");

		await fx.Store.RemoveAsync(updated.Id, Token);
		Assert.HasCount(3, seen);
		Assert.IsEmpty(seen[2].Profiles);

		await fx.Store.AddAsync(Samples.Profile(3), Token);
		await fx.Store.RestoreBackupAsync(Token);
		Assert.HasCount(5, seen);
	}

	[TestMethod]
	public async Task A_listener_that_throws_does_not_fail_the_change_or_stop_the_other_listeners()
	{
		using StoreFixture fx = new();
		int reached = 0;
		fx.Store.Changed += (_, _) => throw new InvalidOperationException("listener bug");
		fx.Store.Changed += (_, _) => reached++;

		HostProfile added = await fx.Store.AddAsync(Samples.Profile(1), Token);

		Assert.AreEqual(1, reached);
		Assert.AreEqual(1, (await fx.Store.LoadAsync(Token)).Profiles.Length);
		Assert.AreEqual(Samples.Id(1), added.Id);
		StringAssert.Contains(fx.Logger.AllText, "handler of the Changed event");
	}

	// ---- Snapshot ----

	[TestMethod]
	public async Task A_snapshot_finds_a_profile_by_identity()
	{
		using StoreFixture fx = new();
		await fx.Store.AddAsync(Samples.Profile(1), Token);
		await fx.Store.AddAsync(Samples.Profile(2), Token);

		ProfileStoreSnapshot snapshot = await fx.Store.LoadAsync(Token);

		Assert.AreEqual("server-2", snapshot.Find(Samples.Id(2))?.Name);
		Assert.IsNull(snapshot.Find(Samples.Id(3)));
	}

	// ---- Logs ----

	[TestMethod]
	public async Task Logs_carry_counts_and_states_but_nothing_about_a_profile()
	{
		InMemorySecretStore secrets = new();
		using StoreFixture fx = new(secrets);
		HostProfile sentinel = Samples.Full(1) with
		{
			Name = "SENTINEL-NAME",
			Address = "sentinel-address.example.test",
			Labels = ["SENTINEL-LABEL"],
			Notes = "SENTINEL-NOTES",
			DefaultLocalFolder = "/sentinel/local/folder",
		};
		SshEndpoint ssh = (SshEndpoint)sentinel.Endpoints[0] with { Name = "SENTINEL-ENDPOINT", UserName = "sentinel-user", PrivateKeyPath = "/sentinel/key/path", DefaultRemoteFolder = "/sentinel/remote" };
		sentinel = sentinel with { Endpoints = [ssh, .. sentinel.Endpoints.Skip(1)] };

		HostProfile added = await fx.Store.AddAsync(sentinel, Token);
		await fx.Store.UpdateAsync(added with { Notes = "SENTINEL-NOTES-2" }, Token);
		await fx.Store.LoadAsync(Token);
		await fx.Store.RestoreBackupAsync(Token);
		await fx.Store.RemoveAsync(added.Id, Token);

		string logs = fx.Logger.AllText;
		StringAssert.Contains(logs, "Profile file written", "the log must not be empty, or this test proves nothing");
		foreach (string word in new[] { "SENTINEL", "sentinel-", "/sentinel/", "example.test" })
			Assert.DoesNotContain(word, logs, StringComparison.Ordinal, $"logs must not contain '{word}'");
	}
}
