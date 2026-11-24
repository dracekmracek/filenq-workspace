// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Data;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Npgsql.PostgresTypes;

namespace FilenQ.Sql.PostgreSql;

/// <summary>
/// A bounded, cancellable, TLS-verified PostgreSQL session. It owns a small connection pool, or, with
/// <see cref="PostgreSqlConnectionOptions.DedicatedConnection"/>, one connection of its own. Every connection verifies
/// the server certificate chain and name (<c>SslMode.VerifyFull</c>), there is no weaker mode, and the password is
/// requested on demand instead of living in a connection string.
/// </summary>
/// <remarks>
/// Results are bounded by <see cref="QueryLimits"/>. When a limit is reached the remainder of the query is canceled
/// on the server instead of being downloaded and discarded. Disposing the session cancels queries that are still running.
/// A request on a pooled session is a transaction of its own and leaves nothing behind. On a dedicated session what a request does to the
/// server session stays: <see cref="TransactionState"/> says whether a transaction block is open.
/// </remarks>
public sealed partial class PostgreSqlSession : IAsyncDisposable
{
	private readonly PostgreSqlConnectionOptions _options;
	private readonly NpgsqlDataSource _dataSource;
	private readonly ILogger _logger;
	private readonly CancellationTokenSource _shutdown = new();
	private int _disposed;

	/// <summary>How long a connection that a session keeps for itself may be silent before the operating system probes it.</summary>
	private const int DedicatedKeepAliveSeconds = 60;

	private PostgreSqlSession(PostgreSqlConnectionOptions options, NpgsqlDataSource dataSource)
	{
		_options = options;
		_dataSource = dataSource;
		_logger = options.Logger ?? NullLogger.Instance;
	}

	/// <summary>Creates a session. No network I/O happens until the first call to <see cref="ConnectAsync"/> or <see cref="ExecuteAsync"/>.</summary>
	/// <exception cref="ArgumentException">An option is invalid.</exception>
	public static PostgreSqlSession Create(PostgreSqlConnectionOptions options)
	{
		ArgumentNullException.ThrowIfNull(options);
		options.Validate();

		PostgreSqlSession session = new(options, BuildDataSource(options));
		PostgreSqlLog.SessionCreated(session._logger, options, options.AllowWrites);
		return session;
	}

	/// <summary>
	/// Opens one connection, verifies the server and reports what it found. Use it for a "test connection" action. A pooled session gives the connection back; a dedicated one
	/// keeps it for its requests, and a second call reports what the first found.
	/// </summary>
	/// <exception cref="PostgreSqlException">The connection or the TLS verification failed, or the credentials were rejected; <see cref="PostgreSqlFailureReason.ConnectionLost"/> for a dedicated session whose connection was lost.</exception>
	public async Task<PostgreSqlServerInfo> ConnectAsync(CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) is not 0, this);

		using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
		try
		{
			if (_options.DedicatedConnection)
				return await ConnectDedicatedAsync(linked.Token).ConfigureAwait(false);

			NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(linked.Token).ConfigureAwait(false);
			await using (connection.ConfigureAwait(false))
			{
				(string? protocol, string? cipher) = await ReadServerReportedTlsAsync(connection, linked.Token).ConfigureAwait(false);
				string version = connection.PostgreSqlVersion.ToString();

				PostgreSqlLog.Connected(_logger, _options, version, protocol);
				return new PostgreSqlServerInfo(version, protocol, cipher);
			}
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			// The driver reports a cancellation that happens inside a callback of ours (the password provider) as a failure of the connection.
			linked.Token.ThrowIfCancellationRequested();

			PostgreSqlException? mapped = PostgreSqlErrors.Map(ex);
			if (mapped is null)
				throw;

			PostgreSqlLog.OperationFailed(_logger, mapped.Reason, mapped.SqlState);
			throw mapped;
		}
	}

	/// <summary>
	/// Runs <paramref name="sql"/> and returns its result sets within <paramref name="limits"/>.
	/// The SQL is sent as written; do not build it from untrusted text.
	/// </summary>
	/// <remarks>
	/// Every cell is the server's own text for the value, so any column type can be shown. All statements of one call run in one
	/// implicit transaction and stop at the first error: if a statement fails, the changes of the statements before it are discarded
	/// too. A call that is canceled after a limit (<see cref="QueryExecutionResult.CanceledAfterLimit"/>) may discard its changes as well.
	/// On a dedicated session inside a transaction block the call runs in a savepoint of its own, so what is undone is the call and not the block;
	/// a call that itself controls the block (<c>BEGIN</c>, <c>COMMIT</c>, <c>ROLLBACK</c>, <c>SAVEPOINT</c>) runs as written.
	/// </remarks>
	/// <exception cref="ArgumentException">The SQL is empty or contains a NUL character, which PostgreSQL cannot receive.</exception>
	/// <exception cref="PostgreSqlException">The connection, TLS verification, authentication or the statement itself failed, or a timeout elapsed; <see cref="PostgreSqlFailureReason.ConnectionLost"/> when the connection of a dedicated session was lost.</exception>
	/// <exception cref="OperationCanceledException">The caller canceled, or the session was disposed while the query ran. The server-side query is canceled.</exception>
	public async Task<QueryExecutionResult> ExecuteAsync(string sql, QueryLimits? limits = null, CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(sql);

		// The protocol delimits strings with NUL. Sent anyway, the text corrupts the message and the server answers with a
		// protocol error that says nothing about the cause.
		if (sql.Contains('\0'))
			throw new ArgumentException("The SQL text must not contain NUL characters; PostgreSQL cannot receive them.", nameof(sql));

		limits ??= QueryLimits.Default;
		limits.Validate();
		ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) is not 0, this);

		using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
		Stopwatch stopwatch = Stopwatch.StartNew();
		try
		{
			return await ExecuteCoreAsync(sql, limits, stopwatch, linked.Token).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			// A cancellation that the driver reports as a failure of the connection (for instance while it opens one) is still the caller's cancellation.
			linked.Token.ThrowIfCancellationRequested();

			PostgreSqlException? mapped = PostgreSqlErrors.Map(ex);
			if (mapped is null)
				throw;

			PostgreSqlLog.OperationFailed(_logger, mapped.Reason, mapped.SqlState);
			throw mapped;
		}
	}

	public async ValueTask DisposeAsync()
	{
		if (Interlocked.Exchange(ref _disposed, 1) is 1)
			return;

		// Cancel what is running first so that disposing the pool does not wait for long queries.
		await _shutdown.CancelAsync().ConfigureAwait(false);
		await CloseDedicatedAsync().ConfigureAwait(false);
		await _dataSource.DisposeAsync().ConfigureAwait(false);
		_shutdown.Dispose();

		PostgreSqlLog.SessionClosed(_logger);
	}

	private async Task<QueryExecutionResult> ExecuteCoreAsync(string sql, QueryLimits limits, Stopwatch stopwatch, CancellationToken cancellationToken)
	{
		if (_options.DedicatedConnection)
			return await ExecuteDedicatedAsync(sql, limits, stopwatch, cancellationToken).ConfigureAwait(false);

		NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
		await using (connection.ConfigureAwait(false))
			return await RunOnConnectionAsync(connection, sql, limits, stopwatch, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>Runs the request on the connection and reads its result within the limits. Whether the connection is given back afterwards is for the caller to decide.</summary>
	private async Task<QueryExecutionResult> RunOnConnectionAsync(NpgsqlConnection connection, string sql, QueryLimits limits, Stopwatch stopwatch, CancellationToken cancellationToken)
	{
		NpgsqlCommand command = new(sql, connection)
		{
			CommandTimeout = (int)Math.Ceiling(limits.CommandTimeout.TotalSeconds),

			// The server's own text for every column. Reading typed values as .NET objects fails on ordinary data
			// (intervals with months, arrays containing NULL, enums, composites, dates before year 1, NaN) and materializes
			// whole arrays before they could be bounded. Text is streamed, so every cell is bounded, whatever its type.
			AllResultTypesAreUnknown = true,
		};

		await using (command.ConfigureAwait(false))
		{
			// Sequential access streams each column, which is what makes cell limits effective.
			NpgsqlDataReader reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken).ConfigureAwait(false);

			// True once we canceled on purpose or an exception is on its way out. Disposing a reader in that state can
			// rethrow the cancellation, which must not hide the first failure.
			bool abandoned = false;
			QueryExecutionResult result;
			try
			{
				List<QueryResultSet> resultSets = [];
				bool resultSetsTruncated = false;
				Budget budget = new(limits.MaxTotalCellCharacters);

				do
				{
					if (resultSets.Count >= limits.MaxResultSets)
					{
						resultSetsTruncated = true;
						abandoned = true;
						await CancelQueryAsync(command).ConfigureAwait(false);
						break;
					}

					PostgreSqlLog.ReadingResultSet(_logger, resultSets.Count);
					QueryResultSet resultSet = await ReadResultSetAsync(reader, limits, budget, cancellationToken).ConfigureAwait(false);

					// The driver skips the statements that return no columns, unless none of the request does: then the reader stays on one empty result, which is no result. A result
					// that was cut stays whatever its columns, because the cut canceled the request and the caller has to be able to tell.
					if (resultSet.Columns.Count > 0 || resultSet.RowsTruncated)
						resultSets.Add(resultSet);

					if (resultSet.RowsTruncated)
					{
						abandoned = true;
						PostgreSqlLog.TruncatedAndCanceled(_logger);
						await CancelQueryAsync(command).ConfigureAwait(false);
						break;
					}
				}
				while (await reader.NextResultAsync(cancellationToken).ConfigureAwait(false));

				// Counts of a request that was canceled halfway would describe an aborted transaction.
				long? rowsAffected = abandoned ? null : RowsAffectedOf(reader);

				long rows = resultSets.Sum(static set => (long)set.Rows.Count);
				bool truncated = resultSetsTruncated || resultSets.Any(static set => set.RowsTruncated);
				PostgreSqlLog.QueryFinished(_logger, resultSets.Count, rows, truncated, stopwatch.ElapsedMilliseconds);

				result = new QueryExecutionResult(resultSets, resultSetsTruncated, stopwatch.Elapsed) { RowsAffected = rowsAffected };
			}
			catch
			{
				abandoned = true;

				// Disposing a reader reads whatever the server still sends, so an unbounded result would be downloaded to the end.
				// The driver cancels the statement when a token fires while a read waits for the network, but not when it fires
				// between reads (the next read just returns a buffered row), and a cancellation thrown by this class's own checks
				// never reaches the driver at all. Stop the statement explicitly. It is a no-op when the statement is already
				// over, which is the case after a server or network error.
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

			// The reader is closed, so the connection can be used again.
			if (HasUnknownTypes(result))
				await ReloadTypeCatalogAsync(connection, cancellationToken).ConfigureAwait(false);

			return result;
		}
	}

	private static bool HasUnknownTypes(QueryExecutionResult result)
		=> result.ResultSets.Any(static set => HasUnknownTypes(set));

	private static bool HasUnknownTypes(QueryResultSet set)
		=> set.Columns.Any(static column => column.DataTypeName == QueryColumn.UnknownDataTypeName);

	/// <summary>
	/// A type created after this connection loaded the driver's catalog is unknown to the driver, which only costs the column's
	/// type name. Loading the catalog again lets later results carry the name. Best effort: the result is already complete,
	/// so a failure here must not turn it into an error.
	/// </summary>
	private static async Task ReloadTypeCatalogAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
	{
		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(10));

		try
		{
			await connection.ReloadTypesAsync(timeout.Token).ConfigureAwait(false);
		}
		catch (Exception)
		{
			// Only labels depend on it.
		}
	}

	private static string DataTypeNameOf(NpgsqlDataReader reader, int ordinal)
		=> reader.GetPostgresType(ordinal) is UnknownBackendType
			? QueryColumn.UnknownDataTypeName
			: reader.GetDataTypeName(ordinal);

	private static async Task<QueryResultSet> ReadResultSetAsync(NpgsqlDataReader reader, QueryLimits limits, Budget budget, CancellationToken cancellationToken)
	{
		int fieldCount = reader.FieldCount;
		QueryColumn[] columns = new QueryColumn[fieldCount];
		for (int i = 0; i < fieldCount; i++)
			columns[i] = new QueryColumn(reader.GetName(i), DataTypeNameOf(reader, i));

		List<IReadOnlyList<QueryCell>> rows = [];
		CellReader cells = new();
		bool rowsTruncated = false;
		bool hasTruncatedCells = false;

		while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
		{
			// Rows that are already buffered are returned without looking at the token, so a canceled token would otherwise be
			// noticed only when the buffer runs dry, and a small result would complete as if nothing had been canceled. Check it
			// here; the exception handler in the caller stops the statement on the server.
			cancellationToken.ThrowIfCancellationRequested();

			// The row that exceeds the limit has been announced by the server but is not materialized.
			if (rows.Count >= limits.MaxRows || budget.Remaining <= 0)
			{
				rowsTruncated = true;
				break;
			}

			QueryCell[] row = new QueryCell[fieldCount];
			for (int i = 0; i < fieldCount; i++)
			{
				QueryCell cell = await cells.ReadAsync(reader, i, limits.MaxCellLength, cancellationToken).ConfigureAwait(false);
				row[i] = cell;
				budget.Remaining -= cell.Text?.Length ?? 0;
				hasTruncatedCells |= cell.IsTruncated;
			}

			rows.Add(row);
		}

		return new QueryResultSet
		{
			Columns = columns,
			Rows = rows,
			RowsTruncated = rowsTruncated,
			HasTruncatedCells = hasTruncatedCells,
		};
	}

	/// <summary>
	/// What the server reported for INSERT, UPDATE, DELETE, MERGE, COPY and MOVE statements of the request, summed; null when
	/// the request had none. Only complete once the reader has been advanced past the last statement.
	/// </summary>
	private static long? RowsAffectedOf(NpgsqlDataReader reader)
	{
		try
		{
			int count = reader.RecordsAffected;
			return count < 0 ? null : count;
		}
		catch (OverflowException)
		{
			// More than int.MaxValue rows; the driver offers the exact figure only through Rows.
			return checked((long)reader.Rows);
		}
	}

	/// <summary>
	/// Asks the server to stop the running statement. Npgsql performs this synchronously (it opens a second connection and
	/// waits for the server to close it), so it runs on the thread pool instead of blocking the caller's context.
	/// Best effort: the callers are either done with the statement or already unwinding from a failure, and the driver
	/// breaks the connection itself if the server does not honor the cancel within its cancellation timeout.
	/// </summary>
	private static async Task CancelQueryAsync(NpgsqlCommand command)
	{
		try
		{
			await Task.Run(command.Cancel).ConfigureAwait(false);
		}
		catch (Exception)
		{
			// Nothing useful can be done with a failed cancel, and it must not replace the failure being reported.
		}
	}

	/// <summary>The server's own report about this session's TLS, or nulls when this role cannot read <c>pg_stat_ssl</c>.</summary>
	private static async Task<(string? Protocol, string? Cipher)> ReadServerReportedTlsAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
	{
		NpgsqlCommand command = new("select version, cipher from pg_stat_ssl where pid = pg_backend_pid() and ssl", connection) { CommandTimeout = 10 };
		await using (command.ConfigureAwait(false))
		{
			try
			{
				NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
				await using (reader.ConfigureAwait(false))
				{
					if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
					{
						string? protocol = await reader.IsDBNullAsync(0, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(0);
						string? cipher = await reader.IsDBNullAsync(1, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(1);
						return (protocol, cipher);
					}
				}
			}
			catch (PostgresException)
			{
				// The view is not readable for this role. The TLS guarantee comes from verify-full, not from this report.
			}

			return (null, null);
		}
	}

	internal static NpgsqlDataSource BuildDataSource(PostgreSqlConnectionOptions options)
	{
		NpgsqlDataSourceBuilder builder = new();
		NpgsqlConnectionStringBuilder settings = builder.ConnectionStringBuilder;

		if (options.ConnectEndpoint is { } endpoint)
		{
			settings.Host = endpoint.Address.ToString();
			settings.Port = endpoint.Port;
		}
		else
		{
			settings.Host = options.ConnectHost ?? options.Host;
			settings.Port = options.Port;
		}

		settings.Database = options.Database;
		settings.Username = options.UserName;
		settings.ApplicationName = options.ApplicationName;

		// The only mode that verifies the certificate chain and the name. Npgsql's weaker modes (Prefer, Require) accept
		// any certificate and are not reachable through these options.
		settings.SslMode = SslMode.VerifyFull;

		// Npgsql's default (Prefer) offers GSS encryption first when a Kerberos credential exists, which would replace verified
		// TLS with a transport this library does not verify, and it retries failed connections without GSS. Verified TLS is the
		// only transport here.
		settings.GssEncryptionMode = GssEncryptionMode.Disable;

		settings.Timeout = (int)Math.Ceiling(options.ConnectTimeout.TotalSeconds);
		settings.Pooling = true;
		settings.MinPoolSize = 0;
		settings.MaxPoolSize = options.MaxConnections;
		settings.ConnectionIdleLifetime = 30;
		ConfigureKeepAlive(settings, options.DedicatedConnection);

		// Server error "Detail" can quote row data; do not attach it to exceptions.
		settings.IncludeErrorDetail = false;

		if (!options.AllowWrites)
			settings.Options = "-c default_transaction_read_only=on";

		// TCP may go to a tunnel's loopback port, but the certificate must be valid for the logical host. Npgsql builds the
		// verifying callback and then lets us adjust the options; in VerifyFull mode it rejects any attempt to replace the callback.
		string tlsHost = options.Host;
		builder.UseSslClientAuthenticationOptionsCallback(sslOptions => sslOptions.TargetHost = tlsHost);

		if (options.TlsTrust.Roots is { } roots)
			builder.UseRootCertificates(roots);

		// Npgsql insists on both providers. This library is asynchronous only: wrapping the async provider in a blocking call
		// would invite sync-over-async deadlocks, so the synchronous one fails loudly if anything ever reaches it.
		Func<CancellationToken, ValueTask<string>> passwordProvider = options.PasswordProvider;
		builder.UsePasswordProvider(
			passwordProvider: static _ => throw new InvalidOperationException("Opening a PostgreSQL connection synchronously is not supported; use the asynchronous API."),
			passwordProviderAsync: (_, cancellationToken) => passwordProvider(cancellationToken));

		return builder.Build();
	}

	/// <summary>
	/// TCP keep-alive on every connection. A connection that is kept for a person's session sits idle for minutes, and a firewall or a NAT drops a flow that says nothing for long.
	/// The operating system's own interval for the probes is hours; a minute keeps the flow alive and tells a dead one soon.
	/// </summary>
	private static void ConfigureKeepAlive(NpgsqlConnectionStringBuilder settings, bool dedicated)
	{
		settings.TcpKeepAlive = true;

		if (dedicated)
		{
			settings.TcpKeepAliveTime = DedicatedKeepAliveSeconds;
			settings.TcpKeepAliveInterval = DedicatedKeepAliveSeconds / 4;
		}
	}

	/// <summary>Mutable character budget shared by the result sets of one request.</summary>
	private sealed class Budget(long remaining)
	{
		public long Remaining { get; set; } = remaining;
	}
}
