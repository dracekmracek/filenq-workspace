// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Terminal;

/// <summary>Why a terminal session ended.</summary>
public enum TerminalEndReason
{
	/// <summary>The program in the terminal exited and its exit code is known (<see cref="TerminalEnd.ExitCode"/>).</summary>
	Exited,

	/// <summary>The program in the terminal ended and the connection told so, without an exit code (an SSH channel that the server closed).</summary>
	Closed,

	/// <summary>The connection broke before the program ended.</summary>
	ConnectionLost,

	/// <summary>The session was disposed by whoever owns it.</summary>
	Disposed,

	/// <summary>The session failed on an error of its own, which is logged (by its type, never with what was typed or printed). It is a defect, not the server's doing.</summary>
	Failed,
}

/// <summary>How a terminal session ended.</summary>
/// <param name="Reason">Why.</param>
/// <param name="ExitCode">The exit code of the program, only for <see cref="TerminalEndReason.Exited"/>.</param>
public sealed record TerminalEnd(TerminalEndReason Reason, int? ExitCode = null);

/// <summary>
/// A terminal without a window: the bytes that a program prints (escape sequences included), the bytes that go to it, and its size. It knows no
/// encoding and draws nothing; whatever draws it reads <see cref="ReadAsync"/> and writes what the person types. One reader and any number of
/// writers are supported; a second concurrent reader is a programming error.
/// </summary>
public interface ITerminalSession : IAsyncDisposable
{
	/// <summary>A label for the person: where the terminal runs (<c>user@host:22</c>). It holds no secret.</summary>
	string Title { get; }

	/// <summary>The size that was last sent to the program.</summary>
	TerminalSize Size { get; }

	/// <summary>Completes when the session ended, whatever the reason, and never fails. Output that was received before the end is still read.</summary>
	Task<TerminalEnd> Completion { get; }

	/// <summary>
	/// Reads what the program printed. Waits for output; the reader that does not come back for more makes the producer wait (see the options of
	/// the session), so that a program that prints without end cannot fill the memory.
	/// </summary>
	/// <returns>The number of bytes put into <paramref name="buffer"/> (at least one), or 0 when the output has ended and everything was read.</returns>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled. Nothing was lost; the next read goes on.</exception>
	ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default);

	/// <summary>
	/// Sends what the person typed or pasted to the program. The bytes are not interpreted. A cancel, and the end of the session, return the caller at
	/// once; a send that waits for the server cannot be interrupted, so it goes on in the background and the next write waits for it.
	/// </summary>
	/// <exception cref="TerminalException">The session has ended or the connection is gone.</exception>
	/// <exception cref="ObjectDisposedException">The session was disposed.</exception>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled; part of the data may have been sent.</exception>
	ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default);

	/// <summary>Tells the program that the window has a new size. Cancel and the end of the session work as for <see cref="WriteAsync"/>.</summary>
	/// <exception cref="TerminalException">The session has ended or the connection is gone.</exception>
	/// <exception cref="ObjectDisposedException">The session was disposed.</exception>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled; the program may still get the new size.</exception>
	ValueTask ResizeAsync(TerminalSize size, CancellationToken cancellationToken = default);
}
