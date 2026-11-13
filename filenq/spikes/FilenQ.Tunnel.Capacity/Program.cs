// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using FilenQ.TestSupport;

return await CapacityMeasurement.RunAsync(args);

/// <summary>Command-line options of the measurement.</summary>
internal sealed record MeasurementOptions(IReadOnlyList<int> Bursts, int Rounds, int LiveConnections, int PayloadBytes, int? MinThreads)
{
	public const string Usage =
		"""
		Usage: FilenQ.Tunnel.Capacity [options]
		  --bursts 4,8,12,20,40,80   sizes of the bursts of simultaneous connections ("none" skips the phase)
		  --rounds 5                 how often each burst size is repeated
		  --live 30                  connections held open one after another (0 skips the phase)
		  --payload-bytes 16384      bytes each burst connection sends and must get back
		  --min-threads N            raise the thread pool's minimum worker thread count first

		The two phases change the thread pool for each other: whatever runs second starts with the threads the first one
		created. Run them in separate processes (--live 0 for the bursts, --bursts none for the live connections) when the
		numbers are to be compared.
		""";

	public static bool TryParse(string[] args, [NotNullWhen(true)] out MeasurementOptions? options, [NotNullWhen(false)] out string? problem)
	{
		List<int> bursts = [4, 8, 12, 20, 40, 80];
		int rounds = 5;
		int live = 30;
		int payload = 16 * 1024;
		int? minThreads = null;
		options = null;
		problem = null;

		for (int i = 0; i < args.Length; i += 2)
		{
			string name = args[i];
			string? value = i + 1 < args.Length ? args[i + 1] : null;

			switch (name)
			{
				case "--bursts" when TryParseList(value, out List<int>? list):
					bursts = list;
					break;
				case "--rounds" when TryParsePositive(value, out int parsedRounds):
					rounds = parsedRounds;
					break;
				case "--live" when TryParseNonNegative(value, out int parsedLive):
					live = parsedLive;
					break;
				case "--payload-bytes" when TryParsePositive(value, out int parsedPayload):
					payload = parsedPayload;
					break;
				case "--min-threads" when TryParsePositive(value, out int parsedMin):
					minThreads = parsedMin;
					break;
				default:
					problem = $"Unknown option or invalid value: {name} {value}";
					return false;
			}
		}

		if (bursts.Count == 0 && live == 0)
		{
			problem = "Nothing to measure: both phases are skipped.";
			return false;
		}

		options = new MeasurementOptions(bursts, rounds, live, payload, minThreads);
		return true;
	}

	private static bool TryParsePositive(string? text, out int value)
		=> int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value > 0;

	private static bool TryParseNonNegative(string? text, out int value)
		=> int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);

	private static bool TryParseList(string? text, [NotNullWhen(true)] out List<int>? values)
	{
		values = null;

		if (text is null)
			return false;

		if (text == "none")
		{
			values = [];
			return true;
		}

		List<int> parsed = [];

		foreach (string part in text.Split(','))
		{
			if (!TryParsePositive(part, out int value))
				return false;

			parsed.Add(value);
		}

		values = parsed;
		return true;
	}
}

internal static class CapacityMeasurement
{
	private const string Succeeded = "ok";

	private static readonly TimeSpan EchoTimeout = TimeSpan.FromSeconds(20);

	public static async Task<int> RunAsync(string[] args)
	{
		if (args.Contains("--help") || args.Contains("-h"))
		{
			Console.WriteLine(MeasurementOptions.Usage);
			return 0;
		}

		if (!MeasurementOptions.TryParse(args, out MeasurementOptions? options, out string? problem))
		{
			Console.Error.WriteLine(problem);
			Console.Error.WriteLine(MeasurementOptions.Usage);
			return 64;
		}

		if (options.MinThreads is int minimum)
		{
			ThreadPool.GetMinThreads(out _, out int minimumCompletionPortThreads);

			if (!ThreadPool.SetMinThreads(minimum, minimumCompletionPortThreads))
			{
				Console.Error.WriteLine("The thread pool refused the requested minimum thread count.");
				return 1;
			}
		}

		using CancellationTokenSource cancellation = new();
		ConsoleCancelEventHandler onCancel = (_, e) =>
		{
			e.Cancel = true;
			cancellation.Cancel();
		};

		Console.CancelKeyPress += onCancel;

		try
		{
			return await MeasureAsync(options, cancellation.Token);
		}
		finally
		{
			Console.CancelKeyPress -= onCancel;
		}
	}

	private static async Task<int> MeasureAsync(MeasurementOptions options, CancellationToken cancellationToken)
	{
		await using TcpEchoServer echo = new();
		SshdFixture? started = await TryStartServerAsync(echo.Port);

		if (started is null)
			return 2;

		await using SshdFixture sshd = started;

		InMemoryHostKeyStore store = new();
		await store.AddAsync(new TrustedHostKey(new HostEndpoint("127.0.0.1", sshd.Port), sshd.HostKey, DateTimeOffset.UtcNow), cancellationToken);

		SshTunnelOptions tunnelOptions = new()
		{
			Host = "127.0.0.1",
			Port = sshd.Port,
			UserName = sshd.UserName,
			Authentication = new PrivateKeyAuthentication(sshd.AuthorizedClientKeyPath),
			HostKeys = store,
			RemoteHost = "127.0.0.1",
			RemotePort = echo.Port,
			ConnectTimeout = TimeSpan.FromSeconds(10),
		};

		await using SshTunnel tunnel = await SshTunnel.StartAsync(tunnelOptions, cancellationToken);

		PrintHeader(options);

		try
		{
			if (options.Bursts.Count > 0)
				await MeasureBurstsAsync(tunnel.LocalEndPoint, options, cancellationToken);

			if (options.LiveConnections > 0)
				await MeasureLiveConnectionsAsync(tunnel.LocalEndPoint, options.LiveConnections, cancellationToken);
		}
		catch (OperationCanceledException)
		{
			Console.WriteLine("Interrupted.");
		}

		Console.WriteLine($"Tunnel state at the end: {tunnel.State}");
		return 0;
	}

	private static async Task<SshdFixture?> TryStartServerAsync(int allowedPort)
	{
		try
		{
			return await SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [allowedPort] });
		}
		catch (IntegrationPrerequisiteMissingException ex)
		{
			Console.Error.WriteLine("This measurement needs OpenSSH (sshd and ssh-keygen) on this machine: " + ex.Message);
			return null;
		}
	}

	private static void PrintHeader(MeasurementOptions options)
	{
		ThreadPool.GetMinThreads(out int minimumWorkers, out _);
		string? sshNet = typeof(Renci.SshNet.SshClient).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

		Console.WriteLine("FilenQ tunnel capacity measurement");
		Console.WriteLine($"  system:        {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture}), {RuntimeInformation.FrameworkDescription}");
		Console.WriteLine($"  SSH.NET:       {sshNet}");
		Console.WriteLine($"  processors:    {Environment.ProcessorCount}");
		Console.WriteLine($"  thread pool:   minimum worker threads {minimumWorkers}{(options.MinThreads is null ? " (default)" : " (raised with --min-threads)")}");
		Console.WriteLine("  server:        a throwaway OpenSSH sshd on loopback; the destination is a loopback echo server");

		if (options.Bursts.Count > 0 && options.LiveConnections > 0)
			Console.WriteLine("  note:          both phases run in this process; the second starts with the thread pool the first one left behind");

		Console.WriteLine();
	}

	private static async Task MeasureBurstsAsync(IPEndPoint endpoint, MeasurementOptions options, CancellationToken cancellationToken)
	{
		Console.WriteLine($"Bursts of simultaneous connections; each sends {options.PayloadBytes} random bytes and must get them back:");
		Console.WriteLine("  burst round   total ms  succeeded  failures");

		List<(int Burst, int Attempted, int Failed, int RoundsWithFailures, long SlowestMilliseconds)> summary = [];

		foreach (int burst in options.Bursts)
		{
			int attempted = 0;
			int failed = 0;
			int roundsWithFailures = 0;
			long slowest = 0;

			for (int round = 1; round <= options.Rounds; round++)
			{
				Stopwatch stopwatch = Stopwatch.StartNew();
				string[] outcomes = await Task.WhenAll(Enumerable.Range(0, burst).Select(_ => EchoOnceAsync(endpoint, options.PayloadBytes, cancellationToken)));
				long elapsed = stopwatch.ElapsedMilliseconds;

				string[] failures = [.. outcomes.Where(static o => o != Succeeded)];
				string failureText = string.Join(", ", failures.GroupBy(static f => f).Select(static g => $"{g.Key} x{g.Count()}"));

				Console.WriteLine($"  {burst,5} {round,5} {elapsed,10} {outcomes.Length - failures.Length,4}/{burst,-4}  {failureText}");

				attempted += burst;
				failed += failures.Length;
				roundsWithFailures += failures.Length > 0 ? 1 : 0;
				slowest = Math.Max(slowest, elapsed);

				// Let SSH.NET finish closing the previous channels before the next burst starts.
				await Task.Delay(TimeSpan.FromMilliseconds(750), cancellationToken);
			}

			summary.Add((burst, attempted, failed, roundsWithFailures, slowest));
		}

		Console.WriteLine();
		Console.WriteLine("Summary per burst size:");
		Console.WriteLine("  burst  rounds with failures  connections failed  slowest round (ms)");

		foreach ((int burst, int attempted, int failed, int roundsWithFailures, long slowest) in summary)
			Console.WriteLine($"  {burst,5}  {roundsWithFailures,6} of {options.Rounds,-8}  {failed,6} of {attempted,-8}  {slowest,10}");

		Console.WriteLine();
	}

	private static async Task MeasureLiveConnectionsAsync(IPEndPoint endpoint, int count, CancellationToken cancellationToken)
	{
		Console.WriteLine("Connections held open one after another; the first 64 bytes sent on each must come back:");
		Console.WriteLine("   open  first echo ms  thread pool threads");

		List<TcpClient> live = [];
		byte[] ping = new byte[64];
		byte[] pong = new byte[ping.Length];
		int slow = 0;
		long slowest = 0;

		try
		{
			for (int i = 1; i <= count; i++)
			{
				Stopwatch stopwatch = Stopwatch.StartNew();
				TcpClient client = new();
				live.Add(client);

				using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
				timeout.CancelAfter(EchoTimeout);

				await client.ConnectAsync(endpoint, timeout.Token);
				NetworkStream stream = client.GetStream();
				await stream.WriteAsync(ping, timeout.Token);
				await stream.ReadExactlyAsync(pong, timeout.Token);

				long elapsed = stopwatch.ElapsedMilliseconds;
				slow += elapsed >= 100 ? 1 : 0;
				slowest = Math.Max(slowest, elapsed);
				Console.WriteLine($"  {i,5}  {elapsed,13}  {ThreadPool.ThreadCount,19}");
			}

			Console.WriteLine($"  {slow} of {count} connections needed 100 ms or more for the first echo; the slowest needed {slowest} ms; {ThreadPool.ThreadCount} thread pool threads exist now.");
		}
		catch (Exception ex) when (IsMeasuredFailure(ex, cancellationToken))
		{
			Console.WriteLine($"  connection {live.Count} failed: {Describe(ex)}");
		}
		finally
		{
			foreach (TcpClient client in live)
				client.Dispose();
		}

		Console.WriteLine();
	}

	private static async Task<string> EchoOnceAsync(IPEndPoint endpoint, int length, CancellationToken cancellationToken)
	{
		try
		{
			using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			timeout.CancelAfter(EchoTimeout);

			using TcpClient client = new();
			await client.ConnectAsync(endpoint, timeout.Token);
			NetworkStream stream = client.GetStream();

			byte[] payload = RandomNumberGenerator.GetBytes(length);
			byte[] echoed = new byte[length];

			// Write and read concurrently so a large payload cannot deadlock on full socket buffers.
			Task write = stream.WriteAsync(payload, timeout.Token).AsTask();
			await stream.ReadExactlyAsync(echoed, timeout.Token);
			await write;

			return payload.AsSpan().SequenceEqual(echoed) ? Succeeded : "wrong bytes";
		}
		catch (Exception ex) when (IsMeasuredFailure(ex, cancellationToken))
		{
			return Describe(ex);
		}
	}

	/// <summary>A failure of one connection is a result; the user's own cancellation is not.</summary>
	private static bool IsMeasuredFailure(Exception exception, CancellationToken userCancellation)
		=> exception is IOException or SocketException || (exception is OperationCanceledException && !userCancellation.IsCancellationRequested);

	private static string Describe(Exception exception)
		=> exception.InnerException is null
			? exception.GetType().Name
			: exception.GetType().Name + "/" + exception.InnerException.GetType().Name;
}
