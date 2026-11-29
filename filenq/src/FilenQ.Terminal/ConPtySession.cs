// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilenQ.Terminal;

/// <summary>
/// A shell on this computer in a Windows pseudo-console (ConPTY). The system side is behind <see cref="IPseudoConsole"/>; this class is the logic that does not
/// depend on it and is tested with a fake on every system: the reader of the output pipe on a thread of its own that waits for room in a bounded queue (so a
/// program that prints without end is slowed down by the full pipe instead of filling the memory), writes and resizes on pool threads that a cancel can leave
/// behind, and an end that is reported only after the last output was queued.
/// </summary>
/// <remarks>
/// Microsoft's advice for the pseudo-console is followed: each pipe is served by a thread of its own, and the console is never closed by the thread that reads. The
/// end of the program is seen first; closing the console then makes the system send what is left and end the pipe, and the reader reads on until it does. The
/// handles of the console are closed when the reader and the program are both done, whoever disposed the session and whenever.
/// </remarks>
public sealed class ConPtySession : ITerminalSession
{
	/// <summary>How much of the output is read from the pipe at a time.</summary>
	private const int ReadChunkSize = 32 * 1024;

	/// <summary>How much of what is typed goes to the pipe at a time: a cancel stops between two of these.</summary>
	internal const int WriteChunkSize = 16 * 1024;

	private readonly IPseudoConsole _console;
	private readonly string _shell;
	private readonly ILogger _logger;
	private readonly ConPtyOptions _options;
	private readonly ArrayPool<byte> _pool;
	private readonly TerminalOutputBuffer _output;
	private readonly TaskCompletionSource<TerminalEnd> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly TaskCompletionSource _outputEnded = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly BlockingCallGate _writeGate = new();
	private readonly BlockingCallGate _resizeGate = new();
	private readonly Task _teardown;

	// Canceled when the session ends: what waits for the pipe or the gate lets go. Not disposed on purpose, like the one of the SSH session: it has no timer and no
	// wait handle, and a call that races the end must still be able to read its token.
	private readonly CancellationTokenSource _lifetime = new();

	private long _size;
	private int _disposed;
	private int _readerWaitsForOutput;
	private long _readerWaitsSince;

	private ConPtySession(IPseudoConsole console, LocalShell shell, TerminalSize size, ConPtyOptions options, ILogger logger)
	{
		_console = console;
		_shell = shell.Id;
		_logger = logger;
		_options = options;
		_pool = options.Pool;
		_output = new TerminalOutputBuffer(options.OutputBufferLimit, _pool);
		_size = Pack(size);

		Title = shell.Name;

		// Not on the thread that finishes last: the reader must not be the one that closes handles.
		_teardown = Task.WhenAll(_outputEnded.Task, console.Exited).ContinueWith(
			static (_, session) => ((ConPtySession)session!).DisposeConsole(),
			this,
			CancellationToken.None,
			TaskContinuationOptions.None,
			TaskScheduler.Default);

		Thread reader = new(PumpOutput) { IsBackground = true, Name = "FilenQ terminal output" };

		reader.Start();

		_ = SuperviseAsync();
	}

	/// <inheritdoc/>
	public string Title { get; }

	/// <inheritdoc/>
	public TerminalSize Size
		=> Unpack(Volatile.Read(ref _size));

	/// <inheritdoc/>
	public Task<TerminalEnd> Completion
		=> _completion.Task;

	/// <summary>Test seam: the id of the process of the program.</summary>
	internal int ProcessId
		=> _console.ProcessId;

	/// <summary>Test seam: the most bytes that ever waited for the reader.</summary>
	internal long PeakBufferedBytes
		=> _output.PeakBufferedBytes;

	/// <summary>Test seam: the bytes that wait for the reader now.</summary>
	internal long BufferedBytes
		=> _output.BufferedBytes;

	/// <summary>Test seam: completes when the handles of the console have been closed.</summary>
	internal Task Teardown
		=> _teardown;

	/// <summary>Starts <paramref name="shell"/> in a pseudo-console of the given size.</summary>
	/// <exception cref="TerminalException">The program could not be started (it is not there, the system refused, or pseudo-consoles are not available).</exception>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled. What the system had made by then is closed.</exception>
	internal static async Task<ConPtySession> StartAsync(IPseudoConsoleFactory factory, LocalShell shell, TerminalSize size, ConPtyOptions? options, ILogger? logger, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(factory);
		ArgumentNullException.ThrowIfNull(shell);
		TerminalSize.ThrowIfInvalid(size);

		options ??= new ConPtyOptions();
		options.Validate();
		logger ??= NullLogger.Instance;

		cancellationToken.ThrowIfCancellationRequested();

		PseudoConsoleStart start = new(shell.Executable, CommandLine.Build(shell.Executable, shell.Arguments), options.WorkingDirectory, size);

		// Making the console and the process is a few calls of the system that wait; they run on a pool thread. A cancel that comes meanwhile leaves them to
		// finish, and what they made is closed then.
		Task<IPseudoConsole> starting = Task.Run(() => factory.Start(start), CancellationToken.None);
		IPseudoConsole console;

		try
		{
			console = await starting.WaitAsync(cancellationToken).ConfigureAwait(false);
		}
		catch (OperationCanceledException)
		{
			// Also when the system finished at the very moment of the cancel: what it made has no owner then either.
			_ = starting.ContinueWith(static task => CloseAbandoned(task), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

			throw;
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			Type errorType = ex.GetType();

			ConPtyLog.StartFailed(logger, shell.Id, errorType);

			if (ex is TerminalException)
				throw;

			throw new TerminalException(TerminalFailureReason.Failed, $"{shell.Name} could not be started.", ex);
		}

		ConPtySession session = new(console, shell, size, options, logger);

		ConPtyLog.Opened(logger, shell.Id, console.ProcessId, size);

		return session;
	}

	/// <inheritdoc/>
	public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
		=> _output.ReadAsync(buffer, cancellationToken);

	/// <inheritdoc/>
	public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		ThrowIfEnded();

		if (data.IsEmpty)
			return;

		Stream input = _console.Input;

		// Ends the wait for the gate and for the pipe, whether the caller cancels or the session ends.
		using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
		CancellationToken token = stop.Token;

		try
		{
			// One call at a time, and a call that was left behind by a cancel is over before the next begins: what is typed must not be reordered.
			using BlockingCallGate.Turn turn = await _writeGate.EnterAsync(token).ConfigureAwait(false);

			while (!data.IsEmpty)
			{
				token.ThrowIfCancellationRequested();
				ThrowIfEnded();

				ReadOnlyMemory<byte> chunk = data[..Math.Min(data.Length, WriteChunkSize)];

				data = data[chunk.Length..];

				// The write may outlive this call (a cancel does not stop a write that waits for the pipe), so it works on a copy of its own that it clears when it
				// is done: what was typed can be a password.
				byte[] copy = _pool.Rent(chunk.Length);
				int length = chunk.Length;

				chunk.CopyTo(copy);

				await turn.RunAsync(() => Send(input, copy, length, _pool, token), token).ConfigureAwait(false);
			}
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && _completion.Task.IsCompletedSuccessfully)
		{
			throw EndedError(_completion.Task.Result);
		}
		catch (Exception ex) when (IsFailureOfConsole(ex))
		{
			throw Translate(ex);
		}
	}

	/// <inheritdoc/>
	public async ValueTask ResizeAsync(TerminalSize size, CancellationToken cancellationToken = default)
	{
		TerminalSize.ThrowIfInvalid(size);
		cancellationToken.ThrowIfCancellationRequested();
		ThrowIfEnded();

		using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
		CancellationToken token = stop.Token;

		try
		{
			// Two resizes that overtake each other would leave the program with the older size.
			using BlockingCallGate.Turn turn = await _resizeGate.EnterAsync(token).ConfigureAwait(false);

			ThrowIfEnded();

			// The size is recorded by the call itself: one that was left behind by a cancel still reaches the program, and then it is the size it has.
			await turn.RunAsync(() => ResizeConsole(size, token), token).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && _completion.Task.IsCompletedSuccessfully)
		{
			throw EndedError(_completion.Task.Result);
		}
		catch (Exception ex) when (IsFailureOfConsole(ex))
		{
			throw Translate(ex);
		}
	}

	/// <summary>
	/// Ends the session: the reader gets no more output, the program and what it started are ended, and the console is closed. A console that does not end in
	/// <see cref="ConPtyOptions.DisposeTimeout"/> is left to finish in the background.
	/// </summary>
	public async ValueTask DisposeAsync()
	{
		if (Interlocked.Exchange(ref _disposed, 1) is 1)
			return;

		_ = TryEnd(TerminalEndReason.Disposed);

		// Also for a session that ended before: whatever is still queued is dropped, and the reader of the pipe that waits for room is let go, so that it can read
		// to the end of the pipe, which a console that is being closed may need.
		_output.Abort();

		TerminateSafely();
		_ = Task.Run(CloseSafely);

		try
		{
			await _teardown.WaitAsync(_options.DisposeTimeout).ConfigureAwait(false);
		}
		catch (TimeoutException)
		{
			ConPtyLog.CloseTimedOut(_logger, _shell);
		}
	}

	/// <summary>Sets the size on the console, on a pool thread, and records it as the size of the session once the console has it. Test seam, like <see cref="Send"/>.</summary>
	internal void ResizeConsole(TerminalSize size, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		_console.Resize(size);
		Volatile.Write(ref _size, Pack(size));
	}

	/// <summary>
	/// Writes one chunk to the pipe, on a pool thread, and gives the copy back to the pool cleared. A cancel that came while the call waited for a thread stops it
	/// before anything is written.
	/// </summary>
	internal static void Send(Stream input, byte[] copy, int length, ArrayPool<byte> pool, CancellationToken cancellationToken)
	{
		try
		{
			cancellationToken.ThrowIfCancellationRequested();

			input.Write(copy, 0, length);
			input.Flush();
		}
		finally
		{
			pool.Return(copy, clearArray: true);
		}
	}

	/// <summary>What a call that needs a running terminal fails with once the session has ended. Pure.</summary>
	internal static Exception EndedError(TerminalEnd end, Exception? inner = null)
	{
		return end.Reason switch
		{
			TerminalEndReason.Disposed => new ObjectDisposedException(nameof(ConPtySession)),
			TerminalEndReason.Failed => new TerminalException(TerminalFailureReason.Failed, "The terminal failed.", inner),
			_ => new TerminalException(TerminalFailureReason.Closed, "The program has ended.", inner),
		};
	}

	/// <summary>The reader of the output pipe: the one thread that reads it, so that the output keeps its order.</summary>
	private void PumpOutput()
	{
#pragma warning disable CA1031 // Nothing may escape from this thread: an error ends the session instead.
		try
		{
			Stream source = _console.Output;

			while (true)
			{
				byte[] chunk = _pool.Rent(ReadChunkSize);
				int read;

				// Only a read that waits for the program counts as silence (see ConPtyOptions.ExitQuietTimeout); a wait for room in the queue does not.
				Volatile.Write(ref _readerWaitsSince, Environment.TickCount64);
				Volatile.Write(ref _readerWaitsForOutput, 1);

				try
				{
					read = source.Read(chunk, 0, ReadChunkSize);
				}
				catch (Exception ex) when (ex is IOException or ObjectDisposedException)
				{
					// A pipe that is broken or closed under the read is a pipe that has ended.
					_pool.Return(chunk, clearArray: true);

					break;
				}
				catch
				{
					_pool.Return(chunk, clearArray: true);

					throw;
				}
				finally
				{
					Volatile.Write(ref _readerWaitsForOutput, 0);
				}

				// The queue owns the chunk from here on, and a read of 0 queues nothing and gives it back.
				_output.Write(chunk, read);

				if (read is 0)
					break;
			}
		}
		catch (Exception ex)
		{
			Type errorType = ex.GetType();

			ConPtyLog.InternalFailure(_logger, _shell, errorType);

			_ = TryEnd(TerminalEndReason.Failed);
		}
		finally
		{
			_ = _outputEnded.TrySetResult();
		}
#pragma warning restore CA1031
	}

	/// <summary>
	/// Waits for the end of the program and reports it once its output has been read to the end. The end of the program comes first: the console is then closed,
	/// which makes the system send what is left and end the pipe.
	/// </summary>
	private async Task SuperviseAsync()
	{
#pragma warning disable CA1031 // Runs on its own and nobody awaits it: an error ends the session instead.
		try
		{
			_ = await Task.WhenAny(_console.Exited, _outputEnded.Task).ConfigureAwait(false);

			if (!_console.Exited.IsCompleted)
			{
				// The pipe ended and the program did not: the console was closed (a disposal does that, and ends the program as well) or it died. A program that is
				// reported a moment later is one that ended last.
				using CancellationTokenSource graceTimer = new();

				_ = await Task.WhenAny(_console.Exited, Task.Delay(_options.ExitGrace, graceTimer.Token)).ConfigureAwait(false);

				// The timer goes with the wait, whichever way it ended.
				await graceTimer.CancelAsync().ConfigureAwait(false);

				if (!_console.Exited.IsCompleted)
				{
					if (!_completion.Task.IsCompleted)
						ConPtyLog.ProgramOutlivedOutput(_logger, _shell);

					TerminateSafely();
					_ = TryEnd(TerminalEndReason.Failed);

					return;
				}
			}

			int exitCode = await _console.Exited.ConfigureAwait(false);

			// The thread that reads is not the one that closes, and it goes on reading while the console is closed.
			_ = Task.Run(CloseSafely);

			await WaitForPipeToEndAsync().ConfigureAwait(false);

			_ = TryEnd(TerminalEndReason.Exited, exitCode);
		}
		catch (Exception ex)
		{
			Type errorType = ex.GetType();

			ConPtyLog.InternalFailure(_logger, _shell, errorType);

			_ = TryEnd(TerminalEndReason.Failed);
		}
#pragma warning restore CA1031
	}

	/// <summary>Waits until the output pipe has ended, or has been silent for <see cref="ConPtyOptions.ExitQuietTimeout"/> while the reader waited for it.</summary>
	private async Task WaitForPipeToEndAsync()
	{
		long quietMilliseconds = (long)_options.ExitQuietTimeout.TotalMilliseconds;
		double stepMilliseconds = Math.Clamp(quietMilliseconds / 4.0, 5, 250);

		using PeriodicTimer timer = new(TimeSpan.FromMilliseconds(stepMilliseconds));

		while (!_outputEnded.Task.IsCompleted)
		{
			if (Volatile.Read(ref _readerWaitsForOutput) is 1 && Environment.TickCount64 - Volatile.Read(ref _readerWaitsSince) >= quietMilliseconds)
			{
				ConPtyLog.OutputDidNotEnd(_logger, _shell);

				return;
			}

			_ = await Task.WhenAny(_outputEnded.Task, timer.WaitForNextTickAsync().AsTask()).ConfigureAwait(false);
		}
	}

	/// <summary>Leaves "open" once, for whichever thread notices the end first. The reader is told that no more output comes (or, for a disposal, that nothing is left).</summary>
	/// <returns><see langword="true"/> when this call ended the session.</returns>
	private bool TryEnd(TerminalEndReason reason, int? exitCode = null)
	{
		if (!_completion.TrySetResult(new TerminalEnd(reason, reason is TerminalEndReason.Exited ? exitCode : null)))
			return false;

		if (reason is TerminalEndReason.Disposed)
			_output.Abort();
		else
			_output.Complete();

		ThreadPool.UnsafeQueueUserWorkItem(static lifetime => lifetime.Cancel(), _lifetime, preferLocal: false);

		ConPtyLog.Ended(_logger, _shell, reason);

		return true;
	}

	/// <summary>Says why a call cannot go on if the session has ended; nothing if it is open.</summary>
	private void ThrowIfEnded()
	{
		if (!_completion.Task.IsCompletedSuccessfully)
			return;

		throw EndedError(_completion.Task.Result);
	}

	/// <summary>
	/// A failure of the pipe or the console, as opposed to a defect of ours. A call that raced the end of the session meets a pipe that is broken or closed.
	/// </summary>
	private bool IsFailureOfConsole(Exception exception)
		=> exception is IOException or ObjectDisposedException
			|| (_completion.Task.IsCompleted && exception is InvalidOperationException);

	/// <summary>What a call that failed on the pipe means: the terminal has ended, whether the session knows it yet or not.</summary>
	private Exception Translate(Exception exception)
		=> _completion.Task.IsCompletedSuccessfully
			? EndedError(_completion.Task.Result, exception)
			: new TerminalException(TerminalFailureReason.Closed, "The program does not take input any more.", exception);

	private void TerminateSafely()
	{
#pragma warning disable CA1031 // Nothing is left to do about a program that cannot be ended, and nothing may escape.
		try
		{
			_console.Terminate();
		}
		catch (Exception ex)
		{
			Type errorType = ex.GetType();

			ConPtyLog.CleanupFailed(_logger, _shell, errorType);
		}
#pragma warning restore CA1031
	}

	private void CloseSafely()
	{
#pragma warning disable CA1031 // See TerminateSafely.
		try
		{
			_console.Close();
		}
		catch (Exception ex)
		{
			Type errorType = ex.GetType();

			ConPtyLog.CleanupFailed(_logger, _shell, errorType);
		}
#pragma warning restore CA1031
	}

	private void DisposeConsole()
	{
#pragma warning disable CA1031 // See TerminateSafely.
		try
		{
			_console.Dispose();
		}
		catch (Exception ex)
		{
			Type errorType = ex.GetType();

			ConPtyLog.CleanupFailed(_logger, _shell, errorType);
		}
#pragma warning restore CA1031
	}

	/// <summary>Ends a program that was started for a caller that went away: nobody reads its output, so the console is closed after its pipes have been.</summary>
	private static void CloseAbandoned(Task<IPseudoConsole> starting)
	{
#pragma warning disable CA1031 // The caller is gone: nothing may escape, and the failure was the caller's to read.
		if (!starting.IsCompletedSuccessfully)
		{
			_ = starting.Exception;

			return;
		}

		try
		{
			starting.Result.Terminate();
			starting.Result.Dispose();
		}
		catch (Exception)
		{
			// Whatever is left is closed with the process.
		}
#pragma warning restore CA1031
	}

	private static long Pack(TerminalSize size)
		=> ((long)size.Columns << 32) | (uint)size.Rows;

	private static TerminalSize Unpack(long packed)
		=> new((int)(packed >> 32), (int)(packed & 0xFFFFFFFF));
}
