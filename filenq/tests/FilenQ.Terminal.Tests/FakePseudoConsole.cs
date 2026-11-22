// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.IO.Pipes;
using System.Text;

namespace FilenQ.Terminal.Tests;

/// <summary>
/// A pseudo-console without Windows: the program is the test, and the pipes are real operating system pipes, so that a read waits for output, a write waits when
/// nobody reads, and the end of a pipe is seen by the reader as it is on Windows. What the test controls is what the program does (<see cref="Say"/>, <see cref="Exit"/>,
/// <see cref="ReadInputAsync"/>) and what the system does when it is asked to close the console (<see cref="FinalFrame"/>, <see cref="EndOutputOnClose"/>).
/// </summary>
internal sealed class FakePseudoConsole : IPseudoConsole
{
	/// <summary>The exit code that a program gets when its console is closed under it (STATUS_CONTROL_C_EXIT).</summary>
	public const int ClosedExitCode = unchecked((int)0xC000013A);

	private readonly object _gate = new();
	private readonly object _sayGate = new();
	private readonly AnonymousPipeServerStream _outputWriter = new(PipeDirection.Out, HandleInheritability.None);
	private readonly AnonymousPipeClientStream _outputReader;
	private readonly AnonymousPipeServerStream _inputReader = new(PipeDirection.In, HandleInheritability.None);
	private readonly AnonymousPipeClientStream _inputWriter;
	private readonly TaskCompletionSource<int> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly List<TerminalSize> _resizes = [];
	private int _closeCalls;
	private int _terminateCalls;
	private int _disposeCalls;
	private int _outputEnded;

	public FakePseudoConsole()
	{
		_outputReader = new AnonymousPipeClientStream(PipeDirection.In, _outputWriter.ClientSafePipeHandle);
		_inputWriter = new AnonymousPipeClientStream(PipeDirection.Out, _inputReader.ClientSafePipeHandle);
	}

	/// <summary>What the system sends when the console is closed, before it ends the pipe: a write that waits when nobody reads, as the closing of a console did on older Windows.</summary>
	public byte[] FinalFrame { get; set; } = [];

	/// <summary>Whether closing the console ends the output pipe, as the system does. Off: a console that never ends it.</summary>
	public bool EndOutputOnClose { get; set; } = true;

	/// <summary>Whether closing the console ends the program, as the system does. Off: a program that is not attached any more and goes on.</summary>
	public bool ExitOnClose { get; set; } = true;

	/// <summary>The exit code that <see cref="Terminate"/> gives the program; <see langword="null"/>: the program ignores it and goes on.</summary>
	public int? TerminateExitCode { get; set; } = 1;

	/// <summary>When set, <see cref="Resize"/> waits for it, as the system does while it is busy with output that nobody reads.</summary>
	public ManualResetEventSlim? ResizeGate { get; set; }

	/// <summary>When set, <see cref="Resize"/> fails with it, as the system does for a console that is gone.</summary>
	public Exception? ResizeFailure { get; set; }

	/// <summary>When set, the session reads its output from this stream, which a test makes fail.</summary>
	public Stream? OutputOverride { get; set; }

	/// <summary>When set, the session writes what is typed to this stream.</summary>
	public Stream? InputOverride { get; set; }

	public int ProcessId => 4242;

	public Stream Output => OutputOverride ?? _outputReader;

	public Stream Input => InputOverride ?? _inputWriter;

	public Task<int> Exited => _exited.Task;

	public IReadOnlyList<TerminalSize> Resizes
	{
		get
		{
			lock (_gate)
				return [.. _resizes];
		}
	}

	public int CloseCalls => Volatile.Read(ref _closeCalls);

	public int TerminateCalls => Volatile.Read(ref _terminateCalls);

	public int DisposeCalls => Volatile.Read(ref _disposeCalls);

	/// <summary>What the program prints. A write waits while nobody reads and the pipe is full.</summary>
	public void Say(ReadOnlySpan<byte> bytes)
	{
		lock (_sayGate)
		{
			ObjectDisposedException.ThrowIf(Volatile.Read(ref _outputEnded) is 1, this);

			_outputWriter.Write(bytes);
			_outputWriter.Flush();
		}
	}

	/// <summary>What the program prints, as UTF-8.</summary>
	public void Say(string text)
		=> Say(Encoding.UTF8.GetBytes(text));

	/// <summary>The program ends with <paramref name="exitCode"/>. The output pipe stays open until the console is closed, as it does on Windows.</summary>
	public void Exit(int exitCode)
		=> _ = _exited.TrySetResult(exitCode);

	/// <summary>The end of the output pipe: what the reader sees when the console is gone. What the program printed is sent first, as the system does.</summary>
	public void EndOutput()
	{
		lock (_sayGate)
		{
			if (Interlocked.Exchange(ref _outputEnded, 1) is 1)
				return;

			_outputWriter.Dispose();
		}
	}

	/// <summary>Reads exactly <paramref name="count"/> bytes that were typed.</summary>
	public async Task<byte[]> ReadInputAsync(int count, CancellationToken cancellationToken)
	{
		byte[] data = new byte[count];

		await _inputReader.ReadExactlyAsync(data, cancellationToken).ConfigureAwait(false);

		return data;
	}

	/// <summary>Reads what is typed until the session ends the input pipe (<see cref="EndInput"/>).</summary>
	public async Task<byte[]> ReadInputToEndAsync(CancellationToken cancellationToken)
	{
		using MemoryStream all = new();

		await _inputReader.CopyToAsync(all, cancellationToken).ConfigureAwait(false);

		return all.ToArray();
	}

	/// <summary>The end of the input pipe, as the session ends it: the program reads what is left and then gets nothing more.</summary>
	public void EndInput()
		=> _inputWriter.Dispose();

	public void Resize(TerminalSize size)
	{
		ObjectDisposedException.ThrowIf(Volatile.Read(ref _closeCalls) > 0, this);

		ResizeGate?.Wait();

		if (ResizeFailure is { } failure)
			throw failure;

		lock (_gate)
			_resizes.Add(size);
	}

	public void Terminate()
	{
		_ = Interlocked.Increment(ref _terminateCalls);

		if (TerminateExitCode is { } code)
			Exit(code);
	}

	public void Close()
	{
		if (Interlocked.Increment(ref _closeCalls) > 1)
			return;

		// The system ends the programs that are attached to the console.
		if (ExitOnClose)
			Exit(ClosedExitCode);

		if (FinalFrame.Length > 0 && Volatile.Read(ref _outputEnded) is 0)
		{
			try
			{
				Say(FinalFrame);
			}
			catch (Exception ex) when (ex is IOException or ObjectDisposedException)
			{
				// Nobody reads any more, or the pipe is gone.
			}
		}

		if (EndOutputOnClose)
			EndOutput();
	}

	public void Dispose()
	{
		if (Interlocked.Increment(ref _disposeCalls) > 1)
			return;

		// The read ends go first: a write that waits for one fails, and the stream that it waits in can be closed.
		_inputReader.Dispose();
		_outputReader.Dispose();
		_inputWriter.Dispose();
		EndOutput();
	}
}

/// <summary>Hands out the fake and remembers what it was asked to start.</summary>
internal sealed class FakePseudoConsoleFactory : IPseudoConsoleFactory
{
	/// <summary>What makes the console; the default makes a plain fake.</summary>
	public Func<PseudoConsoleStart, IPseudoConsole> Create { get; set; } = static _ => new FakePseudoConsole();

	public PseudoConsoleStart? Started { get; private set; }

	/// <summary>The console that was made, when it is a fake.</summary>
	public FakePseudoConsole? Console { get; private set; }

	public IPseudoConsole Start(PseudoConsoleStart start)
	{
		Started = start;

		IPseudoConsole console = Create(start);

		Console = console as FakePseudoConsole;

		return console;
	}
}
