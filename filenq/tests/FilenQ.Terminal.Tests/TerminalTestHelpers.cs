// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace FilenQ.Terminal.Tests;

internal static class TerminalTestHelpers
{
	/// <summary>How long a test waits for something that must happen. A bound, not a pace: tests that pass do not wait this long.</summary>
	public static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

	/// <summary>Types text as the person would: the terminal sends the bytes as they are.</summary>
	public static ValueTask TypeAsync(this ITerminalSession session, string text, CancellationToken cancellationToken)
		=> session.WriteAsync(Encoding.UTF8.GetBytes(text), cancellationToken);

	/// <summary>Types a line and presses Enter, which a terminal sends as a carriage return.</summary>
	public static ValueTask SendLineAsync(this ITerminalSession session, string line, CancellationToken cancellationToken)
		=> session.TypeAsync(line + "\r", cancellationToken);

	/// <summary>Opens the screen of a session whose program has printed its first line, and returns that line.</summary>
	public static async Task<string> ReadReadyAsync(this TerminalScreen screen, CancellationToken cancellationToken)
		=> await screen.ReadUntilAsync("\n", Patience, cancellationToken).ConfigureAwait(false);

	/// <summary>Asks the program for the size of its terminal and returns the answer, for example <c>30 100</c> for 100 columns and 30 rows.</summary>
	public static async Task<string> AskSizeAsync(this ITerminalSession session, TerminalScreen screen, CancellationToken cancellationToken)
	{
		await session.SendLineAsync("size", cancellationToken).ConfigureAwait(false);

		// What the terminal echoes of the typed line comes first, then the answer.
		_ = await screen.ReadUntilAsync("SIZE=", Patience, cancellationToken).ConfigureAwait(false);

		string rest = await screen.ReadUntilAsync("\r\n", Patience, cancellationToken).ConfigureAwait(false);

		return rest.TrimEnd('\r', '\n');
	}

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

	/// <summary>Waits until <paramref name="condition"/> holds, asking every so often (the question is a process that has to be started).</summary>
	public static async Task WaitUntilAsync(Func<Task<bool>> condition, TimeSpan timeout, string what, CancellationToken cancellationToken)
	{
		Stopwatch clock = Stopwatch.StartNew();

		while (!await condition().ConfigureAwait(false))
		{
			if (clock.Elapsed > timeout)
				throw new TimeoutException($"Waited {timeout} for: {what}");

			await Task.Delay(100, cancellationToken).ConfigureAwait(false);
		}
	}

	/// <summary>Whether a process with this id exists. Looking is all that is ever done to a process that a test did not start.</summary>
	public static bool IsProcessRunning(int processId)
	{
		try
		{
			using Process process = Process.GetProcessById(processId);

			return !process.HasExited;
		}
		catch (ArgumentException)
		{
			return false;
		}
	}

	public static int ParseProcessId(string line)
		=> int.Parse(line[(line.IndexOf('=', StringComparison.Ordinal) + 1)..].Trim(), CultureInfo.InvariantCulture);
}
