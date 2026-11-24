// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Npgsql;

namespace FilenQ.Sql.PostgreSql;

/// <summary>The cursor over the reader of a stream. The session closes it when the caller's delegate is over, and what it counts is what the session logs.</summary>
internal sealed class PostgreSqlRowCursor(NpgsqlDataReader reader, IReadOnlyList<QueryColumn> columns) : IPostgreSqlRowCursor
{
	private readonly PostgreSqlValueText _text = new();
	private int _textOrdinal = -1;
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

		EndText();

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

	public ValueTask<int> ReadTextAsync(int ordinal, Memory<char> buffer, CancellationToken cancellationToken)
	{
		ThrowIfNotUsable(ordinal);

		return ReadTextCoreAsync(ordinal, buffer, cancellationToken);
	}

	/// <summary>Ends the cursor: from now on its members refuse.</summary>
	public void Close()
		=> _closed = true;

	private async ValueTask<int> ReadTextCoreAsync(int ordinal, Memory<char> buffer, CancellationToken cancellationToken)
	{
		if (_textOrdinal != ordinal)
		{
			EndText();

			// The driver is moved to the column without waiting on this thread for the network, so taking the stream of the column does not wait either.
			if (await reader.IsDBNullAsync(ordinal, cancellationToken).ConfigureAwait(false))
				throw new InvalidOperationException("The value is NULL and has no text.");

			_text.Start(reader.GetStream(ordinal));
			_textOrdinal = ordinal;
		}

		return await _text.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
	}

	private void EndText()
	{
		_text.End();
		_textOrdinal = -1;
	}

	private void ThrowIfNotUsable(int ordinal)
	{
		ObjectDisposedException.ThrowIf(_closed, this);
		ArgumentOutOfRangeException.ThrowIfNegative(ordinal);
		ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(ordinal, columns.Count);
	}
}
