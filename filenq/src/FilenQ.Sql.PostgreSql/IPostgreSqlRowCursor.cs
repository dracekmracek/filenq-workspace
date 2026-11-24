// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Sql.PostgreSql;

/// <summary>
/// The rows of one request as they arrive from the server, for a caller that writes them somewhere (<see cref="PostgreSqlSession.StreamTableAsync"/> and <see cref="PostgreSqlSession.StreamStatementAsync"/>).
/// Nothing is kept: a row is gone when the next one is read, and a value is read as the server's own text, in pieces of the size the caller chooses, so that a value of a gigabyte costs what a piece costs.
/// </summary>
/// <remarks>
/// <para>
/// Reading goes forward only. In one row the values are read in the order of their columns, each at most once and the text of one value to its end (or disposed) before the next value is asked for;
/// a column may be skipped. Going back, or asking for a row's value before <see cref="ReadRowAsync"/> found the row, is a programming error that the driver reports as <see cref="InvalidOperationException"/>.
/// </para>
/// <para>
/// A cursor is valid only while the call that handed it out runs. Afterwards every member except <see cref="Columns"/> throws <see cref="ObjectDisposedException"/>. A cursor is not safe for use from
/// several threads at once.
/// </para>
/// </remarks>
public interface IPostgreSqlRowCursor
{
	/// <summary>The columns of the result, in order. Empty for a request that returns no columns.</summary>
	IReadOnlyList<QueryColumn> Columns { get; }

	/// <summary>Moves to the next row. Rows that the driver already holds are returned without a look at the token, so the token is checked here.</summary>
	/// <returns><see langword="false"/> when there is no further row; the result has then been read to its end.</returns>
	/// <exception cref="OperationCanceledException">The token fired, or the session was disposed.</exception>
	/// <exception cref="ObjectDisposedException">The call that handed out the cursor is over.</exception>
	ValueTask<bool> ReadRowAsync(CancellationToken cancellationToken);

	/// <summary>Whether the value of the column in the current row is <c>NULL</c>, which is not the same as the empty string.</summary>
	/// <exception cref="ArgumentOutOfRangeException">There is no such column.</exception>
	ValueTask<bool> IsNullAsync(int ordinal, CancellationToken cancellationToken);

	/// <summary>
	/// The text of the value of the column in the current row, as the server writes it, to be read in pieces of any size. The caller disposes it before asking for the next value. It is not valid for a
	/// <c>NULL</c> value; <see cref="IsNullAsync"/> tells.
	/// </summary>
	/// <exception cref="ArgumentOutOfRangeException">There is no such column.</exception>
	TextReader OpenText(int ordinal);
}
