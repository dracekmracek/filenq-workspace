// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;
using FilenQ.Workspace.Binding;
using FilenQ.Workspace.Controller;
using FilenQ.Workspace.Storage;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

/// <summary>Whatever a window does in whatever order, the snapshot says what the binding says, the answers say what changed, and the file ends with what the person ended with.</summary>
[TestClass]
public sealed class WorkspaceControllerRandomTests
{
	private const int Runs = 50;
	private const int StepsPerRun = 60;

	private static readonly TileContent[] Contents =
	[
		TileContent.Empty,
		L.Files(),
		L.Files(),
		L.Hosts(),
		L.Terminal(),
		L.Terminal(HostBinding.Linked),
		L.Sql(HostBinding.Linked),
		L.Sql(),
		TileContent.Of(TileKind.Transfers),
	];

	private static readonly string[] Keys = [BuiltInLayouts.SingleKey, BuiltInLayouts.PairKey, BuiltInLayouts.SysadminKey, "unknown", string.Empty];

	private static readonly string[] Names = ["Ops", "ops", "Build", " ", "\u0001", "A name with spaces", "Workspace", "Workspace 2", new string('n', 100)];

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	private static HostProfile Pooled(int number)
		=> number switch
		{
			1 => ControllerFixture.HostWith(1),
			2 => ControllerFixture.HostWith(2, HostEnvironment.Production),
			3 => H.Host(3),
			4 => H.Host(4, HostEnvironment.Unspecified, H.Ssh(40), H.Ssh(41)),
			_ => ControllerFixture.HostWith(number),
		};

	private static HostDirectory RandomHosts(Random random)
		=> new(Enumerable.Range(1, 5).Where(_ => random.Next(3) != 0).Select(Pooled));

	private static Func<TileLayout, LayoutEdit> RandomEdit(Random random)
	{
		int kind = random.Next(10);
		int a = random.Next(1000);
		int b = random.Next(1000);
		int share = random.Next(-50, 1050);
		TileContent content = Contents[random.Next(Contents.Length)];

		return layout =>
		{
			TileId Tile(int number)
				=> layout.Tiles[number % layout.Tiles.Count].Id;

			return kind switch
			{
				0 or 1 => layout.Split(Tile(a), a % 2 == 0 ? SplitDirection.Columns : SplitDirection.Rows, content, b % 2 == 0),
				2 => layout.Close(Tile(a)),
				3 => layout.Swap(Tile(a), Tile(b)),
				4 => layout.Drop(Tile(a), Tile(b), (DropZone)(a % 5)),
				5 => layout.Splits.Count == 0 ? layout.Equalize() : layout.Resize(layout.Splits[a % layout.Splits.Count].Id, share),
				6 => layout.SetContent(Tile(a), content),
				7 => layout.ChangeKind(Tile(a), content.Kind),
				8 => layout.Focus(Tile(a)),
				_ => layout.ToggleZoom(),
			};
		};
	}

	/// <summary>What is shown is the same. A write that was started by an earlier change may end meanwhile and change what is written, but never what is shown.</summary>
	private static void AssertUnchanged(WorkspaceControllerSnapshot before, WorkspaceControllerSnapshot after, string context)
	{
		Assert.AreEqual(before.Workspace!.Id, after.Workspace!.Id, context);
		Assert.AreEqual(before.Workspace.Name, after.Workspace.Name, context);
		Assert.AreEqual(before.Workspace.LinkedHost, after.Workspace.LinkedHost, context);
		Assert.AreEqual(TileLayoutJson.Write(before.Workspace.Layout), TileLayoutJson.Write(after.Workspace.Layout), context);
		CollectionAssert.AreEqual(before.Targets.ToArray(), after.Targets.ToArray(), context);
		CollectionAssert.AreEqual(before.Workspaces.ToArray(), after.Workspaces.ToArray(), context);
	}

	[TestMethod]
	public async Task Whatever_is_done_the_snapshot_is_consistent_the_answers_are_true_and_the_file_ends_with_what_was_shown()
	{
		int edits = 0;
		int created = 0;
		int deleted = 0;
		int switched = 0;
		int retargeted = 0;

		for (int run = 0; run < Runs; run++)
		{
			int seed = 31000 + run;
			Random random = new(seed);
			await using ControllerFixture f = new();
			HostDirectory hosts = RandomHosts(random);
			WorkspaceTabTarget target = random.Next(3) == 0 ? new WorkspaceTabTarget(host: H.G(1 + random.Next(6))) : WorkspaceTabTarget.Default;

			await f.OpenAsync(Token, target, hosts);
			ControllerFixture.AssertConsistent(f.Snapshot, hosts, $"seed {seed} open");

			for (int step = 0; step < StepsPerRun; step++)
			{
				string context = $"seed {seed} step {step}";
				WorkspaceControllerSnapshot before = f.Snapshot;
				int roll = random.Next(100);

				if (roll < 38)
				{
					bool persist = random.Next(4) != 0;
					WorkspaceEditResult result = f.Controller.Edit(RandomEdit(random), persist);
					WorkspaceControllerSnapshot after = f.Snapshot;

					if (result.Outcome == WorkspaceEditOutcome.Changed)
					{
						edits++;
						Assert.IsGreaterThan(before.Revision, after.Revision, context);
						CollectionAssert.AreEqual(TileRetarget.Compare(before.Targets, after.Targets).ToArray(), result.Changes.ToArray(), context + ": the changes are not what the targets say.");
					}
					else
					{
						AssertUnchanged(before, after, context + ": " + result.Outcome + " changed what is shown.");
						Assert.IsEmpty(result.Changes, context);
					}
				}
				else if (roll < 44)
				{
					WorkspaceEditResult result = f.Controller.ReplaceLayout(Keys[random.Next(Keys.Length)]);

					Assert.IsTrue(result.Outcome is WorkspaceEditOutcome.Changed or WorkspaceEditOutcome.UnknownLayout or WorkspaceEditOutcome.Unchanged, context + ": " + result.Outcome);

					if (result.Outcome == WorkspaceEditOutcome.UnknownLayout)
						AssertUnchanged(before, f.Snapshot, context);
				}
				else if (roll < 54)
				{
					Guid host = random.Next(5) == 0 ? Guid.Empty : H.G(1 + random.Next(6));
					bool known = host == Guid.Empty || hosts.TryGet(host, out _);
					Guid current = before.Workspace!.LinkedHost;
					System.Collections.Immutable.ImmutableArray<TargetChange> preview = f.Controller.PreviewLinkedHost(host);

					AssertUnchanged(before, f.Snapshot, context + ": a preview changed what is shown.");

					WorkspaceEditResult result = f.Controller.SetLinkedHost(host, random.Next(3) != 0);

					if (host == current)
					{
						Assert.AreEqual(WorkspaceEditOutcome.Unchanged, result.Outcome, context);
						Assert.IsEmpty(preview, context);
					}
					else if (!known)
					{
						Assert.AreEqual(WorkspaceEditOutcome.UnknownHost, result.Outcome, context);
						AssertUnchanged(before, f.Snapshot, context);
					}
					else
					{
						Assert.AreEqual(WorkspaceEditOutcome.Changed, result.Outcome, context);
						Assert.AreEqual(host, f.Snapshot.Workspace!.LinkedHost, context);
						CollectionAssert.AreEqual(preview.ToArray(), result.Changes.ToArray(), context + ": the preview was not what was done.");
					}
				}
				else if (roll < 62)
				{
					hosts = RandomHosts(random);
					System.Collections.Immutable.ImmutableArray<TargetChange> changes = f.Controller.UpdateHosts(hosts);

					retargeted += changes.Length;
					CollectionAssert.AreEqual(TileRetarget.Compare(before.Targets, f.Snapshot.Targets).ToArray(), changes.ToArray(), context + ": the changes of the hosts are not what the targets say.");
				}
				else if (roll < 70)
				{
					string name = Names[random.Next(Names.Length)];
					bool usable = WorkspaceNames.TryClean(name, out string cleaned);

					Assert.AreEqual(usable, f.Controller.Rename(name), context);

					if (usable)
					{
						string shown = f.Snapshot.Workspace!.Name;

						Assert.IsTrue(shown.StartsWith(cleaned, StringComparison.Ordinal) || cleaned.Length >= WorkspaceLimits.MaxNameLength - 6, context + ": " + shown + " does not come from " + cleaned);
						Assert.DoesNotContain(shown, f.Snapshot.Workspaces.Where(item => item.Id != f.Snapshot.Workspace.Id).Select(item => item.Name).ToArray(), StringComparer.OrdinalIgnoreCase, context + ": the name is another's.");
					}
					else
					{
						AssertUnchanged(before, f.Snapshot, context);
					}
				}
				else if (roll < 76)
				{
					int count = before.Workspaces.Length;
					bool made = await f.Controller.CreateAsync(Names[random.Next(Names.Length)], Keys[random.Next(Keys.Length)], Token);

					if (made)
					{
						created++;
						Assert.AreEqual(count + 1, f.Snapshot.Workspaces.Length, context);
						Assert.AreEqual(Guid.Empty, f.Snapshot.Workspace!.LinkedHost, context);
					}
					else
					{
						Assert.IsTrue(f.Snapshot.Workspaces.Length >= count, context + ": a refused creation removed a workspace.");
					}
				}
				else if (roll < 82)
				{
					Guid id = random.Next(6) == 0 ? H.G(900) : before.Workspaces[random.Next(before.Workspaces.Length)].Id;
					bool wasShown = id == before.Workspace!.Id;
					bool removed = await f.Controller.DeleteAsync(id, Token);

					Assert.IsTrue(removed, context + ": a file that can be written lets a workspace go.");
					deleted++;
					Assert.IsFalse(f.Snapshot.Workspaces.Any(item => item.Id == id), context + ": the workspace is still listed.");
					Assert.IsFalse(wasShown && f.Snapshot.Workspace!.Id == id, context);
				}
				else if (roll < 88)
				{
					Guid id = random.Next(5) == 0 ? H.G(901) : before.Workspaces[random.Next(before.Workspaces.Length)].Id;
					bool done = await f.Controller.SwitchToAsync(id, Token);

					if (done)
					{
						switched++;
						Assert.AreEqual(id, f.Snapshot.Workspace!.Id, context);
					}
					else
					{
						Assert.AreEqual(before.Workspace!.Id, f.Snapshot.Workspace!.Id, context);
					}
				}
				else if (roll < 94)
				{
					await f.Controller.FlushAsync(Token);
					Assert.IsFalse(f.Snapshot.HasUnsavedChanges, context + ": a flush left something that is not written.");
				}
				else if (roll < 97)
				{
					Assert.IsFalse(await f.Controller.StartFreshAsync(Token), context + ": a file that is fine was moved aside.");
					AssertUnchanged(before, f.Snapshot, context);
				}
				else
				{
					Assert.IsTrue(await f.Controller.ReloadAsync(Token), context);
				}

				ControllerFixture.AssertConsistent(f.Snapshot, hosts, context);
			}

			await f.Controller.FlushAsync(Token);

			WorkspaceControllerSnapshot last = f.Snapshot;
			WorkspaceStoreSnapshot disk = await f.OnDiskAsync(Token);

			Assert.IsFalse(last.HasUnsavedChanges, $"seed {seed} end");
			Assert.AreEqual(WorkspaceSaveProblem.None, last.SaveProblem, $"seed {seed} end");
			Assert.IsTrue(last.CanSave, $"seed {seed} end");
			W.AssertSame([last.Workspace!], [disk.Find(last.Workspace!.Id) ?? throw new AssertFailedException($"seed {seed}: the workspace that is shown is not in the file.")], $"seed {seed} shown");
			CollectionAssert.AreEquivalent(last.Workspaces.Select(item => item.Id).ToArray(), disk.Workspaces.Select(workspace => workspace.Id).ToArray(), $"seed {seed}: the list is not the file.");
			Assert.AreEqual(last.Workspaces.Length, last.Workspaces.Select(item => item.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count(), $"seed {seed}: two workspaces have the same name.");
		}

		Assert.IsGreaterThan(100, edits, "The runs reach edits that change the layout.");
		Assert.IsGreaterThan(10, created);
		Assert.IsGreaterThan(10, deleted);
		Assert.IsGreaterThan(10, switched);
		Assert.IsGreaterThan(5, retargeted);
	}
}
