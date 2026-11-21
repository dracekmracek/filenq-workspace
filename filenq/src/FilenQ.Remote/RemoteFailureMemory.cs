// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Remote;

/// <summary>
/// Remembers for a short time that connecting to a login failed (or that the person declined a question). A file manager reaches storage code in bursts: the
/// properties of a folder, its listing, a retry of the listing, a thumbnail. Without a memory, each of them would connect again, and a declined password or a
/// refused connection would be asked about and reported again and again. With it, the first failure is the answer to all of them, and a person who tries again
/// a moment later is let through.
/// </summary>
/// <remarks>The memory is small and bounded, and it holds no secret. It is safe to use from several threads.</remarks>
public sealed class RemoteFailureMemory
{
	/// <summary>The most logins that are remembered at once; the one that was remembered longest ago is forgotten first.</summary>
	public const int MaxLogins = 64;

	/// <summary>The longest time a failure may be remembered for.</summary>
	public static readonly TimeSpan MaxWindow = TimeSpan.FromMinutes(5);

	private readonly TimeSpan _window;
	private readonly TimeProvider _time;
	private readonly Lock _gate = new();
	private readonly Dictionary<string, Remembered> _failures = new(StringComparer.Ordinal);

	/// <param name="window">How long a failure is remembered for: more than nothing, and not more than <see cref="MaxWindow"/>.</param>
	/// <param name="timeProvider">The clock.</param>
	public RemoteFailureMemory(TimeSpan window, TimeProvider? timeProvider = null)
	{
		ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(window, MaxWindow);

		_window = window;
		_time = timeProvider ?? TimeProvider.System;
	}

	/// <summary>Remembers a failure of a login, in the place of the one that was remembered before for it.</summary>
	public void Record(RemoteTarget target, Exception failure)
	{
		ArgumentNullException.ThrowIfNull(target);
		ArgumentNullException.ThrowIfNull(failure);

		long now = _time.GetTimestamp();

		lock (_gate)
		{
			// A failure that is too old to be returned is forgotten like any other when the memory is full: the oldest goes.
			if (!_failures.ContainsKey(target.Key) && _failures.Count >= MaxLogins)
				_ = _failures.Remove(_failures.MinBy(pair => pair.Value.At).Key);

			_failures[target.Key] = new Remembered(failure, now);
		}
	}

	/// <summary>The failure that was remembered for a login less than the window ago, or <see langword="null"/>.</summary>
	public Exception? GetRecent(RemoteTarget target)
	{
		ArgumentNullException.ThrowIfNull(target);

		long now = _time.GetTimestamp();

		lock (_gate)
		{
			return _failures.TryGetValue(target.Key, out Remembered? remembered) && _time.GetElapsedTime(remembered.At, now) < _window
				? remembered.Failure
				: null;
		}
	}

	/// <summary>Forgets the failure of a login, so that the next attempt is made: the person asked for it.</summary>
	public void Forget(RemoteTarget target)
	{
		ArgumentNullException.ThrowIfNull(target);

		lock (_gate)
			_ = _failures.Remove(target.Key);
	}

	private sealed record Remembered(Exception Failure, long At);
}
