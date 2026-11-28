// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Profiles;
using FilenQ.Workspace.Binding;
using FilenQ.Workspace.Storage;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Controller;

/// <summary>The workspace that a tab opens, and what the window says about how it was found.</summary>
/// <param name="Document">The workspace.</param>
/// <param name="IsNew">Whether it was made now and is not in the file.</param>
/// <param name="Notices">What the tab asked for and did not get.</param>
/// <param name="UnknownLayoutKey">The layout that the host prefers when <see cref="WorkspaceNotices.UnknownLayout"/> is set.</param>
internal readonly record struct WorkspaceChoice(WorkspaceDocument Document, bool IsNew, WorkspaceNotices Notices, string? UnknownLayoutKey);

/// <summary>
/// Decides which workspace a tab opens. It reads nothing and writes nothing, so that every way that a tab can name a workspace, a host or nothing, with a file that has the workspace, has other
/// ones or is empty, and with a host that exists or does not, is a case that can be told apart in a test.
/// </summary>
internal static class WorkspaceChooser
{
	/// <summary>
	/// The workspace for <paramref name="target"/>: the one that it names; else, when it names a host that exists, the first workspace that is on that host, or a new one that is made for the host;
	/// else the first workspace in the file, or a new one when the file has none.
	/// </summary>
	/// <param name="target">What the tab asks for.</param>
	/// <param name="existing">The workspaces in the file, or null when the file cannot be used: then nothing can be found, nothing is said to be missing, and what is returned is new.</param>
	/// <param name="hosts">The profiles that exist.</param>
	/// <param name="defaultName">The name of a workspace that is not made for a host, in the language of the window.</param>
	public static WorkspaceChoice Choose(WorkspaceTabTarget target, ImmutableArray<WorkspaceDocument>? existing, HostDirectory hosts, string defaultName)
	{
		ArgumentNullException.ThrowIfNull(target);
		ArgumentNullException.ThrowIfNull(hosts);

		ImmutableArray<WorkspaceDocument> known = existing is { IsDefault: false } list ? list : [];
		WorkspaceNotices notices = WorkspaceNotices.None;
		WorkspaceDocument? found = null;
		HostProfile? host = null;

		if (target.Workspace != Guid.Empty)
		{
			found = Find(known, target.Workspace);

			if (found is null && existing is not null)
				notices |= WorkspaceNotices.WorkspaceNotFound;
		}

		if (found is null && target.Host != Guid.Empty)
		{
			if (hosts.TryGet(target.Host, out host))
				found = FindOn(known, host.Id);
			else
				notices |= WorkspaceNotices.HostNotFound;
		}

		// A tab that asked for a host that exists gets a workspace on it, made when there is none; one that asked for nothing, or for what is not there, gets the first.
		if (found is null && host is null && !known.IsEmpty)
			found = known[0];

		if (found is not null)
			return new WorkspaceChoice(found, false, notices, null);

		string? preferred = host?.PreferredLayout;
		TileLayout? layout = BuiltInLayouts.Create(preferred);
		string? unknownKey = null;

		if (layout is null)
		{
			if (!string.IsNullOrEmpty(preferred))
			{
				notices |= WorkspaceNotices.UnknownLayout;
				unknownKey = preferred;
			}

			layout = BuiltInLayouts.Create(WorkspaceController.DefaultLayoutKey)!;
		}

		string name = WorkspaceNames.MakeUnique(WorkspaceNames.Clean(host?.Name, defaultName), known.Select(static workspace => workspace.Name));

		return new WorkspaceChoice(new WorkspaceDocument(Guid.NewGuid(), name, layout, host?.Id ?? Guid.Empty), true, notices, unknownKey);
	}

	private static WorkspaceDocument? Find(ImmutableArray<WorkspaceDocument> workspaces, Guid id)
	{
		foreach (WorkspaceDocument workspace in workspaces)
		{
			if (workspace.Id == id)
				return workspace;
		}

		return null;
	}

	private static WorkspaceDocument? FindOn(ImmutableArray<WorkspaceDocument> workspaces, Guid host)
	{
		foreach (WorkspaceDocument workspace in workspaces)
		{
			if (workspace.LinkedHost == host)
				return workspace;
		}

		return null;
	}
}
