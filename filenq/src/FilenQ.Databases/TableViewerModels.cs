// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases;

/// <summary>Where a table viewer stands.</summary>
public enum TableViewerState
{
	/// <summary>No table is open. There is nothing to show.</summary>
	Closed,

	/// <summary>A table is open, and no connection is attached: none was made yet, or it was lost or closed. What was read is forgotten with the connection.</summary>
	NotConnected,

	/// <summary>The first page of the table is being read, or the page after a change of the table or of the page size that dropped what was shown.</summary>
	Loading,

	/// <summary>A page was read; <see cref="TableViewerSnapshot.Page"/> holds it. While another is being read (<see cref="TableViewerSnapshot.IsBusy"/>) the old one stays.</summary>
	Ready,

	/// <summary>The table is not there (any more): it was dropped or renamed since it was opened.</summary>
	Missing,

	/// <summary>The page could not be read; <see cref="TableViewerSnapshot.Failure"/> says why. <see cref="TableViewer.RefreshAsync"/> tries again.</summary>
	Failed,

	/// <summary>The viewer was disposed; nothing is raised any more.</summary>
	Disposed,
}

/// <summary>Everything a window needs to draw one table, as one immutable value.</summary>
/// <param name="Revision">Grows with every change. Changes are announced from whichever thread made them, so two announcements can arrive in the wrong order; the one with the higher revision is the newer.</param>
/// <param name="State">Where the viewer stands.</param>
/// <param name="Schema">The schema of the table that is open; empty when none is.</param>
/// <param name="Relation">The name of the table or view that is open; empty when none is.</param>
/// <param name="Offset">The number of rows before the page that is asked for: the page that is shown, or the one that is being read.</param>
/// <param name="PageSize">The number of rows a page holds at most.</param>
/// <param name="IsBusy">Whether a page is being read: a window shows that it works, and dims what is shown.</param>
/// <param name="Page">The page, only for <see cref="TableViewerState.Ready"/>. While another page is read it is the old one, and its own <see cref="PostgreSqlTablePage.Offset"/> says where it starts.</param>
/// <param name="Failure">What to tell the person; only for <see cref="TableViewerState.Failed"/>.</param>
public sealed record TableViewerSnapshot(
	long Revision,
	TableViewerState State,
	string Schema,
	string Relation,
	long Offset,
	int PageSize,
	bool IsBusy,
	PostgreSqlTablePage? Page,
	DatabaseFailureDescription? Failure)
{
	/// <summary>Whether there are rows before the page that is asked for, so that <see cref="TableViewer.PreviousAsync"/> and <see cref="TableViewer.FirstAsync"/> have somewhere to go.</summary>
	public bool CanGoBack => State is TableViewerState.Loading or TableViewerState.Ready or TableViewerState.Missing or TableViewerState.Failed && Offset > 0;

	/// <summary>Whether the server had rows after the page, and the page is settled: <see cref="TableViewer.NextAsync"/> goes on only then, because where the next page starts is known from this one.</summary>
	public bool CanGoForward => State is TableViewerState.Ready && !IsBusy && Page is { HasMore: true };
}

/// <summary>Carries the new state of a <see cref="TableViewer"/>.</summary>
public sealed class TableViewerChangedEventArgs(TableViewerSnapshot snapshot) : EventArgs
{
	/// <summary>The state after the change.</summary>
	public TableViewerSnapshot Snapshot { get; } = snapshot;
}
