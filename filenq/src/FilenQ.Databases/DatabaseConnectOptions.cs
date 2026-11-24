// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Databases;

/// <summary>How a connection to a database is made. The defaults are the careful ones.</summary>
public sealed record DatabaseConnectOptions
{
	/// <summary>
	/// How many connections to the server the session may hold at once. A query needs one; a second lets the next query start while the end of the last one is cleaned up. A window that keeps
	/// a connection of its own holds one of these for as long as it is connected, an export holds another for as long as it runs, and the lists and pages of the objects of the database need
	/// the last: with fewer, an export that runs makes them wait.
	/// </summary>
	public const int DefaultMaxConnections = 3;

	/// <summary>
	/// Whether the session may change data. <see langword="false"/> (the default) makes the server's connections read-only, which is a convenience against a slip of the
	/// hand and not a security boundary: a user who wants a boundary gives the endpoint a login that cannot write.
	/// </summary>
	public bool AllowWrites { get; init; }

	/// <summary>How long a connection may take to be made, the forward through the SSH server not included (that has its own timeout).</summary>
	public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(15);

	public int MaxConnections { get; init; } = DefaultMaxConnections;

	/// <summary>
	/// Whether the session keeps one connection of its own, so that what one statement does to the server session (a transaction, a <c>SET</c>, a temporary table) is there for
	/// the next. A SQL window needs it; a caller that only asks one question and goes away does not. See <see cref="Sql.PostgreSql.PostgreSqlConnectionOptions.DedicatedConnection"/>.
	/// </summary>
	public bool DedicatedConnection { get; init; }

	/// <summary>A value that the driver would refuse is a mistake of the caller, found before anything is asked or connected.</summary>
	internal void Validate()
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(MaxConnections, 1);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxConnections, 64);

		if (ConnectTimeout < TimeSpan.FromSeconds(1) || ConnectTimeout > TimeSpan.FromMinutes(5))
			throw new ArgumentOutOfRangeException(nameof(ConnectTimeout), ConnectTimeout, "The connect timeout must be between 1 second and 5 minutes.");
	}
}
