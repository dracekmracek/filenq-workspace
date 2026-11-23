// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Data;
using System.Diagnostics;
using System.Text;
using Npgsql;
using NpgsqlTypes;

namespace FilenQ.Sql.PostgreSql;

public sealed partial class PostgreSqlSession
{
	/// <summary>The mark of a text that was cut at a bound.</summary>
	private const string CutMark = "\u2026";

	/// <summary>The character that escapes <c>%</c> and <c>_</c> in a filter. A backslash would mean something else when the server has <c>standard_conforming_strings</c> off.</summary>
	private const char FilterEscape = '!';

	/// <summary>
	/// The schemas of the database, without the internal ones for TOAST and for the temporary tables of sessions, user schemas first.
	/// </summary>
	/// <remarks>
	/// All the catalog requests read what the server's catalog says, on a connection of the pool that is never the one of a person's transaction: with a dedicated session
	/// they run beside the person's requests, see nothing of the person's uncommitted changes and do not disturb the transaction. A dedicated session therefore needs
	/// <see cref="PostgreSqlConnectionOptions.MaxConnections"/> of at least 2. They read; they never change anything. Names come from the server and are not
	/// trusted: put them into SQL only through <see cref="PostgreSqlIdentifier"/>.
	/// </remarks>
	/// <exception cref="InvalidOperationException">The session is dedicated and allows only one connection.</exception>
	/// <exception cref="PostgreSqlException">The connection, TLS verification, authentication or the request failed, or a timeout elapsed.</exception>
	/// <exception cref="OperationCanceledException">The caller canceled, or the session was disposed.</exception>
	public Task<PostgreSqlCatalogPage<PostgreSqlSchemaInfo>> ListSchemasAsync(CancellationToken cancellationToken = default)
		=> ReadCatalogAsync("schemas", ReadSchemasAsync, cancellationToken);

	/// <summary>
	/// The tables, views, materialized views, foreign tables and sequences of <paramref name="schema"/>, by name. <paramref name="nameContains"/> keeps the relations whose name contains it, in any case;
	/// its <c>%</c>, <c>_</c> and <c>!</c> mean themselves.
	/// </summary>
	/// <exception cref="ArgumentException"><paramref name="schema"/> is not a possible name.</exception>
	/// <exception cref="InvalidOperationException">The session is dedicated and allows only one connection.</exception>
	/// <exception cref="PostgreSqlException">The connection, TLS verification, authentication or the request failed, or a timeout elapsed.</exception>
	/// <exception cref="OperationCanceledException">The caller canceled, or the session was disposed.</exception>
	public Task<PostgreSqlCatalogPage<PostgreSqlRelationInfo>> ListRelationsAsync(string schema, string? nameContains = null, CancellationToken cancellationToken = default)
	{
		PostgreSqlIdentifier.ThrowIfNotAName(schema);
		if (nameContains is not null && (nameContains.Contains('\0') || PostgreSqlIdentifier.HasUnpairedSurrogate(nameContains)))
			throw new ArgumentException("The filter must be valid text without NUL characters; PostgreSQL cannot receive them.", nameof(nameContains));

		string? pattern = string.IsNullOrEmpty(nameContains) ? null : "%" + EscapeFilter(nameContains) + "%";
		return ReadCatalogAsync("relations", (connection, token) => ReadRelationsAsync(connection, schema, pattern, token), cancellationToken);
	}

	/// <summary>
	/// What the catalog says about one relation: its columns, indexes, constraints, the query of a view and the size, read in one snapshot.
	/// </summary>
	/// <returns>The details, or <see langword="null"/> when the schema has no such relation (any more).</returns>
	/// <exception cref="ArgumentException">A name is not a possible name.</exception>
	/// <exception cref="InvalidOperationException">The session is dedicated and allows only one connection.</exception>
	/// <exception cref="PostgreSqlException">
	/// The connection, TLS verification, authentication or the request failed, or a timeout elapsed. When another session holds an exclusive lock on the relation, usually with a change of its
	/// structure that has not committed, the request gives up after two seconds with <see cref="PostgreSqlFailureReason.ServerError"/> and <see cref="PostgreSqlException.SqlState"/> <c>55P03</c>;
	/// the lists are not affected by such a lock.
	/// </exception>
	/// <exception cref="OperationCanceledException">The caller canceled, or the session was disposed.</exception>
	public Task<PostgreSqlRelationDetails?> DescribeRelationAsync(string schema, string relation, CancellationToken cancellationToken = default)
	{
		PostgreSqlIdentifier.ThrowIfNotAName(schema);
		PostgreSqlIdentifier.ThrowIfNotAName(relation);
		return ReadCatalogAsync("relation details", (connection, token) => ReadDetailsAsync(connection, schema, relation, token), cancellationToken);
	}

	/// <summary>Runs <paramref name="read"/> on a connection of the pool, with the bounds, the cancellation and the failures that every catalog request, and every page of a table, has. Internal so that a test can give it a reader that fails in ways a server does not.</summary>
	internal async Task<T> ReadCatalogAsync<T>(string what, Func<NpgsqlConnection, CancellationToken, Task<T>> read, CancellationToken cancellationToken)
	{
		ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) is not 0, this);

		// With one connection that a person's session keeps, a request for the pool would wait for it until the connect timeout.
		if (_options.DedicatedConnection && _options.MaxConnections < 2)
			throw new InvalidOperationException("A session with a connection of its own needs MaxConnections of at least 2 to read the catalog beside it.");

		using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
		Stopwatch stopwatch = Stopwatch.StartNew();
		try
		{
			NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(linked.Token).ConfigureAwait(false);
			await using (connection.ConfigureAwait(false))
			{
				T result = await read(connection, linked.Token).ConfigureAwait(false);
				PostgreSqlLog.CatalogRead(_logger, what, stopwatch.ElapsedMilliseconds);
				return result;
			}
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			// A cancellation that the driver reports as a failure of the connection is still the caller's cancellation.
			linked.Token.ThrowIfCancellationRequested();

			PostgreSqlException? mapped = PostgreSqlErrors.Map(ex);
			if (mapped is null)
				throw;

			PostgreSqlLog.OperationFailed(_logger, mapped.Reason, mapped.SqlState);
			throw mapped;
		}
	}

	private static async Task<PostgreSqlCatalogPage<PostgreSqlSchemaInfo>> ReadSchemasAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
	{
		const string Sql = """
			select n.nspname::text,
			       pg_get_userbyid(n.nspowner)::text,
			       (n.nspname = 'information_schema' or left(n.nspname, 3) = 'pg_') as is_system,
			       left(obj_description(n.oid, 'pg_namespace'), @text_limit)
			from pg_namespace n
			where n.nspname <> 'pg_toast' and left(n.nspname, 8) <> 'pg_temp_' and left(n.nspname, 14) <> 'pg_toast_temp_'
			order by is_system, n.nspname
			limit @limit
			""";

		List<PostgreSqlSchemaInfo> items = [];
		bool truncated = await ReadRowsAsync(
			connection,
			Sql,
			static command => command.Parameters.Add(new NpgsqlParameter<int>("limit", PostgreSqlCatalogLimits.MaxSchemas + 1)),
			PostgreSqlCatalogLimits.MaxSchemas,
			async (reader, token) => items.Add(new PostgreSqlSchemaInfo(
				reader.GetString(0),
				reader.GetString(1),
				reader.GetBoolean(2),
				await ReadCutTextAsync(reader, 3, token).ConfigureAwait(false))),
			cancellationToken).ConfigureAwait(false);

		return new PostgreSqlCatalogPage<PostgreSqlSchemaInfo>(items, truncated);
	}

	private static async Task<PostgreSqlCatalogPage<PostgreSqlRelationInfo>> ReadRelationsAsync(NpgsqlConnection connection, string schema, string? pattern, CancellationToken cancellationToken)
	{
		const string Sql = """
			select c.relname::text,
			       c.relkind::text,
			       pg_get_userbyid(c.relowner)::text,
			       case when c.relkind not in ('r', 'p', 'm', 'f') or c.reltuples < 0 then null else c.reltuples::bigint end,
			       c.relispartition,
			       left(obj_description(c.oid, 'pg_class'), @text_limit)
			from pg_class c
			join pg_namespace n on n.oid = c.relnamespace
			where n.nspname::text = @schema
			  and c.relkind in ('r', 'p', 'v', 'm', 'f', 'S')
			  and (cast(@pattern as text) is null or c.relname::text ilike cast(@pattern as text) escape '!')
			order by c.relname
			limit @limit
			""";

		List<PostgreSqlRelationInfo> items = [];
		bool truncated = await ReadRowsAsync(
			connection,
			Sql,
			command =>
			{
				command.Parameters.Add(new NpgsqlParameter<string>("schema", schema));
				command.Parameters.Add(new NpgsqlParameter("pattern", NpgsqlDbType.Text) { Value = (object?)pattern ?? DBNull.Value });
				command.Parameters.Add(new NpgsqlParameter<int>("limit", PostgreSqlCatalogLimits.MaxRelations + 1));
			},
			PostgreSqlCatalogLimits.MaxRelations,
			async (reader, token) => items.Add(new PostgreSqlRelationInfo(
				schema,
				reader.GetString(0),
				RelationKindOf(reader.GetString(1)),
				reader.GetString(2),
				await reader.IsDBNullAsync(3, token).ConfigureAwait(false) ? null : reader.GetInt64(3),
				reader.GetBoolean(4),
				await ReadCutTextAsync(reader, 5, token).ConfigureAwait(false))),
			cancellationToken).ConfigureAwait(false);

		return new PostgreSqlCatalogPage<PostgreSqlRelationInfo>(items, truncated);
	}

	private static async Task<PostgreSqlRelationDetails?> ReadDetailsAsync(NpgsqlConnection connection, string schema, string relation, CancellationToken cancellationToken)
	{
		// The five questions below must be about the same moment: a snapshot of the catalog, not a catalog that changes between them.
		NpgsqlTransaction transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken).ConfigureAwait(false);
		await using (transaction.ConfigureAwait(false))
		{
			try
			{
				// The functions that write out a definition, a default, an index or a constraint, and the one that measures the size, lock the relation they are asked about. A change of its
				// structure that its session has not committed holds an exclusive lock, and the request would wait for that until the timeout of a command, which is long for a pane that
				// someone is looking at. Two seconds are plenty for a lock that is free. SET LOCAL ends with the transaction, so the connection goes back to the pool unchanged.
				NpgsqlCommand limit = new("set local lock_timeout = '2s'", connection, transaction);
				await using (limit.ConfigureAwait(false))
					_ = await limit.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

				PostgreSqlRelationInfo? info = await ReadRelationAsync(connection, transaction, schema, relation, cancellationToken).ConfigureAwait(false);
				if (info is null)
					return null;

				(IReadOnlyList<PostgreSqlColumnInfo> columns, bool columnsCut) = await ReadColumnsAsync(connection, transaction, schema, relation, cancellationToken).ConfigureAwait(false);
				(IReadOnlyList<PostgreSqlIndexInfo> indexes, bool indexesCut) = await ReadIndexesAsync(connection, transaction, schema, relation, cancellationToken).ConfigureAwait(false);
				(IReadOnlyList<PostgreSqlConstraintInfo> constraints, bool constraintsCut) = await ReadConstraintsAsync(connection, transaction, schema, relation, cancellationToken).ConfigureAwait(false);
				(string? definition, bool definitionCut) = await ReadDefinitionAsync(connection, transaction, schema, relation, info.Kind, cancellationToken).ConfigureAwait(false);
				long? size = await ReadSizeAsync(connection, transaction, schema, relation, info.Kind, cancellationToken).ConfigureAwait(false);

				// Nothing was written, so nothing is committed: disposing the transaction rolls it back, which ends the snapshot, on every path out of here.
				return new PostgreSqlRelationDetails(info, columns, indexes, constraints, definition, size, columnsCut || indexesCut || constraintsCut || definitionCut);
			}
			catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.LockNotAvailable)
			{
				throw new PostgreSqlException(
					PostgreSqlFailureReason.ServerError,
					"Another session holds a lock on this relation, usually a change of its structure that has not finished, so its details cannot be read yet. Try again when that session is done.",
					ex.SqlState,
					ex);
			}
		}
	}

	private static async Task<PostgreSqlRelationInfo?> ReadRelationAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema, string relation, CancellationToken cancellationToken)
	{
		const string Sql = """
			select c.relkind::text,
			       pg_get_userbyid(c.relowner)::text,
			       case when c.relkind not in ('r', 'p', 'm', 'f') or c.reltuples < 0 then null else c.reltuples::bigint end,
			       c.relispartition,
			       left(obj_description(c.oid, 'pg_class'), @text_limit)
			from pg_class c
			join pg_namespace n on n.oid = c.relnamespace
			where n.nspname::text = @schema and c.relname::text = @name
			  and c.relkind in ('r', 'p', 'v', 'm', 'f', 'S')
			""";

		PostgreSqlRelationInfo? info = null;
		_ = await ReadRowsAsync(
			connection,
			Sql,
			command =>
			{
				command.Transaction = transaction;
				AddName(command, schema, relation);
			},
			1,
			async (reader, token) => info = new PostgreSqlRelationInfo(
				schema,
				relation,
				RelationKindOf(reader.GetString(0)),
				reader.GetString(1),
				await reader.IsDBNullAsync(2, token).ConfigureAwait(false) ? null : reader.GetInt64(2),
				reader.GetBoolean(3),
				await ReadCutTextAsync(reader, 4, token).ConfigureAwait(false)),
			cancellationToken).ConfigureAwait(false);

		return info;
	}

	private static async Task<(IReadOnlyList<PostgreSqlColumnInfo>, bool)> ReadColumnsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema, string relation, CancellationToken cancellationToken)
	{
		const string Sql = """
			select a.attnum::int,
			       a.attname::text,
			       format_type(a.atttypid, a.atttypmod),
			       a.attnotnull,
			       left(pg_get_expr(d.adbin, d.adrelid), @text_limit),
			       exists (select 1 from pg_index i where i.indrelid = a.attrelid and i.indisprimary and a.attnum = any (i.indkey::int2[])),
			       a.attidentity::text,
			       a.attgenerated::text <> '',
			       left(col_description(a.attrelid, a.attnum), @text_limit)
			from pg_attribute a
			join pg_class c on c.oid = a.attrelid
			join pg_namespace n on n.oid = c.relnamespace
			left join pg_attrdef d on d.adrelid = a.attrelid and d.adnum = a.attnum
			where n.nspname::text = @schema and c.relname::text = @name
			  and a.attnum > 0 and not a.attisdropped
			order by a.attnum
			limit @limit
			""";

		List<PostgreSqlColumnInfo> items = [];
		bool truncated = await ReadRowsAsync(
			connection,
			Sql,
			command =>
			{
				command.Transaction = transaction;
				AddName(command, schema, relation);
				command.Parameters.Add(new NpgsqlParameter<int>("limit", PostgreSqlCatalogLimits.MaxColumns + 1));
			},
			PostgreSqlCatalogLimits.MaxColumns,
			async (reader, token) => items.Add(new PostgreSqlColumnInfo(
				reader.GetInt32(0),
				reader.GetString(1),
				reader.GetString(2),
				reader.GetBoolean(3),
				await ReadCutTextAsync(reader, 4, token).ConfigureAwait(false),
				reader.GetBoolean(5),
				IdentityOf(reader.GetString(6)),
				reader.GetBoolean(7),
				await ReadCutTextAsync(reader, 8, token).ConfigureAwait(false))),
			cancellationToken).ConfigureAwait(false);

		return (items, truncated);
	}

	private static async Task<(IReadOnlyList<PostgreSqlIndexInfo>, bool)> ReadIndexesAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema, string relation, CancellationToken cancellationToken)
	{
		const string Sql = """
			select ic.relname::text,
			       left(pg_get_indexdef(i.indexrelid), @text_limit),
			       i.indisunique,
			       i.indisprimary,
			       i.indisvalid
			from pg_index i
			join pg_class ic on ic.oid = i.indexrelid
			join pg_class c on c.oid = i.indrelid
			join pg_namespace n on n.oid = c.relnamespace
			where n.nspname::text = @schema and c.relname::text = @name
			order by i.indisprimary desc, ic.relname
			limit @limit
			""";

		List<PostgreSqlIndexInfo> items = [];
		bool truncated = await ReadRowsAsync(
			connection,
			Sql,
			command =>
			{
				command.Transaction = transaction;
				AddName(command, schema, relation);
				command.Parameters.Add(new NpgsqlParameter<int>("limit", PostgreSqlCatalogLimits.MaxIndexes + 1));
			},
			PostgreSqlCatalogLimits.MaxIndexes,
			(reader, _) =>
			{
				items.Add(new PostgreSqlIndexInfo(reader.GetString(0), Cut(reader.GetString(1)), reader.GetBoolean(2), reader.GetBoolean(3), reader.GetBoolean(4)));
				return Task.CompletedTask;
			},
			cancellationToken).ConfigureAwait(false);

		return (items, truncated);
	}

	private static async Task<(IReadOnlyList<PostgreSqlConstraintInfo>, bool)> ReadConstraintsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema, string relation, CancellationToken cancellationToken)
	{
		const string Sql = """
			select con.conname::text,
			       con.contype::text,
			       left(pg_get_constraintdef(con.oid, true), @text_limit)
			from pg_constraint con
			join pg_class c on c.oid = con.conrelid
			join pg_namespace n on n.oid = c.relnamespace
			where n.nspname::text = @schema and c.relname::text = @name
			order by case con.contype when 'p' then 0 when 'u' then 1 when 'f' then 2 when 'c' then 3 else 4 end, con.conname
			limit @limit
			""";

		List<PostgreSqlConstraintInfo> items = [];
		bool truncated = await ReadRowsAsync(
			connection,
			Sql,
			command =>
			{
				command.Transaction = transaction;
				AddName(command, schema, relation);
				command.Parameters.Add(new NpgsqlParameter<int>("limit", PostgreSqlCatalogLimits.MaxConstraints + 1));
			},
			PostgreSqlCatalogLimits.MaxConstraints,
			(reader, _) =>
			{
				items.Add(new PostgreSqlConstraintInfo(reader.GetString(0), ConstraintKindOf(reader.GetString(1)), Cut(reader.GetString(2))));
				return Task.CompletedTask;
			},
			cancellationToken).ConfigureAwait(false);

		return (items, truncated);
	}

	private static async Task<(string?, bool)> ReadDefinitionAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema, string relation, PostgreSqlRelationKind kind, CancellationToken cancellationToken)
	{
		if (kind is not (PostgreSqlRelationKind.View or PostgreSqlRelationKind.MaterializedView))
			return (null, false);

		const string Sql = """
			select left(pg_get_viewdef(c.oid, true), @definition_limit + 1)
			from pg_class c
			join pg_namespace n on n.oid = c.relnamespace
			where n.nspname::text = @schema and c.relname::text = @name
			""";

		string? definition = null;
		bool cut = false;
		_ = await ReadRowsAsync(
			connection,
			Sql,
			command =>
			{
				command.Transaction = transaction;
				AddName(command, schema, relation);
			},
			1,
			async (reader, token) =>
			{
				if (await reader.IsDBNullAsync(0, token).ConfigureAwait(false))
					return;

				string text = reader.GetString(0);
				cut = text.Length > PostgreSqlCatalogLimits.MaxDefinitionLength;
				definition = cut ? string.Concat(text.AsSpan(0, PostgreSqlCatalogLimits.MaxDefinitionLength), CutMark) : text;
			},
			cancellationToken).ConfigureAwait(false);

		return (definition, cut);
	}

	private static async Task<long?> ReadSizeAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema, string relation, PostgreSqlRelationKind kind, CancellationToken cancellationToken)
	{
		if (kind is not (PostgreSqlRelationKind.Table or PostgreSqlRelationKind.MaterializedView))
			return null;

		const string Sql = """
			select pg_total_relation_size(c.oid)
			from pg_class c
			join pg_namespace n on n.oid = c.relnamespace
			where n.nspname::text = @schema and c.relname::text = @name
			""";

		long? size = null;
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
				size = reader.GetInt64(0);
				return Task.CompletedTask;
			},
			cancellationToken).ConfigureAwait(false);

		return size;
	}

	/// <summary>
	/// Runs <paramref name="sql"/> and gives each row to <paramref name="readRow"/>, up to <paramref name="maxRows"/>. Returns whether the server had more: the request asks for one row beyond the bound
	/// so that a result of exactly the bound is not reported as cut.
	/// </summary>
	private static async Task<bool> ReadRowsAsync(NpgsqlConnection connection, string sql, Action<NpgsqlCommand> prepare, int maxRows, Func<NpgsqlDataReader, CancellationToken, Task> readRow, CancellationToken cancellationToken)
	{
		NpgsqlCommand command = new(sql, connection) { CommandTimeout = (int)Math.Ceiling(PostgreSqlCatalogLimits.Timeout.TotalSeconds) };
		await using (command.ConfigureAwait(false))
		{
			prepare(command);
			// The driver sends the parameters that the text mentions and no others, so every query can be given both bounds.
			command.Parameters.Add(new NpgsqlParameter<int>("text_limit", PostgreSqlCatalogLimits.MaxTextLength + 1));
			command.Parameters.Add(new NpgsqlParameter<int>("definition_limit", PostgreSqlCatalogLimits.MaxDefinitionLength));

			NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
			await using (reader.ConfigureAwait(false))
			{
				int rows = 0;
				while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
				{
					if (rows >= maxRows)
						return true;

					await readRow(reader, cancellationToken).ConfigureAwait(false);
					rows++;
				}

				return false;
			}
		}
	}

	private static void AddName(NpgsqlCommand command, string schema, string relation)
	{
		command.Parameters.Add(new NpgsqlParameter<string>("schema", schema));
		command.Parameters.Add(new NpgsqlParameter<string>("name", relation));
	}

	/// <summary>A text from the catalog, or <see langword="null"/>. The query asks for one character more than the bound, which tells that the text was cut.</summary>
	private static async Task<string?> ReadCutTextAsync(NpgsqlDataReader reader, int ordinal, CancellationToken cancellationToken)
		=> await reader.IsDBNullAsync(ordinal, cancellationToken).ConfigureAwait(false) ? null : Cut(reader.GetString(ordinal));

	internal static string Cut(string text)
		=> text.Length > PostgreSqlCatalogLimits.MaxTextLength ? string.Concat(text.AsSpan(0, PostgreSqlCatalogLimits.MaxTextLength), CutMark) : text;

	/// <summary>The text for a <c>like</c> pattern in which <c>%</c> and <c>_</c> mean themselves, with <see cref="FilterEscape"/> as the escape character.</summary>
	internal static string EscapeFilter(string text)
	{
		StringBuilder escaped = new(text.Length + 4);
		foreach (char c in text)
		{
			if (c is FilterEscape or '%' or '_')
				escaped.Append(FilterEscape);

			escaped.Append(c);
		}

		return escaped.ToString();
	}

	internal static PostgreSqlRelationKind RelationKindOf(string relkind) => relkind switch
	{
		"r" => PostgreSqlRelationKind.Table,
		"p" => PostgreSqlRelationKind.PartitionedTable,
		"f" => PostgreSqlRelationKind.ForeignTable,
		"v" => PostgreSqlRelationKind.View,
		"m" => PostgreSqlRelationKind.MaterializedView,
		"S" => PostgreSqlRelationKind.Sequence,
		_ => throw new InvalidOperationException("The catalog returned a kind of relation that the query does not ask for."),
	};

	internal static PostgreSqlIdentityKind IdentityOf(string attidentity) => attidentity switch
	{
		"a" => PostgreSqlIdentityKind.Always,
		"d" => PostgreSqlIdentityKind.ByDefault,
		_ => PostgreSqlIdentityKind.None,
	};

	internal static PostgreSqlConstraintKind ConstraintKindOf(string contype) => contype switch
	{
		"p" => PostgreSqlConstraintKind.PrimaryKey,
		"f" => PostgreSqlConstraintKind.ForeignKey,
		"u" => PostgreSqlConstraintKind.Unique,
		"c" => PostgreSqlConstraintKind.Check,
		"x" => PostgreSqlConstraintKind.Exclusion,
		"n" => PostgreSqlConstraintKind.NotNull,
		_ => PostgreSqlConstraintKind.Other,
	};
}
