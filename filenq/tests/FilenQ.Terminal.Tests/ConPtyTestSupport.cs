// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers;

namespace FilenQ.Terminal.Tests;

/// <summary>What the tests of the terminals on this computer have in common: a shell, options with short waits, and a way to start a session on the fake console.</summary>
internal static class ConPtyTestSupport
{
	public static readonly LocalShell Shell = new("pwsh", "PowerShell", @"C:\Program Files\PowerShell\7\pwsh.exe", ["-NoLogo"]);

	/// <summary>Options with waits that a test can outlast: a silent pipe is given up after 150 ms, a program that is not reported after the pipe ended after 300 ms.</summary>
	public static ConPtyOptions Options(ArrayPool<byte>? pool = null, int limit = SshTerminalOptions.MinOutputBufferLimit, TimeSpan? disposeTimeout = null, TimeSpan? exitGrace = null)
		=> new()
		{
			OutputBufferLimit = limit,
			Pool = pool ?? ArrayPool<byte>.Shared,
			ExitQuietTimeout = TimeSpan.FromMilliseconds(150),
			ExitGrace = exitGrace ?? TimeSpan.FromMilliseconds(300),
			DisposeTimeout = disposeTimeout ?? TimeSpan.FromSeconds(20),
		};

	/// <summary>Starts a session of <see cref="Shell"/> on a fake console.</summary>
	public static async Task<(ConPtySession Session, FakePseudoConsole Console)> StartAsync(CancellationToken cancellationToken, ConPtyOptions? options = null, CapturingLogger? logger = null, TerminalSize? size = null, Action<FakePseudoConsole>? prepare = null)
	{
		FakePseudoConsoleFactory factory = new();

		if (prepare is not null)
		{
			factory.Create = _ =>
			{
				FakePseudoConsole made = new();

				prepare(made);

				return made;
			};
		}

		ConPtySession session = await ConPtySession.StartAsync(factory, Shell, size ?? TerminalSize.Default, options ?? Options(), logger, cancellationToken).ConfigureAwait(false);

		return (session, factory.Console!);
	}

	/// <summary>Reads exactly <paramref name="count"/> bytes of output.</summary>
	public static async Task<byte[]> ReadBytesAsync(ITerminalSession session, int count, CancellationToken cancellationToken)
	{
		byte[] result = new byte[count];
		int have = 0;

		while (have < count)
		{
			int read = await session.ReadAsync(result.AsMemory(have), cancellationToken).ConfigureAwait(false);

			if (read is 0)
				throw new InvalidOperationException($"The output ended after {have} of {count} bytes.");

			have += read;
		}

		return result;
	}

	/// <summary>A byte pattern in which no two stretches of 251 bytes are alike, so that a lost, doubled or reordered piece shows.</summary>
	public static byte[] Pattern(int length)
	{
		byte[] data = new byte[length];

		for (int index = 0; index < length; index++)
			data[index] = (byte)((index % 251) + (index / 251 % 5));

		return data;
	}

	/// <summary>A stream that fails every read and write with the exception it was given.</summary>
	internal sealed class FailingStream(Exception failure) : Stream
	{
		public override bool CanRead => true;

		public override bool CanSeek => false;

		public override bool CanWrite => true;

		public override long Length => throw new NotSupportedException();

		public override long Position
		{
			get => throw new NotSupportedException();
			set => throw new NotSupportedException();
		}

		public override void Flush()
		{
		}

		public override int Read(byte[] buffer, int offset, int count)
			=> throw failure;

		public override long Seek(long offset, SeekOrigin origin)
			=> throw new NotSupportedException();

		public override void SetLength(long value)
			=> throw new NotSupportedException();

		public override void Write(byte[] buffer, int offset, int count)
			=> throw failure;
	}
}
