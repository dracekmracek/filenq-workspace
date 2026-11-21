// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Remote.Tests;

/// <summary>
/// A clock that moves only when a test says so, with timers that fire only then. It makes the time-dependent logic (stall limits, grace periods, the interval of
/// progress reports) testable without waiting and without a test that can fail on a slow machine.
/// </summary>
internal sealed class ManualTimeProvider : TimeProvider
{
	private readonly Lock _gate = new();
	private readonly List<ManualTimer> _timers = [];
	private long _now;

	public override long TimestampFrequency
		=> TimeSpan.TicksPerSecond;

	public override long GetTimestamp()
	{
		lock (_gate)
			return _now;
	}

	/// <summary>How many timers wait for their time (a canceled or fired one-shot timer does not).</summary>
	public int PendingTimers
	{
		get
		{
			lock (_gate)
				return _timers.Count;
		}
	}

	public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
	{
		ManualTimer timer = new(this, callback, state);

		timer.Change(dueTime, period);

		return timer;
	}

	/// <summary>Moves the clock forward and fires the timers that fall due on the way, in the order of their time.</summary>
	public void Advance(TimeSpan by)
	{
		long target;

		lock (_gate)
			target = _now + by.Ticks;

		while (true)
		{
			ManualTimer? next = null;

			lock (_gate)
			{
				foreach (ManualTimer timer in _timers)
				{
					if (timer.Due <= target && (next is null || timer.Due < next.Due))
						next = timer;
				}

				if (next is null)
				{
					_now = target;
					return;
				}

				_now = Math.Max(_now, next.Due);

				if (next.Period == Timeout.InfiniteTimeSpan || next.Period == TimeSpan.Zero)
					_timers.Remove(next);
				else
					next.Due += next.Period.Ticks;
			}

			next.Fire();
		}
	}

	/// <summary>
	/// Waits (in real time, but only until it happens) until exactly <paramref name="count"/> timers wait. A test uses it to know that the code under test
	/// has looked at the clock and set its next timer before it moves the clock on.
	/// </summary>
	public async Task WaitForPendingTimersAsync(int count, CancellationToken cancellationToken)
	{
		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(30));

		while (PendingTimers != count)
		{
			if (timeout.IsCancellationRequested)
				throw new TimeoutException($"{PendingTimers} timers wait, not {count}.");

			await Task.Delay(1, CancellationToken.None).ConfigureAwait(false);
		}
	}

	private sealed class ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state) : ITimer
	{
		public long Due { get; set; }

		public TimeSpan Period { get; private set; }

		public void Fire()
			=> callback(state);

		public bool Change(TimeSpan dueTime, TimeSpan period)
		{
			lock (owner._gate)
			{
				_ = owner._timers.Remove(this);

				if (dueTime == Timeout.InfiniteTimeSpan)
					return true;

				Due = owner._now + dueTime.Ticks;
				Period = period;
				owner._timers.Add(this);
			}

			return true;
		}

		public void Dispose()
		{
			lock (owner._gate)
				_ = owner._timers.Remove(this);
		}

		public ValueTask DisposeAsync()
		{
			Dispose();

			return ValueTask.CompletedTask;
		}
	}
}
