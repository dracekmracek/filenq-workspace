// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Sql.PostgreSql;

/// <summary>
/// Hard bounds on what one query may bring into memory. A client that shows query results must never be able to be
/// exhausted by a careless <c>select</c>, so every dimension is limited and the defaults are deliberately modest.
/// </summary>
public sealed record QueryLimits
{
	public static QueryLimits Default { get; } = new();

	/// <summary>Most rows kept per result set. More rows exist when <see cref="QueryResultSet.RowsTruncated"/> is true.</summary>
	public int MaxRows { get; init; } = 1_000;

	/// <summary>Most characters kept per text cell, and most bytes kept per binary cell. Longer cells are cut and flagged.</summary>
	public int MaxCellLength { get; init; } = 4_096;

	/// <summary>Budget of cell characters across the whole result. The row limit also applies when this is spent first.</summary>
	public long MaxTotalCellCharacters { get; init; } = 4_000_000;

	/// <summary>Most result sets kept when one request contains several statements.</summary>
	public int MaxResultSets { get; init; } = 16;

	/// <summary>
	/// How long to wait for the server to answer, and between two parts of a long answer, before the statement is canceled
	/// and the call fails with <see cref="PostgreSqlFailureReason.Timeout"/>. It is a limit on each wait, not on the total duration:
	/// a statement that keeps sending rows never trips it, and is stopped by the row and size limits, by the caller's
	/// cancellation token, or by a <c>statement_timeout</c> set on the server.
	/// </summary>
	public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromSeconds(30);

	internal void Validate()
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(MaxRows, 1);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxRows, 1_000_000);
		ArgumentOutOfRangeException.ThrowIfLessThan(MaxCellLength, 1);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxCellLength, 1_000_000);
		ArgumentOutOfRangeException.ThrowIfLessThan(MaxTotalCellCharacters, 1L);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxTotalCellCharacters, 100_000_000L);
		ArgumentOutOfRangeException.ThrowIfLessThan(MaxResultSets, 1);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxResultSets, 100);

		// Zero would mean "wait forever" to the driver; an unbounded wait is not an option here.
		if (CommandTimeout < TimeSpan.FromSeconds(1) || CommandTimeout > TimeSpan.FromHours(1))
			throw new ArgumentOutOfRangeException(nameof(CommandTimeout), CommandTimeout, "The command timeout must be between 1 second and 1 hour.");
	}
}
