// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Npgsql;

namespace FilenQ.Sql.PostgreSql;

/// <summary>The cursor over the reader of a stream. The session closes it when the caller's delegate is over, and what it counts is what the session logs.</summary>
internal sealed class PostgreSqlRowCursor(NpgsqlDataReader reader, IReadOnlyList<QueryColumn> columns) : IPostgreSqlRowCursor
{
	private bool _closed;

	public IReadOnlyList<QueryColumn> Columns => columns;

	/// <summary>How many rows were read.</summary>
	public long RowsRead { get; private set; }

	/// <summary>The result was read to its end, so nothing of it is left on the wire.</summary>
	public bool Exhausted { get; private set; }

	public async ValueTask<bool> ReadRowAsync(CancellationToken cancellationToken)
	{
		ObjectDisposedException.ThrowIf(_closed, this);

		// Rows that the driver already holds are returned without a look at the token, so a canceled token would otherwise be noticed only when the buffer runs dry.
		cancellationToken.ThrowIfCancellationRequested();

		if (Exhausted)
			return false;

		if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
		{
			RowsRead++;
			return true;
		}

		Exhausted = true;
		return false;
	}

	public ValueTask<bool> IsNullAsync(int ordinal, CancellationToken cancellationToken)
	{
		ThrowIfNotUsable(ordinal);
		return new ValueTask<bool>(reader.IsDBNullAsync(ordinal, cancellationToken));
	}

	public TextReader OpenText(int ordinal)
	{
		ThrowIfNotUsable(ordinal);
		return reader.GetTextReader(ordinal);
	}

	/// <summary>Ends the cursor: from now on its members refuse.</summary>
	public void Close()
		=> _closed = true;

	private void ThrowIfNotUsable(int ordinal)
	{
		ObjectDisposedException.ThrowIf(_closed, this);
		ArgumentOutOfRangeException.ThrowIfNegative(ordinal);
		ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(ordinal, columns.Count);
	}
}
