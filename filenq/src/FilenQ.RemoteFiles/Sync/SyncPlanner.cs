// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;

namespace FilenQ.RemoteFiles.Sync;

/// <summary>
/// Compares a folder of this computer with a folder of a server, folder by folder, and says what a synchronization would do. It reads both trees and changes neither. The rule that
/// everything else follows: <b>an entry that was not understood is left alone on both sides</b>. A link, a special file, a name that differs in case from another, a name the other side cannot have,
/// a folder that could not be read, an entry that a mask left out, a file where a folder is: none of them is copied, replaced or deleted, and a folder that has one of them inside is not deleted.
/// </summary>
internal sealed class SyncPlanner
{
	private readonly IRemoteFileSession _session;
	private readonly SyncOptions _options;
	private readonly SyncMaskSet _masks;
	private readonly string _localRoot;
	private readonly string _remoteRoot;
	private readonly IProgress<SyncScanProgress>? _progress;
	private readonly CancellationToken _cancellationToken;
	private readonly bool _copyLocalToRemote;
	private readonly bool _copyRemoteToLocal;
	private readonly bool _deleteLocalOrphans;
	private readonly bool _deleteRemoteOrphans;
	private readonly bool _ignoreTimes;

	private readonly List<SyncAction> _steps = [];
	private readonly List<SyncAction> _fileDeletes = [];
	private readonly List<SyncAction> _folderDeletes = [];
	private readonly List<SyncProblem> _problems = [];
	private readonly HashSet<string> _blocked = new(StringComparer.Ordinal);
	private int _actionCount;
	private int _problemsTotal;
	private int _upToDate;
	private int _excluded;
	private int _leftOut;
	private int _folders;
	private int _entries;
	private bool _timesNotCompared;
	private bool _sourceEmpty;
	private long? _lastReport;

	private SyncPlanner(IRemoteFileSession session, string localFolder, string remoteFolder, SyncOptions options, IProgress<SyncScanProgress>? progress, CancellationToken cancellationToken)
	{
		_session = session;
		_options = options;
		_masks = options.Exclude.Count is 0 ? SyncMaskSet.Empty : SyncMasks.Parse(options.Exclude);
		_localRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(localFolder));
		_remoteRoot = RemoteFolderTransfer.TrimTrailingSeparators(remoteFolder);
		_progress = progress;
		_cancellationToken = cancellationToken;

		_copyLocalToRemote = options.Direction is SyncDirection.LocalToRemote or SyncDirection.Both;
		_copyRemoteToLocal = options.Direction is SyncDirection.RemoteToLocal or SyncDirection.Both;
		_deleteRemoteOrphans = options.Direction is SyncDirection.LocalToRemote && options.DeleteOrphans;
		_deleteLocalOrphans = options.Direction is SyncDirection.RemoteToLocal && options.DeleteOrphans;

		// A server that cannot keep a time gives each file that it receives the time of its arrival, which is newer than the file it came from: compared by time, every file that was sent would be
		// "changed" again at the next comparison.
		_ignoreTimes = options.Direction is SyncDirection.LocalToRemote && (session.Features & RemoteFeatures.SetModifiedTime) is 0;
	}

	public static Task<SyncPlan> PlanAsync(
		IRemoteFileSession session,
		string localFolder,
		string remoteFolder,
		SyncOptions options,
		IProgress<SyncScanProgress>? progress,
		CancellationToken cancellationToken)
		=> new SyncPlanner(session, localFolder, remoteFolder, options, progress, cancellationToken).RunAsync();

	private static string Child(string relative, string name)
		=> relative.Length is 0 ? name : relative + "/" + name;

	private static int DepthOf(string relative)
		=> relative.Length is 0 ? 0 : relative.Count(static c => c is '/') + 1;

	private async Task<SyncPlan> RunAsync()
	{
		_cancellationToken.ThrowIfCancellationRequested();

		bool localExists = Directory.Exists(_localRoot);

		if (!localExists && File.Exists(_localRoot))
			throw new IOException("The local path is a file, not a folder.");

		bool remoteExists = await RemoteRootExistsAsync().ConfigureAwait(false);

		if (!localExists && !_copyRemoteToLocal)
			throw new DirectoryNotFoundException("The local folder does not exist.");

		if (!remoteExists && !_copyLocalToRemote)
			throw new RemoteFileException(RemoteFailureReason.NotFound, "The folder on the server does not exist.", _remoteRoot);

		if (!localExists && !remoteExists)
			throw new DirectoryNotFoundException("Neither folder exists.");

		if (_options.Direction is SyncDirection.Both && (_session.Features & RemoteFeatures.SetModifiedTime) is 0)
			throw new RemoteFileException(RemoteFailureReason.Unsupported, "This server cannot keep modification times, so a synchronization in both directions could not tell which of two files is newer.", _remoteRoot);

		if (!localExists)
			Add(_steps, new SyncAction { Kind = SyncActionKind.CreateLocalFolder, RelativePath = string.Empty, LocalPath = _localRoot, RemotePath = _remoteRoot, Reason = SyncReason.Missing });

		if (!remoteExists)
			Add(_steps, new SyncAction { Kind = SyncActionKind.CreateRemoteFolder, RelativePath = string.Empty, LocalPath = _localRoot, RemotePath = _remoteRoot, Reason = SyncReason.Missing });

		Stack<Frame> pending = new();
		pending.Push(new Frame(string.Empty, _localRoot, _remoteRoot, localExists, remoteExists, 0, Orphan: false));

		while (pending.TryPop(out Frame frame))
		{
			_cancellationToken.ThrowIfCancellationRequested();

			await ScanAsync(frame, pending).ConfigureAwait(false);
			Report(frame.Relative);
		}

		Report(null, force: true);

		return Build();
	}

	private async Task<bool> RemoteRootExistsAsync()
	{
		try
		{
			RemoteEntry root = await _session.StatAsync(_remoteRoot, _cancellationToken).ConfigureAwait(false);

			if (root.Kind is not RemoteEntryKind.Directory)
				throw new RemoteFileException(RemoteFailureReason.NotADirectory, "The path on the server is not a folder.", _remoteRoot);

			return true;
		}
		catch (RemoteFileException ex) when (ex.Reason is RemoteFailureReason.NotFound)
		{
			return false;
		}
	}

	private async Task ScanAsync(Frame frame, Stack<Frame> pending)
	{
		if (++_folders > _options.MaxFolders)
			throw new RemoteFileException(RemoteFailureReason.FolderTooLarge, $"The trees hold more than {_options.MaxFolders} folders. A server that does not mark links lists a link that leads back up as a folder again and again.");

		List<Item>? local = [];
		List<Item>? remote = [];

		if (frame.LocalExists)
		{
			local = ReadLocal(frame);

			if (local is null)
			{
				Block(frame);

				return;
			}
		}

		if (frame.RemoteExists)
		{
			remote = await ReadRemoteAsync(frame).ConfigureAwait(false);

			if (remote is null)
			{
				Block(frame);

				return;
			}
		}

		_entries += local.Count + remote.Count;

		if (frame.Depth is 0)
		{
			// What a mirror makes of a source that looks empty (a drive that is not there, a folder that was emptied by mistake) is an empty destination, and the person is told so.
			_sourceEmpty = (_deleteRemoteOrphans && local.Count is 0) || (_deleteLocalOrphans && remote.Count is 0);
		}

		Dictionary<string, Item> localByName = new(StringComparer.Ordinal);
		Dictionary<string, Item> remoteByName = new(StringComparer.Ordinal);
		HashSet<string> collided = new(StringComparer.Ordinal);
		Dictionary<string, string> folded = new(StringComparer.OrdinalIgnoreCase);

		Index(local, localByName, folded, collided);
		Index(remote, remoteByName, folded, collided);

		List<string> names = [.. localByName.Keys];

		foreach (string name in remoteByName.Keys)
		{
			if (!localByName.ContainsKey(name))
				names.Add(name);
		}

		names.Sort(StringComparer.Ordinal);

		foreach (string name in names)
		{
			_cancellationToken.ThrowIfCancellationRequested();

			bool hasLocal = localByName.TryGetValue(name, out Item localItem);
			bool hasRemote = remoteByName.TryGetValue(name, out Item remoteItem);
			string relative = Child(frame.Relative, name);

			if (collided.Contains(name))
			{
				AddProblem(SyncProblemKind.NameCollision, relative);
				Block(frame);
				continue;
			}

			bool isDirectory = (hasLocal && localItem.Kind is ItemKind.Directory) || (hasRemote && remoteItem.Kind is ItemKind.Directory);

			if (_masks.IsExcluded(relative, name, isDirectory))
			{
				_excluded++;
				Block(frame);
				continue;
			}

			if (hasLocal && hasRemote)
				Both(frame, relative, localItem, remoteItem, pending);
			else if (hasLocal)
				OnlyLocal(frame, relative, localItem, pending);
			else
				OnlyRemote(frame, relative, remoteItem, pending);
		}
	}

	/// <summary>
	/// Puts the items into a table by name and notes the names that cannot be told apart: two items of one side with the same name, and names that differ only in case, on one side or across the two.
	/// The file system of this computer or of the server may take them for the same file, so that writing one would replace the other.
	/// </summary>
	private static void Index(List<Item> items, Dictionary<string, Item> byName, Dictionary<string, string> folded, HashSet<string> collided)
	{
		foreach (Item item in items)
		{
			if (!byName.TryAdd(item.Name, item))
				_ = collided.Add(item.Name);

			if (!folded.TryGetValue(item.Name, out string? first))
			{
				folded[item.Name] = item.Name;
			}
			else if (!string.Equals(first, item.Name, StringComparison.Ordinal))
			{
				_ = collided.Add(first);
				_ = collided.Add(item.Name);
			}
		}
	}

	private void Both(Frame frame, string relative, Item local, Item remote, Stack<Frame> pending)
	{
		if (local.Kind is ItemKind.Other || remote.Kind is ItemKind.Other)
		{
			_leftOut++;

			return;
		}

		if (local.Kind is ItemKind.Directory && remote.Kind is ItemKind.Directory)
		{
			if (frame.Depth + 1 > _options.MaxDepth)
			{
				AddProblem(SyncProblemKind.TooDeep, relative);

				return;
			}

			pending.Push(new Frame(relative, Path.Combine(frame.LocalPath, local.Name), RemoteFolderTransfer.Combine(frame.RemotePath, remote.Name), true, true, frame.Depth + 1, Orphan: false));

			return;
		}

		if (local.Kind != remote.Kind)
		{
			AddProblem(SyncProblemKind.TypeMismatch, relative);

			return;
		}

		SyncDecisionResult decision = SyncDecision.Decide(
			_options,
			new SyncFileSide(local.Size, local.Modified, local.TimeUsable),
			new SyncFileSide(remote.Size, remote.Modified, remote.TimeUsable),
			_ignoreTimes);

		_timesNotCompared |= decision.TimesNotCompared;

		string localPath = Path.Combine(frame.LocalPath, local.Name);
		string remotePath = RemoteFolderTransfer.Combine(frame.RemotePath, remote.Name);

		switch (decision.Verdict)
		{
			case SyncVerdict.Same:
				_upToDate++;
				break;

			case SyncVerdict.SendLocal:
				Add(_steps, new SyncAction
				{
					Kind = SyncActionKind.Upload,
					RelativePath = relative,
					LocalPath = localPath,
					RemotePath = remotePath,
					Reason = decision.Reason,
					Size = local.Size ?? 0,
					LocalVersion = local.Version,
					RemoteVersion = remote.Version,
				});
				break;

			case SyncVerdict.SendRemote:
				Add(_steps, new SyncAction
				{
					Kind = SyncActionKind.Download,
					RelativePath = relative,
					LocalPath = localPath,
					RemotePath = remotePath,
					Reason = decision.Reason,
					Size = remote.Size ?? 0,
					LocalVersion = local.Version,
					RemoteVersion = remote.Version,
				});
				break;

			case SyncVerdict.DestinationNewer:
				AddProblem(SyncProblemKind.DestinationNewer, relative);
				break;

			default:
				AddProblem(SyncProblemKind.Conflict, relative);
				break;
		}
	}

	private void OnlyLocal(Frame frame, string relative, Item item, Stack<Frame> pending)
	{
		if (item.Kind is ItemKind.Other)
		{
			_leftOut++;
			Block(frame);

			return;
		}

		string localPath = Path.Combine(frame.LocalPath, item.Name);

		if (_copyLocalToRemote)
		{
			if (!_session.IsValidName(item.Name))
			{
				AddProblem(SyncProblemKind.NameNotUsable, relative);

				return;
			}

			string remotePath = RemoteFolderTransfer.Combine(frame.RemotePath, item.Name);

			if (item.Kind is ItemKind.Directory)
			{
				if (frame.Depth + 1 > _options.MaxDepth)
				{
					AddProblem(SyncProblemKind.TooDeep, relative);

					return;
				}

				Add(_steps, new SyncAction { Kind = SyncActionKind.CreateRemoteFolder, RelativePath = relative, LocalPath = localPath, RemotePath = remotePath, Reason = SyncReason.Missing });
				pending.Push(new Frame(relative, localPath, remotePath, true, false, frame.Depth + 1, Orphan: false));

				return;
			}

			Add(_steps, new SyncAction { Kind = SyncActionKind.Upload, RelativePath = relative, LocalPath = localPath, RemotePath = remotePath, Reason = SyncReason.Missing, Size = item.Size ?? 0, LocalVersion = item.Version });

			return;
		}

		if (!_deleteLocalOrphans)
			return;

		string remoteOfOrphan = RemoteFolderTransfer.Combine(frame.RemotePath, item.Name);

		if (item.Kind is ItemKind.Directory)
		{
			if (frame.Depth + 1 > _options.MaxDepth)
			{
				AddProblem(SyncProblemKind.TooDeep, relative);
				Block(frame);

				return;
			}

			Add(_folderDeletes, new SyncAction { Kind = SyncActionKind.DeleteLocalFolder, RelativePath = relative, LocalPath = localPath, RemotePath = remoteOfOrphan, Reason = SyncReason.NotOnSource });
			pending.Push(new Frame(relative, localPath, remoteOfOrphan, true, false, frame.Depth + 1, Orphan: true));

			return;
		}

		Add(_fileDeletes, new SyncAction { Kind = SyncActionKind.DeleteLocalFile, RelativePath = relative, LocalPath = localPath, RemotePath = remoteOfOrphan, Reason = SyncReason.NotOnSource, Size = item.Size ?? 0, LocalVersion = item.Version });
	}

	private void OnlyRemote(Frame frame, string relative, Item item, Stack<Frame> pending)
	{
		if (item.Kind is ItemKind.Other)
		{
			_leftOut++;
			Block(frame);

			return;
		}

		string remotePath = RemoteFolderTransfer.Combine(frame.RemotePath, item.Name);

		if (_copyRemoteToLocal)
		{
			// The name is made into a name of this computer by nobody: a name that this computer cannot have is not written under another one, which a later comparison would take for a new file.
			if (!LocalFileName.IsSafe(item.Name))
			{
				AddProblem(SyncProblemKind.NameNotUsable, relative);

				return;
			}

			string localPath = Path.Combine(frame.LocalPath, item.Name);

			if (item.Kind is ItemKind.Directory)
			{
				if (frame.Depth + 1 > _options.MaxDepth)
				{
					AddProblem(SyncProblemKind.TooDeep, relative);

					return;
				}

				Add(_steps, new SyncAction { Kind = SyncActionKind.CreateLocalFolder, RelativePath = relative, LocalPath = localPath, RemotePath = remotePath, Reason = SyncReason.Missing });
				pending.Push(new Frame(relative, localPath, remotePath, false, true, frame.Depth + 1, Orphan: false));

				return;
			}

			Add(_steps, new SyncAction { Kind = SyncActionKind.Download, RelativePath = relative, LocalPath = localPath, RemotePath = remotePath, Reason = SyncReason.Missing, Size = item.Size ?? 0, RemoteVersion = item.Version });

			return;
		}

		if (!_deleteRemoteOrphans)
			return;

		string localOfOrphan = Path.Combine(frame.LocalPath, item.Name);

		if (item.Kind is ItemKind.Directory)
		{
			if (frame.Depth + 1 > _options.MaxDepth)
			{
				AddProblem(SyncProblemKind.TooDeep, relative);
				Block(frame);

				return;
			}

			Add(_folderDeletes, new SyncAction { Kind = SyncActionKind.DeleteRemoteFolder, RelativePath = relative, LocalPath = localOfOrphan, RemotePath = remotePath, Reason = SyncReason.NotOnSource });
			pending.Push(new Frame(relative, localOfOrphan, remotePath, false, true, frame.Depth + 1, Orphan: true));

			return;
		}

		Add(_fileDeletes, new SyncAction { Kind = SyncActionKind.DeleteRemoteFile, RelativePath = relative, LocalPath = localOfOrphan, RemotePath = remotePath, Reason = SyncReason.NotOnSource, Size = item.Size ?? 0, RemoteVersion = item.Version });
	}

	/// <summary>The entries of a folder of this computer, or <see langword="null"/> when it cannot be read (and the problem is noted). A folder that was asked for by the person is not noted but thrown.</summary>
	private List<Item>? ReadLocal(Frame frame)
	{
		try
		{
			List<Item> items = [];

			foreach (FileSystemInfo info in new DirectoryInfo(frame.LocalPath).EnumerateFileSystemInfos())
			{
				if (info.LinkTarget is not null)
				{
					items.Add(new Item(info.Name, ItemKind.Other, null, null, false, null));
				}
				else if (info is DirectoryInfo)
				{
					items.Add(new Item(info.Name, ItemKind.Directory, null, null, true, null));
				}
				else
				{
					long length = ((FileInfo)info).Length;
					DateTimeOffset modified = new(info.LastWriteTimeUtc, TimeSpan.Zero);
					items.Add(new Item(info.Name, ItemKind.File, length, modified, true, new RemoteFileVersion(length, modified, IsExact: true)));
				}
			}

			return items;
		}
		catch (Exception ex) when (frame.Depth > 0 && ex is IOException or UnauthorizedAccessException)
		{
			AddProblem(SyncProblemKind.Unreadable, frame.Relative, ex);

			return null;
		}
	}

	/// <summary>The entries of a folder of the server, or <see langword="null"/> when it cannot be read (and the problem is noted). A folder that was asked for by the person is not noted but thrown.</summary>
	private async Task<List<Item>?> ReadRemoteAsync(Frame frame)
	{
		try
		{
			List<Item> items = [];

			await foreach (RemoteEntry entry in _session.ListAsync(frame.RemotePath, _cancellationToken).ConfigureAwait(false))
			{
				ItemKind kind = entry.Kind switch
				{
					RemoteEntryKind.File => ItemKind.File,
					RemoteEntryKind.Directory => ItemKind.Directory,
					_ => ItemKind.Other,
				};

				items.Add(new Item(entry.Name, kind, kind is ItemKind.File ? entry.Size : null, entry.Modified, entry.Modified is not null && entry.IsModifiedExact, RemoteFileVersion.Of(entry)));
			}

			return items;
		}
		catch (RemoteFileException ex) when (frame.Depth > 0 && RemoteFolderTransfer.IsFailureOfOneEntry(ex))
		{
			AddProblem(SyncProblemKind.Unreadable, frame.Relative, ex);

			return null;
		}
	}

	/// <summary>
	/// An orphan folder that holds something that stays (a left-out entry, a folder that was not read) must not be deleted, and neither must the folders around it: they are noted, and their deletion
	/// is dropped from the plan at the end.
	/// </summary>
	private void Block(Frame frame)
	{
		if (!frame.Orphan)
			return;

		string current = frame.Relative;

		while (true)
		{
			if (!_blocked.Add(current) || current.Length is 0)
				return;

			int slash = current.LastIndexOf('/');
			current = slash < 0 ? string.Empty : current[..slash];
		}
	}

	private void Add(List<SyncAction> list, SyncAction action)
	{
		if (_actionCount >= _options.MaxActions)
			throw new RemoteFileException(RemoteFailureReason.FolderTooLarge, $"The comparison found more than {_options.MaxActions} things to do.");

		_actionCount++;
		list.Add(action);
	}

	private void AddProblem(SyncProblemKind kind, string relative, Exception? error = null)
	{
		_problemsTotal++;

		if (_problems.Count < SyncOptions.MaxProblemsKept)
			_problems.Add(new SyncProblem(kind, relative, error));
	}

	private void Report(string? currentFolder, bool force = false)
	{
		if (_progress is null)
			return;

		long now = Stopwatch.GetTimestamp();

		if (!force && _lastReport is { } last && Stopwatch.GetElapsedTime(last, now) < _options.ProgressInterval)
			return;

		_lastReport = now;
		_progress.Report(new SyncScanProgress(_folders, _entries, _actionCount, currentFolder));
	}

	private SyncPlan Build()
	{
		// The folders to delete go last and the deepest first, so that each is empty when its turn comes; those that hold something that stays are not deleted at all.
		List<SyncAction> actions = [.. _steps, .. _fileDeletes];
		actions.AddRange(_folderDeletes.Where(folder => !_blocked.Contains(folder.RelativePath)).OrderByDescending(static folder => DepthOf(folder.RelativePath)));

		return new SyncPlan(_localRoot, _remoteRoot, _options, actions, _problemsTotal, [.. _problems], _upToDate, _excluded, _leftOut, _timesNotCompared, _sourceEmpty && actions.Exists(static action => action.IsDelete));
	}

	private enum ItemKind
	{
		File,
		Directory,

		/// <summary>A link or a special file.</summary>
		Other,
	}

	private readonly record struct Item(string Name, ItemKind Kind, long? Size, DateTimeOffset? Modified, bool TimeUsable, RemoteFileVersion? Version);

	/// <param name="Relative">The path from the synchronized folders.</param>
	/// <param name="LocalPath">The path on this computer, which is where the folder would be when it does not exist.</param>
	/// <param name="RemotePath">The path on the server, likewise.</param>
	/// <param name="LocalExists">Whether the folder exists on this computer.</param>
	/// <param name="RemoteExists">Whether the folder exists on the server.</param>
	/// <param name="Depth">0 for the folders that were given.</param>
	/// <param name="Orphan">The folder is on one side only and is to be deleted, with what is in it.</param>
	private readonly record struct Frame(string Relative, string LocalPath, string RemotePath, bool LocalExists, bool RemoteExists, int Depth, bool Orphan);
}
