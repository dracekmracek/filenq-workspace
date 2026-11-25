// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using FilenQ.RemoteFiles;
using FilenQ.Sftp;
using FilenQ.TestSupport;

return await ThroughputMeasurement.RunAsync(args);

/// <summary>Command-line options of the measurement.</summary>
internal sealed record MeasurementOptions(int SizeMiB, int Rounds, int Entries, int SmallFiles, int SmallKiB, int BufferKiB, int Parallel, bool SkipCli, int DelayMs, int LimitKiB)
{
	public const string Usage =
		"""
		Usage: FilenQ.Sftp.Throughput [options]
		  --size-mib 256       size of the large file that is uploaded and downloaded
		  --rounds 3           how often each large transfer is repeated
		  --entries 10000      entries of the folder that is listed (0 skips the phase)
		  --small-files 500    number of small files transferred one by one and several at once (0 skips the phase)
		  --small-kib 4        size of each small file
		  --buffer-kib 32      SftpOptions.BufferSize
		  --parallel 8         transfers at once on one session in the small-file phase
		  --delay-ms 0         one-way delay of a simulated link in milliseconds (0 and no limit: connect directly); every operation is then also measured in round trips
		  --limit-kib 0        speed limit of the simulated link in KiB/s (0: none)
		  --skip-cli           do not time OpenSSH's own sftp on the same file (the reference that tells how much of a number is the server's)
		""";

	public static bool TryParse(string[] args, [NotNullWhen(true)] out MeasurementOptions? options, [NotNullWhen(false)] out string? problem)
	{
		int size = 256;
		int rounds = 3;
		int entries = 10_000;
		int small = 500;
		int smallKiB = 4;
		int buffer = 32;
		int parallel = 8;
		int delayMs = 0;
		int limitKiB = 0;
		bool skipCli = false;
		options = null;
		problem = null;

		for (int i = 0; i < args.Length; i++)
		{
			string name = args[i];

			if (name is "--skip-cli")
			{
				skipCli = true;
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
				case "--size-mib": size = number; break;
				case "--rounds": rounds = number; break;
				case "--entries": entries = number; break;
				case "--small-files": small = number; break;
				case "--small-kib": smallKiB = number; break;
				case "--buffer-kib": buffer = number; break;
				case "--parallel": parallel = number; break;
				case "--delay-ms": delayMs = number; break;
				case "--limit-kib": limitKiB = number; break;
				default:
					problem = $"Unknown option {name}.";
					return false;
			}
		}

		if (size < 1 || rounds < 1 || smallKiB < 1 || buffer < 4 || buffer > 1024 || parallel < 1)
		{
			problem = "Sizes, rounds, buffer (4 to 1024 KiB) and parallelism must be positive.";
			return false;
		}

		options = new MeasurementOptions(size, rounds, entries, small, smallKiB, buffer, parallel, skipCli, delayMs, limitKiB);
		return true;
	}
}

internal static class ThroughputMeasurement
{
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

		using TempDirectory work = new("filenq-sftp-throughput");
		SshdFixture sshd;

		try
		{
			sshd = await SshdFixture.StartAsync(new SshdFixtureOptions { EnableSftp = true });
		}
		catch (IntegrationPrerequisiteMissingException ex)
		{
			Console.Error.WriteLine(ex.Message);
			return 3;
		}

		await using (sshd)
		{
			// A simulated link sits in front of the server when a delay or a limit is asked for: the client talks to it and it paces the bytes.
			LinkSimulator? link = options.DelayMs > 0 || options.LimitKiB > 0
				? LinkSimulator.Start(sshd.Port, options.LimitKiB * 1024L, TimeSpan.FromMilliseconds(options.DelayMs))
				: null;

			await using LinkSimulator? linkScope = link;
			int port = link?.Port ?? sshd.Port;

			InMemoryHostKeyStore hostKeys = new();
			await hostKeys.AddAsync(new TrustedHostKey(new HostEndpoint("127.0.0.1", port), sshd.HostKey, DateTimeOffset.UtcNow), CancellationToken.None);

			SshConnectionOptions connection = new()
			{
				Host = "127.0.0.1",
				Port = port,
				UserName = sshd.UserName,
				Authentication = new PrivateKeyAuthentication(sshd.AuthorizedClientKeyPath),
				HostKeys = hostKeys,
				ConnectTimeout = TimeSpan.FromSeconds(10),
			};

			SftpOptions sftp = new() { BufferSize = options.BufferKiB * 1024 };

			Console.WriteLine($"FilenQ.Sftp throughput on {Environment.OSVersion} ({System.Runtime.InteropServices.RuntimeInformation.OSArchitecture}), {Environment.ProcessorCount} processors, .NET {Environment.Version}");
			Console.WriteLine("Server: a throwaway OpenSSH sshd on loopback. Numbers are what this machine does with the server in the same room: they show the client's own cost and flaws, not any network.");
			Console.WriteLine($"Buffer: {options.BufferKiB} KiB. Nothing here fails because of a number.");

			if (link is not null)
				Console.WriteLine($"Simulated link: {options.DelayMs} ms one way ({2 * options.DelayMs} ms round trip), {(options.LimitKiB > 0 ? $"{options.LimitKiB} KiB/s" : "no speed limit")}.");

			Console.WriteLine();

			await MeasureConnectAsync(connection, sftp);

			if (options.DelayMs > 0)
				await MeasureOperationsAsync(connection, sftp, work, options.DelayMs);

			if (options.Entries > 0)
				await MeasureListingAsync(connection, sftp, work, sshd, options);

			await MeasureLargeFileAsync(connection, sftp, work, sshd, options);

			if (options.SmallFiles > 0)
				await MeasureSmallFilesAsync(connection, sftp, work, options);
		}

		return 0;
	}

	private static async Task MeasureConnectAsync(SshConnectionOptions connection, SftpOptions sftp)
	{
		List<double> times = [];

		for (int i = 0; i < 5; i++)
		{
			long start = Stopwatch.GetTimestamp();
			await using SftpSession session = await SftpSession.ConnectAsync(connection, sftp);
			times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
		}

		Console.WriteLine($"connect (key exchange, host key check, login, SFTP subsystem): {Summary(times)} ms");
		Console.WriteLine();
	}

	/// <summary>What each operation costs in round trips: the time it takes over a link of a known delay, divided by the time of one round trip.</summary>
	private static async Task MeasureOperationsAsync(SshConnectionOptions connection, SftpOptions sftp, TempDirectory work, int delayMs)
	{
		const int Runs = 5;
		double roundTripMs = 2.0 * delayMs;
		string folder = work.Combine("ops");
		string listed = Path.Combine(folder, "listed");
		Directory.CreateDirectory(listed);

		for (int i = 0; i < 10; i++)
			File.WriteAllBytes(Path.Combine(listed, $"e{i}.dat"), []);

		byte[] content = new byte[4096];
		new Random(11).NextBytes(content);
		string source = work.Combine("ops-source.dat");
		File.WriteAllBytes(source, content);
		string editFolder = work.Combine("ops-edit");

		await using SftpSession session = await SftpSession.ConnectAsync(connection, sftp);

		async Task Time(string name, Func<int, Task> prepare, Func<int, Task> action)
		{
			List<double> times = [];

			for (int run = 0; run < Runs; run++)
			{
				await prepare(run);
				long start = Stopwatch.GetTimestamp();
				await action(run);
				times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
			}

			times.Sort();
			double median = times[Runs / 2];

			Console.WriteLine($"{name,-44} median {median,7:F0} ms = {median / roundTripMs,5:F1} round trips (smallest {times[0]:F0}, largest {times[^1]:F0})");
		}

		static Task Nothing(int run)
			=> Task.CompletedTask;

		Console.WriteLine($"operations over the simulated link ({roundTripMs:F0} ms per round trip; a 4 KiB file where a file is meant):");

		await Time("stat", Nothing, _ => session.StatAsync(folder));
		await Time("list 10 entries", Nothing, async run =>
		{
			await foreach (SftpEntry entry in session.ListAsync(listed))
				_ = entry;
		});
		await Time("create a folder", Nothing, run => session.CreateDirectoryAsync($"{folder}/made-{run}"));
		await Time("delete an empty folder", Nothing, run => session.DeleteAsync($"{folder}/made-{run}"));

		await Time("rename", run =>
		{
			File.WriteAllBytes(Path.Combine(folder, $"from-{run}.dat"), content);
			return Task.CompletedTask;
		}, run => session.RenameAsync($"{folder}/from-{run}.dat", $"{folder}/to-{run}.dat"));

		await Time("download a file", Nothing, run => session.DownloadFileAsync($"{folder}/to-{run}.dat", Path.Combine(work.Path, $"ops-down-{run}.dat")));
		await Time("upload a new file", Nothing, run => session.UploadFileAsync(source, $"{folder}/new-{run}.dat"));
		await Time("upload replacing a file", Nothing, run => session.UploadFileAsync(source, $"{folder}/new-{run}.dat", new SftpUploadOptions { Overwrite = true }));
		await Time("upload replacing a file, written directly", Nothing, run => session.UploadFileAsync(source, $"{folder}/new-{run}.dat", new SftpUploadOptions { Overwrite = true, WriteDirectly = true }));

		await Time("open a file for editing (download)", Nothing, async run =>
		{
			await using RemoteEditSession edit = await RemoteEditSession.OpenAsync(session, $"{folder}/new-{run}.dat", new RemoteEditOptions { WorkFolder = editFolder });
			_ = await edit.CloseAsync(discardChanges: true);
		});

		RemoteEditSession?[] edits = new RemoteEditSession?[Runs];

		await Time("save an edited file", async run =>
		{
			edits[run] = await RemoteEditSession.OpenAsync(session, $"{folder}/new-{run}.dat", new RemoteEditOptions { WorkFolder = editFolder });
			File.AppendAllText(edits[run]!.LocalPath, "x");
		}, run => edits[run]!.SaveAsync());

		foreach (RemoteEditSession? edit in edits)
		{
			if (edit is not null)
			{
				_ = await edit.CloseAsync(discardChanges: true);
				await edit.DisposeAsync();
			}
		}

		Console.WriteLine();
	}

	private static async Task MeasureListingAsync(SshConnectionOptions connection, SftpOptions sftp, TempDirectory work, SshdFixture sshd, MeasurementOptions options)
	{
		int entries = options.Entries;
		string folder = work.Combine("many");
		Directory.CreateDirectory(folder);

		for (int i = 0; i < entries; i++)
			File.WriteAllBytes(Path.Combine(folder, $"entry-{i:D7}.dat"), []);

		await using SftpSession session = await SftpSession.ConnectAsync(connection, sftp);

		for (int round = 1; round <= 3; round++)
		{
			GC.Collect();
			long allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
			long start = Stopwatch.GetTimestamp();
			double first = 0;
			int count = 0;

			await foreach (SftpEntry entry in session.ListAsync(folder))
			{
				if (count++ == 0)
					first = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

				_ = entry;
			}

			double total = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
			long allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;

			Console.WriteLine($"list {count:N0} entries, round {round}: first entry after {first:F0} ms, all after {total:F0} ms ({count / (total / 1000):N0} entries/s), {allocated / (double)count:F0} bytes allocated per entry");
		}

		if (!options.SkipCli)
			await MeasureOpenSshListingAsync(sshd, work, folder, entries);

		Console.WriteLine();
	}

	/// <summary>The reference for a listing: the same server and folder through OpenSSH's own client, once for a folder of one entry (what starting the program and logging in cost) and once for the big one.</summary>
	private static async Task MeasureOpenSshListingAsync(SshdFixture sshd, TempDirectory work, string folder, int entries)
	{
		string? sftpTool = FindSftp();

		if (sftpTool is null)
			return;

		string[] common = await CreateCliArgumentsAsync(sshd, work);
		string small = work.Combine("one");
		Directory.CreateDirectory(small);
		File.WriteAllBytes(Path.Combine(small, "only.dat"), []);

		foreach ((string path, string label) in new[] { (small, "1 entry (starting the program and logging in)"), (folder, $"{entries:N0} entries") })
		{
			string batchFile = work.Combine("batch-list.txt");
			await File.WriteAllTextAsync(batchFile, $"ls -1 \"{path}\"\n");

			long start = Stopwatch.GetTimestamp();
			_ = await ManagedProcess.RunAsync(sftpTool, [.. common, "-b", batchFile, $"{sshd.UserName}@127.0.0.1"], TimeSpan.FromMinutes(5));

			Console.WriteLine($"reference, OpenSSH sftp, ls -1 of {label}: {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0} ms");
		}
	}

	private static async Task<string[]> CreateCliArgumentsAsync(SshdFixture sshd, TempDirectory work)
	{
		string knownHosts = work.Combine("known_hosts");
		await File.WriteAllTextAsync(knownHosts, $"[127.0.0.1]:{sshd.Port} {sshd.HostKey.KeyType} {Convert.ToBase64String(sshd.HostKey.AsSpan())}\n");

		return
		[
			"-q", "-P", sshd.Port.ToString(CultureInfo.InvariantCulture), "-i", sshd.AuthorizedClientKeyPath, "-o", "IdentitiesOnly=yes", "-o", "BatchMode=yes",
			"-o", "StrictHostKeyChecking=yes", "-o", $"UserKnownHostsFile={knownHosts}", "-o", "GlobalKnownHostsFile=/dev/null",
		];
	}

	private static async Task MeasureLargeFileAsync(SshConnectionOptions connection, SftpOptions sftp, TempDirectory work, SshdFixture sshd, MeasurementOptions options)
	{
		long size = options.SizeMiB * 1024L * 1024L;
		string source = work.Combine("large.bin");
		byte[] expected = WriteRandomFile(source, size);
		Process self = Process.GetCurrentProcess();

		await using SftpSession session = await SftpSession.ConnectAsync(connection, sftp);

		for (int round = 1; round <= options.Rounds; round++)
		{
			string downloaded = work.Combine($"downloaded-{round}.bin");
			TimeSpan cpuBefore = CpuTime(self);
			long start = Stopwatch.GetTimestamp();
			await session.DownloadFileAsync(source, downloaded);
			double seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
			TimeSpan cpu = CpuTime(self) - cpuBefore;

			Console.WriteLine($"download {options.SizeMiB} MiB, round {round}: {options.SizeMiB / seconds:F0} MiB/s ({seconds:F2} s, {cpu.TotalSeconds:F2} CPU-s in this process, {cpu.TotalSeconds / (options.SizeMiB / 1024.0):F1} CPU-s per GiB)");

			if (!CryptographicOperations.FixedTimeEquals(Sha256(downloaded), expected))
				Console.WriteLine("  !! the downloaded file differs from the original");

			File.Delete(downloaded);
		}

		await MeasureResumedDownloadAsync(session, source, work, options, expected);

		for (int round = 1; round <= options.Rounds; round++)
		{
			string target = work.Combine($"uploaded-{round}.bin");
			TimeSpan cpuBefore = CpuTime(self);
			long start = Stopwatch.GetTimestamp();
			await session.UploadFileAsync(source, target);
			double seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
			TimeSpan cpu = CpuTime(self) - cpuBefore;

			Console.WriteLine($"upload {options.SizeMiB} MiB, round {round}: {options.SizeMiB / seconds:F0} MiB/s ({seconds:F2} s, {cpu.TotalSeconds:F2} CPU-s in this process, {cpu.TotalSeconds / (options.SizeMiB / 1024.0):F1} CPU-s per GiB)");

			if (!CryptographicOperations.FixedTimeEquals(Sha256(target), expected))
				Console.WriteLine("  !! the uploaded file differs from the original");

			File.Delete(target);
		}

		if (!options.SkipCli)
			await MeasureOpenSshAsync(sshd, work, source, options);

		Console.WriteLine();
	}

	/// <summary>A download that was stopped half way and is continued: the rest is read with a plain read loop, not the library's pipelined download, so it may be slower.</summary>
	private static async Task MeasureResumedDownloadAsync(SftpSession session, string source, TempDirectory work, MeasurementOptions options, byte[] expected)
	{
		string target = work.Combine("resumed.bin");
		long half = options.SizeMiB * 1024L * 1024L / 2;
		using CancellationTokenSource stop = new();

		try
		{
			await session.DownloadFileAsync(source, target, progress: new Callback(p =>
			{
				if (p.BytesTransferred >= half)
					stop.Cancel();
			}), cancellationToken: stop.Token);
		}
		catch (OperationCanceledException)
		{
			// As intended.
		}

		long start = Stopwatch.GetTimestamp();
		SftpDownloadResult result = await session.DownloadFileAsync(source, target);
		double seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
		double rest = (result.Bytes - result.ResumedFromBytes) / (1024.0 * 1024.0);

		Console.WriteLine($"download continued from {result.ResumedFromBytes / (1024.0 * 1024.0):F0} MiB: the remaining {rest:F0} MiB at {rest / seconds:F0} MiB/s ({seconds:F2} s)");

		if (!CryptographicOperations.FixedTimeEquals(Sha256(target), expected))
			Console.WriteLine("  !! the continued file differs from the original");

		File.Delete(target);
	}

	private sealed class Callback(Action<SftpTransferProgress> handler) : IProgress<SftpTransferProgress>
	{
		public void Report(SftpTransferProgress value)
			=> handler(value);
	}

	private static async Task MeasureOpenSshAsync(SshdFixture sshd, TempDirectory work, string source, MeasurementOptions options)
	{
		string? sftpTool = FindSftp();

		if (sftpTool is null)
		{
			Console.WriteLine("OpenSSH's sftp was not found; no reference.");
			return;
		}

		string[] common = await CreateCliArgumentsAsync(sshd, work);

		for (int round = 1; round <= options.Rounds; round++)
		{
			string batchFile = work.Combine("batch.txt");
			string target = work.Combine($"cli-{round}.bin");
			await File.WriteAllTextAsync(batchFile, $"get \"{source}\" \"{target}\"\nput \"{source}\" \"{target}.up\"\n");

			long start = Stopwatch.GetTimestamp();
			_ = await ManagedProcess.RunAsync(sftpTool, [.. common, "-b", batchFile, $"{sshd.UserName}@127.0.0.1"], TimeSpan.FromMinutes(5));
			double seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;

			Console.WriteLine($"reference, OpenSSH sftp, get and put of {options.SizeMiB} MiB each, round {round}: {2 * options.SizeMiB / seconds:F0} MiB/s together ({seconds:F2} s)");
			File.Delete(target);
			File.Delete(target + ".up");
		}
	}

	private static async Task MeasureSmallFilesAsync(SshConnectionOptions connection, SftpOptions sftp, TempDirectory work, MeasurementOptions options)
	{
		string folder = work.Combine("small");
		Directory.CreateDirectory(folder);
		byte[] content = new byte[options.SmallKiB * 1024];
		new Random(7).NextBytes(content);

		for (int i = 0; i < options.SmallFiles; i++)
			File.WriteAllBytes(Path.Combine(folder, $"s-{i:D5}.dat"), content);

		string local = work.Combine("small-local");
		Directory.CreateDirectory(local);

		await using SftpSession session = await SftpSession.ConnectAsync(connection, sftp);

		long start = Stopwatch.GetTimestamp();

		for (int i = 0; i < options.SmallFiles; i++)
			await session.DownloadFileAsync($"{folder}/s-{i:D5}.dat", Path.Combine(local, $"d-{i:D5}.dat"));

		double seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
		Console.WriteLine($"{options.SmallFiles:N0} small files of {options.SmallKiB} KiB, downloaded one after another: {options.SmallFiles / seconds:F0} files/s ({seconds:F2} s)");

		start = Stopwatch.GetTimestamp();

		for (int i = 0; i < options.SmallFiles; i++)
			await session.UploadFileAsync(Path.Combine(local, $"d-{i:D5}.dat"), $"{folder}/u-{i:D5}.dat");

		seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
		Console.WriteLine($"{options.SmallFiles:N0} small files of {options.SmallKiB} KiB, uploaded one after another: {options.SmallFiles / seconds:F0} files/s ({seconds:F2} s)");

		start = Stopwatch.GetTimestamp();
		await Parallel.ForEachAsync(Enumerable.Range(0, options.SmallFiles), new ParallelOptions { MaxDegreeOfParallelism = options.Parallel }, async (i, token) =>
			await session.DownloadFileAsync($"{folder}/s-{i:D5}.dat", Path.Combine(local, $"p-{i:D5}.dat"), cancellationToken: token));

		seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
		Console.WriteLine($"{options.SmallFiles:N0} small files, downloaded {options.Parallel} at a time on one session: {options.SmallFiles / seconds:F0} files/s ({seconds:F2} s)");

		start = Stopwatch.GetTimestamp();
		await Parallel.ForEachAsync(Enumerable.Range(0, options.SmallFiles), new ParallelOptions { MaxDegreeOfParallelism = options.Parallel }, async (i, token) =>
			await session.UploadFileAsync(Path.Combine(local, $"p-{i:D5}.dat"), $"{folder}/q-{i:D5}.dat", cancellationToken: token));

		seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
		Console.WriteLine($"{options.SmallFiles:N0} small files, uploaded {options.Parallel} at a time on one session: {options.SmallFiles / seconds:F0} files/s ({seconds:F2} s)");
		Console.WriteLine();
	}

	private static string? FindSftp()
	{
		string name = OperatingSystem.IsWindows() ? "sftp.exe" : "sftp";

		foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
		{
			string candidate = Path.Combine(directory, name);

			if (File.Exists(candidate))
				return candidate;
		}

		return null;
	}

	private static TimeSpan CpuTime(Process process)
	{
		process.Refresh();
		return process.TotalProcessorTime;
	}

	private static byte[] WriteRandomFile(string path, long length)
	{
		Random random = new(42);
		byte[] block = new byte[1024 * 1024];

		using FileStream stream = new(path, FileMode.Create, FileAccess.Write, FileShare.None);
		using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

		for (long written = 0; written < length;)
		{
			int count = (int)Math.Min(block.Length, length - written);
			random.NextBytes(block.AsSpan(0, count));
			stream.Write(block, 0, count);
			hash.AppendData(block, 0, count);
			written += count;
		}

		return hash.GetHashAndReset();
	}

	private static byte[] Sha256(string path)
	{
		using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
		return SHA256.HashData(stream);
	}

	private static string Summary(List<double> values)
	{
		values.Sort();
		return $"median {values[values.Count / 2]:F0}, smallest {values[0]:F0}, largest {values[^1]:F0}";
	}
}
