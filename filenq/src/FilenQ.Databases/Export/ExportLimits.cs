// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Databases.Export;

/// <summary>
/// How much one export may write. An export is a stream, so what is held in memory does not depend on these; they bound the file. The defaults are far above what a person exports on purpose and
/// finite, so that a statement that goes on for ever does not fill a disk. A limit that is reached ends the export with a complete file: it ends after the row in which it was reached, which is
/// written whole, so the size can exceed <see cref="MaxBytes"/> by one row.
/// </summary>
public sealed record ExportLimits
{
	/// <summary>The largest value of <see cref="MaxRows"/>.</summary>
	public const long LargestMaxRows = 10_000_000_000L;

	/// <summary>The largest value of <see cref="MaxBytes"/>: one tebibyte.</summary>
	public const long LargestMaxBytes = 1L << 40;

	/// <summary>The most rows written; when more follow, the export ends as <see cref="ExportOutcome.StoppedAtRowLimit"/>. The header is not a row.</summary>
	public long MaxRows { get; init; } = 100_000_000L;

	/// <summary>The most bytes written, header and line ends included; when more rows follow, the export ends as <see cref="ExportOutcome.StoppedAtByteLimit"/>.</summary>
	public long MaxBytes { get; init; } = 64L * 1024 * 1024 * 1024;

	internal void Validate()
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(MaxRows, 1L);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxRows, LargestMaxRows);
		ArgumentOutOfRangeException.ThrowIfLessThan(MaxBytes, 1L);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxBytes, LargestMaxBytes);
	}
}
