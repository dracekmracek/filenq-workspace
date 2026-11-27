// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Sockets;
using FilenQ.NetworkTools.Dns;
using FilenQ.TestSupport;

namespace FilenQ.NetworkTools.Tests;

/// <summary>A question that reached a scripted server, and how it came.</summary>
/// <param name="Transport">How the question came.</param>
/// <param name="Query">What the question says.</param>
/// <param name="Remote">Where it came from.</param>
/// <param name="TrailingBytes">Over TCP: the bytes that had already arrived after the message, which the length before it did not announce; always zero over UDP.</param>
internal sealed record DnsServerRequest(DnsTransportKind Transport, DnsQueryInfo Query, IPEndPoint Remote, int TrailingBytes = 0);

/// <summary>What a scripted server does with a question.</summary>
internal sealed record DnsServerAction(IReadOnlyList<byte[]> Messages, TimeSpan Delay, bool Unframed, bool Hangup, int ChunkSize = 0, bool Hold = false, bool Reset = false)
{
	/// <summary>Sends each message: as a datagram over UDP, and over TCP after its length.</summary>
	public static DnsServerAction Reply(params byte[][] messages)
		=> new(messages, TimeSpan.Zero, false, false);

	/// <summary>Sends each message after a pause.</summary>
	public static DnsServerAction After(TimeSpan delay, params byte[][] messages)
		=> new(messages, delay, false, false);

	/// <summary>Says nothing at all (a connection over TCP stays open).</summary>
	public static DnsServerAction Silence { get; } = new([], TimeSpan.Zero, false, false);

	/// <summary>Sends the bytes as they are: one datagram over UDP, and over TCP the bytes without a length before them.</summary>
	public static DnsServerAction Raw(params byte[][] bytes)
		=> new(bytes, TimeSpan.Zero, true, false);

	/// <summary>Over TCP, closes the connection without an answer; over UDP, says nothing.</summary>
	public static DnsServerAction Close { get; } = new([], TimeSpan.Zero, false, true);

	/// <summary>Over TCP, ends the connection with a reset, as a program that crashed does; over UDP, says nothing.</summary>
	public static DnsServerAction Abort { get; } = new([], TimeSpan.Zero, false, false, Reset: true);

	/// <summary>Sends the messages (over TCP, with their lengths) in pieces of the given size, with a pause between the pieces.</summary>
	public static DnsServerAction Trickle(int chunkSize, params byte[][] messages)
		=> new(messages, TimeSpan.Zero, false, false, chunkSize);

	/// <summary>Sends the messages, then closes the connection (over TCP).</summary>
	public DnsServerAction ThenClose()
		=> this with { Hangup = true };

	/// <summary>Sends the messages, then keeps the connection open without sending anything more (over TCP).</summary>
	public DnsServerAction ThenHold()
		=> this with { Hold = true };
}

/// <summary>
/// A name server on the loopback address that answers as a test says: a socket for UDP and a listener for TCP on the same port, and a script that is given each question and returns what to send. The
/// script writes the bytes of its answers itself (<see cref="WireBuilder"/>), so that what the client reads is what the test wrote and not what the library would have written.
/// </summary>
internal sealed class ScriptedDnsServer : IAsyncDisposable
{
	private readonly Socket _udp;
	private readonly TcpListener _tcp;
	private readonly Func<DnsServerRequest, DnsServerAction> _script;
	private readonly CancellationTokenSource _stop = new();
	private readonly Lock _gate = new();
	private readonly List<DnsServerRequest> _requests = [];
	private readonly List<Task> _tasks = [];
	private Task _udpLoop = Task.CompletedTask;
	private Task _tcpLoop = Task.CompletedTask;

	private ScriptedDnsServer(Socket udp, TcpListener tcp, Func<DnsServerRequest, DnsServerAction> script)
	{
		_udp = udp;
		_tcp = tcp;
		_script = script;
		Endpoint = (IPEndPoint)udp.LocalEndPoint!;
	}

	public IPEndPoint Endpoint { get; }

	public IReadOnlyList<DnsServerRequest> Requests
	{
		get
		{
			lock (_gate)
				return [.. _requests];
		}
	}

	public int Count(DnsTransportKind transport)
		=> Requests.Count(request => request.Transport == transport);

	/// <summary>Starts a server whose script is called for every question; on the IPv6 loopback address when <paramref name="ipv6"/> is set, which not every computer has.</summary>
	public static ScriptedDnsServer Start(Func<DnsServerRequest, DnsServerAction> script, bool ipv6 = false)
	{
		IPAddress address = ipv6 ? IPAddress.IPv6Loopback : IPAddress.Loopback;

		// A port that is free for UDP is not always free for TCP: take another one when it is not.
		for (int attempt = 0; attempt < 50; attempt++)
		{
			Socket udp;

			try
			{
				udp = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
				udp.Bind(new IPEndPoint(address, 0));
			}
			catch (SocketException ex) when (ipv6)
			{
				throw new IntegrationPrerequisiteMissingException($"The IPv6 loopback address cannot be used on this computer ({ex.SocketErrorCode}).");
			}

			TcpListener tcp = new(address, ((IPEndPoint)udp.LocalEndPoint!).Port);

			try
			{
				tcp.Start();
			}
			catch (SocketException)
			{
				udp.Dispose();

				continue;
			}

			ScriptedDnsServer server = new(udp, tcp, script);

			server._udpLoop = Task.Run(server.ServeUdpAsync);
			server._tcpLoop = Task.Run(server.ServeTcpAsync);

			return server;
		}

		throw new InvalidOperationException("No port was free for both UDP and TCP.");
	}

	public async ValueTask DisposeAsync()
	{
		await _stop.CancelAsync().ConfigureAwait(false);
		_udp.Dispose();
		_tcp.Stop();

		Task[] tasks;

		lock (_gate)
			tasks = [.. _tasks, _udpLoop, _tcpLoop];

		foreach (Task task in tasks)
		{
			try
			{
				await task.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
			}
			catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException or IOException or TimeoutException)
			{
				// The server is shutting down: what its tasks were doing is of no interest.
			}
		}

		_stop.Dispose();
	}

	private void Track(Task task)
	{
		lock (_gate)
			_tasks.Add(task);
	}

	private DnsServerAction Receive(DnsServerRequest request)
	{
		lock (_gate)
			_requests.Add(request);

		return _script(request);
	}

	private async Task ServeUdpAsync()
	{
		byte[] buffer = new byte[65535];
		EndPoint any = new IPEndPoint(Endpoint.AddressFamily is AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);

		try
		{
			while (!_stop.IsCancellationRequested)
			{
				SocketReceiveFromResult received = await _udp.ReceiveFromAsync(buffer, SocketFlags.None, any, _stop.Token).ConfigureAwait(false);

				Track(AnswerUdpAsync(buffer.AsSpan(0, received.ReceivedBytes).ToArray(), (IPEndPoint)received.RemoteEndPoint));
			}
		}
		catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
		{
			// Stopped.
		}
	}

	private async Task AnswerUdpAsync(byte[] datagram, IPEndPoint remote)
	{
		DnsServerAction action = Receive(new DnsServerRequest(DnsTransportKind.Udp, DnsQueryInfo.Read(datagram), remote));

		if (action.Delay > TimeSpan.Zero)
			await Task.Delay(action.Delay, _stop.Token).ConfigureAwait(false);

		foreach (byte[] message in action.Messages)
			_ = await _udp.SendToAsync(message, SocketFlags.None, remote, _stop.Token).ConfigureAwait(false);
	}

	private async Task ServeTcpAsync()
	{
		try
		{
			while (!_stop.IsCancellationRequested)
			{
				TcpClient client = await _tcp.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);

				Track(AnswerTcpAsync(client));
			}
		}
		catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
		{
			// Stopped.
		}
	}

	private async Task AnswerTcpAsync(TcpClient client)
	{
		try
		{
			using (client)
			{
				NetworkStream stream = client.GetStream();
				IPEndPoint remote = (IPEndPoint)client.Client.RemoteEndPoint!;
				byte[] prefix = new byte[2];

				while (await stream.ReadAtLeastAsync(prefix, 2, throwOnEndOfStream: false, _stop.Token).ConfigureAwait(false) is 2)
				{
					byte[] message = new byte[(prefix[0] << 8) | prefix[1]];

					await stream.ReadExactlyAsync(message, _stop.Token).ConfigureAwait(false);

					DnsServerAction action = Receive(new DnsServerRequest(DnsTransportKind.Tcp, DnsQueryInfo.Read(message), remote, client.Available));

					if (action.Delay > TimeSpan.Zero)
						await Task.Delay(action.Delay, _stop.Token).ConfigureAwait(false);

					foreach (byte[] reply in action.Messages)
					{
						byte[] bytes = action.Unframed ? reply : [(byte)(reply.Length >> 8), (byte)reply.Length, .. reply];

						for (int offset = 0; offset < bytes.Length; offset += action.ChunkSize > 0 ? action.ChunkSize : bytes.Length)
						{
							int count = action.ChunkSize > 0 ? Math.Min(action.ChunkSize, bytes.Length - offset) : bytes.Length;

							await stream.WriteAsync(bytes.AsMemory(offset, count), _stop.Token).ConfigureAwait(false);

							if (action.ChunkSize > 0)
								await Task.Delay(1, _stop.Token).ConfigureAwait(false);
						}
					}

					if (action.Reset)
					{
						// A linger time of zero makes the close a reset and not an orderly end.
						client.LingerState = new LingerOption(true, 0);

						return;
					}

					if (action.Hold)
						await Task.Delay(Timeout.InfiniteTimeSpan, _stop.Token).ConfigureAwait(false);

					if (action.Hangup || action.Unframed)
						return;
				}
			}
		}
		catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException or IOException)
		{
			// The client went away or the server is stopping.
		}
	}
}
