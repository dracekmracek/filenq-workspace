// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Sockets;

namespace FilenQ.NetworkTools;

/// <summary>Opens a TCP connection to one address. It is a seam so that a test can make a connection hang, fail in a chosen way or hand out a stream of its own.</summary>
internal interface ITcpConnector
{
	/// <summary>Connects and returns the stream; disposing it closes the connection. Nothing is sent. A failure is thrown as a <see cref="SocketException"/>, a cancellation as an <see cref="OperationCanceledException"/>.</summary>
	ValueTask<Stream> ConnectAsync(IPEndPoint endpoint, CancellationToken cancellationToken);
}

internal sealed class SocketTcpConnector : ITcpConnector
{
	public static SocketTcpConnector Instance { get; } = new();

	public async ValueTask<Stream> ConnectAsync(IPEndPoint endpoint, CancellationToken cancellationToken)
	{
		Socket socket = new(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };

		try
		{
			await socket.ConnectAsync(endpoint, cancellationToken).ConfigureAwait(false);

			return new NetworkStream(socket, ownsSocket: true);
		}
		catch
		{
			socket.Dispose();

			throw;
		}
	}
}

/// <summary>What a failed connection means to a person.</summary>
internal static class TcpOutcomes
{
	/// <summary>The attempt that a failed connection to <paramref name="address"/> makes: a refusal, a timeout and an unreachable network have outcomes of their own, and anything else is a failure that names the socket error.</summary>
	public static TcpAttempt Failure(IPAddress address, SocketException error, TimeSpan elapsed)
	{
		TcpAttemptOutcome outcome = error.SocketErrorCode switch
		{
			SocketError.ConnectionRefused => TcpAttemptOutcome.Refused,
			SocketError.TimedOut => TcpAttemptOutcome.TimedOut,
			SocketError.HostUnreachable or SocketError.NetworkUnreachable or SocketError.NetworkDown or SocketError.HostDown => TcpAttemptOutcome.Unreachable,
			_ => TcpAttemptOutcome.Failed,
		};

		return new TcpAttempt(address, outcome, elapsed, outcome is TcpAttemptOutcome.Failed ? error.SocketErrorCode.ToString() : null);
	}
}
