// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers;

namespace FilenQ.Terminal;

/// <summary>
/// The queue between whatever receives the output of a program (a thread of the SSH library that must not be stopped for long, but may be held
/// back for as long as the reader is behind) and the one reader. The producer waits while more than <c>limit</c> bytes are queued: a program that
/// prints without end then slows down to the speed of the reader instead of filling the memory. Chunks are rented from the array pool and go back
/// to it, cleared, when they have been read or when the queue is abandoned.
/// </summary>
internal sealed class TerminalOutputBuffer
{
	private readonly object _gate = new();
	private readonly Queue<Chunk> _chunks = new();
	private readonly long _limit;
	private readonly ArrayPool<byte> _pool;
	private int _headOffset;
	private long _buffered;
	private long _peak;
	private int _writers;
	private bool _completed;
	private bool _aborted;
	private TaskCompletionSource? _readerWaiting;
	private int _reading;

	/// <param name="limit">The number of queued bytes from which <see cref="Write"/> waits. A chunk that arrives while fewer are queued is queued whole, so the queue can hold a chunk more than this.</param>
	/// <param name="pool">The pool the chunks were rented from and go back to; the shared pool when null.</param>
	public TerminalOutputBuffer(int limit, ArrayPool<byte>? pool = null)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

		_limit = limit;
		_pool = pool ?? ArrayPool<byte>.Shared;
	}

	/// <summary>The bytes that are queued now.</summary>
	public long BufferedBytes
	{
		get
		{
			lock (_gate)
				return _buffered;
		}
	}

	/// <summary>The most bytes that were ever queued at one time.</summary>
	public long PeakBufferedBytes
	{
		get
		{
			lock (_gate)
				return _peak;
		}
	}

	/// <summary>
	/// Queues output, and waits while the queue is full. Called by the producer, on its own thread. Ownership of <paramref name="rented"/>, an array from
	/// the pool of the queue, passes to the queue, which returns it to the pool. A call that begins after <see cref="Complete"/> or
	/// <see cref="Abort"/> drops its output; one that was waiting when <see cref="Complete"/> came still queues its output, and
	/// <see cref="Abort"/> drops it. With <paramref name="waitForRoom"/> off the output is queued whatever is queued already: for a moment when nobody can read yet.
	/// </summary>
	public void Write(byte[] rented, int length, bool waitForRoom = true)
	{
		ArgumentNullException.ThrowIfNull(rented);
		ArgumentOutOfRangeException.ThrowIfNegative(length);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(length, rented.Length);

		TaskCompletionSource? waiting;

		lock (_gate)
		{
			if (length == 0 || _completed || _aborted)
			{
				_pool.Return(rented, clearArray: true);

				return;
			}

			_writers++;

			try
			{
				while (waitForRoom && _buffered >= _limit && !_aborted)
					Monitor.Wait(_gate);
			}
			finally
			{
				_writers--;
			}

			if (_aborted)
			{
				_pool.Return(rented, clearArray: true);

				return;
			}

			_chunks.Enqueue(new Chunk(rented, length));
			_buffered += length;
			_peak = Math.Max(_peak, _buffered);

			waiting = _readerWaiting;
			_readerWaiting = null;
		}

		waiting?.TrySetResult();
	}

	/// <summary>Says that no more calls of <see cref="Write"/> will begin. What is queued can still be read, and the read after it returns 0.</summary>
	public void Complete()
	{
		TaskCompletionSource? waiting;

		lock (_gate)
		{
			_completed = true;
			waiting = _readerWaiting;
			_readerWaiting = null;
		}

		waiting?.TrySetResult();
	}

	/// <summary>Gives up the queue: what is queued is dropped, the producer stops waiting, and the reader gets 0.</summary>
	public void Abort()
	{
		TaskCompletionSource? waiting;

		lock (_gate)
		{
			_aborted = true;

			while (_chunks.TryDequeue(out Chunk chunk))
				_pool.Return(chunk.Array, clearArray: true);

			_headOffset = 0;
			_buffered = 0;
			waiting = _readerWaiting;
			_readerWaiting = null;

			Monitor.PulseAll(_gate);
		}

		waiting?.TrySetResult();
	}

	/// <summary>
	/// Reads what is queued, as much as fits into <paramref name="destination"/>, waiting for the first byte. Only one read may be waiting at a time.
	/// </summary>
	/// <returns>The number of bytes read; 0 when the output has ended and everything was read, or the queue was abandoned.</returns>
	public async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken)
	{
		if (destination.IsEmpty)
			throw new ArgumentException("A read needs room for at least one byte.", nameof(destination));

		if (Interlocked.Exchange(ref _reading, 1) is 1)
			throw new InvalidOperationException("The output of a terminal is read by one reader at a time.");

		try
		{
			while (true)
			{
				cancellationToken.ThrowIfCancellationRequested();

				TaskCompletionSource waiting;

				lock (_gate)
				{
					if (_buffered > 0)
						return CopyOut(destination.Span);

					// A writer that is still waiting for room has output that is not queued yet: the end is not the end while it is there.
					if (_aborted || (_completed && _writers is 0))
						return 0;

					waiting = _readerWaiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
				}

				await waiting.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
			}
		}
		finally
		{
			Volatile.Write(ref _reading, 0);
		}
	}

	/// <summary>Copies from the head of the queue. The caller holds the lock.</summary>
	private int CopyOut(Span<byte> destination)
	{
		int copied = 0;

		while (copied < destination.Length && _chunks.TryPeek(out Chunk head))
		{
			int count = Math.Min(head.Length - _headOffset, destination.Length - copied);

			head.Array.AsSpan(_headOffset, count).CopyTo(destination[copied..]);

			copied += count;
			_headOffset += count;

			if (_headOffset == head.Length)
			{
				_ = _chunks.Dequeue();
				_pool.Return(head.Array, clearArray: true);
				_headOffset = 0;
			}
		}

		_buffered -= copied;

		// The producer waits for the queue to fall below the limit; it is let go as soon as it has.
		if (_buffered < _limit)
			Monitor.PulseAll(_gate);

		return copied;
	}

	private readonly record struct Chunk(byte[] Array, int Length);
}
