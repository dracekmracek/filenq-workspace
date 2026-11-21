// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Runtime.ExceptionServices;

namespace FilenQ.Sftp;

/// <summary>
/// The local file as SSH.NET reads it for an upload. When the transfer is canceled, or the local file cannot be read, the data simply ends instead of
/// the read throwing: the library then finishes in order, waits for the answers to what it has sent and closes the remote file. A library that is made
/// to throw leaves the remote file open until the session ends (observed against OpenSSH: one open file in the server per canceled upload), which on
/// some servers also keeps the half-written temporary file from being deleted. <see cref="ThrowIfEnded"/> then reports why the data was cut short.
/// The stream does not own <c>source</c>, and it is read-only and not seekable.
/// </summary>
internal sealed class EndingStream(Stream source, CancellationToken stop) : Stream
{
	private ExceptionDispatchInfo? _failure;
	private bool _ended;

	public override bool CanRead
		=> true;

	public override bool CanSeek
		=> false;

	public override bool CanWrite
		=> false;

	public override long Length
		=> throw new NotSupportedException();

	public override long Position
	{
		get => throw new NotSupportedException();
		set => throw new NotSupportedException();
	}

	/// <summary>
	/// Throws what cut the data short: the failure of the local file (as it was), or the cancellation. Does nothing when the data ran to its end. Call it
	/// after the library has returned.
	/// </summary>
	public void ThrowIfEnded()
	{
		_failure?.Throw();

		if (_ended)
			throw new OperationCanceledException(stop);
	}

	/// <summary>Never throws: the library must see the end of the data, not an exception.</summary>
	public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
	{
		if (_ended || stop.IsCancellationRequested)
		{
			_ended = true;

			return 0;
		}

		try
		{
			return await source.ReadAsync(buffer, stop).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (stop.IsCancellationRequested)
		{
			_ended = true;

			return 0;
		}
#pragma warning disable CA1031 // Whatever the local file throws ends the data and is thrown by ThrowIfEnded, after the library has closed the remote file.
		catch (Exception ex)
#pragma warning restore CA1031
		{
			_failure = ExceptionDispatchInfo.Capture(ex);
			_ended = true;

			return 0;
		}
	}

	public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
		=> ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

	public override int Read(byte[] buffer, int offset, int count)
		=> throw new NotSupportedException("The data is read asynchronously.");

	public override void Flush()
	{
	}

	public override long Seek(long offset, SeekOrigin origin)
		=> throw new NotSupportedException();

	public override void SetLength(long value)
		=> throw new NotSupportedException();

	public override void Write(byte[] buffer, int offset, int count)
		=> throw new NotSupportedException();
}
