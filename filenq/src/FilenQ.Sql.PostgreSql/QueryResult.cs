// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Sql.PostgreSql;

/// <summary>
/// A result column: its name and the SQL type name the driver reports for it, for example <c>integer</c>, <c>text</c>,
/// <c>timestamp with time zone</c> or a schema-qualified name such as <c>public.mood</c> for a user-defined type.
/// </summary>
/// <remarks>
/// A type created after the connection was opened is not in the driver's catalog yet, so its name is
/// <see cref="UnknownDataTypeName"/> in the first result that contains it. The values are still shown correctly. The session
/// reloads the catalog afterwards, so later results carry the real name.
/// </remarks>
public sealed record QueryColumn(string Name, string DataTypeName)
{
	/// <summary>The <see cref="DataTypeName"/> of a column whose type the driver does not know yet.</summary>
	public const string UnknownDataTypeName = "(unknown type)";
}

/// <summary>
/// One cell. <see cref="Text"/> is the value exactly as the server prints it (what <c>psql</c> shows: <c>t</c> and <c>f</c>
/// for booleans, <c>\x</c> followed by hexadecimal digits for <c>bytea</c>, <c>{1,NULL}</c> for arrays), or
/// <see langword="null"/> for SQL NULL. <see cref="IsTruncated"/> means the value was longer than the limit.
/// </summary>
public readonly record struct QueryCell(string? Text, bool IsTruncated)
{
	public bool IsNull => Text is null;
}

/// <summary>
/// One result set of a request, bounded by <see cref="QueryLimits"/>. Only statements that return columns (<c>SELECT</c>,
/// <c>... RETURNING</c>, <c>SHOW</c>, <c>VALUES</c>) produce a result set; the driver does not expose the others.
/// </summary>
public sealed class QueryResultSet
{
	// Not "required": the type information that the XAML compiler generates for the app creates an instance of every public type that has a
	// parameterless constructor and cannot set required members (CS9035). A set without columns and rows is a valid, empty one.
	public IReadOnlyList<QueryColumn> Columns { get; init; } = [];

	public IReadOnlyList<IReadOnlyList<QueryCell>> Rows { get; init; } = [];

	/// <summary>True when the server had more rows than the limits allowed. The rest was canceled, not downloaded.</summary>
	public bool RowsTruncated { get; init; }

	/// <summary>True when at least one cell was cut at <see cref="QueryLimits.MaxCellLength"/>.</summary>
	public bool HasTruncatedCells { get; init; }
}

/// <summary>Everything a request returned, within the limits.</summary>
/// <param name="ResultSets">One entry per statement that returned columns, in statement order.</param>
/// <param name="ResultSetsTruncated">More result sets existed than <see cref="QueryLimits.MaxResultSets"/> allowed. The rest was canceled.</param>
/// <param name="Elapsed">Wall-clock time of the whole call, including connecting.</param>
public sealed record QueryExecutionResult(IReadOnlyList<QueryResultSet> ResultSets, bool ResultSetsTruncated, TimeSpan Elapsed)
{
	/// <summary>
	/// Rows changed by the request's <c>INSERT</c>, <c>UPDATE</c>, <c>DELETE</c>, <c>MERGE</c>, <c>COPY</c> and <c>MOVE</c> statements,
	/// summed, as the server reported them. <see langword="null"/> when the request contained no such statement, and also when
	/// the request was canceled after a limit (<see cref="CanceledAfterLimit"/>), because the counts of an unfinished request would mislead.
	/// </summary>
	public long? RowsAffected { get; init; }

	/// <summary>
	/// True when a limit was reached and the rest of the request was canceled on the server instead of being downloaded.
	/// </summary>
	/// <remarks>
	/// All statements of one request run in one implicit transaction. If the server was still executing when the cancel arrived,
	/// the cancel aborts that transaction and every change the request made is discarded. If the server had already finished,
	/// the changes are kept. Which one happens depends on timing, so a caller that allows writes must not rely on either
	/// outcome and should show this flag next to the result.
	/// </remarks>
	public bool CanceledAfterLimit => ResultSetsTruncated || ResultSets.Any(static set => set.RowsTruncated);
}

/// <summary>
/// What a successful connection revealed about the server. TLS is mandatory for every session, so a connection that
/// exists is encrypted and verified. <see cref="TlsProtocol"/> and <see cref="TlsCipher"/> are what the server itself
/// reports for this very session (<c>pg_stat_ssl</c>), or <see langword="null"/> when it does not report them.
/// </summary>
public sealed record PostgreSqlServerInfo(string ServerVersion, string? TlsProtocol, string? TlsCipher);
