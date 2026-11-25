// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Runtime.ExceptionServices;

namespace FilenQ.Ftp;

/// <summary>
/// Where the library writes the data of a download: the part file. It counts what was written (the progress of the transfer, and the sign of life that keeps the watch over the transfer quiet) and keeps
/// what the local file threw: the library that reads from the server may wrap or swallow it, and the caller must get a full disk as a full disk, not as a failure of the server. It refuses to write beyond the
/// size that the server named, so that a server that sends more cannot fill the disk.
/// </summary>
/// <param name="limit">The length that the file must not grow beyond (the size that the server named), or <see langword="null"/> when the server named none.</param>
internal sealed class DownloadSink(FileStream file, long baseOffset, TransferProgress report, long? limit = null) : Stream
{
	private ExceptionDispatchInfo? _failure;

	public override bool CanRead
		=> false;

	public override bool CanSeek
		=> false;

	public override bool CanWrite
		=> true;

	public override long Length
		=> file.Length;

	public override long Position
	{
		get => file.Position;
		set => throw new NotSupportedException();
	}

	/// <summary>How many bytes of the file this transfer has written (not counting what was there when it began).</summary>
	public long Written
		=> file.Position - baseOffset;

	/// <summary>What the local file threw, when it did. When the library failed, this is the cause, and whatever the library made of it is not.</summary>
	public Exception? LocalFailure
		=> _failure?.SourceException;

	/// <summary>True when the server sent more than the size that it named. What came beyond that size was not written.</summary>
	public bool Overflowed { get; private set; }

	public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
	{
		if (limit is { } max && file.Position + buffer.Length > max)
		{
			Overflowed = true;

			throw new InvalidDataException("The server sent more data than the size that it named.");
		}

		try
		{
			await file.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException or NotSupportedException)
		{
			_failure = ExceptionDispatchInfo.Capture(ex);

			throw;
		}

		report.Report(Written);
	}

	public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
		=> WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

	public override void Write(byte[] buffer, int offset, int count)
		=> throw new NotSupportedException("The data is written asynchronously.");

	public override Task FlushAsync(CancellationToken cancellationToken)
		=> file.FlushAsync(cancellationToken);

	public override void Flush()
	{
	}

	public override int Read(byte[] buffer, int offset, int count)
		=> throw new NotSupportedException();

	public override long Seek(long offset, SeekOrigin origin)
		=> throw new NotSupportedException();

	public override void SetLength(long value)
		=> throw new NotSupportedException();
}

/// <summary>
/// The local file as the library reads it for an upload. When the transfer is canceled, or the local file cannot be read, the data simply ends instead of the read throwing: the library then finishes in
/// order, waits for the answer to what it has sent and closes the data connection, so the conversation with the server stays usable and the half-written file can be removed. <see cref="ThrowIfEnded"/>
/// then reports why the data was cut short. The stream does not own <c>source</c>, and it is read-only and not seekable.
/// </summary>
internal sealed class EndingStream(Stream source, TransferProgress report, CancellationToken stop) : Stream
{
	private ExceptionDispatchInfo? _failure;
	private long _read;
	private bool _ended;

	public override bool CanRead
		=> true;

	public override bool CanSeek
		=> false;

	public override bool CanWrite
		=> false;

	/// <summary>
	/// Not known to the library on purpose. After the last byte the library waits, without a limit, until the data connection has taken as many bytes as the length that it was told at the start; data that
	/// ends early (a cancel, a local file that fails) would then hold the upload for ever. A stream of unknown length is read to its end, whatever that is.
	/// </summary>
	public override long Length
		=> throw new NotSupportedException("The length of the data is not known to the library.");

	public override long Position
	{
		get => _read;
		set => throw new NotSupportedException();
	}

	/// <summary>How many bytes the library has taken.</summary>
	public long BytesRead
		=> Volatile.Read(ref _read);

	/// <summary>What the local file threw, when it did; the data ended there.</summary>
	public Exception? LocalFailure
		=> _failure?.SourceException;

	/// <summary>
	/// Throws what cut the data short: the failure of the local file (as it was), or the cancellation. Does nothing when the data ran to its end. Call it after the library has returned.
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
			int read = await source.ReadAsync(buffer, stop).ConfigureAwait(false);

			if (read > 0)
			{
				_read += read;
				report.Report(_read);
			}

			return read;
		}
		catch (OperationCanceledException) when (stop.IsCancellationRequested)
		{
			_ended = true;

			return 0;
		}
#pragma warning disable CA1031 // Whatever the local file throws ends the data and is thrown by ThrowIfEnded, after the library has closed the data connection.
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
