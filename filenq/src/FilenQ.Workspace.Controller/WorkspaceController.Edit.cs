// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Workspace.Binding;
using FilenQ.Workspace.Storage;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Controller;

public sealed partial class WorkspaceController
{
	/// <summary>
	/// Changes the layout of the workspace that is shown by one of the edits of <see cref="TileLayout"/> (split, close, drop, swap, resize, change of tool, focus, zoom). The answer names what the tiles work on
	/// now that they did not, so that the window ends the sessions that <see cref="TargetChange.EndsSession"/> says and tells the person about a production host.
	/// </summary>
	/// <param name="edit">The edit, as a function of the layout that is shown, for example <c>layout =&gt; layout.Split(tile, direction, content)</c>. It runs once, with the lock held: it must be quick and must not
	/// call the controller.</param>
	/// <param name="persist">Whether the change is written in the background now. A change that comes many times a second (the drag of a divider) is made with false and written by the last one, or by
	/// <see cref="FlushAsync"/>; a change that is not written yet is in <see cref="WorkspaceControllerSnapshot.HasUnsavedChanges"/>.</param>
	public WorkspaceEditResult Edit(Func<TileLayout, LayoutEdit> edit, bool persist = true)
	{
		ArgumentNullException.ThrowIfNull(edit);

		WorkspaceControllerSnapshot? changed;
		WorkspaceEditResult result;

		lock (_gate)
		{
			if (IsDisposed || _current is null)
				return WorkspaceEditResult.NotOpen;

			LayoutEdit made = edit(_current.Layout);

			if (!made.Succeeded)
				return WorkspaceEditResult.RefusedFor(made.Refusal);

			if (!made.Changed)
				return WorkspaceEditResult.Unchanged;

			WorkspaceDocument next = _current with { Layout = made.Layout };

			// The function belongs to the caller, and a layout that was not made by the edits of the library could be anything.
			if (next.FindProblem() is not null)
				return WorkspaceEditResult.RefusedFor(LayoutRefusal.InvalidContent);

			result = ApplyLocked(next, persist, out changed);
		}

		Raise(changed);

		return result;
	}

	/// <summary>Replaces the layout of the workspace that is shown by a built-in one, which puts the tiles back as they were made. Every tile that is not the same tool on the same target ends its session.</summary>
	/// <param name="layoutKey">One of <see cref="BuiltInLayouts.Keys"/>.</param>
	/// <param name="persist">As for <see cref="Edit"/>.</param>
	public WorkspaceEditResult ReplaceLayout(string layoutKey, bool persist = true)
	{
		TileLayout? layout = BuiltInLayouts.Create(layoutKey);

		if (layout is null)
			return WorkspaceEditResult.UnknownLayout;

		WorkspaceControllerSnapshot? changed;
		WorkspaceEditResult result;

		lock (_gate)
		{
			if (IsDisposed || _current is null)
				return WorkspaceEditResult.NotOpen;

			result = ApplyLocked(_current with { Layout = layout }, persist, out changed);
		}

		Raise(changed);

		return result;
	}

	/// <summary>
	/// What would become of the tiles if the workspace were put on <paramref name="host"/>, without changing anything: the window shows a person which sessions would end and which production host would be
	/// used, and only then calls <see cref="SetLinkedHost"/>. Empty when no workspace is shown.
	/// </summary>
	/// <param name="host">The identity of a profile, or <see cref="Guid.Empty"/> for this computer.</param>
	public ImmutableArray<TargetChange> PreviewLinkedHost(Guid host)
	{
		lock (_gate)
		{
			if (IsDisposed || _current is null)
				return [];

			return TileRetarget.OnLinkedHostChange(_current.Layout, _current.LinkedHost, host, _hosts);
		}
	}

	/// <summary>
	/// Puts the workspace on a host, or on this computer: the tiles that follow the host of the workspace work on it from now on. Nothing is connected; the answer names the sessions that must end and the
	/// production hosts that tiles now work on.
	/// </summary>
	/// <param name="host">The identity of a profile that exists, or <see cref="Guid.Empty"/> for this computer.</param>
	/// <param name="persist">As for <see cref="Edit"/>.</param>
	public WorkspaceEditResult SetLinkedHost(Guid host, bool persist = true)
	{
		WorkspaceControllerSnapshot? changed;
		WorkspaceEditResult result;

		lock (_gate)
		{
			if (IsDisposed || _current is null)
				return WorkspaceEditResult.NotOpen;

			if (host == _current.LinkedHost)
				return WorkspaceEditResult.Unchanged;

			if (host != Guid.Empty && !_hosts.TryGet(host, out _))
				return WorkspaceEditResult.UnknownHost;

			result = ApplyLocked(_current with { LinkedHost = host }, persist, out changed);
		}

		Raise(changed);

		return result;
	}

	/// <summary>
	/// Takes the profiles that exist now, after a host was added, edited or removed, and works out again what every tile works on. The answer names the tiles whose target changed: a session of a tile
	/// whose host was removed or lost the endpoint that the tile used must end (<see cref="TargetChange.EndsSession"/>), and a host that became a production host is said once
	/// (<see cref="TargetChange.EntersProduction"/>). Empty when nothing a tile works on changed, which is the case for a host that was only renamed.
	/// </summary>
	public ImmutableArray<TargetChange> UpdateHosts(HostDirectory hosts)
	{
		ArgumentNullException.ThrowIfNull(hosts);

		WorkspaceControllerSnapshot? changed;
		ImmutableArray<TargetChange> changes;

		lock (_gate)
		{
			if (IsDisposed)
				return [];

			_hosts = hosts;

			if (_current is null)
				return [];

			ImmutableArray<TileTarget> targets = TileTargets.Resolve(_current.Layout, _current.LinkedHost, hosts);

			if (targets.SequenceEqual(_targets))
				return [];

			changes = TileRetarget.Compare(_targets, targets);
			_targets = targets;
			changed = Publish();
		}

		WorkspaceControllerLog.Retargeted(_logger, changes.Length);
		Raise(changed);

		return changes;
	}

	/// <summary>Makes <paramref name="next"/> the workspace that is shown, with the lock held, and says what the tiles work on now that they did not.</summary>
	private WorkspaceEditResult ApplyLocked(WorkspaceDocument next, bool persist, out WorkspaceControllerSnapshot changed)
	{
		ImmutableArray<TileTarget> targets = TileTargets.Resolve(next.Layout, next.LinkedHost, _hosts);
		ImmutableArray<TargetChange> changes = TileRetarget.Compare(_targets, targets);

		_current = next;
		_targets = targets;
		_dirty = true;
		changed = Publish();

		if (persist)
			_ = StartSave();

		return WorkspaceEditResult.ChangedBy(changes);
	}

	/// <summary>Makes <paramref name="document"/> the workspace that is shown, with the lock held. Nothing that a tab asked for and did not get is said about it any more.</summary>
	private void ShowLocked(WorkspaceDocument document, bool dirty)
	{
		_current = document;
		_dirty = dirty;
		_targets = TileTargets.Resolve(document.Layout, document.LinkedHost, _hosts);
		_notices = WorkspaceNotices.None;
		_unknownLayoutKey = null;
	}
}
