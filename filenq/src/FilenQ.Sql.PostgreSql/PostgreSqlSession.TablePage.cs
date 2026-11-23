// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Data;
using System.Diagnostics;
using Npgsql;

namespace FilenQ.Sql.PostgreSql;

public sealed partial class PostgreSqlSession
{
	/// <summary>
	/// One page of the rows of a table, a partitioned table, a view, a materialized view or a foreign table: <paramref name="pageSize"/> rows after the first <paramref name="offset"/>, in the order
	/// of the primary key when the relation has one and as the server gives them otherwise (<see cref="PostgreSqlTablePage.Order"/> says which).
	/// </summary>
	/// <remarks>
	/// The page is read on a connection of the pool that is never the one of a person's transaction, in a transaction of its own that cannot write, whatever the session allows, and that gives up
	/// waiting for a lock after two seconds. With a dedicated session the page therefore does not see what the person has not committed and does not disturb the transaction; such a session needs
	/// <see cref="PostgreSqlConnectionOptions.MaxConnections"/> of at least 2. A cell is cut at <see cref="QueryLimits.MaxCellLength"/> and a page at the budget of characters of
	/// <see cref="QueryLimits.MaxTotalCellCharacters"/>, which is why the next page starts at <see cref="PostgreSqlTablePage.NextOffset"/>. The name of the relation, and of the columns of its key, reach the
	/// SQL text only through <see cref="PostgreSqlIdentifier"/>; the numbers are parameters.
	/// </remarks>
	/// <returns>The page, or <see langword="null"/> when the schema has no such table or view (any more); a sequence is not one.</returns>
	/// <exception cref="ArgumentException">A name is not a possible name.</exception>
	/// <exception cref="ArgumentOutOfRangeException">The offset is negative or beyond <see cref="PostgreSqlTablePageLimits.MaxOffset"/>, or the page size is not between 1 and <see cref="PostgreSqlTablePageLimits.MaxPageSize"/>.</exception>
	/// <exception cref="InvalidOperationException">The session is dedicated and allows only one connection.</exception>
	/// <exception cref="PostgreSqlException">
	/// The connection, TLS verification, authentication or the statement failed (a missing privilege is <see cref="PostgreSqlFailureReason.ServerError"/> with <c>42501</c>), or a timeout elapsed. When another
	/// session holds an exclusive lock on the relation, usually with a change of its structure that has not committed, the request gives up after two seconds with
	/// <see cref="PostgreSqlFailureReason.ServerError"/> and <see cref="PostgreSqlException.SqlState"/> <c>55P03</c>.
	/// </exception>
	/// <exception cref="OperationCanceledException">The caller canceled, or the session was disposed. The statement on the server is canceled.</exception>
	public Task<PostgreSqlTablePage?> ReadTablePageAsync(string schema, string relation, long offset, int pageSize, CancellationToken cancellationToken = default)
	{
		PostgreSqlIdentifier.ThrowIfNotAName(schema);
		PostgreSqlIdentifier.ThrowIfNotAName(relation);
		ArgumentOutOfRangeException.ThrowIfNegative(offset);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, PostgreSqlTablePageLimits.MaxOffset);
		ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, PostgreSqlTablePageLimits.MaxPageSize);

		return ReadCatalogAsync("table page", (connection, token) => ReadPageAsync(connection, schema, relation, offset, pageSize, token), cancellationToken);
	}

	private static async Task<PostgreSqlTablePage?> ReadPageAsync(NpgsqlConnection connection, string schema, string relation, long offset, int pageSize, CancellationToken cancellationToken)
	{
		Stopwatch stopwatch = Stopwatch.StartNew();
		PostgreSqlTablePage? page = await ReadPageInTransactionAsync(connection, schema, relation, offset, pageSize, stopwatch, cancellationToken).ConfigureAwait(false);

		// The transaction is over, so the connection can be asked again. A type that was created after the driver loaded its catalog is unknown to it, which costs the name of the type of a column and
		// nothing else; loading the catalog again lets the next page carry the name, as it does for the request of a person.
		if (page is not null && HasUnknownTypes(page.Result))
			await ReloadTypeCatalogAsync(connection, cancellationToken).ConfigureAwait(false);

		return page;
	}

	private static async Task<PostgreSqlTablePage?> ReadPageInTransactionAsync(NpgsqlConnection connection, string schema, string relation, long offset, int pageSize, Stopwatch stopwatch, CancellationToken cancellationToken)
	{
		NpgsqlTransaction transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken).ConfigureAwait(false);
		await using (transaction.ConfigureAwait(false))
		{
			try
			{
				// READ ONLY, because a view can call a function that writes, and a session that allows writes would let it. A relation that another session has locked exclusively, usually with a change of its
				// structure that has not finished, would make the request wait for the timeout of a command, which is long for a window that someone is looking at; two seconds are plenty for a lock
				// that is free. Pages of a table with no key are read from its start, in the order of the file, and not from wherever another scan of the same table happens to be, which would shuffle
				// them. SET LOCAL ends with the transaction, so the connection goes back to the pool unchanged.
				NpgsqlCommand setup = new("set transaction read only; set local lock_timeout = '2s'; set local synchronize_seqscans = off", connection, transaction);
				await using (setup.ConfigureAwait(false))
					_ = await setup.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

				IReadOnlyList<string>? key = await ReadPrimaryKeyAsync(connection, transaction, schema, relation, cancellationToken).ConfigureAwait(false);
				if (key is null)
					return null;

				QueryResultSet rows = await ReadRowsOfPageAsync(connection, transaction, schema, relation, key, offset, pageSize, cancellationToken).ConfigureAwait(false);
				PostgreSqlPageOrder order = key.Count is 0 ? PostgreSqlPageOrder.None : PostgreSqlPageOrder.PrimaryKey;

				// Nothing was written, so nothing is committed: disposing the transaction rolls it back on every path out of here.
				return new PostgreSqlTablePage(rows, offset, pageSize, order, key, stopwatch.Elapsed);
			}
			catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.LockNotAvailable)
			{
				throw new PostgreSqlException(
					PostgreSqlFailureReason.ServerError,
					"Another session holds a lock on this relation, usually a change of its structure that has not finished, so its rows cannot be read yet. Try again when that session is done.",
					ex.SqlState,
					ex);
			}
		}
	}

	/// <summary>
	/// The columns of the primary key in the order of the key, empty when the relation has none, or <see langword="null"/> when the schema has no such table, view, materialized view or foreign table.
	/// A sequence is not one of them: what <see cref="PostgreSqlRelationInfo.CanBrowse"/> leaves out is left out here.
	/// </summary>
	private static async Task<IReadOnlyList<string>?> ReadPrimaryKeyAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema, string relation, CancellationToken cancellationToken)
	{
		const string Sql = """
			select array(
			           select a.attname::text
			           from unnest(i.indkey::int2[]) with ordinality as k(attnum, position)
			           join pg_attribute a on a.attrelid = i.indrelid and a.attnum = k.attnum
			           order by k.position)
			from pg_class c
			join pg_namespace n on n.oid = c.relnamespace
			left join pg_index i on i.indrelid = c.oid and i.indisprimary
			where n.nspname::text = @schema and c.relname::text = @name
			  and c.relkind in ('r', 'p', 'v', 'm', 'f')
			""";

		IReadOnlyList<string>? key = null;
		_ = await ReadRowsAsync(
			connection,
			Sql,
			command =>
			{
				command.Transaction = transaction;
				AddName(command, schema, relation);
			},
			1,
			(reader, _) =>
			{
				key = reader.GetFieldValue<string[]>(0);
				return Task.CompletedTask;
			},
			cancellationToken).ConfigureAwait(false);

		return key;
	}

	private static async Task<QueryResultSet> ReadRowsOfPageAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema, string relation, IReadOnlyList<string> key, long offset, int pageSize, CancellationToken cancellationToken)
	{
		QueryLimits limits = QueryLimits.Default with { MaxRows = pageSize };
		string order = key.Count is 0 ? string.Empty : " order by " + string.Join(", ", key.Select(PostgreSqlIdentifier.Quote));

		// The statement asks for one row beyond the page, which is how the page learns that the relation goes on. Names are quoted, numbers are parameters.
		NpgsqlCommand command = new($"select * from {PostgreSqlIdentifier.Qualify(schema, relation)}{order} limit @limit offset @offset", connection, transaction)
		{
			CommandTimeout = (int)Math.Ceiling(limits.CommandTimeout.TotalSeconds),

			// The server's own text for every column, bounded cell by cell, as for the request of a person.
			AllResultTypesAreUnknown = true,
		};

		await using (command.ConfigureAwait(false))
		{
			command.Parameters.Add(new NpgsqlParameter<long>("limit", pageSize + 1L));
			command.Parameters.Add(new NpgsqlParameter<long>("offset", offset));

			NpgsqlDataReader reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken).ConfigureAwait(false);

			// True once we canceled on purpose or an exception is on its way out: disposing a reader in that state can rethrow the cancellation, which must not hide the first failure.
			bool abandoned = false;
			try
			{
				QueryResultSet page = await ReadResultSetAsync(reader, limits, new Budget(limits.MaxTotalCellCharacters), cancellationToken).ConfigureAwait(false);

				// A full page leaves the one row that was asked for beyond it, and disposing the reader reads that. A page that the budget of characters cut short leaves up to a thousand more, which
				// are not downloaded to be thrown away.
				if (page.RowsTruncated && page.Rows.Count < pageSize)
				{
					abandoned = true;
					await CancelQueryAsync(command).ConfigureAwait(false);
				}

				return page;
			}
			catch
			{
				abandoned = true;

				// The driver stops the statement when the token fires while a read waits for the network, but not between two reads.
				await CancelQueryAsync(command).ConfigureAwait(false);
				throw;
			}
			finally
			{
				try
				{
					await reader.DisposeAsync().ConfigureAwait(false);
				}
				catch (Exception) when (abandoned)
				{
					// Expected after a deliberate cancel (SQLSTATE 57014) and irrelevant after another failure.
				}
			}
		}
	}
}
