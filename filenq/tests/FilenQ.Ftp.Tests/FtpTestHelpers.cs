// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;

namespace FilenQ.Ftp.Tests;

internal static class FtpTestHelpers
{
	/// <summary>Reads a listing to its end.</summary>
	public static async Task<List<FtpEntry>> ReadAsync(this IAsyncEnumerable<FtpEntry> source, CancellationToken cancellationToken = default)
	{
		List<FtpEntry> entries = [];

		await foreach (FtpEntry entry in source.WithCancellation(cancellationToken).ConfigureAwait(false))
			entries.Add(entry);

		return entries;
	}

	public static string[] Names(IEnumerable<FtpEntry> entries)
		=> [.. entries.Select(static entry => entry.Name).Order(StringComparer.Ordinal)];

	/// <summary>The names of what is in a local folder, sorted: the witness of what an operation left on the server.</summary>
	public static string[] LocalNames(string directory)
		=> [.. Directory.EnumerateFileSystemEntries(directory).Select(static path => Path.GetFileName(path)).Order(StringComparer.Ordinal)];

	/// <summary>The size of the largest file in a folder that matches <paramref name="pattern"/>: how far a transfer has come, seen by the one that holds the file, which is the witness that a test can trust.</summary>
	public static long LargestFile(string directory, string pattern)
		=> Directory.EnumerateFiles(directory, pattern).Select(static path => new FileInfo(path).Length).DefaultIfEmpty(0).Max();

	/// <summary>Waits until <paramref name="condition"/> holds, looking at it every few milliseconds.</summary>
	public static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout, string what, CancellationToken cancellationToken)
	{
		Stopwatch clock = Stopwatch.StartNew();

		while (!condition())
		{
			if (clock.Elapsed > timeout)
				throw new TimeoutException($"Waited {timeout} for: {what}");

			await Task.Delay(10, cancellationToken).ConfigureAwait(false);
		}
	}

	/// <summary>The commands that the server received that start with <paramref name="command"/>.</summary>
	public static string[] Received(FilenQ.TestSupport.FtpServerFixture server, string command)
		=> [.. server.ReadCommands().Where(line => line == command || line.StartsWith(command + " ", StringComparison.Ordinal))];
}
