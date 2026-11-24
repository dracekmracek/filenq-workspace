// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Sql.PostgreSql;

/// <summary>What bounds a stream of rows besides the caller: the time the server may stay silent. The number of rows and the size of a value are not bounded here, because the caller does not keep them.</summary>
public sealed record PostgreSqlStreamOptions
{
	/// <summary>The value of <see cref="CommandTimeout"/> when none is set.</summary>
	public static TimeSpan DefaultCommandTimeout { get; } = TimeSpan.FromMinutes(5);

	/// <summary>
	/// How long to wait for the server to answer, and between two parts of a long answer, before the statement is canceled and the call fails with <see cref="PostgreSqlFailureReason.Timeout"/>. It is a limit on
	/// each wait, not on the total duration: a statement that keeps sending rows never trips it. The default is long because the first row of an aggregate over a large table can take minutes.
	/// </summary>
	public TimeSpan CommandTimeout { get; init; } = DefaultCommandTimeout;

	internal void Validate()
	{
		// Zero would mean "wait forever" to the driver; an unbounded wait is not an option here.
		if (CommandTimeout < TimeSpan.FromSeconds(1) || CommandTimeout > TimeSpan.FromHours(1))
			throw new ArgumentOutOfRangeException(nameof(CommandTimeout), CommandTimeout, "The command timeout must be between 1 second and 1 hour.");
	}
}
