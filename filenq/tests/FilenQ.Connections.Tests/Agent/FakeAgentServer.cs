// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Net.Sockets;
using FilenQ.Connections.Agent;
using FilenQ.TestSupport;

namespace FilenQ.Connections.Tests.Agent;

/// <summary>What the fake agent holds of one connection: the stream, and the ways to read a request and to write whatever an agent, broken or not, could write.</summary>
internal sealed class FakeAgentConnection(Stream stream, ConcurrentQueue<byte[]> requests, CancellationToken stopped)
{
	public Stream Stream { get; } = stream;

	/// <summary>Ends when the fake agent is shut down; a handler that hangs waits for it.</summary>
	public CancellationToken Stopped { get; } = stopped;

	/// <summary>Reads one framed message of the client: the length, then that many bytes.</summary>
	public async Task<byte[]> ReadRequestAsync()
	{
		byte[] header = new byte[sizeof(uint)];
		await Stream.ReadExactlyAsync(header, Stopped).ConfigureAwait(false);

		byte[] message = new byte[BinaryPrimitives.ReadUInt32BigEndian(header)];
		await Stream.ReadExactlyAsync(message, Stopped).ConfigureAwait(false);
		requests.Enqueue(message);

		return message;
	}

	/// <summary>Writes a message the way an agent does: its length, then the message.</summary>
	public async Task ReplyAsync(byte[] message)
	{
		byte[] frame = new byte[sizeof(uint) + message.Length];
		BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)message.Length);
		message.CopyTo(frame, sizeof(uint));

		await WriteRawAsync(frame).ConfigureAwait(false);
	}

	/// <summary>Writes exactly these bytes, framed or not.</summary>
	public async Task WriteRawAsync(byte[] bytes)
	{
		await Stream.WriteAsync(bytes, Stopped).ConfigureAwait(false);
		await Stream.FlushAsync(Stopped).ConfigureAwait(false);
	}
}

/// <summary>
/// An agent that the test controls, on a Unix socket or a named pipe: whatever the handler does with a connection is what the client meets, so that what a real agent never does
/// (answers with garbage, stops half-way, says nothing) can be tried. A real <c>ssh-agent</c> is used for what a real agent does; this one is for what it must never be believed to do.
/// </summary>
internal sealed class FakeAgentServer : IAsyncDisposable
{
	private readonly CancellationTokenSource _stop = new();
	private readonly ConcurrentBag<Task> _connections = [];
	private readonly Func<FakeAgentConnection, Task> _handler;
	private readonly TempDirectory? _directory;
	private readonly Socket? _listener;
	private readonly Task _acceptLoop;
	private int _accepted;

	private FakeAgentServer(Func<FakeAgentConnection, Task> handler, TempDirectory? directory, Socket? listener, string address, bool isPipe)
	{
		_handler = handler;
		_directory = directory;
		_listener = listener;
		Address = address;
		IsPipe = isPipe;
		Transport = isPipe ? new NamedPipeAgentTransport(address) : new UnixSocketAgentTransport(address);
		_acceptLoop = Task.Run(isPipe ? AcceptPipesAsync : AcceptSocketsAsync);
	}

	/// <summary>The path of the socket, or the name of the pipe.</summary>
	public string Address { get; }

	public bool IsPipe { get; }

	/// <summary>The transport of the library that reaches this agent.</summary>
	public ISshAgentTransport Transport { get; }

	/// <summary>How many connections were made.</summary>
	public int Accepted
		=> Volatile.Read(ref _accepted);

	/// <summary>The requests that handlers read, in the order they were read.</summary>
	public ConcurrentQueue<byte[]> Requests { get; } = new();

	public static FakeAgentServer StartUnix(Func<FakeAgentConnection, Task> handler)
	{
		TempDirectory directory = TempDirectory.CreateShort("fqf");
		string path = directory.Combine("a");

		Socket listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
		listener.Bind(new UnixDomainSocketEndPoint(path));
		listener.Listen(16);

		return new FakeAgentServer(handler, directory, listener, path, isPipe: false);
	}

	public static FakeAgentServer StartPipe(Func<FakeAgentConnection, Task> handler)
		=> new(handler, directory: null, listener: null, $"fqf-{Guid.NewGuid():N}", isPipe: true);

	/// <summary>Answers every request with the same message.</summary>
	public static Func<FakeAgentConnection, Task> AnswerWith(byte[] message)
		=> async connection =>
		{
			await connection.ReadRequestAsync().ConfigureAwait(false);
			await connection.ReplyAsync(message).ConfigureAwait(false);
		};

	/// <summary>Reads the request and then neither answers nor closes, until the fake agent is shut down.</summary>
	public static async Task HangAsync(FakeAgentConnection connection)
	{
		await connection.ReadRequestAsync().ConfigureAwait(false);
		await Task.Delay(Timeout.Infinite, connection.Stopped).ConfigureAwait(false);
	}

	public async ValueTask DisposeAsync()
	{
		await _stop.CancelAsync().ConfigureAwait(false);
		_listener?.Dispose();

		try
		{
			await Task.WhenAll([_acceptLoop, .. _connections]).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is OperationCanceledException or TimeoutException or IOException or ObjectDisposedException or SocketException)
		{
			// What was in flight ended with the fake agent.
		}

		_stop.Dispose();
		_directory?.Dispose();
	}

	private async Task AcceptSocketsAsync()
	{
		try
		{
			while (!_stop.IsCancellationRequested)
			{
				Socket client = await _listener!.AcceptAsync(_stop.Token).ConfigureAwait(false);
				Start(new NetworkStream(client, ownsSocket: true));
			}
		}
		catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
		{
			// Shut down.
		}
	}

	private async Task AcceptPipesAsync()
	{
		try
		{
			while (!_stop.IsCancellationRequested)
			{
				NamedPipeServerStream pipe = new(Address, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

				try
				{
					await pipe.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
				}
				catch
				{
					await pipe.DisposeAsync().ConfigureAwait(false);
					throw;
				}

				Start(pipe);
			}
		}
		catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or IOException)
		{
			// Shut down.
		}
	}

	private void Start(Stream stream)
	{
		Interlocked.Increment(ref _accepted);

		_connections.Add(Task.Run(async () =>
		{
			try
			{
				await using (stream.ConfigureAwait(false))
					await _handler(new FakeAgentConnection(stream, Requests, _stop.Token)).ConfigureAwait(false);
			}
			catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or SocketException or EndOfStreamException)
			{
				// The client went away, or the fake agent was shut down.
			}
		}));
	}
}
