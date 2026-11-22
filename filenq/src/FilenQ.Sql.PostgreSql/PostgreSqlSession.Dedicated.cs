// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Data;
using System.Diagnostics;
using Npgsql;

namespace FilenQ.Sql.PostgreSql;

/// <summary>
/// The part of the session that keeps one connection of its own (<see cref="PostgreSqlConnectionOptions.DedicatedConnection"/>). A pooled request gives its connection back
/// and forgets what it did to the server session; a dedicated one is the person's session, so a transaction, a <c>SET</c> and a temporary table last from one request to the
/// next, and what the session knows about the transaction is kept here.
/// </summary>
public sealed partial class PostgreSqlSession
{
	/// <summary>
	/// The savepoint that a request inside a transaction block runs in, which is the session's own: the names of a person's savepoints differ, and are left alone. Without it a
	/// request that fails, is stopped or is cut at a row limit would fail the whole block, and the person would lose what they did before it.
	/// </summary>
	private const string RequestSavepoint = "filenq_request";

	/// <summary>How long the session may spend finding out where the transaction stands, and putting it right, after a request. The person's own token is not used for it: it is the one that stopped the request.</summary>
	private static readonly TimeSpan s_settleTimeout = TimeSpan.FromSeconds(30);

	/// <summary>How long closing waits for a request that was told to stop. A request that does not stop must not keep the session open for ever.</summary>
	private static readonly TimeSpan s_closeWait = TimeSpan.FromSeconds(10);

	private const int ProbeCommandTimeoutSeconds = 10;

	private readonly SemaphoreSlim _requests = new(1, 1);
	private Dedicated? _dedicated;
	private int _transaction;
	private int _broken;

	/// <summary>
	/// Where the transaction of a session with a <see cref="PostgreSqlConnectionOptions.DedicatedConnection"/> stands, as far as the session knows after the last request. It is
	/// found out from the server when the request can have changed it in a way that the words of the request do not say; see <see cref="PostgreSqlTransactionState"/>.
	/// <see cref="PostgreSqlTransactionState.Idle"/> for a session that takes its connections from the pool, and for one whose connection was lost.
	/// </summary>
	public PostgreSqlTransactionState TransactionState
		=> (PostgreSqlTransactionState)Volatile.Read(ref _transaction);

	/// <summary>
	/// Whether the connection that the session keeps for itself was lost. A broken session refuses every request with <see cref="PostgreSqlFailureReason.ConnectionLost"/>: it never
	/// connects again by itself, because the transaction that was open on the lost connection is gone, and a request that quietly ran on a new one would run outside it.
	/// Always <see langword="false"/> for a session that takes its connections from the pool.
	/// </summary>
	public bool IsBroken
		=> Volatile.Read(ref _broken) is not 0;

	private async Task<PostgreSqlServerInfo> ConnectDedicatedAsync(CancellationToken cancellationToken)
	{
		await _requests.WaitAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			return (await EnsureDedicatedAsync(cancellationToken).ConfigureAwait(false)).Server;
		}
		finally
		{
			_ = _requests.Release();
		}
	}

	/// <summary>Opens the connection of the session if it has none yet. Called with the place in the line of requests held.</summary>
	private async Task<Dedicated> EnsureDedicatedAsync(CancellationToken cancellationToken)
	{
		if (_dedicated is { } existing)
		{
			if (existing.Connection.State is ConnectionState.Open)
				return existing;

			await MarkBrokenAsync(existing.Connection).ConfigureAwait(false);
		}

		if (IsBroken)
			throw new PostgreSqlException(PostgreSqlFailureReason.ConnectionLost, "The connection of this session was lost. A request needs a new session.");

		NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			(string? protocol, string? cipher) = await ReadServerReportedTlsAsync(connection, cancellationToken).ConfigureAwait(false);
			Dedicated opened = new(connection, new PostgreSqlServerInfo(connection.PostgreSqlVersion.ToString(), protocol, cipher));

			PostgreSqlLog.Connected(_logger, _options, opened.Server.ServerVersion, protocol);
			_dedicated = opened;

			return opened;
		}
		catch
		{
			await connection.DisposeAsync().ConfigureAwait(false);
			throw;
		}
	}

	/// <summary>
	/// Runs a request on the connection of the session, one at a time. Inside a transaction block the request runs in a savepoint of its own, so that a failure, a stop or a cut
	/// at a row limit undoes the request and not the block. A request that itself starts, ends or changes the block (<c>BEGIN</c>, <c>COMMIT</c>, <c>SAVEPOINT</c>) runs as it
	/// is, because inside a savepoint it would mean something else, or nothing.
	/// </summary>
	private async Task<QueryExecutionResult> ExecuteDedicatedAsync(string sql, QueryLimits limits, Stopwatch stopwatch, CancellationToken cancellationToken)
	{
		await _requests.WaitAsync(cancellationToken).ConfigureAwait(false);

		try
		{
			NpgsqlConnection connection = (await EnsureDedicatedAsync(cancellationToken).ConfigureAwait(false)).Connection;
			PostgreSqlTransactionState before = TransactionState;
			SqlTransactionWords words = SqlStatements.Scan(sql);
			bool wrapped = before is PostgreSqlTransactionState.InTransaction && !words.ControlsTransaction;
			QueryExecutionResult result;

			try
			{
				result = await RunOnConnectionAsync(connection, wrapped ? Wrap(sql) : sql, limits, stopwatch, cancellationToken).ConfigureAwait(false);
			}
			catch (Exception ex)
			{
				await SettleAsync(connection, before, words, wrapped, succeeded: false).ConfigureAwait(false);

				// The person's own stop stays a stop; anything else that ended a request on a connection that is gone is the loss of the session.
				if (IsBroken && ex is not OperationCanceledException)
					throw LostException(ex);

				throw;
			}

			// A result that was cut at a limit ended with the request canceled on the server.
			await SettleAsync(connection, before, words, wrapped, succeeded: !result.CanceledAfterLimit).ConfigureAwait(false);

			return result;
		}
		finally
		{
			_ = _requests.Release();
		}
	}

	/// <summary>
	/// The request, set between the savepoint and its release. The release is on a line of its own after a semicolon, so that a comment at the end of the person's text, or a
	/// missing semicolon, cannot swallow it. All of it travels in one go; the driver sends the statements one after the other without waiting.
	/// </summary>
	private static string Wrap(string sql)
		=> $"SAVEPOINT {RequestSavepoint};\n{sql}\n;RELEASE SAVEPOINT {RequestSavepoint}";

	/// <summary>
	/// What the transaction is after a request, and the savepoint put right if the request left the block failed inside it. Never throws: a session that cannot find out takes the
	/// careful side, a failed transaction, which only a rollback leaves; a connection that is gone breaks the session.
	/// </summary>
	private async Task SettleAsync(NpgsqlConnection connection, PostgreSqlTransactionState before, SqlTransactionWords words, bool wrapped, bool succeeded)
	{
		if (connection.State is not ConnectionState.Open)
		{
			await MarkBrokenAsync(connection).ConfigureAwait(false);
			return;
		}

		if (Predict(before, words, wrapped, succeeded) is { } known)
		{
			SetTransaction(known);
			return;
		}

		using CancellationTokenSource settling = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
		settling.CancelAfter(s_settleTimeout);

		try
		{
			PostgreSqlTransactionState actual = await ProbeAsync(connection, settling.Token).ConfigureAwait(false);

			// Only a block that the server reports as failed is put right. Rolling back to a savepoint that is not there would itself fail a block that is fine.
			if (wrapped && actual is PostgreSqlTransactionState.InFailedTransaction)
				actual = await RollBackToRequestSavepointAsync(connection, settling.Token).ConfigureAwait(false);

			SetTransaction(actual);
		}
		catch (Exception ex)
		{
			if (connection.State is not ConnectionState.Open)
			{
				await MarkBrokenAsync(connection).ConfigureAwait(false);
				return;
			}

			PostgreSqlLog.TransactionUnknown(_logger, ex.GetType());
			SetTransaction(PostgreSqlTransactionState.InFailedTransaction);
		}
	}

	/// <summary>What the transaction is after the request when the request alone says so; <see langword="null"/> when the server has to be asked.</summary>
	private static PostgreSqlTransactionState? Predict(PostgreSqlTransactionState before, SqlTransactionWords words, bool wrapped, bool succeeded)
	{
		// A request in its savepoint that ran to its release changed nothing about the block; one that did not has to be looked at.
		if (wrapped)
			return succeeded ? PostgreSqlTransactionState.InTransaction : null;

		// Outside a block each request is a transaction of its own, which ends with the request. In a failed block the server refuses what is not a rollback.
		if (!words.ControlsTransaction)
			return before;

		return succeeded ? words.StateAfterSuccess : null;
	}

	/// <summary>
	/// Asks the server whether a transaction block is open and whether it failed. <c>SET LOCAL</c> takes effect only inside a block, so a second request can see whether it did:
	/// the answer does not depend on which messages the person asked the server to send, and nothing is changed that matters. Two requests, because in one the first would still
	/// be inside the implicit transaction of the second.
	/// </summary>
	private static async Task<PostgreSqlTransactionState> ProbeAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
	{
		try
		{
			NpgsqlCommand set = new("SET LOCAL filenq.probe = 'on'", connection) { CommandTimeout = ProbeCommandTimeoutSeconds };
			await using (set.ConfigureAwait(false))
				_ = await set.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
		}
		catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.InFailedSqlTransaction)
		{
			return PostgreSqlTransactionState.InFailedTransaction;
		}

		NpgsqlCommand read = new("SELECT current_setting('filenq.probe', true)", connection) { CommandTimeout = ProbeCommandTimeoutSeconds };
		await using (read.ConfigureAwait(false))
		{
			object? value = await read.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);

			return value is "on" ? PostgreSqlTransactionState.InTransaction : PostgreSqlTransactionState.Idle;
		}
	}

	/// <summary>Undoes what the request did and leaves the block as it was before it. When the savepoint is not there, the block is what the server says it is.</summary>
	private static async Task<PostgreSqlTransactionState> RollBackToRequestSavepointAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
	{
		NpgsqlCommand command = new($"ROLLBACK TO SAVEPOINT {RequestSavepoint};\nRELEASE SAVEPOINT {RequestSavepoint}", connection) { CommandTimeout = ProbeCommandTimeoutSeconds };

		try
		{
			await using (command.ConfigureAwait(false))
				_ = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

			return PostgreSqlTransactionState.InTransaction;
		}
		catch (PostgresException)
		{
			return await ProbeAsync(connection, cancellationToken).ConfigureAwait(false);
		}
	}

	private void SetTransaction(PostgreSqlTransactionState state)
	{
		if ((PostgreSqlTransactionState)Interlocked.Exchange(ref _transaction, (int)state) != state)
			PostgreSqlLog.TransactionChanged(_logger, state);
	}

	/// <summary>The connection is gone, and the transaction with it. Closes what is left of it; the session refuses every request from now on.</summary>
	private async Task MarkBrokenAsync(NpgsqlConnection connection)
	{
		bool hadTransaction = TransactionState is not PostgreSqlTransactionState.Idle;

		_dedicated = null;
		Volatile.Write(ref _broken, 1);
		Volatile.Write(ref _transaction, (int)PostgreSqlTransactionState.Idle);
		PostgreSqlLog.ConnectionLost(_logger, hadTransaction);

		try
		{
			await connection.DisposeAsync().ConfigureAwait(false);
		}
		catch (Exception)
		{
			// The connection is broken already; closing it again has nothing more to say.
		}
	}

	/// <summary>The loss of the connection, with what the server said as it closed it when it said anything: an administrator ending the session, or a timeout of an idle transaction.</summary>
	private static PostgreSqlException LostException(Exception cause)
	{
		PostgresException? server = cause as PostgresException;

		return new PostgreSqlException(
			PostgreSqlFailureReason.ConnectionLost,
			server is null ? "The connection to the database was lost." : $"The server closed the connection: {server.MessageText}",
			server?.SqlState,
			cause);
	}

	/// <summary>Closes the connection of the session. A transaction that is still open is rolled back by the server as the connection ends.</summary>
	private async Task CloseDedicatedAsync()
	{
		if (!_options.DedicatedConnection || !await _requests.WaitAsync(s_closeWait).ConfigureAwait(false))
			return;

		try
		{
			if (_dedicated is not { } dedicated)
				return;

			_dedicated = null;

			if (TransactionState is not PostgreSqlTransactionState.Idle)
				PostgreSqlLog.ClosedInTransaction(_logger);

			try
			{
				await dedicated.Connection.DisposeAsync().ConfigureAwait(false);
			}
			catch (Exception)
			{
				// Closing is the end of the connection; the server rolls back what was not committed whatever happens here.
			}
		}
		finally
		{
			_ = _requests.Release();
		}
	}

	/// <summary>The connection that the session keeps, and what the server said about itself when it was opened.</summary>
	private sealed record Dedicated(NpgsqlConnection Connection, PostgreSqlServerInfo Server);
}
