// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Data;
using System.Diagnostics;
using System.Net.Sockets;
using Npgsql;

namespace FilenQ.Sql.PostgreSql;

public sealed partial class PostgreSqlSession
{
	/// <summary>
	/// Hands every row of a table, a partitioned table, a view, a materialized view or a foreign table to <paramref name="consume"/>, one after the other, as the server sends them: all of them, not a
	/// page, in the order the server gives them (not sorted, so that the server does not have to sort before the first row arrives).
	/// </summary>
	/// <remarks>
	/// <para>
	/// The rows are read on a connection of the pool that is never the one of a person's transaction, in a transaction of its own that cannot write, whatever the session allows, and that gives up waiting for
	/// a lock after two seconds. With a dedicated session the stream therefore does not see what the person has not committed and does not disturb the transaction; such a session needs
	/// <see cref="PostgreSqlConnectionOptions.MaxConnections"/> of at least 2, and a stream keeps one of them for as long as it runs, so a window that also reads the catalog and pages beside a stream needs 3.
	/// Nothing is bounded here but the time the server may stay silent (<see cref="PostgreSqlStreamOptions"/>): what is read is the caller's to keep or to write, and the caller decides when to stop. A read
	/// transaction that lasts holds a lock on the relation that blocks a change of its structure, and keeps the server from cleaning up the rows it can still see; the caller makes it as short as it can.
	/// The name of the relation reaches the SQL text only through <see cref="PostgreSqlIdentifier"/>.
	/// </para>
	/// <para>
	/// When <paramref name="consume"/> returns before the last row was read, the rest is not downloaded: the statement is canceled on the server. When it throws, the statement is canceled and its exception
	/// reaches the caller as it is; a failure of the file that the caller writes to is not a failure of the database. When it returns, the cursor is closed.
	/// </para>
	/// </remarks>
	/// <param name="schema">The schema of the relation.</param>
	/// <param name="relation">The name of the relation.</param>
	/// <param name="consume">Reads the rows from the cursor. It is not called when the schema has no such relation.</param>
	/// <param name="options">Null for the defaults.</param>
	/// <returns><see langword="false"/> when the schema has no such table or view (any more); a sequence is not one. <see langword="true"/> when <paramref name="consume"/> ran.</returns>
	/// <exception cref="ArgumentException">A name is not a possible name.</exception>
	/// <exception cref="ArgumentOutOfRangeException">An option is out of range.</exception>
	/// <exception cref="InvalidOperationException">The session is dedicated and allows only one connection.</exception>
	/// <exception cref="PostgreSqlException">
	/// The connection, TLS verification, authentication or the statement failed (a missing privilege is <see cref="PostgreSqlFailureReason.ServerError"/> with <c>42501</c>), or a timeout elapsed. When another
	/// session holds an exclusive lock on the relation, usually with a change of its structure that has not committed, the request gives up after two seconds with
	/// <see cref="PostgreSqlFailureReason.ServerError"/> and <see cref="PostgreSqlException.SqlState"/> <c>55P03</c>.
	/// </exception>
	/// <exception cref="OperationCanceledException">The caller canceled, or the session was disposed. The statement on the server is canceled.</exception>
	public Task<bool> StreamTableAsync(string schema, string relation, Func<IPostgreSqlRowCursor, CancellationToken, Task> consume, PostgreSqlStreamOptions? options = null, CancellationToken cancellationToken = default)
	{
		PostgreSqlIdentifier.ThrowIfNotAName(schema);
		PostgreSqlIdentifier.ThrowIfNotAName(relation);
		ArgumentNullException.ThrowIfNull(consume);

		options ??= new PostgreSqlStreamOptions();
		options.Validate();

		return StreamAsync("table", new StreamJob(options, consume), (connection, job, token) => StreamTableInTransactionAsync(connection, schema, relation, job, token), cancellationToken);
	}

	/// <summary>
	/// Runs <paramref name="sql"/>, which is one statement, again and hands every row of its result to <paramref name="consume"/>, one after the other, as the server sends them. The SQL is sent as written; do not
	/// build it from untrusted text.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The statement runs on a connection of the pool that is never the one of a person's transaction, in a transaction of its own that cannot write, whatever the session allows: a statement that writes
	/// (<c>INSERT ... RETURNING</c>, <c>SELECT ... FOR UPDATE</c>, a call of <c>nextval</c>, a function that writes) fails with SQLSTATE <c>25006</c> and changes nothing, and what the statement
	/// does that is not a change of data (<c>pg_sleep</c>, an advisory lock, a call out of the database) happens again. The result is what the data is now and what the server commits: it can differ from the
	/// result that a person saw, whether another session changed the data or the statement is not deterministic (<c>random()</c>, <c>now()</c>), and with a dedicated session it leaves out what the person's open
	/// transaction has not committed. A statement waits for a lock that another session holds until the caller cancels. Everything else is as for <see cref="StreamTableAsync"/>, which also says what is
	/// bounded and what happens when <paramref name="consume"/> returns or throws early.
	/// </para>
	/// <para>
	/// The cursor has no columns when the statement returns none (<c>UPDATE</c> without <c>RETURNING</c> cannot run here, but <c>SET</c> and <c>SELECT</c> with an empty list can): there is nothing to read then,
	/// and <see cref="IPostgreSqlRowCursor.ReadRowAsync"/> says whether the statement still produced rows (a <c>SELECT</c> with no columns produces them).
	/// </para>
	/// </remarks>
	/// <param name="sql">One statement. A semicolon after it is allowed; comments are.</param>
	/// <param name="consume">Reads the rows from the cursor.</param>
	/// <param name="options">Null for the defaults.</param>
	/// <exception cref="ArgumentException">The SQL is empty, contains a NUL character, or is not exactly one statement.</exception>
	/// <exception cref="ArgumentOutOfRangeException">An option is out of range.</exception>
	/// <exception cref="InvalidOperationException">The session is dedicated and allows only one connection.</exception>
	/// <exception cref="PostgreSqlException">The connection, TLS verification, authentication or the statement itself failed, or a timeout elapsed.</exception>
	/// <exception cref="OperationCanceledException">The caller canceled, or the session was disposed. The statement on the server is canceled.</exception>
	public async Task StreamStatementAsync(string sql, Func<IPostgreSqlRowCursor, CancellationToken, Task> consume, PostgreSqlStreamOptions? options = null, CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(sql);

		// The protocol delimits strings with NUL; see ExecuteAsync.
		if (sql.Contains('\0'))
			throw new ArgumentException("The SQL text must not contain NUL characters; PostgreSQL cannot receive them.", nameof(sql));

		if (SqlStatements.CountStatements(sql) is not 1)
			throw new ArgumentException("The SQL text must be exactly one statement: the rows of a statement are streamed, and a request with several statements has several results.", nameof(sql));

		ArgumentNullException.ThrowIfNull(consume);

		options ??= new PostgreSqlStreamOptions();
		options.Validate();

		_ = await StreamAsync("statement", new StreamJob(options, consume), (connection, job, token) => StreamStatementInTransactionAsync(connection, sql, job, token), cancellationToken).ConfigureAwait(false);
	}

	/// <summary>Opens a connection of the pool and runs the stream on it with the cancellation and the failures of every request of a pooled session, except that what the caller's own code throws is not mapped.</summary>
	private async Task<bool> StreamAsync(string what, StreamJob job, Func<NpgsqlConnection, StreamJob, CancellationToken, Task<bool>> run, CancellationToken cancellationToken)
	{
		ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) is not 0, this);

		// With one connection that a person's session keeps, a request for the pool would wait for it until the connect timeout.
		if (_options.DedicatedConnection && _options.MaxConnections < 2)
			throw new InvalidOperationException("A session with a connection of its own needs MaxConnections of at least 2 to stream rows beside it.");

		using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
		Stopwatch stopwatch = Stopwatch.StartNew();
		try
		{
			NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(linked.Token).ConfigureAwait(false);
			await using (connection.ConfigureAwait(false))
			{
				bool found = await run(connection, job, linked.Token).ConfigureAwait(false);
				PostgreSqlLog.RowsStreamed(_logger, what, job.RowsRead, stopwatch.ElapsedMilliseconds);
				return found;
			}
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			// A cancellation that the driver reports as a failure of the connection is still the caller's cancellation.
			linked.Token.ThrowIfCancellationRequested();

			// A write to a file that fails with an IOException is the caller's failure, not a lost connection; the driver reports its own failures as its own exceptions.
			if (ReferenceEquals(ex, job.ConsumerFailure) && ex is IOException or SocketException or TimeoutException)
				throw;

			PostgreSqlException? mapped = PostgreSqlErrors.Map(ex);
			if (mapped is null)
				throw;

			PostgreSqlLog.OperationFailed(_logger, mapped.Reason, mapped.SqlState);
			throw mapped;
		}
	}

	private static async Task<bool> StreamTableInTransactionAsync(NpgsqlConnection connection, string schema, string relation, StreamJob job, CancellationToken cancellationToken)
	{
		NpgsqlTransaction transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken).ConfigureAwait(false);
		await using (transaction.ConfigureAwait(false))
		{
			try
			{
				// READ ONLY, because a view can call a function that writes, and a session that allows writes would let it. Two seconds are plenty for a lock that is free, and a relation that another
				// session has locked exclusively would otherwise be waited for as long as a command may take. Scans that start where another scan of the table is are not wanted: they give the rows in
				// a different order every time. SET LOCAL ends with the transaction, so the connection goes back to the pool unchanged.
				await SetUpStreamAsync(connection, transaction, "set transaction read only; set local lock_timeout = '2s'; set local synchronize_seqscans = off", cancellationToken).ConfigureAwait(false);

				if (await ReadPrimaryKeyAsync(connection, transaction, schema, relation, cancellationToken).ConfigureAwait(false) is null)
					return false;

				// Names are quoted; there is nothing else in the statement. There is no ORDER BY on purpose.
				await RunStreamAsync(connection, transaction, $"select * from {PostgreSqlIdentifier.Qualify(schema, relation)}", job, cancellationToken).ConfigureAwait(false);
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

		await ReloadIfTypesUnknownAsync(connection, job, cancellationToken).ConfigureAwait(false);
		return true;
	}

	private static async Task<bool> StreamStatementInTransactionAsync(NpgsqlConnection connection, string sql, StreamJob job, CancellationToken cancellationToken)
	{
		NpgsqlTransaction transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken).ConfigureAwait(false);
		await using (transaction.ConfigureAwait(false))
		{
			// READ ONLY for the same reason as for a table. A lock that another session holds is waited for, as the person's own run of the statement waits.
			await SetUpStreamAsync(connection, transaction, "set transaction read only", cancellationToken).ConfigureAwait(false);
			await RunStreamAsync(connection, transaction, sql, job, cancellationToken).ConfigureAwait(false);
		}

		await ReloadIfTypesUnknownAsync(connection, job, cancellationToken).ConfigureAwait(false);
		return true;
	}

	private static async Task SetUpStreamAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, CancellationToken cancellationToken)
	{
		NpgsqlCommand setup = new(sql, connection, transaction);
		await using (setup.ConfigureAwait(false))
			_ = await setup.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
	}

	/// <summary>The transaction is over, so the connection can be asked again. A type that was created after the driver loaded its catalog costs the name of the type of a column and nothing else.</summary>
	private static async Task ReloadIfTypesUnknownAsync(NpgsqlConnection connection, StreamJob job, CancellationToken cancellationToken)
	{
		if (job.TypesUnknown)
			await ReloadTypeCatalogAsync(connection, cancellationToken).ConfigureAwait(false);
	}

	private static async Task RunStreamAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, StreamJob job, CancellationToken cancellationToken)
	{
		NpgsqlCommand command = new(sql, connection, transaction)
		{
			CommandTimeout = (int)Math.Ceiling(job.Options.CommandTimeout.TotalSeconds),

			// The server's own text for every column, as for the request of a person.
			AllResultTypesAreUnknown = true,
		};

		await using (command.ConfigureAwait(false))
		{
			NpgsqlDataReader reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken).ConfigureAwait(false);

			// True once we canceled on purpose or an exception is on its way out: disposing a reader in that state can rethrow the cancellation, which must not hide the first failure.
			bool abandoned = false;
			PostgreSqlRowCursor? cursor = null;
			try
			{
				QueryColumn[] columns = new QueryColumn[reader.FieldCount];
				for (int i = 0; i < columns.Length; i++)
					columns[i] = new QueryColumn(reader.GetName(i), DataTypeNameOf(reader, i));

				job.TypesUnknown = columns.Any(static column => column.DataTypeName == QueryColumn.UnknownDataTypeName);
				cursor = new PostgreSqlRowCursor(reader, columns);

				try
				{
					await job.Consume(cursor, cancellationToken).ConfigureAwait(false);
				}
				catch (Exception ex)
				{
					job.ConsumerFailure = ex;
					throw;
				}

				// A result that was not read to its end is not downloaded to be thrown away.
				if (!cursor.Exhausted)
				{
					abandoned = true;
					await CancelQueryAsync(command).ConfigureAwait(false);
				}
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
				cursor?.Close();
				job.RowsRead = cursor?.RowsRead ?? 0;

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

	/// <summary>What one stream is given and what it reports back to the call that started it.</summary>
	private sealed class StreamJob(PostgreSqlStreamOptions options, Func<IPostgreSqlRowCursor, CancellationToken, Task> consume)
	{
		public PostgreSqlStreamOptions Options { get; } = options;

		public Func<IPostgreSqlRowCursor, CancellationToken, Task> Consume { get; } = consume;

		/// <summary>What the caller's code failed with, so that the failure of a file is told from the failure of the connection.</summary>
		public Exception? ConsumerFailure { get; set; }

		public long RowsRead { get; set; }

		public bool TypesUnknown { get; set; }
	}
}
