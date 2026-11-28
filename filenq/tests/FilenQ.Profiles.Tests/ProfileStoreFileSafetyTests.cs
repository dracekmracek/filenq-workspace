// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles.Storage;

namespace FilenQ.Profiles.Tests;

/// <summary>What the store does with files that are damaged, newer, huge, left over from a crash or used by another process.</summary>
[TestClass]
public sealed class ProfileStoreFileSafetyTests
{
	private const string ValidProfile = """
		{
		  "id": "00000001-0000-0000-0000-000000000000",
		  "name": "valid",
		  "address": "valid.example.test",
		  "version": 1,
		  "createdUtc": "2026-01-01T10:00:00+00:00",
		  "modifiedUtc": "2026-01-01T10:00:00+00:00",
		  "labels": [],
		  "endpoints": []
		}
		""";

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	private static string Document(string profiles, int schemaVersion = 1, string extra = "")
		=> $$"""{ "schemaVersion": {{schemaVersion}}, "revision": 5, "savedUtc": "2026-01-01T10:00:00+00:00"{{extra}}, "profiles": [ {{profiles}} ] }""";

	// ---- A file that cannot be used is never overwritten ----

	[TestMethod]
	[DataRow("{ TOPSECRET not json")]
	[DataRow("")]
	[DataRow("   ")]
	[DataRow("null")]
	[DataRow("[]")]
	[DataRow("42")]
	[DataRow("{}")]
	[DataRow("{ \"schemaVersion\": \"1\", \"profiles\": [] }")]
	[DataRow("{ \"schemaVersion\": 0, \"profiles\": [] }")]
	[DataRow("{ \"schemaVersion\": -3, \"profiles\": [] }")]
	[DataRow("{ \"schemaVersion\": 1, \"profiles\": [ { \"id\": \"not a guid\" } ] }")]
	[DataRow("{ \"schemaVersion\": 1, \"profiles\": [ { \"name\": \"no id or address\" } ] }")]
	[DataRow("{ \"schemaVersion\": 1, \"profiles\": \"not a list\" }")]
	[DataRow("{ \"schemaVersion\": 1, \"profiles\": [], \"unexpected\": true }")]
	[DataRow("{ \"schemaVersion\": 1, \"schemaVersion\": 1, \"profiles\": [] }")]
	[DataRow("{ \"schemaVersion\": 1, \"profiles\": [], \"profiles\": [] }")]
	[DataRow("{ \"schemaVersion\": 1, \"profiles\": [], \"\\ud800\": 1 }")]
	[DataRow("{ \"\\udc00\": 1, \"schemaVersion\": 1, \"profiles\": [] }")]
	[DataRow("{ \"schemaVersion\": 1, \"profiles\": [ { \"\\ud83d\": 1 } ] }")]
	[DataRow("{ \"schemaVersion\": 1, \"profiles\": [ { \"name\": \"\\ud800\" } ] }")]
	public async Task A_file_that_cannot_be_read_is_reported_protected_and_left_byte_for_byte(string content)
	{
		using StoreFixture fx = new();
		fx.WriteText(content);
		byte[] before = fx.ReadBytes();

		ProfileStoreSnapshot snapshot = await fx.Store.LoadAsync(Token);

		Assert.AreEqual(ProfileStoreStatus.Unreadable, snapshot.Status);
		Assert.IsFalse(snapshot.CanWrite);
		Assert.IsEmpty(snapshot.Profiles);
		Assert.IsFalse(string.IsNullOrWhiteSpace(snapshot.Problem));
		Assert.DoesNotContain("TOPSECRET", snapshot.Problem!, StringComparison.Ordinal, "the problem text must not echo the content of the file");

		ProfileStoreUnavailableException refusal = await Assert.ThrowsAsync<ProfileStoreUnavailableException>(async () => await fx.Store.AddAsync(Samples.Profile(1), Token));
		Assert.AreEqual(ProfileStoreStatus.Unreadable, refusal.Status);
		await Assert.ThrowsAsync<ProfileStoreUnavailableException>(async () => await fx.Store.RemoveAsync(Samples.Id(1), Token));

		CollectionAssert.AreEqual(before, fx.ReadBytes());
		Assert.IsFalse(File.Exists(fx.BackupPath), "no backup is made of a file that is not going to be replaced");
		Assert.IsFalse(File.Exists(fx.TempPath));
	}

	[TestMethod]
	[DataRow("{ \"id\": \"00000001-0000-0000-0000-000000000000\", \"name\": \"x\", \"address\": \"x.example.test\", \"version\": 1, \"labels\": [], \"endpoints\": [], \"surprise\": 1 }", "an unknown property")]
	[DataRow("{ \"id\": \"00000001-0000-0000-0000-000000000000\", \"name\": \"x\", \"address\": \"x.example.test\", \"version\": 1, \"labels\": [], \"endpoints\": [], \"environment\": \"Sandbox\" }", "an unknown enum name")]
	[DataRow("{ \"id\": \"00000001-0000-0000-0000-000000000000\", \"name\": \"x\", \"address\": \"x.example.test\", \"version\": 1, \"labels\": [], \"endpoints\": [ { \"kind\": \"telnet\", \"id\": \"00000002-0000-0000-0000-000000000000\" } ] }", "an unknown endpoint kind")]
	[DataRow("{ \"id\": \"00000001-0000-0000-0000-000000000000\", \"name\": \"x\", \"address\": \"x.example.test\", \"version\": 1, \"labels\": [], \"endpoints\": [ { \"id\": \"00000002-0000-0000-0000-000000000000\" } ] }", "an endpoint without a kind")]
	[DataRow("{ \"id\": \"00000001-0000-0000-0000-000000000000\", \"name\": \"x\", \"address\": \"x.example.test\", \"version\": 1, \"labels\": [], \"endpoints\": [ { \"kind\": \"ssh\", \"id\": \"00000002-0000-0000-0000-000000000000\", \"password\": \"hunter2\" } ] }", "a plain text where a secret reference is expected")]
	public async Task A_profile_that_does_not_match_the_format_makes_the_whole_file_unreadable(string profile, string reason)
	{
		using StoreFixture fx = new();
		fx.WriteText(Document(profile));
		byte[] before = fx.ReadBytes();

		ProfileStoreSnapshot snapshot = await fx.Store.LoadAsync(Token);

		Assert.AreEqual(ProfileStoreStatus.Unreadable, snapshot.Status, reason);
		Assert.DoesNotContain("hunter2", snapshot.Problem!, StringComparison.Ordinal, "a value in the file must not be echoed in the problem text");
		CollectionAssert.AreEqual(before, fx.ReadBytes());
	}

	[TestMethod]
	public async Task A_rule_violation_inside_the_file_makes_it_unreadable_and_the_problem_says_how_many()
	{
		using StoreFixture fx = new();
		string duplicateNames = Document(ValidProfile + ", " + ValidProfile.Replace("00000001", "00000002", StringComparison.Ordinal));
		fx.WriteText(duplicateNames);

		ProfileStoreSnapshot snapshot = await fx.Store.LoadAsync(Token);

		Assert.AreEqual(ProfileStoreStatus.Unreadable, snapshot.Status);
		StringAssert.Contains(snapshot.Problem, "rule violation");
		StringAssert.Contains(snapshot.Problem, "Profiles[1].Name");
	}

	[TestMethod]
	public async Task A_file_cut_off_in_the_middle_is_unreadable_not_empty()
	{
		using StoreFixture fx = new();
		await fx.Store.AddAsync(Samples.Full(1), Token);
		byte[] whole = fx.ReadBytes();
		File.WriteAllBytes(fx.FilePath, whole[..(whole.Length / 2)]);

		ProfileStoreSnapshot snapshot = await fx.Store.LoadAsync(Token);

		Assert.AreEqual(ProfileStoreStatus.Unreadable, snapshot.Status);
		Assert.IsFalse(snapshot.CanWrite);
		Assert.IsFalse(string.IsNullOrWhiteSpace(snapshot.Problem));
	}

	[TestMethod]
	public async Task A_file_larger_than_the_limit_is_refused_without_being_read()
	{
		using StoreFixture fx = new();
		Directory.CreateDirectory(fx.FolderPath);
		await using (FileStream huge = new(fx.FilePath, FileMode.Create, FileAccess.Write))
			huge.SetLength(ProfileLimits.MaxFileBytes + 1);

		ProfileStoreSnapshot snapshot = await fx.Store.LoadAsync(Token);

		Assert.AreEqual(ProfileStoreStatus.Unreadable, snapshot.Status);
		StringAssert.Contains(snapshot.Problem, "larger than the limit");
		await Assert.ThrowsAsync<ProfileStoreUnavailableException>(async () => await fx.Store.AddAsync(Samples.Profile(1), Token));
	}

	// ---- A newer file is never touched ----

	[TestMethod]
	public async Task A_file_from_a_newer_version_is_neither_read_nor_changed()
	{
		using StoreFixture fx = new();
		fx.WriteText(Document(ValidProfile, schemaVersion: 99, extra: ", \"futureFeature\": { \"x\": 1 }"));
		byte[] before = fx.ReadBytes();

		ProfileStoreSnapshot snapshot = await fx.Store.LoadAsync(Token);

		Assert.AreEqual(ProfileStoreStatus.NewerVersion, snapshot.Status);
		Assert.IsFalse(snapshot.CanWrite);
		Assert.IsEmpty(snapshot.Profiles);
		StringAssert.Contains(snapshot.Problem, "99");

		ProfileStoreUnavailableException refusal = await Assert.ThrowsAsync<ProfileStoreUnavailableException>(async () => await fx.Store.AddAsync(Samples.Profile(2), Token));
		Assert.AreEqual(ProfileStoreStatus.NewerVersion, refusal.Status);
		CollectionAssert.AreEqual(before, fx.ReadBytes(), "an older program must not drop what it does not understand");
	}

	// ---- Starting fresh ----

	[TestMethod]
	public async Task Starting_fresh_moves_an_unreadable_file_aside_keeps_its_bytes_and_allows_writing_again()
	{
		using StoreFixture fx = new();
		fx.WriteText("{ broken");
		byte[] broken = fx.ReadBytes();

		ProfileStoreSnapshot fresh = await fx.Store.StartFreshAsync(Token);

		Assert.AreEqual(ProfileStoreStatus.Missing, fresh.Status);
		Assert.IsTrue(fresh.CanWrite);
		Assert.IsFalse(File.Exists(fx.FilePath));
		string[] aside = fx.Siblings(".unreadable-");
		Assert.HasCount(1, aside);
		CollectionAssert.AreEqual(broken, File.ReadAllBytes(aside[0]));

		await fx.Store.AddAsync(Samples.Profile(1), Token);
		Assert.HasCount(1, (await fx.Store.LoadAsync(Token)).Profiles);
	}

	[TestMethod]
	public async Task Starting_fresh_moves_a_newer_file_aside_under_its_own_name()
	{
		using StoreFixture fx = new();
		fx.WriteText(Document(ValidProfile, schemaVersion: 7));
		byte[] newer = fx.ReadBytes();

		await fx.Store.StartFreshAsync(Token);

		string[] aside = fx.Siblings(".newer-");
		Assert.HasCount(1, aside);
		CollectionAssert.AreEqual(newer, File.ReadAllBytes(aside[0]));
	}

	[TestMethod]
	public async Task Two_files_moved_aside_in_the_same_millisecond_do_not_overwrite_each_other()
	{
		using StoreFixture fx = new();

		for (int round = 0; round < 3; round++)
		{
			fx.WriteText($"{{ broken {round}");
			await fx.Store.StartFreshAsync(Token);
		}

		string[] aside = fx.Siblings(".unreadable-");
		Assert.HasCount(3, aside, "the clock never moved, yet every file survived");
		CollectionAssert.AreEquivalent(new[] { "{ broken 0", "{ broken 1", "{ broken 2" }, aside.Select(File.ReadAllText).ToArray());
	}

	[TestMethod]
	public async Task Starting_fresh_refuses_to_move_a_file_that_can_be_read_or_that_is_not_there()
	{
		using StoreFixture fx = new();
		await Assert.ThrowsAsync<InvalidOperationException>(async () => await fx.Store.StartFreshAsync(Token));

		await fx.Store.AddAsync(Samples.Profile(1), Token);
		byte[] before = fx.ReadBytes();

		await Assert.ThrowsAsync<InvalidOperationException>(async () => await fx.Store.StartFreshAsync(Token));

		CollectionAssert.AreEqual(before, fx.ReadBytes());
		Assert.IsEmpty(fx.Siblings(".unreadable-"));
	}

	// ---- Leftovers of a crash ----

	[TestMethod]
	public async Task A_temporary_file_left_by_a_crash_is_ignored_when_reading_and_replaced_by_the_next_write()
	{
		using StoreFixture fx = new();
		await fx.Store.AddAsync(Samples.Profile(1), Token);
		File.WriteAllText(fx.TempPath, "half a document, written when the power went out");

		ProfileStoreSnapshot snapshot = await fx.Store.LoadAsync(Token);
		Assert.AreEqual(ProfileStoreStatus.Ok, snapshot.Status);
		Assert.HasCount(1, snapshot.Profiles);

		await fx.Store.AddAsync(Samples.Profile(2), Token);

		Assert.IsFalse(File.Exists(fx.TempPath));
		Assert.HasCount(2, (await fx.Store.LoadAsync(Token)).Profiles);
	}

	[TestMethod]
	public async Task A_lock_file_left_behind_by_an_earlier_process_blocks_nobody()
	{
		using StoreFixture fx = new();
		Directory.CreateDirectory(fx.FolderPath);
		File.WriteAllText(fx.LockPath, "left behind");

		await fx.Store.AddAsync(Samples.Profile(1), Token);

		Assert.HasCount(1, (await fx.Store.LoadAsync(Token)).Profiles);
	}

	// ---- Several writers ----

	[TestMethod]
	public async Task Concurrent_adds_through_one_store_are_all_kept()
	{
		using StoreFixture fx = new();

		await Task.WhenAll(Enumerable.Range(1, 16).Select(number => fx.Store.AddAsync(Samples.Profile(number), Token).AsTask()));

		ProfileStoreSnapshot snapshot = await fx.Store.LoadAsync(Token);
		Assert.HasCount(16, snapshot.Profiles);
		Assert.AreEqual(16, snapshot.Revision, "every add was a separate write");
		Assert.HasCount(16, snapshot.Profiles.Select(p => p.Id).Distinct().ToArray());
	}

	[TestMethod]
	public async Task Concurrent_adds_through_several_stores_on_one_file_are_all_kept()
	{
		using StoreFixture fx = new();
		ProfileStore[] stores = [fx.Create(), fx.Create(), fx.Create(), fx.Create()];

		await Task.WhenAll(Enumerable.Range(1, 24).Select(number => stores[number % stores.Length].AddAsync(Samples.Profile(number), Token).AsTask()));

		ProfileStoreSnapshot snapshot = await fx.Store.LoadAsync(Token);
		Assert.HasCount(24, snapshot.Profiles, "two windows adding at once must not lose a profile");
		Assert.AreEqual(24, snapshot.Revision);
	}

	[TestMethod]
	public async Task Of_two_stores_updating_the_same_profile_from_the_same_version_exactly_one_wins()
	{
		using StoreFixture fx = new();
		HostProfile added = await fx.Store.AddAsync(Samples.Profile(1, "original"), Token);
		ProfileStore[] stores = [fx.Create(), fx.Create()];

		Task<HostProfile>[] attempts = [.. stores.Select((store, index) => store.UpdateAsync(added with { Name = $"writer-{index}" }, Token).AsTask())];
		await Task.WhenAll(attempts.Select(Settle));

		Assert.AreEqual(1, attempts.Count(t => t.IsCompletedSuccessfully), "one update wins");
		Assert.AreEqual(1, attempts.Count(t => t.IsFaulted && t.Exception!.InnerException is ProfileConflictException), "the other is told that the profile changed");
		Assert.AreEqual(2, (await fx.Store.LoadAsync(Token)).Profiles[0].Version);

		static async Task Settle(Task task)
		{
			try
			{
				await task.ConfigureAwait(false);
			}
			catch (ProfileConflictException)
			{
			}
		}
	}

	[TestMethod]
	public async Task A_reader_never_sees_a_half_written_file_while_another_store_keeps_writing()
	{
		using StoreFixture fx = new();
		HostProfile current = await fx.Store.AddAsync(Samples.Full(1) with { Notes = new string('a', 7_000) }, Token);
		using ProfileStore writer = new(fx.FilePath);
		using CancellationTokenSource stop = new();
		List<ProfileStoreStatus> statuses = [];

		Task reading = Task.Run(
			async () =>
			{
				while (!stop.IsCancellationRequested)
					statuses.Add((await fx.Store.LoadAsync(Token)).Status);
			},
			Token);

		for (int round = 0; round < 60; round++)
			current = await writer.UpdateAsync(current with { Notes = new string((char)('a' + (round % 26)), 7_000 + round) }, Token);

		await stop.CancelAsync();
		await reading;

		Assert.IsGreaterThan(0, statuses.Count);
		Assert.IsTrue(statuses.All(status => status == ProfileStoreStatus.Ok), $"statuses seen: {string.Join(", ", statuses.GroupBy(s => s).Select(g => $"{g.Key} x{g.Count()}"))}");
	}

	// ---- The lock ----

	[TestMethod]
	public async Task A_change_fails_with_a_busy_error_when_another_process_holds_the_lock_and_works_once_it_is_released()
	{
		using StoreFixture fx = new(lockTimeout: TimeSpan.FromMilliseconds(250));
		Directory.CreateDirectory(fx.FolderPath);

		await using (FileStream foreign = new(fx.LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
		{
			await Assert.ThrowsAsync<ProfileStoreBusyException>(async () => await fx.Store.AddAsync(Samples.Profile(1), Token));
			Assert.IsFalse(File.Exists(fx.FilePath), "nothing was written while the lock was held elsewhere");

			// Reading takes no lock, so the user interface can still show the profiles.
			Assert.AreEqual(ProfileStoreStatus.Missing, (await fx.Store.LoadAsync(Token)).Status);
		}

		await fx.Store.AddAsync(Samples.Profile(1), Token);
		Assert.HasCount(1, (await fx.Store.LoadAsync(Token)).Profiles);
	}

	[TestMethod]
	public async Task Waiting_for_a_lock_can_be_canceled()
	{
		using StoreFixture fx = new(lockTimeout: TimeSpan.FromSeconds(30));
		Directory.CreateDirectory(fx.FolderPath);
		using CancellationTokenSource cancel = new();

		await using (FileStream foreign = new(fx.LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
		{
			cancel.CancelAfter(TimeSpan.FromMilliseconds(150));

			await Assert.ThrowsAsync<OperationCanceledException>(async () => await fx.Store.AddAsync(Samples.Profile(1), cancel.Token));
		}

		await fx.Store.AddAsync(Samples.Profile(1), Token);
		Assert.HasCount(1, (await fx.Store.LoadAsync(Token)).Profiles, "the canceled attempt left the store usable");
	}

	[TestMethod]
	public async Task A_token_that_is_already_canceled_stops_every_operation_before_it_changes_anything()
	{
		using StoreFixture fx = new();
		await fx.Store.AddAsync(Samples.Profile(1), Token);
		byte[] before = fx.ReadBytes();
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(async () => await fx.Store.LoadAsync(canceled.Token));
		await Assert.ThrowsAsync<OperationCanceledException>(async () => await fx.Store.AddAsync(Samples.Profile(2), canceled.Token));
		await Assert.ThrowsAsync<OperationCanceledException>(async () => await fx.Store.RemoveAsync(Samples.Id(1), canceled.Token));
		await Assert.ThrowsAsync<OperationCanceledException>(async () => await fx.Store.RestoreBackupAsync(canceled.Token));

		CollectionAssert.AreEqual(before, fx.ReadBytes());
	}

	// ---- Permissions ----

	[TestMethod]
	public async Task On_Unix_the_files_are_private_to_the_user()
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("Unix file modes do not exist on Windows; the profile file there inherits the permissions of the user's data folder.");
			return;
		}

		using StoreFixture fx = new();
		await fx.Store.AddAsync(Samples.Profile(1), Token);
		await fx.Store.AddAsync(Samples.Profile(2), Token);

		const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
		Assert.AreEqual(OwnerOnly, File.GetUnixFileMode(fx.FilePath), "profile file");
		Assert.AreEqual(OwnerOnly, File.GetUnixFileMode(fx.BackupPath), "backup");
		Assert.AreEqual(OwnerOnly, File.GetUnixFileMode(fx.LockPath), "lock file");
	}
}
