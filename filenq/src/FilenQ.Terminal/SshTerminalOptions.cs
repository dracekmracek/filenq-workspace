// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers;

namespace FilenQ.Terminal;

/// <summary>The terminal-specific settings of an SSH terminal. Where to connect and how to log in is <see cref="FilenQ.Connections.Ssh.SshConnectionOptions"/>.</summary>
public sealed class SshTerminalOptions
{
	/// <summary>The longest <see cref="TerminalName"/>.</summary>
	public const int MaxTerminalNameLength = 64;

	/// <summary>The smallest <see cref="OutputBufferLimit"/>: a few of the library's reads.</summary>
	public const int MinOutputBufferLimit = 16 * 1024;

	/// <summary>The largest <see cref="OutputBufferLimit"/>.</summary>
	public const int MaxOutputBufferLimit = 64 * 1024 * 1024;

	/// <summary>
	/// What the program is told the terminal is (the <c>TERM</c> variable on the server), so that it picks the escape sequences that the renderer
	/// understands. Letters, digits and <c>. _ + -</c> only: the name goes to the server as it is.
	/// </summary>
	public string TerminalName { get; init; } = "xterm-256color";

	/// <summary>
	/// How many bytes of output may wait for the reader before the program is held back: it is the SSH window, not the memory, that then decides
	/// how fast it prints. A bigger queue smooths out a reader that works in bursts, a smaller one makes a flood stop sooner.
	/// </summary>
	public int OutputBufferLimit { get; init; } = 1024 * 1024;

	/// <summary>How long opening the terminal may take once the connection is up: the server has to accept a pseudo-terminal and start a shell.</summary>
	public TimeSpan OpenTimeout { get; init; } = TimeSpan.FromSeconds(20);

	/// <summary>Test seam: where the buffers of the session come from and go back to. Whatever the pool, every buffer goes back cleared: it held what was typed or printed.</summary>
	internal ArrayPool<byte> Pool { get; init; } = ArrayPool<byte>.Shared;

	internal void Validate()
	{
		ArgumentException.ThrowIfNullOrEmpty(TerminalName);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(TerminalName.Length, MaxTerminalNameLength);

		foreach (char character in TerminalName)
		{
			if (!char.IsAsciiLetterOrDigit(character) && character is not ('.' or '_' or '+' or '-'))
				throw new ArgumentException("The terminal name may hold only letters, digits and . _ + -", nameof(TerminalName));
		}

		ArgumentOutOfRangeException.ThrowIfLessThan(OutputBufferLimit, MinOutputBufferLimit);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(OutputBufferLimit, MaxOutputBufferLimit);

		if (OpenTimeout <= TimeSpan.Zero || OpenTimeout > TimeSpan.FromMinutes(5))
			throw new ArgumentOutOfRangeException(nameof(OpenTimeout), "The open timeout must be between 0 and 5 minutes.");
	}
}
