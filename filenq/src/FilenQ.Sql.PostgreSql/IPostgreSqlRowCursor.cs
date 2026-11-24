// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Sql.PostgreSql;

/// <summary>
/// The rows of one request as they arrive from the server, for a caller that writes them somewhere (<see cref="PostgreSqlSession.StreamTableAsync"/> and <see cref="PostgreSqlSession.StreamStatementAsync"/>).
/// Nothing is kept: a row is gone when the next one is read, and a value is read as the server's own text, in pieces of the size the caller chooses, so that a value of a gigabyte costs what a piece costs.
/// </summary>
/// <remarks>
/// <para>
/// Reading goes forward only. In one row the values are read in the order of their columns, each at most once; a value is read before the next one is asked for (asking whether another column is null,
/// or for its text, leaves what was not read of the one before), and a column may be skipped. Going back, or asking for a row's value before <see cref="ReadRowAsync"/> found the row, is a programming error
/// that the driver reports as <see cref="InvalidOperationException"/>.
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

	/// <summary>Whether the value of the column in the current row is <c>NULL</c>, which is not the same as the empty string. Asking leaves the text of the value that was being read.</summary>
	/// <exception cref="ArgumentOutOfRangeException">There is no such column.</exception>
	ValueTask<bool> IsNullAsync(int ordinal, CancellationToken cancellationToken);

	/// <summary>
	/// Reads the next characters of the text of the value of the column in the current row, as the server writes it, into the buffer. The buffer is filled unless the value ends in it, so a count below the
	/// length of the buffer is the last piece of the value, and 0 says that there is nothing more (a value of no characters is 0 at the first call). Each call goes on where the one before ended for as long as it
	/// names the same column. A value is not read as text where it is <c>NULL</c>; <see cref="IsNullAsync"/> tells.
	/// </summary>
	/// <param name="ordinal">The column.</param>
	/// <param name="buffer">Where the characters go; it is not empty.</param>
	/// <param name="cancellationToken">Stops the reading.</param>
	/// <exception cref="ArgumentOutOfRangeException">There is no such column.</exception>
	/// <exception cref="ArgumentException">The buffer is empty.</exception>
	/// <exception cref="InvalidOperationException">The value is <c>NULL</c>, or the column was passed.</exception>
	/// <exception cref="System.Text.DecoderFallbackException">The bytes are not UTF-8; they are not changed into other characters. PostgreSQL does not send such bytes to a client of UTF-8 (it refuses with SQLSTATE 22021, as it does for a database of the encoding SQL_ASCII that holds them), so this is for a server that is less strict.</exception>
	ValueTask<int> ReadTextAsync(int ordinal, Memory<char> buffer, CancellationToken cancellationToken);
}
