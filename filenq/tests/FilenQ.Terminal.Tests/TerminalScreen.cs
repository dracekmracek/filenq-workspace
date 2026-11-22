// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;

namespace FilenQ.Terminal.Tests;

/// <summary>
/// The reading side of a terminal in a test: it pulls from the session, keeps what it has read, and hands it out up to a marker, so that a test can say
/// "wait until the program printed this". It holds raw bytes (a terminal's output is not text), and decodes only for the tests that compare text.
/// </summary>
internal sealed class TerminalScreen(ITerminalSession session)
{
	private readonly List<byte> _pending = [];
	private readonly byte[] _buffer = new byte[16 * 1024];

	/// <summary>Everything that was read so far, including what was handed out already.</summary>
	public long TotalBytes { get; private set; }

	/// <summary>True when the session's output has ended and every byte was read.</summary>
	public bool AtEnd { get; private set; }

	/// <summary>What was read but not handed out yet, as text.</summary>
	public string PendingText
		=> Encoding.UTF8.GetString([.. _pending]);

	/// <summary>Reads until <paramref name="marker"/> was printed and returns the output up to and including it; what follows stays for the next call.</summary>
	public async Task<string> ReadUntilAsync(string marker, TimeSpan timeout, CancellationToken cancellationToken)
		=> Encoding.UTF8.GetString(await ReadBytesUntilAsync(Encoding.UTF8.GetBytes(marker), timeout, cancellationToken).ConfigureAwait(false));

	/// <summary>Reads until <paramref name="marker"/> was printed and returns the output up to and including it; what follows stays for the next call.</summary>
	public async Task<byte[]> ReadBytesUntilAsync(byte[] marker, TimeSpan timeout, CancellationToken cancellationToken)
	{
		using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

		limit.CancelAfter(timeout);

		try
		{
			// What an earlier round searched is not searched again, but a marker may begin in it: a flood of megabytes must not be scanned once per read.
			int searched = 0;

			while (true)
			{
				int at = IndexOf(marker, Math.Max(0, searched - (marker.Length - 1)));

				if (at >= 0)
				{
					int end = at + marker.Length;
					byte[] result = [.. _pending.Take(end)];

					_pending.RemoveRange(0, end);

					return result;
				}

				if (AtEnd)
					throw new InvalidOperationException($"The output ended before '{Encoding.UTF8.GetString(marker)}' was printed. Read so far: {Describe(PendingText)}");

				searched = _pending.Count;

				await ReadMoreAsync(limit.Token).ConfigureAwait(false);
			}
		}
		catch (OperationCanceledException) when (limit.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
		{
			throw new TimeoutException($"'{Encoding.UTF8.GetString(marker)}' was not printed in {timeout}. Read so far: {Describe(PendingText)}");
		}
	}

	/// <summary>Reads until the output ends, and returns everything that was not handed out yet.</summary>
	public async Task<byte[]> ReadToEndAsync(TimeSpan timeout, CancellationToken cancellationToken)
	{
		using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

		limit.CancelAfter(timeout);

		try
		{
			while (!AtEnd)
				await ReadMoreAsync(limit.Token).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (limit.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
		{
			throw new TimeoutException($"The output did not end in {timeout}. Read so far: {Describe(PendingText)}");
		}

		byte[] result = [.. _pending];

		_pending.Clear();

		return result;
	}

	/// <summary>Reads once, waiting for at least a byte; what it got is kept for the marker searches.</summary>
	public async Task ReadMoreAsync(CancellationToken cancellationToken)
	{
		int read = await session.ReadAsync(_buffer, cancellationToken).ConfigureAwait(false);

		if (read is 0)
		{
			AtEnd = true;

			return;
		}

		TotalBytes += read;
		_pending.AddRange(_buffer.AsSpan(0, read));
	}

	private int IndexOf(byte[] marker, int from)
	{
		if (_pending.Count - from < marker.Length)
			return -1;

		ReadOnlySpan<byte> pending = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_pending)[from..];
		int at = pending.IndexOf(marker);

		return at < 0 ? -1 : from + at;
	}

	private static string Describe(string text)
		=> text.Length <= 400 ? text : string.Concat("…", text.AsSpan(text.Length - 400));
}
