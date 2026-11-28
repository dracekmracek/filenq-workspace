// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Workspace.Binding;
using FilenQ.Workspace.Storage;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Controller;

public sealed partial class WorkspaceController
{
	/// <summary>
	/// Shows the workspace that <paramref name="target"/> asks for (see <see cref="WorkspaceTabTarget"/>), out of what the file holds. What was shown before is written first and replaced; a window calls
	/// this once, when its tab is first shown. A workspace that has to be made (the file has none, or none that is on the host) is written at once when the file can be written.
	/// </summary>
	/// <param name="target">What the tab asks for.</param>
	/// <param name="hosts">The profiles that exist now.</param>
	/// <param name="cancellationToken">Stops the reading of the file; a write that has begun is finished.</param>
	/// <returns>A task that ends when the workspace is shown and, if it was made, written or refused. It does not fail for a file that cannot be read, is protected, or is full: the snapshot says so.</returns>
	public async ValueTask OpenAsync(WorkspaceTabTarget target, HostDirectory hosts, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(target);
		ArgumentNullException.ThrowIfNull(hosts);

		if (!await EnterAsync(cancellationToken).ConfigureAwait(false))
			return;

		try
		{
			await FlushAsync(cancellationToken).ConfigureAwait(false);

			(WorkspaceStoreSnapshot file, bool notRead) = await ReadFileAsync(cancellationToken).ConfigureAwait(false);

			await ShowChosenAsync(target, hosts, file, notRead, cancellationToken).ConfigureAwait(false);
		}
		finally
		{
			_ = _operations.Release();
		}
	}

	/// <summary>
	/// Reads the file again, for a file that could not be read or that a person repaired outside the program. The workspace that is shown stays, with every change that was made to it; when the file can be
	/// used now, that workspace is written, so that nothing that was done while it could not be is lost.
	/// </summary>
	/// <returns>True when the file was read and can be written; false when it could not be read, or is damaged or newer.</returns>
	public async ValueTask<bool> ReloadAsync(CancellationToken cancellationToken)
	{
		if (!await EnterAsync(cancellationToken).ConfigureAwait(false))
			return false;

		try
		{
			(WorkspaceStoreSnapshot file, bool notRead) = await ReadFileAsync(cancellationToken).ConfigureAwait(false);

			return await KeepShownAsync(file, notRead, cancellationToken).ConfigureAwait(false);
		}
		finally
		{
			_ = _operations.Release();
		}
	}

	/// <summary>
	/// Shows another workspace of the file. What is shown now is written first, and when that cannot be done the switch is refused, so that a change is never dropped without a word.
	/// </summary>
	/// <returns>False when the workspace is not in the file, the file cannot be read, or what is shown could not be written; the workspace that is shown stays.</returns>
	public async ValueTask<bool> SwitchToAsync(Guid workspace, CancellationToken cancellationToken)
	{
		if (!await EnterAsync(cancellationToken).ConfigureAwait(false))
			return false;

		try
		{
			lock (_gate)
			{
				if (_current?.Id == workspace)
					return true;
			}

			if (!await FlushedAsync(cancellationToken).ConfigureAwait(false))
				return false;

			(WorkspaceStoreSnapshot file, bool notRead) = await ReadFileAsync(cancellationToken).ConfigureAwait(false);
			WorkspaceControllerSnapshot? changed;
			bool switched = false;

			lock (_gate)
			{
				if (IsDisposed)
					return false;

				_file = file;
				_fileNotRead = notRead;
				_problem = ProblemOf(file, notRead);

				if (!notRead && file.Find(workspace) is { } found)
				{
					ShowLocked(found, dirty: false);
					switched = true;
				}

				changed = Publish();
			}

			Raise(changed);

			return switched;
		}
		finally
		{
			_ = _operations.Release();
		}
	}

	/// <summary>
	/// Makes a workspace from a built-in layout, writes it and shows it. It is on no host: the person chooses one. The name is cleaned, and made different from the names that exist.
	/// </summary>
	/// <param name="name">The name. Nothing usable in it means <c>defaultName</c> of the constructor.</param>
	/// <param name="layoutKey">One of <see cref="BuiltInLayouts.Keys"/>.</param>
	/// <returns>False when the key is not known, the file cannot be written (the snapshot says why), or what is shown could not be written first; nothing changed then.</returns>
	public async ValueTask<bool> CreateAsync(string name, string layoutKey, CancellationToken cancellationToken)
	{
		TileLayout? layout = BuiltInLayouts.Create(layoutKey);

		if (layout is null)
			return false;

		if (!await EnterAsync(cancellationToken).ConfigureAwait(false))
			return false;

		try
		{
			if (!await FlushedAsync(cancellationToken).ConfigureAwait(false))
				return false;

			WorkspaceDocument document;

			lock (_gate)
			{
				if (IsDisposed || !CanSaveLocked())
					return false;

				document = new WorkspaceDocument(
					Guid.NewGuid(),
					WorkspaceNames.MakeUnique(WorkspaceNames.Clean(name, _defaultName), _file.Workspaces.Select(static workspace => workspace.Name)),
					layout);
			}

			WorkspaceStoreSnapshot after;

			try
			{
				after = await _store.SaveAsync(document, cancellationToken).ConfigureAwait(false);
			}
			catch (Exception ex) when (IsStoreFailure(ex))
			{
				RecordFailure(ex);

				return false;
			}

			WorkspaceControllerSnapshot? changed;

			lock (_gate)
			{
				if (IsDisposed)
					return false;

				_file = after;
				_problem = WorkspaceSaveProblem.None;
				ShowLocked(document, dirty: false);
				changed = Publish();
			}

			Raise(changed);

			return true;
		}
		finally
		{
			_ = _operations.Release();
		}
	}

	/// <summary>
	/// Gives the workspace that is shown another name: cleaned, and made different from the names of the others. It is written in the background like any other change.
	/// </summary>
	/// <returns>False when no workspace is shown, or nothing usable is left of <paramref name="name"/>. True when the workspace has the name afterwards, also when it had it before and nothing changed.</returns>
	public bool Rename(string name)
	{
		if (!WorkspaceNames.TryClean(name, out string cleaned))
			return false;

		WorkspaceControllerSnapshot? changed;

		lock (_gate)
		{
			if (IsDisposed || _current is null)
				return false;

			WorkspaceDocument current = _current;
			string unique = WorkspaceNames.MakeUnique(cleaned, BuildList().Where(listed => listed.Id != current.Id).Select(static listed => listed.Name));

			if (string.Equals(unique, current.Name, StringComparison.Ordinal))
				return true;

			_current = current with { Name = unique };
			_dirty = true;
			changed = Publish();
			_ = StartSave();
		}

		Raise(changed);

		return true;
	}

	/// <summary>
	/// Removes a workspace from the file. When it is the one that is shown, the first one that is left is shown instead, or a new one when there is none. Nothing is asked here: the window asks the person.
	/// </summary>
	/// <returns>True when the workspace is not in the file afterwards; false when the file cannot be written (the snapshot says why).</returns>
	public async ValueTask<bool> DeleteAsync(Guid workspace, CancellationToken cancellationToken)
	{
		if (!await EnterAsync(cancellationToken).ConfigureAwait(false))
			return false;

		bool retired = false;
		bool wasDirty = false;

		try
		{
			Task? running = null;

			lock (_gate)
			{
				if (IsDisposed || !CanSaveLocked())
					return false;

				// What is removed is not written any more, not what is going on and not what a change that comes meanwhile would start: a write after the removal would bring it back.
				if (_current?.Id == workspace)
				{
					retired = true;
					wasDirty = _dirty;
					_retired = workspace;
					_dirty = false;
					running = _saving;
				}
			}

			if (running is not null)
				await running.WaitAsync(cancellationToken).ConfigureAwait(false);

			WorkspaceStoreSnapshot after;

			try
			{
				after = await _store.RemoveAsync(workspace, cancellationToken).ConfigureAwait(false);
			}
			catch (Exception ex) when (IsStoreFailure(ex))
			{
				Unretire(workspace, wasDirty);
				RecordFailure(ex);

				return false;
			}

			WorkspaceControllerSnapshot? changed;
			Task? saving = null;

			lock (_gate)
			{
				if (IsDisposed)
					return false;

				_file = after;
				_problem = WorkspaceSaveProblem.None;

				if (_current?.Id == workspace)
				{
					WorkspaceChoice next = WorkspaceChooser.Choose(WorkspaceTabTarget.Default, after.Workspaces, _hosts, _defaultName);

					_retired = Guid.Empty;
					ShowLocked(next.Document, dirty: next.IsNew);
					saving = next.IsNew ? StartSave() : null;
				}

				changed = Publish();
			}

			Raise(changed);

			if (saving is not null)
				await saving.WaitAsync(cancellationToken).ConfigureAwait(false);

			return true;
		}
		finally
		{
			if (retired)
				Unretire(workspace, wasDirty);

			_ = _operations.Release();
		}
	}

	/// <summary>Lets the workspace that was being removed be written again, when it is still the one that is shown because the removal did not happen.</summary>
	private void Unretire(Guid workspace, bool wasDirty)
	{
		lock (_gate)
		{
			if (_retired != workspace)
				return;

			_retired = Guid.Empty;

			if (_current?.Id == workspace)
				_dirty |= wasDirty;
		}
	}

	/// <summary>
	/// Moves a file that is damaged or was written by a newer build aside, which is the person's decision and never the program's, and writes the workspace that is shown into a new file.
	/// </summary>
	/// <returns>False when the file is not damaged or newer, or could not be moved; the snapshot says what the file is.</returns>
	public async ValueTask<bool> StartFreshAsync(CancellationToken cancellationToken)
	{
		if (!await EnterAsync(cancellationToken).ConfigureAwait(false))
			return false;

		try
		{
			WorkspaceStoreSnapshot fresh;

			try
			{
				fresh = await _store.StartFreshAsync(cancellationToken).ConfigureAwait(false);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				RecordFailure(ex);

				return false;
			}
			catch (InvalidOperationException)
			{
				// The file can be read: nothing was moved.
				return false;
			}

			return await KeepShownAsync(fresh, notRead: false, cancellationToken).ConfigureAwait(false);
		}
		finally
		{
			_ = _operations.Release();
		}
	}

	/// <summary>
	/// Brings back the version of the file before the last write, which is the person's decision. The file that is replaced is moved aside, not deleted. The workspace that the tab asked for is shown again
	/// out of the restored file; what was shown from memory is dropped.
	/// </summary>
	/// <returns>False when there is no backup or it cannot be used; the snapshot says what the file is.</returns>
	public async ValueTask<bool> RestoreBackupAsync(CancellationToken cancellationToken)
	{
		if (!await EnterAsync(cancellationToken).ConfigureAwait(false))
			return false;

		try
		{
			WorkspaceStoreSnapshot restored;

			try
			{
				restored = await _store.RestoreBackupAsync(cancellationToken).ConfigureAwait(false);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				RecordFailure(ex);

				return false;
			}
			catch (InvalidOperationException)
			{
				// There is no backup, or the backup cannot be used: the file is as it was.
				return false;
			}

			WorkspaceTabTarget target;
			HostDirectory hosts;

			lock (_gate)
			{
				target = _target;
				hosts = _hosts;
			}

			await ShowChosenAsync(target, hosts, restored, notRead: false, cancellationToken).ConfigureAwait(false);

			return true;
		}
		finally
		{
			_ = _operations.Release();
		}
	}

	/// <summary>Takes the one place that reads the file and replaces the workspace, and says false when the controller was closed.</summary>
	private async ValueTask<bool> EnterAsync(CancellationToken cancellationToken)
	{
		await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);

		if (!IsDisposed)
			return true;

		_ = _operations.Release();

		return false;
	}

	/// <summary>Writes what is not written; false when something is still not written afterwards, so that a caller that would drop it can refuse.</summary>
	private async ValueTask<bool> FlushedAsync(CancellationToken cancellationToken)
	{
		await FlushAsync(cancellationToken).ConfigureAwait(false);

		lock (_gate)
			return !_dirty && !_writing;
	}

	private async ValueTask<(WorkspaceStoreSnapshot File, bool NotRead)> ReadFileAsync(CancellationToken cancellationToken)
	{
		try
		{
			return (await _store.LoadAsync(cancellationToken).ConfigureAwait(false), false);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			WorkspaceControllerLog.FileNotRead(_logger, ex.GetType());

			return (NothingRead, true);
		}
	}

	private static WorkspaceSaveProblem ProblemOf(WorkspaceStoreSnapshot file, bool notRead)
	{
		if (notRead)
			return WorkspaceSaveProblem.FileNotRead;

		return file.CanWrite ? WorkspaceSaveProblem.None : WorkspaceSaveProblem.FileProtected;
	}

	/// <summary>Shows the workspace that <paramref name="target"/> asks for out of <paramref name="file"/>, and writes it at once when it had to be made.</summary>
	private async ValueTask ShowChosenAsync(WorkspaceTabTarget target, HostDirectory hosts, WorkspaceStoreSnapshot file, bool notRead, CancellationToken cancellationToken)
	{
		bool usable = !notRead && file.CanWrite;
		WorkspaceChoice choice = WorkspaceChooser.Choose(target, usable ? file.Workspaces : null, hosts, _defaultName);
		WorkspaceControllerSnapshot? changed;
		Task? saving = null;

		lock (_gate)
		{
			if (IsDisposed)
				return;

			_target = target;
			_hosts = hosts;
			_file = file;
			_fileNotRead = notRead;
			_problem = ProblemOf(file, notRead);
			ShowLocked(choice.Document, dirty: choice.IsNew);
			_notices = choice.Notices;
			_unknownLayoutKey = choice.UnknownLayoutKey;
			changed = Publish();
			saving = choice.IsNew ? StartSave() : null;
		}

		WorkspaceControllerLog.Opened(_logger, file.Workspaces.Length, file.Status, choice.IsNew, choice.Notices);
		Raise(changed);

		if (saving is not null)
			await saving.WaitAsync(cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Takes the state of the file that was read (or made by moving the old one aside) and keeps showing the workspace that is shown, writing it when it has changes that the file does not have.
	/// A controller that shows nothing yet opens what its last target asked for.
	/// </summary>
	private async ValueTask<bool> KeepShownAsync(WorkspaceStoreSnapshot file, bool notRead, CancellationToken cancellationToken)
	{
		WorkspaceTabTarget target;
		HostDirectory hosts;
		bool shown;
		WorkspaceControllerSnapshot? changed = null;
		Task? saving = null;

		lock (_gate)
		{
			if (IsDisposed)
				return false;

			target = _target;
			hosts = _hosts;
			shown = _current is not null;

			if (shown)
			{
				_file = file;
				_fileNotRead = notRead;
				_problem = ProblemOf(file, notRead);
				changed = Publish();
				saving = _dirty ? StartSave() : null;
			}
		}

		if (!shown)
		{
			await ShowChosenAsync(target, hosts, file, notRead, cancellationToken).ConfigureAwait(false);
		}
		else
		{
			Raise(changed);

			if (saving is not null)
				await saving.WaitAsync(cancellationToken).ConfigureAwait(false);
		}

		return !notRead && file.CanWrite;
	}
}
