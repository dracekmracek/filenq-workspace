// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Remote.Transfers;

/// <summary>
/// The speed of one transfer over its last few seconds: a number that follows what the link does now, not the average of an hour. It keeps a short ring of (time, bytes) samples; the
/// speed is the bytes between the oldest and the newest sample that are still in the window, over the time between them. Not thread safe: the queue's lock guards it.
/// </summary>
internal sealed class TransferSpeed
{
	/// <summary>How far back a sample counts.</summary>
	internal static readonly TimeSpan Window = TimeSpan.FromSeconds(5);

	/// <summary>Less than this between the oldest and the newest sample says nothing: a number from a few milliseconds jumps wildly.</summary>
	internal static readonly TimeSpan MinSpan = TimeSpan.FromMilliseconds(500);

	/// <summary>A report that comes sooner than this after the sample before the newest one replaces the newest: a fast link reports thousands of times a second, and the ring must still span the window.</summary>
	internal static readonly TimeSpan SampleInterval = TimeSpan.FromMilliseconds(100);

	private const int Capacity = 64;

	private readonly Sample[] _samples = new Sample[Capacity];
	private int _start;
	private int _count;

	/// <summary>Forgets everything: a new attempt starts counting again.</summary>
	public void Reset()
	{
		_start = 0;
		_count = 0;
	}

	/// <summary>Adds what the transfer has moved at <paramref name="timestamp"/> (a timestamp of <paramref name="time"/>).</summary>
	public void Add(TimeProvider time, long timestamp, long bytes)
	{
		Purge(time, timestamp);

		// A count that went back is another run (a retry of a folder starts at 0): the old samples say nothing about it.
		if (_count > 0 && bytes < At(_count - 1).Bytes)
			Reset();

		if (_count >= 2 && time.GetElapsedTime(At(_count - 2).Timestamp, timestamp) < SampleInterval)
		{
			_samples[(_start + _count - 1) % Capacity] = new Sample(timestamp, bytes);

			return;
		}

		if (_count == Capacity)
		{
			_start = (_start + 1) % Capacity;
			_count--;
		}

		_samples[(_start + _count) % Capacity] = new Sample(timestamp, bytes);
		_count++;
	}

	/// <summary>The speed in bytes per second at <paramref name="now"/>, or <see langword="null"/> when too little was moved or too little time has passed to say.</summary>
	public double? BytesPerSecond(TimeProvider time, long now)
	{
		Purge(time, now);

		if (_count < 2)
			return null;

		Sample first = At(0);
		Sample last = At(_count - 1);
		TimeSpan span = time.GetElapsedTime(first.Timestamp, last.Timestamp);

		return span < MinSpan ? null : (last.Bytes - first.Bytes) / span.TotalSeconds;
	}

	private Sample At(int index)
		=> _samples[(_start + index) % Capacity];

	private void Purge(TimeProvider time, long now)
	{
		while (_count > 0 && time.GetElapsedTime(At(0).Timestamp, now) > Window)
		{
			_start = (_start + 1) % Capacity;
			_count--;
		}
	}

	private readonly record struct Sample(long Timestamp, long Bytes);
}
