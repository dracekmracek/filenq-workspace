// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers;

namespace FilenQ.Terminal;

/// <summary>The settings of a terminal on this computer.</summary>
public sealed class ConPtyOptions
{
	/// <summary>
	/// How many bytes of output may wait for the reader before the program is held back: the pipe of the pseudo-console then fills, and the program waits for
	/// room in it, so a program that prints without end is slowed down to the speed of the reader instead of filling the memory.
	/// </summary>
	public int OutputBufferLimit { get; init; } = 1024 * 1024;

	/// <summary>The folder the program starts in; <see langword="null"/> for the folder of this process.</summary>
	public string? WorkingDirectory { get; init; }

	/// <summary>Test seam: where the buffers of the session come from and go back to. Whatever the pool, every buffer goes back cleared: it held what was typed or printed.</summary>
	internal ArrayPool<byte> Pool { get; init; } = ArrayPool<byte>.Shared;

	/// <summary>
	/// Test seam: how long the output of a program that has ended may stay silent before the session ends without waiting for the system to close the pipe. Time
	/// that the reader of the session spends behind does not count: output that waits for it is not a silent pipe.
	/// </summary>
	internal TimeSpan ExitQuietTimeout { get; init; } = TimeSpan.FromSeconds(5);

	/// <summary>Test seam: how long the program gets to be reported as ended once the output has ended, before the session says that something went wrong.</summary>
	internal TimeSpan ExitGrace { get; init; } = TimeSpan.FromSeconds(2);

	/// <summary>Test seam: how long <see cref="ConPtySession.DisposeAsync"/> waits for the program and the pipes to end; what is stuck is left to finish in the background.</summary>
	internal TimeSpan DisposeTimeout { get; init; } = TimeSpan.FromSeconds(10);

	internal void Validate()
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(OutputBufferLimit, SshTerminalOptions.MinOutputBufferLimit);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(OutputBufferLimit, SshTerminalOptions.MaxOutputBufferLimit);

		if (WorkingDirectory is not null && !LocalShell.IsFullPath(WorkingDirectory + @"\x"))
			throw new ArgumentException("The working directory is a full path without quotation marks or control characters.", nameof(WorkingDirectory));

		ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ExitQuietTimeout, TimeSpan.Zero);
		ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ExitGrace, TimeSpan.Zero);
		ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(DisposeTimeout, TimeSpan.Zero);
	}
}
