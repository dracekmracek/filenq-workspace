// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using System.Threading.Channels;

namespace FilenQ.Terminal.Tests.Bridge;

/// <summary>
/// A terminal session that a test drives by hand: what it prints is what the test says, in the pieces the test says (one piece per read, so a test decides
/// where the reads end), and everything that is sent to it is recorded. A hook per call lets a test block it, or make it fail, as a real session can.
/// </summary>
internal sealed class FakeTerminalSession : ITerminalSession
{
	private readonly Channel<byte[]> _output = Channel.CreateUnbounded<byte[]>();
	private readonly TaskCompletionSource<TerminalEnd> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly object _gate = new();
	private readonly List<byte[]> _writes = [];
	private readonly List<ReadOnlyMemory<byte>> _writtenMemory = [];
	private readonly List<TerminalSize> _resizes = [];
	private byte[] _pending = [];
	private int _offset;
	private int _writesStarted;
	private int _readsStarted;
	private int _disposed;

	public FakeTerminalSession(TerminalSize? size = null)
	{
		Size = size ?? TerminalSize.Default;
	}

	public string Title => "fake terminal";

	public TerminalSize Size { get; private set; }

	public Task<TerminalEnd> Completion => _completion.Task;

	/// <summary>Runs inside every write, before it is recorded: a test blocks here, or throws.</summary>
	public Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask>? OnWrite { get; set; }

	/// <summary>
	/// Runs inside every read, before it looks at the output: a test blocks here. The token is the one of the read, and a hook that does not look at it is a session that
	/// does not stop reading when it is asked to.
	/// </summary>
	public Func<CancellationToken, ValueTask>? OnRead { get; set; }

	/// <summary>Runs inside every resize, before it is applied.</summary>
	public Func<TerminalSize, CancellationToken, ValueTask>? OnResize { get; set; }

	/// <summary>When set, every read throws it instead of reading.</summary>
	public Exception? ReadFailure { get; set; }

	/// <summary>How many reads have begun, including one that waits in <see cref="OnRead"/>.</summary>
	public int ReadsStarted => Volatile.Read(ref _readsStarted);

	/// <summary>Every write that completed, in order.</summary>
	public IReadOnlyList<byte[]> Writes
	{
		get
		{
			lock (_gate)
				return [.. _writes];
		}
	}

	/// <summary>Everything that was written, as the one text that a program reads.</summary>
	public string WrittenText
	{
		get
		{
			lock (_gate)
				return Encoding.UTF8.GetString(_writes.SelectMany(static write => write).ToArray());
		}
	}

	/// <summary>The very memory that each write was given: after the host has released it, a test can see whether it was cleared.</summary>
	public IReadOnlyList<ReadOnlyMemory<byte>> WrittenMemory
	{
		get
		{
			lock (_gate)
				return [.. _writtenMemory];
		}
	}

	/// <summary>How many writes have begun, including one that waits in <see cref="OnWrite"/>.</summary>
	public int WritesStarted => Volatile.Read(ref _writesStarted);

	/// <summary>Every resize that completed, in order.</summary>
	public IReadOnlyList<TerminalSize> Resizes
	{
		get
		{
			lock (_gate)
				return [.. _resizes];
		}
	}

	public bool IsDisposed => Volatile.Read(ref _disposed) is 1;

	/// <summary>The pieces that were printed and that no read has taken yet, the one that a read has begun included.</summary>
	public int UnreadChunks => _output.Reader.Count + (_offset < _pending.Length ? 1 : 0);

	/// <summary>Prints bytes: the next read returns exactly these (or the rest of them, when the buffer of the read is smaller).</summary>
	public void Print(params byte[] bytes)
		=> _ = _output.Writer.TryWrite(bytes);

	public void Print(string text)
		=> Print(Encoding.UTF8.GetBytes(text));

	/// <summary>The program ended: the output ends after what was printed, and <see cref="Completion"/> completes.</summary>
	public void End(TerminalEnd end)
	{
		_ = _output.Writer.TryComplete();
		_ = _completion.TrySetResult(end);
	}

	public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
	{
		_ = Interlocked.Increment(ref _readsStarted);

		if (ReadFailure is { } failure)
			throw failure;

		if (OnRead is { } hook)
			await hook(cancellationToken).ConfigureAwait(false);

		while (_offset >= _pending.Length)
		{
			if (!await _output.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
				return 0;

			if (_output.Reader.TryRead(out byte[]? next))
			{
				_pending = next;
				_offset = 0;
			}
		}

		int count = Math.Min(buffer.Length, _pending.Length - _offset);

		_pending.AsMemory(_offset, count).CopyTo(buffer);
		_offset += count;

		return count;
	}

	public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
	{
		_ = Interlocked.Increment(ref _writesStarted);

		if (OnWrite is { } hook)
			await hook(data, cancellationToken).ConfigureAwait(false);

		lock (_gate)
		{
			_writes.Add(data.ToArray());
			_writtenMemory.Add(data);
		}
	}

	public async ValueTask ResizeAsync(TerminalSize size, CancellationToken cancellationToken = default)
	{
		if (OnResize is { } hook)
			await hook(size, cancellationToken).ConfigureAwait(false);

		lock (_gate)
		{
			_resizes.Add(size);
			Size = size;
		}
	}

	public ValueTask DisposeAsync()
	{
		if (Interlocked.Exchange(ref _disposed, 1) is 0)
			End(new TerminalEnd(TerminalEndReason.Disposed));

		return ValueTask.CompletedTask;
	}
}
