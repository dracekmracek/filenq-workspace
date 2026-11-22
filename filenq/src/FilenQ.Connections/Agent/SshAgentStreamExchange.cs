// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers.Binary;
using System.Net.Sockets;

namespace FilenQ.Connections.Agent;

/// <summary>
/// One exchange with an agent over a stream (a Unix socket, a named pipe): a connection is opened for the request and closed after the answer, and a message goes over
/// the stream with its length in front of it, as a <c>uint32</c> (draft-miller-ssh-agent, section 3). A connection per request is what <c>ssh-add</c> does too; it costs a few
/// microseconds, and an agent that was restarted in between is simply found again.
/// </summary>
internal static class SshAgentStreamExchange
{
	/// <summary>Opens the connection to the agent. It throws <see cref="SshAgentException"/> for what it knows about the failure; the caller's token ends it with an <see cref="OperationCanceledException"/>.</summary>
	internal delegate Task<Stream> Connect(CancellationToken cancellationToken);

	/// <param name="connect">Opens the connection.</param>
	/// <param name="request">The message to send, without its length.</param>
	/// <param name="timeout">How long the whole exchange may take, the connection included.</param>
	/// <param name="cancellationToken">Cancels the exchange.</param>
	/// <exception cref="SshAgentException">The agent cannot be reached, did not answer in time, closed the connection, or sent a length that no message has.</exception>
	internal static async Task<byte[]> ExchangeAsync(Connect connect, ReadOnlyMemory<byte> request, TimeSpan timeout, CancellationToken cancellationToken)
	{
		if (request.IsEmpty || request.Length > SshAgentProtocol.MaxMessageLength)
			throw new ArgumentException("A message to an agent is not empty and not longer than 256 KiB.", nameof(request));

		ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);

		using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		deadline.CancelAfter(timeout);

		try
		{
			Stream stream = await connect(deadline.Token).ConfigureAwait(false);

			await using (stream.ConfigureAwait(false))
			{
				return await ExchangeAsync(stream, request, deadline.Token).ConfigureAwait(false);
			}
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
		{
			// Not the caller's token: the time ran out.
			throw new SshAgentException(SshAgentFailureReason.TimedOut, "The SSH agent did not answer in time.");
		}
	}

	private static async Task<byte[]> ExchangeAsync(Stream stream, ReadOnlyMemory<byte> request, CancellationToken cancellationToken)
	{
		try
		{
			// The length and the message go out in one write, so that an agent that reads the length first finds the message behind it.
			byte[] frame = new byte[sizeof(uint) + request.Length];
			BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)request.Length);
			request.CopyTo(frame.AsMemory(sizeof(uint)));

			await stream.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
			await stream.FlushAsync(cancellationToken).ConfigureAwait(false);

			byte[] header = new byte[sizeof(uint)];
			await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);

			uint length = BinaryPrimitives.ReadUInt32BigEndian(header);

			if (length is 0 || length > SshAgentProtocol.MaxMessageLength)
				throw new SshAgentException(SshAgentFailureReason.BadAnswer, "The SSH agent announced a message that no agent sends.");

			byte[] message = new byte[length];
			await stream.ReadExactlyAsync(message, cancellationToken).ConfigureAwait(false);

			return message;
		}
		catch (Exception ex) when (ex is EndOfStreamException or IOException or SocketException or ObjectDisposedException)
		{
			// A stream may report the end of the time as a failed read; it is the time that ended, not the agent.
			cancellationToken.ThrowIfCancellationRequested();

			throw new SshAgentException(SshAgentFailureReason.Disconnected, "The SSH agent closed the connection before it had answered.", ex);
		}
	}
}
