// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text.Json.Nodes;
using FilenQ.Profiles.Storage;

namespace FilenQ.Profiles.Tests;

/// <summary>
/// There is only schema version 1 today, so these tests drive the migration machinery with a made-up second version. They prove what
/// the store promises before the first real migration is written: it runs in memory, keeps the old file, and refuses what it cannot migrate.
/// </summary>
[TestClass]
public sealed class ProfileStoreMigrationTests
{
	private const string VersionOneFile = """
		{
		  "schemaVersion": 1,
		  "revision": 4,
		  "savedUtc": "2026-01-01T09:00:00+00:00",
		  "profiles": [
		    {
		      "id": "00000001-0000-0000-0000-000000000000",
		      "name": "old profile",
		      "hostname": "Old.Example.Test",
		      "version": 3,
		      "createdUtc": "2025-05-05T05:05:05+00:00",
		      "modifiedUtc": "2025-06-06T06:06:06+00:00",
		      "labels": [ "legacy" ],
		      "endpoints": []
		    }
		  ]
		}
		""";

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	private static ProfileStore Version2Store(StoreFixture fx, params IProfileMigration[] migrations)
		=> new(fx.FilePath, null, fx.Clock, fx.Logger, 2, migrations);

	[TestMethod]
	public void Every_version_below_the_current_one_has_a_migration_and_the_chain_has_no_gaps()
	{
		for (int version = 1; version < ProfileDocument.CurrentSchemaVersion; version++)
		{
			Assert.AreEqual(1, ProfileMigrations.Current.Count(m => m.FromVersion == version), $"there must be exactly one migration from schema version {version}");
		}

		Assert.IsFalse(ProfileMigrations.Current.Any(m => m.FromVersion >= ProfileDocument.CurrentSchemaVersion || m.FromVersion < 1), "a migration reads a version that is older than the current one");
	}

	[TestMethod]
	public async Task Reading_an_older_file_migrates_it_in_memory_and_leaves_the_file_alone()
	{
		using StoreFixture fx = new();
		fx.WriteText(VersionOneFile);
		byte[] before = fx.ReadBytes();
		using ProfileStore store = Version2Store(fx, new HostnameToAddress());

		ProfileStoreSnapshot snapshot = await store.LoadAsync(Token);

		Assert.AreEqual(ProfileStoreStatus.Ok, snapshot.Status);
		Assert.AreEqual(4, snapshot.Revision);
		Assert.HasCount(1, snapshot.Profiles);
		Assert.AreEqual("old.example.test", snapshot.Profiles[0].Address, "the migrated and normalized address");
		Assert.AreEqual(3, snapshot.Profiles[0].Version);
		CollectionAssert.AreEqual(before, fx.ReadBytes(), "reading must not rewrite the file");
		Assert.IsEmpty(fx.Siblings(".v1"));
		StringAssert.Contains(fx.Logger.AllText, "migrated in memory from schema 1 to 2");
	}

	[TestMethod]
	public async Task The_first_write_after_a_migration_keeps_the_old_file_once_and_later_writes_do_not_touch_that_copy()
	{
		using StoreFixture fx = new();
		fx.WriteText(VersionOneFile);
		byte[] original = fx.ReadBytes();
		using ProfileStore store = Version2Store(fx, new HostnameToAddress());

		await store.AddAsync(Samples.Profile(2), Token);

		string preMigration = fx.FilePath + ".v1";
		Assert.IsTrue(File.Exists(preMigration));
		CollectionAssert.AreEqual(original, File.ReadAllBytes(preMigration), "the file as the older version wrote it");
		CollectionAssert.AreEqual(original, File.ReadAllBytes(fx.BackupPath), "and the rolling backup is the same file");
		StringAssert.Contains(fx.ReadText(), "\"schemaVersion\": 2");
		Assert.IsFalse(fx.ReadText().Contains("hostname", StringComparison.Ordinal), "the old property is gone");

		HostProfile migrated = (await store.LoadAsync(Token)).Profiles[0];
		Assert.AreEqual(5, (await store.LoadAsync(Token)).Revision, "the revision continues from the old file");
		Assert.AreEqual(new DateTimeOffset(2025, 5, 5, 5, 5, 5, TimeSpan.Zero), migrated.CreatedUtc, "history is carried over");

		await store.UpdateAsync(migrated with { Name = "renamed" }, Token);

		CollectionAssert.AreEqual(original, File.ReadAllBytes(preMigration), "the copy of the original is never replaced");
		CollectionAssert.AreNotEqual(original, File.ReadAllBytes(fx.BackupPath), "the rolling backup moved on");
	}

	[TestMethod]
	public async Task A_migration_that_fails_makes_the_file_unreadable_and_protects_it()
	{
		using StoreFixture fx = new();
		fx.WriteText(VersionOneFile);
		byte[] before = fx.ReadBytes();
		using ProfileStore store = Version2Store(fx, new FailingMigration());

		ProfileStoreSnapshot snapshot = await store.LoadAsync(Token);

		Assert.AreEqual(ProfileStoreStatus.Unreadable, snapshot.Status);
		StringAssert.Contains(snapshot.Problem, "migration from schema version 1 failed");
		StringAssert.Contains(snapshot.Problem, nameof(InvalidOperationException));
		Assert.DoesNotContain("TOPSECRET", snapshot.Problem!, StringComparison.Ordinal, "the message of the exception may contain file content and is not repeated");
		await Assert.ThrowsAsync<ProfileStoreUnavailableException>(async () => await store.AddAsync(Samples.Profile(2), Token));
		CollectionAssert.AreEqual(before, fx.ReadBytes());
	}

	[TestMethod]
	public async Task A_missing_step_in_the_chain_makes_the_file_unreadable()
	{
		using StoreFixture fx = new();
		fx.WriteText(VersionOneFile);
		using ProfileStore store = new(fx.FilePath, null, fx.Clock, fx.Logger, 3, [new HostnameToAddress()]);

		ProfileStoreSnapshot snapshot = await store.LoadAsync(Token);

		Assert.AreEqual(ProfileStoreStatus.Unreadable, snapshot.Status);
		StringAssert.Contains(snapshot.Problem, "no migration from schema version 2");
	}

	[TestMethod]
	public async Task A_file_that_is_already_current_runs_no_migration()
	{
		using StoreFixture fx = new();
		using ProfileStore store = Version2Store(fx, new FailingMigration());
		await store.AddAsync(Samples.Profile(1), Token);

		ProfileStoreSnapshot snapshot = await store.LoadAsync(Token);

		Assert.AreEqual(ProfileStoreStatus.Ok, snapshot.Status);
		Assert.HasCount(1, snapshot.Profiles);
	}

	[TestMethod]
	public async Task A_version_above_the_current_one_is_a_newer_file_even_when_migrations_exist()
	{
		using StoreFixture fx = new();
		fx.WriteText(VersionOneFile.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 3", StringComparison.Ordinal));
		using ProfileStore store = Version2Store(fx, new HostnameToAddress());

		ProfileStoreSnapshot snapshot = await store.LoadAsync(Token);

		Assert.AreEqual(ProfileStoreStatus.NewerVersion, snapshot.Status);
	}

	private sealed class HostnameToAddress : IProfileMigration
	{
		public int FromVersion => 1;

		public void Apply(JsonObject document)
		{
			foreach (JsonNode? node in document["profiles"]!.AsArray())
			{
				JsonObject profile = node!.AsObject();
				profile["address"] = profile["hostname"]!.GetValue<string>();
				profile.Remove("hostname");
			}
		}
	}

	private sealed class FailingMigration : IProfileMigration
	{
		public int FromVersion => 1;

		public void Apply(JsonObject document)
			=> throw new InvalidOperationException("cannot migrate TOPSECRET content");
	}
}
