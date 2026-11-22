// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Terminal.Bridge;

/// <summary>
/// The flow control of the output: the pieces that were sent to the page and that it has not acknowledged yet, counted in characters. A piece is sent only
/// when the page is not more than <c>limit</c> characters behind, so the memory of the page is bounded however much a program prints, and when the page
/// is slow the wait comes back to the reader of the session, which holds the program back (see <see cref="TerminalOutputBuffer"/>). A page that
/// acknowledges what it has not been sent, or what it acknowledged already, is not believed.
/// </summary>
internal sealed class AckWindow
{
	private readonly object _gate = new();
	private readonly Queue<(long Sequence, int Length)> _pending = new();
	private readonly long _limit;
	private long _inFlight;
	private long _lastSent;
	private long _lastAcknowledged;
	private long _peak;
	private TaskCompletionSource? _room;

	/// <param name="limit">The most characters that may be sent and not acknowledged.</param>
	public AckWindow(int limit)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

		_limit = limit;
	}

	/// <summary>The characters that were sent and are not acknowledged.</summary>
	public long InFlight
	{
		get
		{
			lock (_gate)
				return _inFlight;
		}
	}

	/// <summary>The most characters that were ever in flight at one time.</summary>
	public long PeakInFlight
	{
		get
		{
			lock (_gate)
				return _peak;
		}
	}

	/// <summary>
	/// Waits until a piece of this length may be sent, and counts it as sent. A piece that is longer than the whole window goes alone, when nothing else
	/// is in flight: it could never be sent otherwise.
	/// </summary>
	/// <returns>The number of the piece: 1, 2, 3, and so on.</returns>
	public async ValueTask<long> ReserveAsync(int length, CancellationToken cancellationToken)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(length, 1);

		while (true)
		{
			cancellationToken.ThrowIfCancellationRequested();

			TaskCompletionSource room;

			lock (_gate)
			{
				if (_inFlight is 0 || _inFlight + length <= _limit)
				{
					long sequence = ++_lastSent;

					_pending.Enqueue((sequence, length));
					_inFlight += length;
					_peak = Math.Max(_peak, _inFlight);

					return sequence;
				}

				room = _room ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			}

			await room.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
		}
	}

	/// <summary>The page says that it has drawn the pieces up to this number.</summary>
	/// <returns>False when the number is not one that was sent and not acknowledged yet: then nothing changes.</returns>
	public bool Acknowledge(long sequence)
	{
		TaskCompletionSource? room;

		lock (_gate)
		{
			if (sequence <= _lastAcknowledged || sequence > _lastSent)
				return false;

			while (_pending.TryPeek(out (long Sequence, int Length) piece) && piece.Sequence <= sequence)
			{
				_ = _pending.Dequeue();
				_inFlight -= piece.Length;
			}

			_lastAcknowledged = sequence;
			room = _room;
			_room = null;
		}

		room?.TrySetResult();

		return true;
	}
}
