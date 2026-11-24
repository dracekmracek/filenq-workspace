// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases.Export;

/// <summary>What is exported.</summary>
public enum ExportSourceKind
{
	/// <summary>Every row of a table, a view, a materialized view, a partitioned table or a foreign table.</summary>
	Table,

	/// <summary>The result of one statement, which is run again for it.</summary>
	Statement,
}

/// <summary>What is being exported, for a pane to say: a table by its schema and name, a statement by nothing (its text is the person's own and can be long).</summary>
/// <param name="Kind">Whether it is a table or a statement.</param>
/// <param name="Schema">The schema of the table; null for a statement.</param>
/// <param name="Relation">The name of the table or view; null for a statement.</param>
public sealed record ExportSource(ExportSourceKind Kind, string? Schema = null, string? Relation = null);

/// <summary>How an export ended.</summary>
public enum ExportOutcome
{
	/// <summary>Every row was written, and the file is there.</summary>
	Completed,

	/// <summary>The rows of <see cref="ExportLimits.MaxRows"/> were written and more follow; the file is there and ends with the last row that was written.</summary>
	StoppedAtRowLimit,

	/// <summary>The size of <see cref="ExportLimits.MaxBytes"/> was reached and more rows follow; the file is there and ends with the row in which the limit was reached.</summary>
	StoppedAtByteLimit,

	/// <summary>The person stopped it. No file was kept, and a file that was to be replaced was not touched.</summary>
	Canceled,

	/// <summary>It was started and failed; <see cref="ExportResult.Failure"/> says why. No file was kept, and a file that was to be replaced was not touched.</summary>
	Failed,

	/// <summary>It was not started: there is no connection, or another export runs. <see cref="ExportResult.Failure"/> says which.</summary>
	Rejected,
}

/// <summary>Why an export did not give a file.</summary>
public enum ExportFailureKind
{
	/// <summary>There is no connection to read from.</summary>
	NotConnected,

	/// <summary>Another export of this window runs; there is one at a time.</summary>
	Busy,

	/// <summary>The connection ended while the export ran.</summary>
	ConnectionEnded,

	/// <summary>The path is not a possible full path to a file.</summary>
	InvalidPath,

	/// <summary>The folder of the file does not exist; an export does not make folders.</summary>
	FolderMissing,

	/// <summary>The path is a folder.</summary>
	TargetIsFolder,

	/// <summary>A file is there and the export was not asked to replace it.</summary>
	TargetExists,

	/// <summary>The account may not write there.</summary>
	AccessDenied,

	/// <summary>Another program has the file open, as a spreadsheet does.</summary>
	FileLocked,

	/// <summary>The disk is full, or the quota of the account is.</summary>
	DiskFull,

	/// <summary>The file could not be written for another reason of the file system.</summary>
	FileError,

	/// <summary>The table or view is not there (any more).</summary>
	TableMissing,

	/// <summary>The text is not exactly one statement.</summary>
	InvalidStatement,

	/// <summary>The result has no columns, so there is nothing to write.</summary>
	NoColumns,

	/// <summary>The database or the server failed or refused; the message is theirs.</summary>
	SourceFailed,

	/// <summary>Something that this layer did not expect; the log has what kind of failure it was.</summary>
	Unexpected,
}

/// <summary>What a person is told when an export did not give a file.</summary>
/// <param name="Kind">What kind of failure it is, for a pane to choose what to offer.</param>
/// <param name="Title">A short statement of what went wrong.</param>
/// <param name="Message">What happened and what can be done about it.</param>
public sealed record ExportFailure(ExportFailureKind Kind, string Title, string Message);

/// <summary>How an export ended and what it wrote.</summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="Rows">The rows written, not counting the header; for a failure or a cancellation, those written before it.</param>
/// <param name="Bytes">The bytes written; for a failure or a cancellation, those written before it, none of which is kept.</param>
/// <param name="GuardedCells">How many values were written with an apostrophe before them because a spreadsheet would take them for a formula; see <see cref="CsvFormat.GuardFormulas"/>.</param>
/// <param name="Elapsed">How long it took.</param>
/// <param name="Failure">Why there is no file; null when there is one.</param>
public sealed record ExportResult(ExportOutcome Outcome, long Rows, long Bytes, long GuardedCells, TimeSpan Elapsed, ExportFailure? Failure = null)
{
	/// <summary>Whether a file was kept: the export completed, or stopped at a limit with a file that is whole.</summary>
	public bool HasFile => Outcome is ExportOutcome.Completed or ExportOutcome.StoppedAtRowLimit or ExportOutcome.StoppedAtByteLimit;
}

/// <summary>What a request for an export asks for, besides what to export.</summary>
/// <param name="Path">The full path of the file to write; a path that is not a full one is refused.</param>
public sealed record ExportRequest(string Path)
{
	/// <summary>Whether a file that is there may be replaced. It is replaced only when the new one is whole, in one step; a failure leaves it as it was.</summary>
	public bool Overwrite { get; init; }

	/// <summary>How the file is written.</summary>
	public CsvFormat Format { get; init; } = new();

	/// <summary>How much may be written.</summary>
	public ExportLimits Limits { get; init; } = new();

	/// <summary>
	/// How long the server may stay silent, at the start of the statement or between two rows, before the export is given up as a timeout; it is a limit on each wait, not on the export. A
	/// statement that computes for long before its first row needs more than the default of <see cref="PostgreSqlStreamOptions.DefaultCommandTimeout"/>; null is the default.
	/// </summary>
	public TimeSpan? CommandTimeout { get; init; }

	/// <summary>The shortest value of <see cref="CommandTimeout"/>: one second.</summary>
	public static TimeSpan ShortestCommandTimeout { get; } = TimeSpan.FromSeconds(1);

	/// <summary>The longest value of <see cref="CommandTimeout"/>: one hour.</summary>
	public static TimeSpan LongestCommandTimeout { get; } = TimeSpan.FromHours(1);

	internal PostgreSqlStreamOptions? StreamOptions => CommandTimeout is { } timeout ? new PostgreSqlStreamOptions { CommandTimeout = timeout } : null;

	internal void Validate()
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(Path);
		ArgumentNullException.ThrowIfNull(Format);
		ArgumentNullException.ThrowIfNull(Limits);
		Limits.Validate();

		if (CommandTimeout is { } timeout && (timeout < ShortestCommandTimeout || timeout > LongestCommandTimeout))
			throw new ArgumentOutOfRangeException(nameof(CommandTimeout), timeout, "The command timeout must be between 1 second and 1 hour.");
	}
}

/// <summary>Where an exporter stands.</summary>
public enum ExportState
{
	/// <summary>Nothing runs, and no result is kept.</summary>
	Idle,

	/// <summary>An export runs.</summary>
	Running,

	/// <summary>An export has ended, and its result is kept until the next one starts or the pane dismisses it.</summary>
	Finished,

	/// <summary>The exporter is closed.</summary>
	Disposed,
}

/// <summary>What an exporter is doing, as a pane shows it. A value never changes; a change gives a new one with a higher <see cref="Revision"/>.</summary>
public sealed record ExportSnapshot
{
	/// <summary>Grows with every change.</summary>
	public long Revision { get; init; }

	/// <summary>Where the exporter stands.</summary>
	public ExportState State { get; init; }

	/// <summary>Whether there is a connection to read from, so that an export can be asked for.</summary>
	public bool Attached { get; init; }

	/// <summary>What is exported, or was, while <see cref="State"/> is <see cref="ExportState.Running"/> or <see cref="ExportState.Finished"/>.</summary>
	public ExportSource? Source { get; init; }

	/// <summary>The path of the file, while an export runs or after it ended.</summary>
	public string? Path { get; init; }

	/// <summary>The rows written so far, while an export runs.</summary>
	public long Rows { get; init; }

	/// <summary>The bytes written so far, while an export runs.</summary>
	public long Bytes { get; init; }

	/// <summary>How long the export has run, as of the last change; its total once it ended.</summary>
	public TimeSpan Elapsed { get; init; }

	/// <summary>How the last export ended, while <see cref="State"/> is <see cref="ExportState.Finished"/>.</summary>
	public ExportResult? Result { get; init; }
}

/// <summary>What changed in an exporter.</summary>
/// <param name="Snapshot">The state after the change.</param>
public sealed class ExportChangedEventArgs(ExportSnapshot snapshot) : EventArgs
{
	/// <summary>The state after the change.</summary>
	public ExportSnapshot Snapshot { get; } = snapshot;
}
