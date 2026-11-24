// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using FilenQ.Sql.PostgreSql;
using Microsoft.Extensions.Logging;

namespace FilenQ.Databases.Export;

/// <summary>
/// One export from the start to the file: prepares the file, streams the rows into it as CSV and puts the file in place when all of it is written. It never throws for a failure of the request,
/// the file or the database; it tells how it ended in the result. It throws only for a request that is not valid, which is a mistake of the caller.
/// </summary>
internal static class ExportJob
{
	/// <summary>How often progress is reported while rows are written.</summary>
	internal static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(250);

	/// <summary>Runs an export.</summary>
	/// <param name="exporter">Where the rows come from.</param>
	/// <param name="source">What is exported.</param>
	/// <param name="sql">The statement, for a statement.</param>
	/// <param name="request">Where the file goes and how it is written.</param>
	/// <param name="onProgress">Told the rows and the bytes written so far, at most once in <see cref="ProgressInterval"/>; never with a lock of the caller held.</param>
	/// <param name="logger">Receives how it ended, never the path, the names or the values.</param>
	/// <param name="cancellationToken">Stops it; a stopped export keeps no file.</param>
	public static async Task<ExportResult> RunAsync(IDatabaseExporter exporter, ExportSource source, string? sql, ExportRequest request, Action<long, long>? onProgress, ILogger logger, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(exporter);
		ArgumentNullException.ThrowIfNull(source);
		ArgumentNullException.ThrowIfNull(request);
		ArgumentNullException.ThrowIfNull(logger);
		request.Validate();

		Stopwatch stopwatch = Stopwatch.StartNew();
		ExportFile? file = null;
		Run? run = null;

		ExportResult Ended(ExportOutcome outcome, ExportFailure? failure = null)
		{
			ExportResult result = new(outcome, run?.Rows ?? 0, run?.Sink?.BytesTotal ?? 0, run?.Writer?.GuardedCells ?? 0, stopwatch.Elapsed, failure);

			ExportLog.Ended(logger, source.Kind, outcome, result.Rows, result.Bytes, result.GuardedCells, stopwatch.ElapsedMilliseconds);

			return result;
		}

		try
		{
			file = ExportFile.Create(request.Path, request.Overwrite);
			run = new Run(file, request, onProgress);

			bool found = true;

			if (source.Kind is ExportSourceKind.Table)
				found = await exporter.StreamTableAsync(source.Schema!, source.Relation!, run.ConsumeAsync, request.StreamOptions, cancellationToken).ConfigureAwait(false);
			else
				await exporter.StreamStatementAsync(sql!, run.ConsumeAsync, request.StreamOptions, cancellationToken).ConfigureAwait(false);

			if (!found)
				return Failed(ExportFailureKind.TableMissing);

			if (run.NoColumns || run.Sink is null)
				return Failed(ExportFailureKind.NoColumns);

			// Only now: a failure while the stream is closed, which the file cannot know about, must not leave a file that looks whole.
			await run.Sink.CompleteAsync(cancellationToken).ConfigureAwait(false);
			await file.CommitAsync(cancellationToken).ConfigureAwait(false);

			return Ended(run.Outcome);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			return Ended(ExportOutcome.Canceled);
		}
		catch (PostgreSqlException ex)
		{
			ExportLog.Failed(logger, source.Kind, ExportFailureKind.SourceFailed);

			return Ended(ExportOutcome.Failed, ExportFailures.FromSource(ex));
		}
		catch (ArgumentException ex) when (ex.ParamName is "sql")
		{
			return Failed(ExportFailureKind.InvalidStatement);
		}
		catch (Exception ex) when (ExportFileErrors.Classify(ex) is { } kind)
		{
			// What the runtime said about the file is logged by its type and number, not by its words, which name the path.
			Exception cause = ex is ExportFileException { InnerException: { } inner } ? inner : ex;

			if (cause is not ExportFileException)
				ExportLog.FileFailed(logger, cause.GetType(), cause.HResult);

			return Failed(kind);
		}
#pragma warning disable CA1031 // An export that fails for a reason that was not foreseen must end as a failure that is told, and must not take down the window: it is logged by its type.
		catch (Exception ex)
		{
			ExportLog.Unexpected(logger, "An export", ex.GetType());

			return Failed(ExportFailureKind.Unexpected);
		}
#pragma warning restore CA1031
		finally
		{
			if (file is not null)
				await file.DisposeAsync().ConfigureAwait(false);
		}

		ExportResult Failed(ExportFailureKind kind)
		{
			ExportLog.Failed(logger, source.Kind, kind);

			return Ended(ExportOutcome.Failed, ExportFailures.For(kind));
		}
	}

	/// <summary>What one export holds while the rows go through it.</summary>
	private sealed class Run(ExportFile file, ExportRequest request, Action<long, long>? onProgress)
	{
		private long _lastProgress = Stopwatch.GetTimestamp();

		public Utf8Sink? Sink { get; private set; }

		public CsvWriter? Writer { get; private set; }

		public long Rows { get; private set; }

		public bool NoColumns { get; private set; }

		public ExportOutcome Outcome { get; private set; } = ExportOutcome.Completed;

		/// <summary>Writes the rows of the cursor; returns early, with the outcome of the limit that was reached, when more rows follow than may be written.</summary>
		public async Task ConsumeAsync(IPostgreSqlRowCursor cursor, CancellationToken cancellationToken)
		{
			IReadOnlyList<QueryColumn> columns = cursor.Columns;

			if (columns.Count is 0)
			{
				NoColumns = true;

				return;
			}

			bool[] guarded = new bool[columns.Count];

			for (int index = 0; index < guarded.Length; index++)
				guarded[index] = CsvWriter.CanHoldFormula(columns[index]);

			CsvFormat format = request.Format;
			ExportLimits limits = request.Limits;
			Utf8Sink sink = new(file.Stream);
			CsvWriter writer = new(sink, format);

			Sink = sink;
			Writer = writer;

			if (format.ByteOrderMark)
				sink.WriteByteOrderMark();

			if (format.IncludeHeader)
				await writer.WriteHeaderAsync(columns, cancellationToken).ConfigureAwait(false);

			while (await cursor.ReadRowAsync(cancellationToken).ConfigureAwait(false))
			{
				// The limits are checked against a row that is there, so that an export that ends exactly at a limit is complete, and one that has more is told so.
				if (Rows >= limits.MaxRows)
				{
					Outcome = ExportOutcome.StoppedAtRowLimit;

					return;
				}

				if (sink.BytesTotal >= limits.MaxBytes)
				{
					Outcome = ExportOutcome.StoppedAtByteLimit;

					return;
				}

				await writer.WriteRowAsync(cursor, guarded, cancellationToken).ConfigureAwait(false);

				Rows++;

				ReportProgress(sink);
			}
		}

		private void ReportProgress(Utf8Sink sink)
		{
			if (onProgress is null)
				return;

			long now = Stopwatch.GetTimestamp();

			if (Stopwatch.GetElapsedTime(_lastProgress, now) < ProgressInterval)
				return;

			_lastProgress = now;

			onProgress(Rows, sink.BytesTotal);
		}
	}
}
