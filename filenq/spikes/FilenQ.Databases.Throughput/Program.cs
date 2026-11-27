// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;
using FilenQ.Connections.HostKeys;
using FilenQ.Databases;
using FilenQ.Databases.Export;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Secrets;
using FilenQ.Remote;
using FilenQ.TestSupport;

return await ExportMeasurement.RunAsync(args);

/// <summary>Command-line options of the measurement.</summary>
internal sealed record MeasurementOptions(int Rows, int WideRows, int HugeMiB, int Rounds, int DelayMs, int LimitKiB, bool SkipReference)
{
	public const string Usage =
		"""
		Usage: FilenQ.Databases.Throughput [options]
		  --rows 5000000       rows of each of the two ordinary tables (a narrow one of three columns and a typical one of six)
		  --wide-rows 100000   rows of the table with a text of 4,096 characters in each row (0 skips the phase)
		  --huge-mib 256       size of the single text value that is exported alone (0 skips the phase)
		  --rounds 3           how often the export of the typical table is repeated
		  --delay-ms 0         one-way delay of a simulated link in milliseconds (0 and no limit: connect directly)
		  --limit-kib 0        speed limit of the simulated link in KiB/s (0: none)
		  --skip-reference     do not time PostgreSQL's own psql copying the same tables (the reference that tells how much of a number is the server's)
		""";

	public static bool TryParse(string[] args, [NotNullWhen(true)] out MeasurementOptions? options, [NotNullWhen(false)] out string? problem)
	{
		int rows = 5_000_000;
		int wide = 100_000;
		int huge = 256;
		int rounds = 3;
		int delayMs = 0;
		int limitKiB = 0;
		bool skipReference = false;
		options = null;
		problem = null;

		for (int i = 0; i < args.Length; i++)
		{
			string name = args[i];

			if (name is "--skip-reference")
			{
				skipReference = true;
				continue;
			}

			string? value = i + 1 < args.Length ? args[++i] : null;

			if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int number))
			{
				problem = $"{name} needs a non-negative whole number.";
				return false;
			}

			switch (name)
			{
				case "--rows": rows = number; break;
				case "--wide-rows": wide = number; break;
				case "--huge-mib": huge = number; break;
				case "--rounds": rounds = number; break;
				case "--delay-ms": delayMs = number; break;
				case "--limit-kib": limitKiB = number; break;
				default:
					problem = $"Unknown option {name}.";
					return false;
			}
		}

		if (rows < 1 || rounds < 1 || huge > 900)
		{
			problem = "--rows and --rounds must be at least 1, and --huge-mib at most 900 (a text value of PostgreSQL is at most 1 GiB).";
			return false;
		}

		options = new MeasurementOptions(rows, wide, huge, rounds, delayMs, limitKiB, skipReference);

		return true;
	}
}

/// <summary>Answers no question: the tool connects to a database that trusts its password and does not use SSH.</summary>
internal sealed class NoQuestions : IRemoteInteraction, IDatabaseInteraction
{
	public ValueTask<bool> ConfirmHostKeyAsync(HostKeyPrompt prompt, CancellationToken cancellationToken)
		=> throw Unexpected();

	public ValueTask<bool> ConfirmCertificateAsync(CertificatePrompt prompt, CancellationToken cancellationToken)
		=> throw Unexpected();

	public ValueTask<string?> RequestUserNameAsync(UserNamePrompt prompt, CancellationToken cancellationToken)
		=> throw Unexpected();

	public ValueTask<string?> RequestPasswordAsync(PasswordPrompt prompt, CancellationToken cancellationToken)
		=> throw Unexpected();

	public ValueTask<string?> RequestKeyPassphraseAsync(PassphrasePrompt prompt, CancellationToken cancellationToken)
		=> throw Unexpected();

	public ValueTask<IReadOnlyList<string>?> AnswerQuestionsAsync(QuestionsPrompt prompt, CancellationToken cancellationToken)
		=> throw Unexpected();

	public ValueTask<string?> RequestPasswordAsync(DatabasePasswordPrompt prompt, CancellationToken cancellationToken)
		=> throw Unexpected();

	private static InvalidOperationException Unexpected()
		=> new("The measurement was asked a question that it cannot answer.");
}

/// <summary>What one export cost, measured around the call and by sampling the process while it ran.</summary>
internal sealed record ExportCost(ExportResult Result, TimeSpan Wall, TimeSpan Cpu, long Allocated, int[] Collections, long WorkingSetBefore, long PeakWorkingSet, long PeakManagedHeap, List<double> Probes, long FileBytes, long WorkItems, int PeakThreads);

internal static class ExportMeasurement
{
	private const string Schema = "thr";
	private const double MiB = 1024.0 * 1024.0;

	public static async Task<int> RunAsync(string[] args)
	{
		if (args.Length > 0 && args[0] is "-h" or "--help")
		{
			Console.WriteLine(MeasurementOptions.Usage);
			return 0;
		}

		if (!MeasurementOptions.TryParse(args, out MeasurementOptions? options, out string? problem))
		{
			Console.Error.WriteLine(problem);
			Console.Error.WriteLine(MeasurementOptions.Usage);
			return 2;
		}

		using TempDirectory work = new("filenq-export-throughput");
		PostgreSqlFixture pg;

		try
		{
			pg = await PostgreSqlFixture.StartAsync();
		}
		catch (IntegrationPrerequisiteMissingException ex)
		{
			Console.Error.WriteLine(ex.Message);
			return 3;
		}

		await using (pg)
		{
			LinkSimulator? link = options.DelayMs > 0 || options.LimitKiB > 0
				? LinkSimulator.Start(pg.Port, options.LimitKiB * 1024L, TimeSpan.FromMilliseconds(options.DelayMs))
				: null;

			await using LinkSimulator? linkScope = link;
			int port = link?.Port ?? pg.Port;

			Console.WriteLine($"FilenQ.Databases export throughput on {Environment.OSVersion} ({RuntimeInformation.OSArchitecture}), {Environment.ProcessorCount} processors, .NET {Environment.Version}");
			Console.WriteLine("Server: a throwaway PostgreSQL on loopback with TLS (verify-full against its own authority), the tables unlogged. Numbers are what this machine does with the server in the same room: they show the client's own cost and flaws, not any network.");
			Console.WriteLine("Each export goes through SqlWorkbench.Exports like the dialog's: one connection of the pool, a read-only transaction, the default format (comma, CRLF, header, formulas guarded). Nothing here fails because of a number.");

			if (link is not null)
				Console.WriteLine($"Simulated link: {options.DelayMs} ms one way ({2 * options.DelayMs} ms round trip), {(options.LimitKiB > 0 ? $"{options.LimitKiB} KiB/s" : "no speed limit")}.");

			Console.WriteLine();

			Console.WriteLine($"server: {(await RunPsqlAsync(pg, PostgreSqlFixture.AdminUser, pg.AdminPassword, "select version()", TimeSpan.FromMinutes(1))).Trim()}");

			await PrepareAsync(pg, options);

			string authority = work.Combine("authority.pem");
			await File.WriteAllTextAsync(authority, pg.Pki.RootCertificatePem);

			Guid profileId = Guid.NewGuid();
			Guid endpointId = Guid.NewGuid();
			SecretRef passwordRef = new(profileId, endpointId, SecretPurpose.Password);

			PostgreSqlEndpoint endpoint = new()
			{
				Id = endpointId,
				Password = passwordRef,
				Name = "app",
				Host = "127.0.0.1",
				Port = port,
				UserName = PostgreSqlFixture.AppUser,
				Database = PostgreSqlFixture.DatabaseName,
				ServerName = PostgreSqlFixture.ServerName,
				RootCertificatePath = authority,
			};

			HostProfile profile = new()
			{
				Id = profileId,
				Name = "export-throughput",
				Address = "127.0.0.1",
				Endpoints = [endpoint],
			};

			InMemorySecretStore secrets = new();
			await secrets.SetAsync(passwordRef, pg.AppPassword, CancellationToken.None);

			NoQuestions questions = new();
			RemoteConnector remote = new(new InMemoryHostKeyStore(), secrets, questions);
			DatabaseConnector connector = new(remote, secrets, questions, _ => null);

			await using SqlWorkbench window = new(connector, profile, endpoint);

			if (await window.ConnectAsync() is not SqlConnectOutcome.Connected)
			{
				Console.Error.WriteLine("The window could not connect to the throwaway server.");
				return 4;
			}

			string folder = work.Combine("out");
			Directory.CreateDirectory(folder);

			CsvFormat guarded = new();
			CsvFormat unguarded = new() { GuardFormulas = false };

			Console.WriteLine();
			await MeasureAsync(window, "narrow table (3 columns)", "narrow", folder, guarded);

			for (int round = 1; round <= options.Rounds; round++)
				await MeasureAsync(window, $"typical table (6 columns), round {round}", "typical", folder, guarded);

			await MeasureAsync(window, "typical table, formula guard off", "typical", folder, unguarded);

			if (options.WideRows > 0)
				await MeasureAsync(window, "wide table (a text of 4,096 characters in each row)", "wide", folder, guarded);

			if (options.HugeMiB > 0)
				await MeasureAsync(window, $"one row with a text of {options.HugeMiB} MiB", "huge", folder, guarded);

			Console.WriteLine();
			await MeasureStopAsync(window, folder);

			Console.WriteLine();
			await MeasureResultWindowAsync(window);

			if (!options.SkipReference)
			{
				Console.WriteLine();
				Console.WriteLine("reference, PostgreSQL's psql copying the same tables to a file with the server formatting the CSV (what the server and libpq do alone; no guard, no limits, no progress, no part file):");

				foreach (string table in new[] { "narrow", "typical", "wide", "huge" })
				{
					if ((table is "wide" && options.WideRows < 1) || (table is "huge" && options.HugeMiB < 1))
						continue;

					await MeasureReferenceAsync(pg, port, table, Path.Combine(folder, table + ".reference.csv"));
				}
			}
		}

		return 0;
	}

	private static async Task PrepareAsync(PostgreSqlFixture pg, MeasurementOptions options)
	{
		long start = Stopwatch.GetTimestamp();

		string sql = $"""
			drop schema if exists {Schema} cascade;
			create schema {Schema};
			create unlogged table {Schema}.narrow as
				select g::bigint as id, (g % 1000)::int as n, date '2020-01-01' + (g % 3000) as d from generate_series(1, {options.Rows}) g;
			create unlogged table {Schema}.typical as
				select g::bigint as id,
				       'customer ' || (g % 100000) as name,
				       timestamptz '2026-01-01 00:00:00+00' + make_interval(secs => g % 31536000) as created,
				       ((g % 1000000)::numeric / 100) as amount,
				       (g % 3 = 0) as active,
				       case when g % 7 = 0 then null else md5(g::text) end as note
				from generate_series(1, {options.Rows}) g;
			create unlogged table {Schema}.wide as
				select g::int as id, repeat(md5(g::text), 128) as body from generate_series(1, {Math.Max(options.WideRows, 1)}) g;
			create unlogged table {Schema}.huge (id int, body text);
			alter table {Schema}.huge alter column body set storage external;
			insert into {Schema}.huge select 1, repeat('abcdefghijklmnopqrstuvwxyz012345', {Math.Max(options.HugeMiB, 1) * 32768});
			grant usage on schema {Schema} to {PostgreSqlFixture.AppUser};
			grant select on all tables in schema {Schema} to {PostgreSqlFixture.AppUser};
			""";

		await RunPsqlAsync(pg, PostgreSqlFixture.AdminUser, pg.AdminPassword, sql, TimeSpan.FromMinutes(30));

		string sizes = await RunPsqlAsync(
			pg,
			PostgreSqlFixture.AdminUser,
			pg.AdminPassword,
			$"select relname || ': ' || reltuples::bigint || ' rows, ' || pg_total_relation_size(oid) || ' bytes' from pg_class where relnamespace = '{Schema}'::regnamespace and relkind = 'r' order by relname",
			TimeSpan.FromMinutes(5));

		Console.WriteLine($"prepared in {Stopwatch.GetElapsedTime(start).TotalSeconds:F0} s (a count of rows that the server has not analyzed yet may read -1 or 0):");

		foreach (string line in sizes.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
			Console.WriteLine($"  {Schema}.{line}");
	}

	private static async Task MeasureAsync(SqlWorkbench window, string label, string relation, string folder, CsvFormat format)
	{
		string path = Path.Combine(folder, relation + ".csv");
		ExportCost cost = await ExportOnceAsync(window, relation, path, format);

		Console.WriteLine(Describe(label, cost));
	}

	private static async Task<ExportCost> ExportOnceAsync(SqlWorkbench window, string relation, string path, CsvFormat format)
	{
		GC.Collect();
		GC.WaitForPendingFinalizers();
		GC.Collect();

		using Process self = Process.GetCurrentProcess();
		self.Refresh();

		long workingSetBefore = self.WorkingSet64;
		TimeSpan cpuBefore = self.TotalProcessorTime;
		long allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
		long workItemsBefore = ThreadPool.CompletedWorkItemCount;
		int[] before = [GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2)];

		using CancellationTokenSource stop = new();
		Task<(long WorkingSet, long Heap, int Threads)> sampler = SampleAsync(stop.Token);
		Task<List<double>> prober = ProbeAsync(window, stop.Token);

		long start = Stopwatch.GetTimestamp();
		ExportResult result = await window.Exports.ExportTableAsync(Schema, relation, new ExportRequest(path) { Overwrite = true, Format = format });
		TimeSpan wall = Stopwatch.GetElapsedTime(start);

		await stop.CancelAsync();

		(long peakWorkingSet, long peakHeap, int peakThreads) = await sampler;
		List<double> probes = await prober;

		self.Refresh();

		TimeSpan cpu = self.TotalProcessorTime - cpuBefore;
		long allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
		long workItems = ThreadPool.CompletedWorkItemCount - workItemsBefore;
		int[] collections = [GC.CollectionCount(0) - before[0], GC.CollectionCount(1) - before[1], GC.CollectionCount(2) - before[2]];

		long fileBytes = File.Exists(path) ? new FileInfo(path).Length : 0;

		if (File.Exists(path))
			File.Delete(path);

		return new ExportCost(result, wall, cpu, allocated, collections, workingSetBefore, peakWorkingSet, peakHeap, probes, fileBytes, workItems, peakThreads);
	}

	/// <summary>Samples the working set of this process, its managed heap and the threads of its pool every 50 ms until it is told to stop.</summary>
	private static async Task<(long WorkingSet, long Heap, int Threads)> SampleAsync(CancellationToken stop)
	{
		using Process self = Process.GetCurrentProcess();
		using PeriodicTimer timer = new(TimeSpan.FromMilliseconds(50));
		long peakWorkingSet = 0;
		long peakHeap = 0;
		int peakThreads = 0;

		try
		{
			while (await timer.WaitForNextTickAsync(stop))
			{
				self.Refresh();
				peakWorkingSet = Math.Max(peakWorkingSet, self.WorkingSet64);
				peakHeap = Math.Max(peakHeap, GC.GetTotalMemory(forceFullCollection: false));
				peakThreads = Math.Max(peakThreads, ThreadPool.ThreadCount);
			}
		}
		catch (OperationCanceledException)
		{
			// The export is over.
		}

		return (peakWorkingSet, peakHeap, peakThreads);
	}

	/// <summary>Runs a statement of the window every 25 ms while the export runs and records how long each took: the window must not feel the export.</summary>
	private static async Task<List<double>> ProbeAsync(SqlWorkbench window, CancellationToken stop)
	{
		List<double> latencies = [];

		while (!stop.IsCancellationRequested)
		{
			long start = Stopwatch.GetTimestamp();
			SqlRun run = await window.RunAsync("select 1", CancellationToken.None);
			double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

			if (run.Outcome is SqlRunOutcome.Succeeded)
				latencies.Add(elapsed);

			try
			{
				await Task.Delay(25, stop);
			}
			catch (OperationCanceledException)
			{
				break;
			}
		}

		return latencies;
	}

	private static string Describe(string label, ExportCost cost)
	{
		ExportResult result = cost.Result;

		if (result.Outcome is not ExportOutcome.Completed)
			return $"{label}: the export did not complete: {result.Outcome} ({result.Failure?.Message})";

		double seconds = cost.Wall.TotalSeconds;
		double mib = cost.FileBytes / MiB;
		double rowsPerSecond = result.Rows / seconds;
		double cpuPerGiB = mib > 0 ? cost.Cpu.TotalSeconds / (mib / 1024.0) : 0;

		return $"{label}: {result.Rows:N0} rows, {mib:F0} MiB of CSV in {seconds:F1} s = {rowsPerSecond:N0} rows/s, {mib / seconds:F1} MiB/s; "
			+ $"client CPU {cost.Cpu.TotalSeconds:F1} s ({cpuPerGiB:F1} CPU-s per GiB); allocated {cost.Allocated / MiB:N0} MiB ({cost.Allocated / Math.Max(result.Rows, 1):N0} bytes per row); "
			+ $"thread pool: {cost.WorkItems:N0} work items ({(double)cost.WorkItems / Math.Max(result.Rows, 1):F2} per row), at most {cost.PeakThreads} threads; "
			+ $"collections {cost.Collections[0]}/{cost.Collections[1]}/{cost.Collections[2]}; peak working set {cost.PeakWorkingSet / MiB:N0} MiB (before: {cost.WorkingSetBefore / MiB:N0}), peak managed heap {cost.PeakManagedHeap / MiB:N0} MiB; "
			+ $"guarded cells {result.GuardedCells:N0}; the window's \"select 1\" during the export: {Summary(cost.Probes)}";
	}

	/// <summary>Starts a long export, stops it after two seconds and times how long it takes to end, and whether anything was left behind.</summary>
	private static async Task MeasureStopAsync(SqlWorkbench window, string folder)
	{
		string path = Path.Combine(folder, "stopped.csv");
		Task<ExportResult> running = window.Exports.ExportTableAsync(Schema, "typical", new ExportRequest(path) { Overwrite = true });

		if (await Task.WhenAny(running, Task.Delay(TimeSpan.FromSeconds(2))) == running)
		{
			ExportResult finished = await running;

			Console.WriteLine($"stop: not measured, the export of the typical table was over after {finished.Elapsed.TotalSeconds:F1} s ({finished.Outcome}), before the stop at 2 s; use more rows");
			File.Delete(path);

			return;
		}

		long start = Stopwatch.GetTimestamp();
		window.Exports.Cancel();
		ExportResult result = await running;
		double endedAfter = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

		string[] leftovers = Directory.GetFiles(folder, "*.filenq-part");

		Console.WriteLine(
			$"stop after 2 s of the typical table: {result.Outcome} {endedAfter:F0} ms after the stop, {result.Rows:N0} rows were read, the target exists: {File.Exists(path)}, part files left: {leftovers.Length}");
	}

	/// <summary>What a person waits for when a statement that reads a large table is run in the window: the rows the window keeps are read and the rest is not downloaded.</summary>
	private static async Task MeasureResultWindowAsync(SqlWorkbench window)
	{
		const int Runs = 20;

		Console.WriteLine($"result window: select * from a table, the window keeps 1,000 rows and cancels the rest ({Runs} runs after one that is not counted):");

		foreach (string relation in new[] { "narrow", "typical" })
		{
			List<double> times = [];
			long items = 0;
			long rows = 0;

			for (int run = 0; run <= Runs; run++)
			{
				long itemsBefore = ThreadPool.CompletedWorkItemCount;
				long start = Stopwatch.GetTimestamp();
				SqlRun result = await window.RunAsync($"select * from {Schema}.{relation}", CancellationToken.None);
				double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

				if (result.Outcome is not SqlRunOutcome.Succeeded)
				{
					Console.WriteLine($"  {relation}: the statement ended as {result.Outcome}: {result.Failure?.Message}");

					return;
				}

				rows = result.Result!.ResultSets[0].Rows.Count;

				if (run > 0)
				{
					times.Add(elapsed);
					items += ThreadPool.CompletedWorkItemCount - itemsBefore;
				}
			}

			Console.WriteLine($"  {relation}: {rows:N0} rows kept, {Summary(times)}; thread pool work items per run {items / Runs:N0}");
		}
	}

	private static async Task MeasureReferenceAsync(PostgreSqlFixture pg, int port, string table, string path)
	{
		string psql = Path.Combine(ToolLocator.PostgreSqlBinDirectory, OperatingSystem.IsWindows() ? "psql.exe" : "psql");
		string conninfo = $"host=127.0.0.1 port={port} dbname={PostgreSqlFixture.DatabaseName} user={PostgreSqlFixture.AppUser} sslmode=require";

		long start = Stopwatch.GetTimestamp();

		await ManagedProcess.RunAsync(
			psql,
			["-X", "-q", "-v", "ON_ERROR_STOP=1", "-d", conninfo, "-c", $"\\copy {Schema}.{table} to '{path}' with (format csv, header)"],
			TimeSpan.FromMinutes(30),
			environment: new Dictionary<string, string> { ["PGPASSWORD"] = pg.AppPassword, ["PGCONNECT_TIMEOUT"] = "10" });

		TimeSpan wall = Stopwatch.GetElapsedTime(start);
		double mib = new FileInfo(path).Length / MiB;

		File.Delete(path);

		Console.WriteLine($"  {table}: {mib:F0} MiB in {wall.TotalSeconds:F1} s = {mib / wall.TotalSeconds:F1} MiB/s");
	}

	private static Task<string> RunPsqlAsync(PostgreSqlFixture pg, string user, string password, string sql, TimeSpan timeout)
	{
		string psql = Path.Combine(ToolLocator.PostgreSqlBinDirectory, OperatingSystem.IsWindows() ? "psql.exe" : "psql");
		string conninfo = $"host=127.0.0.1 port={pg.Port} dbname={PostgreSqlFixture.DatabaseName} user={user} sslmode=require";

		return ManagedProcess.RunAsync(
			psql,
			["-X", "-q", "-t", "-A", "-v", "ON_ERROR_STOP=1", "-d", conninfo, "-c", sql],
			timeout,
			environment: new Dictionary<string, string> { ["PGPASSWORD"] = password, ["PGCONNECT_TIMEOUT"] = "10" });
	}

	private static string Summary(List<double> values)
	{
		if (values.Count == 0)
			return "no statement completed";

		List<double> sorted = [.. values];

		sorted.Sort();

		return $"median {sorted[sorted.Count / 2]:F1} ms, 99th percentile {sorted[(int)(0.99 * (sorted.Count - 1))]:F1} ms, largest {sorted[^1]:F1} ms ({sorted.Count} statements)";
	}
}
