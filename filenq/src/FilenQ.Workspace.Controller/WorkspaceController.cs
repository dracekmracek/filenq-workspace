// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Workspace.Binding;
using FilenQ.Workspace.Storage;
using FilenQ.Workspace.Tiles;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilenQ.Workspace.Controller;

/// <summary>
/// Holds the one workspace that a window shows and decides what the window may do with it: which workspace a tab opens, what every tile works on, what a change does to the sessions that the
/// tiles have, and when and whether the workspace is written. The window draws <see cref="Snapshot"/>, listens to <see cref="Changed"/> and calls the methods; it never has to work out which
/// workspace to open, which tiles must end a session when the host changes, or what to do with a file that cannot be used.
/// </summary>
/// <remarks>
/// <para>
/// <b>What it guarantees.</b> A file that is damaged, newer than this build, or could not be read is never written over: the workspace is shown from memory, works, and says so
/// (<see cref="WorkspaceControllerSnapshot.CanSave"/>) until the person decides (<see cref="StartFreshAsync"/>, <see cref="RestoreBackupAsync"/>). A tile that asked for a host is never moved to another
/// one when the host is gone (the binding library decides that). Nothing here connects to anything: a restored workspace starts no session, and the answer to a change names the sessions that must end.
/// </para>
/// <para>
/// <b>Threads.</b> Every member may be called from any thread. <see cref="Changed"/> is raised on the thread that made the change, never while a lock is held and never after disposal, so a window
/// must switch to its own thread in the handler. The snapshot is immutable. A change that is written in the background never throws: a failure is in <see cref="WorkspaceControllerSnapshot.SaveProblem"/>.
/// </para>
/// <para>
/// Nothing about a workspace is logged: no name, host or place. The class does not own the store.
/// </para>
/// </remarks>
public sealed partial class WorkspaceController : IAsyncDisposable
{
	/// <summary>The built-in layout of a workspace that nothing else decides: four squares, files and a terminal above, the list of hosts and a database below.</summary>
	public const string DefaultLayoutKey = BuiltInLayouts.SysadminKey;

	private static readonly WorkspaceStoreSnapshot NothingRead = new([], 0, WorkspaceStoreStatus.Missing, null, false);

	private readonly WorkspaceStore _store;
	private readonly string _defaultName;
	private readonly ILogger _logger;
	private readonly object _gate = new();

	/// <summary>Lets one of the operations that read the file and replace the workspace (open, switch, create, delete, start fresh, restore) run at a time.</summary>
	private readonly SemaphoreSlim _operations = new(1, 1);

	// Everything from here to the end of the fields is guarded by _gate.
	private WorkspaceDocument? _current;
	private WorkspaceTabTarget _target = WorkspaceTabTarget.Default;
	private HostDirectory _hosts = HostDirectory.Empty;
	private ImmutableArray<TileTarget> _targets = [];
	private WorkspaceStoreSnapshot _file = NothingRead;
	private bool _fileNotRead;
	private bool _dirty;
	private bool _writing;
	private WorkspaceSaveProblem _problem;
	private WorkspaceNotices _notices;
	private string? _unknownLayoutKey;
	private Task? _saving;

	/// <summary>The workspace that is being removed from the file: nothing of it is written any more, so that a write cannot bring it back.</summary>
	private Guid _retired;
	private long _revision;
	private WorkspaceControllerSnapshot _snapshot;

	private int _disposed;

	/// <param name="store">The file of workspaces. The controller reads and writes it, and never disposes it.</param>
	/// <param name="defaultName">The name of a workspace that is not made for a host, in the language of the window.</param>
	/// <param name="logger">Receives counts, statuses and the types of exceptions; never a name, a host or a place.</param>
	public WorkspaceController(WorkspaceStore store, string defaultName, ILogger? logger = null)
	{
		ArgumentNullException.ThrowIfNull(store);

		_store = store;
		_defaultName = WorkspaceNames.Clean(defaultName, null);
		_logger = logger ?? NullLogger.Instance;
		_snapshot = BuildSnapshot();
	}

	/// <summary>The state now. Reading it is cheap and never blocks for long.</summary>
	public WorkspaceControllerSnapshot Snapshot
	{
		get
		{
			lock (_gate)
				return _snapshot;
		}
	}

	/// <summary>Raised after every change of the snapshot, on the thread that made it, never while a lock is held, and never after the controller was disposed.</summary>
	public event EventHandler<WorkspaceControllerChangedEventArgs>? Changed;

	private bool IsDisposed
		=> Volatile.Read(ref _disposed) is 1;

	/// <summary>
	/// Writes what is not written yet, then closes the controller: it changes nothing afterwards and raises no event. A later call does nothing. A write that cannot be made (the file is protected, or
	/// busy) is not an error here: the person was told by <see cref="WorkspaceControllerSnapshot.HasUnsavedChanges"/>.
	/// </summary>
	public async ValueTask DisposeAsync()
	{
		if (IsDisposed)
			return;

		await FlushAsync(CancellationToken.None).ConfigureAwait(false);

		_ = Interlocked.Exchange(ref _disposed, 1);
	}

	/// <summary>Makes the snapshot of the state, with the lock held.</summary>
	private WorkspaceControllerSnapshot BuildSnapshot()
		=> new(
			_revision,
			_current,
			_targets,
			BuildList(),
			_file.Status,
			_file.Problem,
			_file.BackupAvailable,
			CanSaveLocked(),
			_dirty || _writing,
			_problem,
			_notices,
			_unknownLayoutKey);

	/// <summary>Whether a change would be accepted by the file: it was read and is not protected.</summary>
	private bool CanSaveLocked()
		=> !_fileNotRead && _file.CanWrite;

	/// <summary>The workspaces in the file, with the one that is shown as it is on the screen, and that one at the end when the file does not have it yet.</summary>
	private ImmutableArray<WorkspaceListItem> BuildList()
	{
		ImmutableArray<WorkspaceListItem>.Builder list = ImmutableArray.CreateBuilder<WorkspaceListItem>(_file.Workspaces.Length + 1);
		bool listed = false;

		foreach (WorkspaceDocument workspace in _file.Workspaces)
		{
			if (_current is not null && workspace.Id == _current.Id)
			{
				list.Add(ItemOf(_current));
				listed = true;
			}
			else
			{
				list.Add(ItemOf(workspace));
			}
		}

		if (_current is not null && !listed)
			list.Add(ItemOf(_current));

		return list.ToImmutable();
	}

	private static WorkspaceListItem ItemOf(WorkspaceDocument workspace)
		=> new(workspace.Id, workspace.Name, workspace.LinkedHost);

	/// <summary>Replaces the snapshot with the current state, a revision later. Called with the lock held; the caller raises the event after it let go.</summary>
	private WorkspaceControllerSnapshot Publish()
	{
		_revision++;
		_snapshot = BuildSnapshot();

		return _snapshot;
	}

	private void Raise(WorkspaceControllerSnapshot? snapshot)
	{
		EventHandler<WorkspaceControllerChangedEventArgs>? handlers = Changed;

		if (snapshot is null || handlers is null || IsDisposed)
			return;

		WorkspaceControllerChangedEventArgs args = new(snapshot);

		// Each handler on its own: one that throws (a window that is gone) does not keep the others from being told.
		foreach (EventHandler<WorkspaceControllerChangedEventArgs> handler in handlers.GetInvocationList())
		{
			try
			{
				handler(this, args);
			}
#pragma warning disable CA1031 // A handler of the window that fails must not stop the logic: it is logged by its type.
			catch (Exception ex)
			{
				WorkspaceControllerLog.HandlerFailed(_logger, ex.GetType());
			}
#pragma warning restore CA1031
		}
	}
}
