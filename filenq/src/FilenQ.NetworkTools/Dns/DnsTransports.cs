// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace FilenQ.NetworkTools.Dns;

/// <summary>What came back from one exchange with a server. A message is carried only for <see cref="DnsAttemptOutcome.Answered"/>.</summary>
/// <param name="Outcome">How the exchange ended.</param>
/// <param name="Message">The bytes of the message (without the length that a stream puts before it); <see langword="null"/> when none came.</param>
/// <param name="IgnoredPackets">How many datagrams were thrown away because they did not answer the question.</param>
/// <param name="Detail">The words of the system for a failure, or what is wrong with the traffic; never text that a server sent.</param>
internal sealed record DnsExchange(DnsAttemptOutcome Outcome, byte[]? Message, int IgnoredPackets, string? Detail)
{
	public static DnsExchange Answered(byte[] message, int ignoredPackets)
		=> new(DnsAttemptOutcome.Answered, message, ignoredPackets, null);

	public static DnsExchange Failed(DnsAttemptOutcome outcome, int ignoredPackets, string? detail)
		=> new(outcome, null, ignoredPackets, detail);
}

/// <summary>Tells whether a datagram answers the question that was sent.</summary>
internal delegate bool DnsDatagramFilter(ReadOnlySpan<byte> datagram);

/// <summary>
/// What the client needs of the network: one exchange over UDP and one over TCP. A time limit that runs out ends the exchange with <see cref="DnsAttemptOutcome.TimedOut"/>; the cancellation of the token
/// that is passed in is thrown as <see cref="OperationCanceledException"/>. Everything else that goes wrong is an outcome, never an exception, so that a query reports it.
/// </summary>
internal interface IDnsTransport
{
	/// <summary>Sends a question in a datagram and waits for a datagram that <paramref name="accept"/> takes.</summary>
	Task<DnsExchange> ExchangeUdpAsync(IPEndPoint server, byte[] query, DnsDatagramFilter accept, TimeSpan timeout, CancellationToken cancellationToken);

	/// <summary>Connects, sends a question after its length and reads the message that follows its length.</summary>
	Task<DnsExchange> ExchangeTcpAsync(IPEndPoint server, byte[] query, TimeSpan timeout, CancellationToken cancellationToken);
}

/// <summary>
/// The exchanges over sockets. A UDP exchange uses a socket of its own that is connected to the server, so that the system itself drops what comes from anywhere else, and a datagram that does not answer the
/// question (another ID, another question, not a response) is thrown away and waited past, at most <see cref="MaxIgnoredPackets"/> times, so that traffic that a stranger sends cannot hold the exchange
/// for long or end it.
/// </summary>
internal sealed class SocketDnsTransport : IDnsTransport
{
	/// <summary>The most datagrams that an exchange throws away before it gives up.</summary>
	public const int MaxIgnoredPackets = 32;

	private const int MaxDatagramLength = 65535;

	public async Task<DnsExchange> ExchangeUdpAsync(IPEndPoint server, byte[] query, DnsDatagramFilter accept, TimeSpan timeout, CancellationToken cancellationToken)
	{
		int ignored = 0;

		try
		{
			using Socket socket = new(server.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
			using CancellationTokenSource timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

			timer.CancelAfter(timeout);

			await socket.ConnectAsync(server, timer.Token).ConfigureAwait(false);
			_ = await socket.SendAsync(query, SocketFlags.None, timer.Token).ConfigureAwait(false);

			byte[] buffer = new byte[MaxDatagramLength];

			while (true)
			{
				int length = await socket.ReceiveAsync(buffer, SocketFlags.None, timer.Token).ConfigureAwait(false);

				if (accept(buffer.AsSpan(0, length)))
					return DnsExchange.Answered(buffer.AsSpan(0, length).ToArray(), ignored);

				if (++ignored > MaxIgnoredPackets)
					return DnsExchange.Failed(DnsAttemptOutcome.Malformed, ignored, "Too many datagrams came that did not answer the question.");
			}
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
		{
			return DnsExchange.Failed(DnsAttemptOutcome.TimedOut, ignored, null);
		}
		catch (SocketException ex)
		{
			return Map(ex, ignored, udp: true);
		}
	}

	public async Task<DnsExchange> ExchangeTcpAsync(IPEndPoint server, byte[] query, TimeSpan timeout, CancellationToken cancellationToken)
	{
		try
		{
			using Socket socket = new(server.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
			using CancellationTokenSource timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

			timer.CancelAfter(timeout);

			await socket.ConnectAsync(server, timer.Token).ConfigureAwait(false);

			byte[] framed = new byte[2 + query.Length];

			BinaryPrimitives.WriteUInt16BigEndian(framed, (ushort)query.Length);
			query.CopyTo(framed, 2);

			int sent = 0;

			while (sent < framed.Length)
				sent += await socket.SendAsync(framed.AsMemory(sent), SocketFlags.None, timer.Token).ConfigureAwait(false);

			byte[] prefix = new byte[2];

			if (!await ReadExactlyAsync(socket, prefix, timer.Token).ConfigureAwait(false))
				return DnsExchange.Failed(DnsAttemptOutcome.Failed, 0, "ConnectionClosed");

			byte[] message = new byte[BinaryPrimitives.ReadUInt16BigEndian(prefix)];

			if (!await ReadExactlyAsync(socket, message, timer.Token).ConfigureAwait(false))
				return DnsExchange.Failed(DnsAttemptOutcome.Failed, 0, "ConnectionClosed");

			return DnsExchange.Answered(message, 0);
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
		{
			return DnsExchange.Failed(DnsAttemptOutcome.TimedOut, 0, null);
		}
		catch (SocketException ex)
		{
			return Map(ex, 0, udp: false);
		}
	}

	/// <summary>Fills the buffer; false when the server closed the connection first.</summary>
	private static async Task<bool> ReadExactlyAsync(Socket socket, byte[] buffer, CancellationToken cancellationToken)
	{
		int read = 0;

		while (read < buffer.Length)
		{
			int count = await socket.ReceiveAsync(buffer.AsMemory(read), SocketFlags.None, cancellationToken).ConfigureAwait(false);

			if (count is 0)
				return false;

			read += count;
		}

		return true;
	}

	/// <summary>
	/// What a socket error means for the exchange. Over UDP the answer of the network to a datagram that nobody listens for shows as a refusal (Linux and macOS) or as a reset (Windows); over TCP a reset
	/// is a connection that the server ended and is a failure of its own.
	/// </summary>
	internal static DnsExchange Map(SocketException ex, int ignored, bool udp)
	{
		DnsAttemptOutcome outcome = ex.SocketErrorCode switch
		{
			SocketError.ConnectionRefused or SocketError.NetworkUnreachable or SocketError.HostUnreachable or SocketError.NetworkDown or SocketError.HostDown => DnsAttemptOutcome.Unreachable,
			SocketError.ConnectionReset when udp => DnsAttemptOutcome.Unreachable,
			SocketError.TimedOut => DnsAttemptOutcome.TimedOut,
			_ => DnsAttemptOutcome.Failed,
		};

		return DnsExchange.Failed(outcome, ignored, ex.SocketErrorCode.ToString());
	}
}
