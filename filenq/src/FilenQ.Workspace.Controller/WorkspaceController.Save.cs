// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Workspace.Storage;

namespace FilenQ.Workspace.Controller;

public sealed partial class WorkspaceController
{
	/// <summary>
	/// Writes what is not written yet and waits until it is. It does not throw for a write that fails: the snapshot says why (<see cref="WorkspaceControllerSnapshot.SaveProblem"/>), and the change stays
	/// to be written by the next change or the next flush. A window flushes when a drag of a divider ends and when its tab closes.
	/// </summary>
	public async ValueTask FlushAsync(CancellationToken cancellationToken)
	{
		Task? saving;

		lock (_gate)
			saving = IsDisposed ? null : _saving ?? (_dirty ? StartSave() : null);

		if (saving is not null)
			await saving.WaitAsync(cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Makes sure that a write is going on when there is something to write and it can be written, with the lock held. The one that is going on writes what is added meanwhile, so a drag of a divider that
	/// changes the layout sixty times a second is at most one write and one more.
	/// </summary>
	private Task StartSave()
	{
		if (_saving is { } running)
			return running;

		if (IsDisposed || !_dirty || _current is null || _current.Id == _retired || !CanSaveLocked())
			return Task.CompletedTask;

		_saving = Task.Run(SaveLoopAsync);

		return _saving;
	}

	/// <summary>
	/// Writes the workspace that is shown for as long as it has changes that are not written. The first failure ends the loop and leaves the change marked, so that a failing disk is not written to
	/// in a loop; the next change or flush starts it again.
	/// </summary>
	private async Task SaveLoopAsync()
	{
		while (true)
		{
			WorkspaceDocument document;

			lock (_gate)
			{
				if (!_dirty || _current is null || _current.Id == _retired || !CanSaveLocked())
				{
					_saving = null;

					return;
				}

				document = _current;
				_dirty = false;
				_writing = true;
			}

			WorkspaceStoreSnapshot? written = null;
			Exception? failure = null;

			try
			{
				written = await _store.SaveAsync(document, CancellationToken.None).ConfigureAwait(false);
			}
#pragma warning disable CA1031 // A write in the background has nobody to throw to: every failure is recorded as a problem that the snapshot shows, and the type of an unexpected one is logged.
			catch (Exception ex)
			{
				failure = ex;
			}
#pragma warning restore CA1031

			WorkspaceControllerSnapshot? changed;
			WorkspaceSaveProblem problem = WorkspaceSaveProblem.None;

			lock (_gate)
			{
				_writing = false;

				if (failure is null)
				{
					_file = written!;
					_problem = WorkspaceSaveProblem.None;
				}
				else
				{
					(WorkspaceSaveProblem Problem, WorkspaceStoreStatus? Status, string? Detail) failed = Classify(failure);

					problem = failed.Problem;

					// A workspace that was left while its write was going on is not shown any more, and the one that is shown has nothing to write because of it.
					if (_current?.Id == document.Id)
						_dirty = true;

					ApplyFailureLocked(failed.Problem, failed.Status, failed.Detail);
					_saving = null;
				}

				changed = Publish();
			}

			if (failure is null)
			{
				WorkspaceControllerLog.Written(_logger, written!.Revision);
			}
			else
			{
				if (!IsStoreFailure(failure))
					WorkspaceControllerLog.Unexpected(_logger, failure.GetType());

				WorkspaceControllerLog.NotWritten(_logger, problem);
			}

			Raise(changed);

			if (failure is not null)
				return;
		}
	}

	/// <summary>Whether <paramref name="exception"/> is what the store reports when it cannot do what it was asked: a file that is protected, busy or full, or a disk that refuses.</summary>
	private static bool IsStoreFailure(Exception exception)
		=> exception is WorkspaceStoreUnavailableException or WorkspaceStoreBusyException or WorkspaceLimitException or IOException or UnauthorizedAccessException;

	/// <summary>What a failure is to the person: the problem, and for a file that turned out to be protected, what it is.</summary>
	private static (WorkspaceSaveProblem Problem, WorkspaceStoreStatus? Status, string? Detail) Classify(Exception exception)
		=> exception switch
		{
			WorkspaceStoreUnavailableException unavailable => (WorkspaceSaveProblem.FileProtected, unavailable.Status, unavailable.Problem),
			WorkspaceStoreBusyException => (WorkspaceSaveProblem.Busy, null, null),
			WorkspaceLimitException => (WorkspaceSaveProblem.Limit, null, null),
			_ => (WorkspaceSaveProblem.Failed, null, null),
		};

	/// <summary>Records the failure of an operation of the store that was not a write of the workspace that is shown.</summary>
	private void RecordFailure(Exception exception)
	{
		(WorkspaceSaveProblem problem, WorkspaceStoreStatus? status, string? detail) = Classify(exception);
		WorkspaceControllerSnapshot? changed;

		lock (_gate)
		{
			if (IsDisposed)
				return;

			ApplyFailureLocked(problem, status, detail);
			changed = Publish();
		}

		WorkspaceControllerLog.NotWritten(_logger, problem);
		Raise(changed);
	}

	/// <summary>
	/// Takes a failure into the state, with the lock held. A file that turned out to be protected (another window left it damaged, a newer build wrote it) is protected from now on: the list of its
	/// workspaces is no longer known.
	/// </summary>
	private void ApplyFailureLocked(WorkspaceSaveProblem problem, WorkspaceStoreStatus? status, string? detail)
	{
		_problem = problem;

		if (status is { } protectedStatus)
			_file = new WorkspaceStoreSnapshot([], _file.Revision, protectedStatus, detail, _file.BackupAvailable);
	}
}
