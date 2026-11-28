// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Profiles;
using FilenQ.Workspace.Binding;
using FilenQ.Workspace.Controller;
using FilenQ.Workspace.Storage;
using FilenQ.Workspace.Tiles;
using Microsoft.Extensions.Logging;

namespace FilenQ.Workspace.Tests;

/// <summary>A logger that keeps what it is given, so that a test can say what was never logged.</summary>
internal sealed class CaptureLogger : ILogger
{
	private readonly List<string> _entries = [];

	public IReadOnlyList<string> Entries
	{
		get
		{
			lock (_entries)
				return [.. _entries];
		}
	}

	public IDisposable? BeginScope<TState>(TState state)
		where TState : notnull
		=> null;

	public bool IsEnabled(LogLevel logLevel)
		=> true;

	public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
	{
		string text = logLevel + ": " + formatter(state, exception) + (exception is null ? string.Empty : " | " + exception.GetType().FullName);

		lock (_entries)
			_entries.Add(text);
	}
}

/// <summary>A controller on a store in a folder of its own, with the events that it raised and a way to look at what is on disk.</summary>
internal sealed class ControllerFixture : IAsyncDisposable
{
	private readonly List<WorkspaceControllerSnapshot> _seen = [];

	public ControllerFixture(string defaultName = "Workspace", TimeSpan? lockTimeout = null, int? maxFileBytes = null)
	{
		Store = new WorkspaceStore(Folder.File(), logger: Log) { LockTimeout = lockTimeout ?? TimeSpan.FromSeconds(10), MaxFileBytes = maxFileBytes ?? WorkspaceLimits.MaxFileBytes };
		Controller = new WorkspaceController(Store, defaultName, Log);
		Controller.Changed += (_, e) =>
		{
			lock (_seen)
				_seen.Add(e.Snapshot);
		};
	}

	public TempFolder Folder { get; } = new();

	public CaptureLogger Log { get; } = new();

	public WorkspaceStore Store { get; }

	public WorkspaceController Controller { get; }

	public WorkspaceControllerSnapshot Snapshot
		=> Controller.Snapshot;

	public IReadOnlyList<WorkspaceControllerSnapshot> Seen
	{
		get
		{
			lock (_seen)
				return [.. _seen];
		}
	}

	public Task OpenAsync(CancellationToken cancellationToken, WorkspaceTabTarget? target = null, HostDirectory? hosts = null)
		=> Controller.OpenAsync(target ?? WorkspaceTabTarget.Default, hosts ?? HostDirectory.Empty, cancellationToken).AsTask();

	/// <summary>What another store sees in the file now.</summary>
	public async Task<WorkspaceStoreSnapshot> OnDiskAsync(CancellationToken cancellationToken)
	{
		using WorkspaceStore reader = new(Folder.File());

		return await reader.LoadAsync(cancellationToken);
	}

	/// <summary>Puts workspaces in the file through a store of its own, as another window would.</summary>
	public async Task SeedAsync(CancellationToken cancellationToken, params WorkspaceDocument[] workspaces)
	{
		using WorkspaceStore other = new(Folder.File());

		foreach (WorkspaceDocument workspace in workspaces)
			await other.SaveAsync(workspace, cancellationToken);
	}

	public byte[] FileBytes()
		=> File.ReadAllBytes(Folder.File());

	/// <summary>The first tile of a kind in the layout that is shown.</summary>
	public TileId TileOf(TileKind kind)
		=> Snapshot.Workspace!.Layout.Tiles.First(tile => tile.Content.Kind == kind).Id;

	public async ValueTask DisposeAsync()
	{
		await Controller.DisposeAsync();
		Store.Dispose();
		Folder.Dispose();
	}

	/// <summary>A directory of hosts that have an SSH login and a database, with identities from the number: host n has login 10n and database 10n+1.</summary>
	public static HostDirectory Hosts(params int[] numbers)
		=> new(numbers.Select(number => HostWith(number)));

	public static HostProfile HostWith(int number, HostEnvironment environment = HostEnvironment.Unspecified, string? preferredLayout = null)
		=> H.Host(number, environment, H.Ssh(number * 10), H.Postgres((number * 10) + 1)) with { PreferredLayout = preferredLayout };

	/// <summary>The invariants of a snapshot: what the tiles work on is what the binding says for the layout, the host of the workspace and the profiles; the list has the workspace that is shown.</summary>
	public static void AssertConsistent(WorkspaceControllerSnapshot snapshot, HostDirectory hosts, string context = "")
	{
		if (snapshot.Workspace is null)
		{
			Assert.IsEmpty(snapshot.Targets, context + ": no workspace, no targets.");

			return;
		}

		ImmutableArray<TileTarget> expected = TileTargets.Resolve(snapshot.Workspace.Layout, snapshot.Workspace.LinkedHost, hosts);

		CollectionAssert.AreEqual(expected.ToArray(), snapshot.Targets.ToArray(), context + ": the targets are not what the binding says.");
		Assert.IsTrue(snapshot.Workspaces.Any(item => item.Id == snapshot.Workspace.Id && item.Name == snapshot.Workspace.Name && item.LinkedHost == snapshot.Workspace.LinkedHost), context + ": the workspace that is shown is not in the list as it is shown.");
		Assert.AreEqual(snapshot.Workspaces.Length, snapshot.Workspaces.Select(item => item.Id).Distinct().Count(), context + ": a workspace is in the list twice.");
		Assert.IsNull(snapshot.Workspace.FindProblem(), context + ": the workspace that is shown breaks a rule of the file.");
	}
}
