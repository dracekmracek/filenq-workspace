// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers;
using Npgsql;

namespace FilenQ.Sql.PostgreSql;

/// <summary>
/// Reads cells without ever holding more than the limit. Every column arrives as the server's own text (the command
/// asks for text results), so every type, including arrays, enums, composites and values a .NET type cannot represent
/// (<c>numeric NaN</c>, dates before year 1, intervals with months), is streamed as text and only its first
/// <c>maxLength</c> characters are kept. One reader serves the cells of one result, one at a time.
/// </summary>
/// <remarks>
/// Memory is bounded; bandwidth is not. A value longer than the limit is skipped by the driver, which still has to read it
/// off the network, because the protocol cannot send a prefix of an arbitrary expression.
/// </remarks>
internal sealed class CellReader
{
	private readonly PostgreSqlValueText _text = new();

	public async ValueTask<QueryCell> ReadAsync(NpgsqlDataReader reader, int ordinal, int maxLength, CancellationToken cancellationToken)
	{
		if (await reader.IsDBNullAsync(ordinal, cancellationToken).ConfigureAwait(false))
			return new QueryCell(null, false);

		// One more than the limit, so that "exactly at the limit" is distinguishable from "longer than the limit".
		char[] buffer = ArrayPool<char>.Shared.Rent(maxLength + 1);
		try
		{
			_text.Start(reader.GetStream(ordinal));

			int read = await _text.ReadAsync(buffer.AsMemory(0, maxLength + 1), cancellationToken).ConfigureAwait(false);
			bool truncated = read > maxLength;
			return new QueryCell(new string(buffer, 0, truncated ? maxLength : read), truncated);
		}
		finally
		{
			_text.End();
			ArrayPool<char>.Shared.Return(buffer);
		}
	}
}
