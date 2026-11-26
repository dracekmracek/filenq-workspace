// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.NetworkTools.Tests;

/// <summary>A clock that stands at one moment: what the validity of a certificate is compared with in a test.</summary>
internal sealed class ClockAt(DateTimeOffset now) : TimeProvider
{
	public override DateTimeOffset GetUtcNow()
		=> now;
}

/// <summary>
/// A clock that moves only when a test moves it, so that a duration which the tool measures can be asserted exactly. With a step, every reading of the timestamp moves it by that step as well:
/// what the tool measures between two readings (with nothing read in between) is then exactly one step, however long the work really took.
/// </summary>
internal sealed class SteppedClock(DateTimeOffset start, TimeSpan step = default) : TimeProvider
{
	private long _ticks;

	public SteppedClock()
		: this(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero))
	{
	}

	public override long TimestampFrequency
		=> TimeSpan.TicksPerSecond;

	public override DateTimeOffset GetUtcNow()
		=> start + TimeSpan.FromTicks(Interlocked.Read(ref _ticks));

	public override long GetTimestamp()
		=> Interlocked.Add(ref _ticks, step.Ticks) - step.Ticks;

	public void Advance(TimeSpan by)
		=> _ = Interlocked.Add(ref _ticks, by.Ticks);
}
