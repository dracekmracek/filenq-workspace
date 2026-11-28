// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Workspace.Storage;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

/// <summary>
/// Random workspaces written and read back, and long random series of saves, removals, loads and restores through two stores on one file (two windows) against a plain list that does what the
/// store is meant to do. The runs are the same every time (a fixed seed for each), and a failure names the seed and the step.
/// </summary>
[TestClass]
public sealed class WorkspaceStoreRandomTests
{
	private const int RoundTrips = 300;
	private const int Series = 40;
	private const int Steps = 60;

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	private static readonly string[] Names = ["Main", "Správa serverů", "Prod / DB", "日本語", "emoji 😀", "a", "  padded  ", "with \"quotes\" and \\ slashes", "<b>markup</b> & more"];

	private static readonly string?[] Places = [null, "/", "/srv/www", "C:\\Users\\me\\Documents", "\\\\server\\share\\dir", "ftp://user@host/dir", "folder with spaces", "česká složka/πρόγραμμα", "line\u2028separator", "a \"quoted\" <place> & more", "😀/📁", "public.orders"];

	private static TileContent RandomContent(Random random)
	{
		string? place = Places[random.Next(Places.Length)];

		return random.Next(8) switch
		{
			0 => TileContent.Empty,
			1 => TileContent.Of(TileKind.Files, HostBinding.None, place),
			2 => TileContent.Of(TileKind.Files, HostBinding.Linked, place),
			3 => TileContent.Of(TileKind.Terminal, random.Next(2) == 0 ? HostBinding.Linked : HostBinding.Pinned(H.G(random.Next(1, 9))), place),
			4 => TileContent.Of(TileKind.Sql, HostBinding.Pinned(H.G(random.Next(1, 9)), H.G(random.Next(100, 109))), place),
			5 => TileContent.Of(TileKind.Hosts),
			6 => TileContent.Of(TileKind.Transfers),
			_ => TileContent.Of(TileKind.RemoteDesktop, HostBinding.Linked),
		};
	}

	private static TileLayout RandomLayout(Random random)
	{
		int rows = random.Next(1, 4);
		int columns = random.Next(1, 4);
		TileLayout layout = TilePresets.Grid(rows, columns, [.. Enumerable.Range(0, rows * columns).Select(_ => RandomContent(random))]);

		// Some of the layouts have been edited: a share moved, a tile zoomed or the focus elsewhere.
		if (layout.Splits.Count > 0 && random.Next(2) == 0)
			layout = layout.Resize(layout.Splits[random.Next(layout.Splits.Count)].Id, random.Next(TileLimits.MinShare, TileLimits.MaxShare + 1)).Layout;

		if (random.Next(3) == 0)
			layout = layout.Focus(layout.Tiles[random.Next(layout.Tiles.Count)].Id).Layout;

		if (random.Next(4) == 0)
			layout = layout.Zoom(layout.Tiles[random.Next(layout.Tiles.Count)].Id).Layout;

		return layout;
	}

	private static WorkspaceDocument RandomWorkspace(Random random, int number)
		=> new(H.G(number), Names[random.Next(Names.Length)], RandomLayout(random), random.Next(3) == 0 ? Guid.Empty : H.G(random.Next(1, 9)));

	[TestMethod]
	public void Random_workspaces_are_written_and_read_back_as_they_were_and_what_is_written_again_is_the_same_bytes()
	{
		int zoomed = 0;

		for (int run = 0; run < RoundTrips; run++)
		{
			int seed = 5000 + run;
			Random random = new(seed);
			ImmutableArray<WorkspaceDocument> workspaces = [.. Enumerable.Range(1, random.Next(0, 9)).Select(number => RandomWorkspace(random, number).Normalized())];
			long revision = random.Next(0, 1_000_000);

			byte[] bytes = WorkspaceFile.Serialize(revision, workspaces);
			WorkspaceFileContent content = WorkspaceFile.Parse(bytes);

			Assert.AreEqual(WorkspaceStoreStatus.Ok, content.Status, $"seed {seed}: {content.Problem}");
			Assert.AreEqual(revision, content.Revision, $"seed {seed}");
			W.AssertSame(workspaces, content.Workspaces, $"seed {seed}");
			CollectionAssert.AreEqual(bytes, WorkspaceFile.Serialize(content.Revision, content.Workspaces), $"seed {seed}: writing what was read gives the same bytes.");

			zoomed += workspaces.Count(w => w.Layout.Zoomed is not null);
		}

		Assert.IsGreaterThan(50, zoomed, "The runs include layouts that are zoomed.");
	}

	[TestMethod]
	public async Task Whatever_is_saved_removed_and_restored_through_two_stores_the_file_holds_what_a_list_would_and_the_backup_is_the_version_before_the_last_write()
	{
		int saves = 0;
		int removals = 0;
		int restores = 0;
		int refusedRestores = 0;
		int announced = 0;

		for (int series = 0; series < Series; series++)
		{
			int seed = 9000 + series;
			Random random = new(seed);
			using TempFolder folder = new();
			using WorkspaceStore first = new(folder.File(), new FixedTime());
			using WorkspaceStore second = new(folder.File(), new FixedTime());
			WorkspaceStore[] stores = [first, second];
			first.Changed += (_, _) => announced++;
			second.Changed += (_, _) => announced++;

			List<WorkspaceDocument> model = [];
			List<WorkspaceDocument>? backup = null;
			bool fileExists = false;
			long revision = 0;

			for (int step = 0; step < Steps; step++)
			{
				WorkspaceStore store = stores[random.Next(stores.Length)];
				string context = $"seed {seed} step {step}";
				int action = random.Next(100);

				if (action < 45)
				{
					WorkspaceDocument workspace = RandomWorkspace(random, random.Next(1, 12)).Normalized();
					int index = model.FindIndex(w => w.Id == workspace.Id);

					List<WorkspaceDocument> before = [.. model];
					await store.SaveAsync(workspace, Token);
					saves++;

					if (index < 0)
						model.Add(workspace);
					else
						model[index] = workspace;

					backup = fileExists ? before : backup;
					fileExists = true;
					revision++;
				}
				else if (action < 70)
				{
					Guid id = H.G(random.Next(1, 12));
					int index = model.FindIndex(w => w.Id == id);

					List<WorkspaceDocument> before = [.. model];
					await store.RemoveAsync(id, Token);

					if (index >= 0)
					{
						removals++;
						model.RemoveAt(index);
						backup = fileExists ? before : backup;
						fileExists = true;
						revision++;
					}
				}
				else if (action < 82)
				{
					if (backup is null)
					{
						await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await store.RestoreBackupAsync(Token));
						refusedRestores++;
					}
					else
					{
						await store.RestoreBackupAsync(Token);
						model = [.. backup];
						revision++;
						restores++;
					}
				}

				WorkspaceStoreSnapshot loaded = await stores[random.Next(stores.Length)].LoadAsync(Token);

				Assert.AreEqual(fileExists ? WorkspaceStoreStatus.Ok : WorkspaceStoreStatus.Missing, loaded.Status, context);
				Assert.AreEqual(revision, loaded.Revision, context);
				W.AssertSame(model, loaded.Workspaces, context);
				Assert.AreEqual(fileExists && backup is not null, loaded.BackupAvailable, context);
				Assert.IsLessThanOrEqualTo(WorkspaceLimits.MaxWorkspaces, loaded.Workspaces.Length, context);
				Assert.AreEqual(loaded.Workspaces.Length, loaded.Workspaces.Select(w => w.Id).Distinct().Count(), context);
			}
		}

		Assert.IsGreaterThan(500, saves, "The series save a lot.");
		Assert.IsGreaterThan(100, removals, "The series remove a lot.");
		Assert.IsGreaterThan(50, restores, "The series restore a backup.");
		Assert.IsGreaterThan(10, refusedRestores, "The series ask for a backup that is not there.");
		Assert.AreEqual(saves + removals + restores, announced, "Every write is announced once, by the store that made it, and nothing else is.");
	}
}
