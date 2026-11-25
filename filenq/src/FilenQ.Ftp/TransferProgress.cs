// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Ftp;

/// <summary>
/// Hands progress to the caller at most once per interval (100 ms by default) and never backwards, however many threads report. Reports under a lock so that the order the caller sees is the order of
/// the values; the callback is expected to return quickly (a <see cref="Progress{T}"/> only posts). Every report, delivered or not, also counts as a sign of life for the watch over the transfer
/// (<see cref="LastActivity"/>).
/// </summary>
internal sealed class TransferProgress(IProgress<FtpTransferProgress>? target, TimeSpan interval, TimeProvider? time = null)
{
	/// <summary>How often progress is delivered at most.</summary>
	public static readonly TimeSpan DefaultInterval = TimeSpan.FromMilliseconds(100);

	private readonly TimeProvider _time = time ?? TimeProvider.System;
	private readonly Lock _gate = new();
	private long _baseOffset;
	private long? _total;
	private long _lastTimestamp;
	private long _lastReported = -1;
	private long _lastActivity = (time ?? TimeProvider.System).GetTimestamp();

	/// <summary>Says where the transfer starts and how big the whole is, once the transfer knows (a resumed transfer starts after what it already has).</summary>
	public void Begin(long baseOffset, long? total)
	{
		lock (_gate)
		{
			_baseOffset = baseOffset;
			_total = total;
		}
	}

	/// <summary>When data last moved, as a <see cref="TimeProvider.GetTimestamp"/> value. Readable from any thread.</summary>
	public long LastActivity
		=> Volatile.Read(ref _lastActivity);

	/// <summary>Counts the moment as a sign of life (the start of a transfer, before the first data).</summary>
	public void Touch()
		=> Volatile.Write(ref _lastActivity, _time.GetTimestamp());

	/// <summary>How long ago the last sign of life was.</summary>
	public TimeSpan Silence
		=> _time.GetElapsedTime(LastActivity);

	/// <param name="transferred">Bytes transferred by this call, not counting what a resumed transfer already had.</param>
	public void Report(long transferred)
	{
		Touch();

		if (target is null)
			return;

		lock (_gate)
		{
			long absolute = _baseOffset + transferred;

			if (absolute <= _lastReported)
				return;

			long now = _time.GetTimestamp();

			if (_lastReported >= 0 && _time.GetElapsedTime(_lastTimestamp, now) < interval)
				return;

			_lastTimestamp = now;
			_lastReported = absolute;
			target.Report(new FtpTransferProgress(absolute, _total));
		}
	}

	/// <summary>The start of a transfer, so that a resumed one shows where it continues.</summary>
	public void ReportNow(long transferred)
	{
		Touch();

		if (target is null)
			return;

		lock (_gate)
		{
			long absolute = _baseOffset + transferred;

			_lastTimestamp = _time.GetTimestamp();
			_lastReported = absolute;
			target.Report(new FtpTransferProgress(absolute, _total));
		}
	}

	/// <summary>The end of a transfer, always delivered, whatever the interval.</summary>
	public void ReportFinal(long absolute)
	{
		Touch();

		if (target is null)
			return;

		lock (_gate)
		{
			_lastReported = absolute;
			target.Report(new FtpTransferProgress(absolute, _total));
		}
	}
}
