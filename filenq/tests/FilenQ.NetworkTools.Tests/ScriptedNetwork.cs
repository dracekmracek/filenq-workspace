// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FilenQ.NetworkTools.Tests;

/// <summary>A resolver that answers as a test says, and counts how often it was asked.</summary>
internal sealed class ScriptedResolver(Func<string, CancellationToken, ValueTask<Resolution>> script) : IHostResolver
{
	private int _calls;

	public int Calls
		=> Volatile.Read(ref _calls);

	public static ScriptedResolver Answering(params IPAddress[] addresses)
		=> new((_, _) => ValueTask.FromResult(new Resolution(NameResolution.Resolved, addresses, null)));

	public static ScriptedResolver Failing(NameResolution outcome)
		=> new((_, _) => ValueTask.FromResult(Resolution.Of(outcome)));

	/// <summary>A resolver that never answers; only its cancellation ends the wait.</summary>
	public static ScriptedResolver Silent()
		=> new(async (_, token) =>
		{
			await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);

			return default;
		});

	public ValueTask<Resolution> ResolveAsync(string host, CancellationToken cancellationToken)
	{
		_ = Interlocked.Increment(ref _calls);

		return script(host, cancellationToken);
	}
}

/// <summary>A connector that behaves as a test says for every address, and records what it was asked to do.</summary>
internal sealed class ScriptedConnector(Func<IPEndPoint, CancellationToken, ValueTask<Stream>> script) : ITcpConnector
{
	private readonly Lock _gate = new();
	private readonly List<IPEndPoint> _endpoints = [];
	private readonly List<CancellationToken> _tokens = [];

	public IReadOnlyList<IPEndPoint> Endpoints
	{
		get
		{
			lock (_gate)
				return [.. _endpoints];
		}
	}

	public IReadOnlyList<CancellationToken> Tokens
	{
		get
		{
			lock (_gate)
				return [.. _tokens];
		}
	}

	public static ScriptedConnector Failing(SocketError error)
		=> new((_, _) => throw new SocketException((int)error));

	/// <summary>A connector whose connections never complete; only their cancellation ends the wait.</summary>
	public static ScriptedConnector Hanging()
		=> new(async (_, token) =>
		{
			await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);

			return Stream.Null;
		});

	public ValueTask<Stream> ConnectAsync(IPEndPoint endpoint, CancellationToken cancellationToken)
	{
		lock (_gate)
		{
			_endpoints.Add(endpoint);
			_tokens.Add(cancellationToken);
		}

		return script(endpoint, cancellationToken);
	}
}

/// <summary>
/// A stream that delivers what a test scripted, with pauses, and then either ends or stays silent. It records what was written to it (a tool must write nothing),
/// how often it was read and whether it was disposed.
/// </summary>
internal sealed class ScriptedStream : Stream
{
	private readonly Queue<(TimeSpan Delay, byte[] Data)> _script;
	private readonly bool _endsAtEnd;
	private byte[] _remainder = [];
	private int _reads;
	private int _written;
	private bool _disposed;

	public ScriptedStream(IEnumerable<(TimeSpan Delay, byte[] Data)> script, bool endsAtEnd = true)
	{
		_script = new Queue<(TimeSpan, byte[])>(script);
		_endsAtEnd = endsAtEnd;
	}

	public static ScriptedStream Saying(string text, bool endsAtEnd = true)
		=> new([(TimeSpan.Zero, Encoding.UTF8.GetBytes(text))], endsAtEnd);

	public static ScriptedStream SayingBytes(byte[] data, bool endsAtEnd = true)
		=> new([(TimeSpan.Zero, data)], endsAtEnd);

	public static ScriptedStream Silent()
		=> new([], endsAtEnd: false);

	/// <summary>A stream whose every read fails as a connection that the peer reset or the network lost does.</summary>
	public static ScriptedStream Failing(Exception failure)
		=> new([], endsAtEnd: false) { ReadFailure = failure };

	/// <summary>What happens at the start of every read, before it answers (a test cancels a token at the moment the read ends, for instance).</summary>
	public Action? OnRead { get; init; }

	public Exception? ReadFailure { get; init; }

	public int Reads
		=> Volatile.Read(ref _reads);

	public int BytesWritten
		=> Volatile.Read(ref _written);

	public bool Disposed
		=> Volatile.Read(ref _disposed);

	public override bool CanRead => true;

	public override bool CanSeek => false;

	public override bool CanWrite => true;

	public override long Length => throw new NotSupportedException();

	public override long Position
	{
		get => throw new NotSupportedException();
		set => throw new NotSupportedException();
	}

	public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
	{
		_ = Interlocked.Increment(ref _reads);
		OnRead?.Invoke();

		if (ReadFailure is not null)
			throw ReadFailure;

		if (_remainder.Length is 0)
		{
			if (!_script.TryPeek(out (TimeSpan Delay, byte[] Data) next))
			{
				if (_endsAtEnd)
					return 0;

				await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);

				return 0;
			}

			if (next.Delay > TimeSpan.Zero)
				await Task.Delay(next.Delay, cancellationToken).ConfigureAwait(false);

			_ = _script.Dequeue();
			_remainder = next.Data;
		}

		int count = Math.Min(buffer.Length, _remainder.Length);

		_remainder.AsMemory(0, count).CopyTo(buffer);
		_remainder = _remainder[count..];

		return count;
	}

	public override int Read(byte[] buffer, int offset, int count)
		=> throw new NotSupportedException();

	public override void Write(byte[] buffer, int offset, int count)
		=> _ = Interlocked.Add(ref _written, count);

	public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
	{
		_ = Interlocked.Add(ref _written, buffer.Length);

		return ValueTask.CompletedTask;
	}

	public override void Flush()
	{
	}

	public override long Seek(long offset, SeekOrigin origin)
		=> throw new NotSupportedException();

	public override void SetLength(long value)
		=> throw new NotSupportedException();

	protected override void Dispose(bool disposing)
	{
		Volatile.Write(ref _disposed, true);
		base.Dispose(disposing);
	}
}

/// <summary>What a <see cref="LoopbackServer"/> does with a connection once it has accepted it.</summary>
internal enum LoopbackBehavior
{
	/// <summary>Says the greeting (if any), then waits for the client to end the connection, counting the bytes the client sends.</summary>
	WaitForClose,

	/// <summary>Closes the connection in an orderly way at once.</summary>
	CloseAtOnce,

	/// <summary>Resets the connection at once (the client sees a reset, not an end of the stream).</summary>
	ResetAtOnce,
}

/// <summary>A real listener on a loopback address that does what a test says with each connection and counts what it saw.</summary>
internal sealed class LoopbackServer : IAsyncDisposable
{
	private readonly TcpListener _listener;
	private readonly CancellationTokenSource _stop = new();
	private readonly byte[]? _greeting;
	private readonly LoopbackBehavior _behavior;
	private readonly Task _accepting;
	private int _accepted;
	private long _received;
	private int _closedByPeer;

	public LoopbackServer(IPAddress? address = null, byte[]? greeting = null, LoopbackBehavior behavior = LoopbackBehavior.WaitForClose)
	{
		_greeting = greeting;
		_behavior = behavior;
		_listener = new TcpListener(address ?? IPAddress.Loopback, 0);
		_listener.Start();
		Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
		_accepting = Task.Run(AcceptAsync);
	}

	public int Port { get; }

	public int Accepted
		=> Volatile.Read(ref _accepted);

	/// <summary>How many bytes the clients sent in all.</summary>
	public long Received
		=> Interlocked.Read(ref _received);

	/// <summary>How many connections the client ended while the server waited.</summary>
	public int ClosedByPeer
		=> Volatile.Read(ref _closedByPeer);

	/// <summary>A closed port: the port of a listener that has been stopped.</summary>
	public static int ClosedPort(IPAddress? address = null)
	{
		TcpListener listener = new(address ?? IPAddress.Loopback, 0);
		listener.Start();

		int port = ((IPEndPoint)listener.LocalEndpoint).Port;

		listener.Stop();

		return port;
	}

	/// <summary>Waits until the clients have ended <paramref name="count"/> connections.</summary>
	public Task<bool> WaitForClosedAsync(int count, TimeSpan timeout, CancellationToken cancellationToken)
		=> FilenQ.TestSupport.TestWait.UntilAsync(() => ClosedByPeer >= count, timeout, cancellationToken);

	public async ValueTask DisposeAsync()
	{
		await _stop.CancelAsync().ConfigureAwait(false);
		_listener.Stop();

		try
		{
			await _accepting.ConfigureAwait(false);
		}
		catch (OperationCanceledException)
		{
		}

		_stop.Dispose();
	}

	private async Task AcceptAsync()
	{
		List<Task> handlers = [];

		try
		{
			while (!_stop.IsCancellationRequested)
			{
				Socket socket = await _listener.AcceptSocketAsync(_stop.Token).ConfigureAwait(false);

				_ = Interlocked.Increment(ref _accepted);
				handlers.Add(HandleAsync(socket));
			}
		}
		catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
		{
		}

		await Task.WhenAll(handlers).ConfigureAwait(false);
	}

	private async Task HandleAsync(Socket socket)
	{
		using (socket)
		{
			try
			{
				switch (_behavior)
				{
					case LoopbackBehavior.CloseAtOnce:
						socket.Shutdown(SocketShutdown.Both);

						return;

					case LoopbackBehavior.ResetAtOnce:
						socket.LingerState = new LingerOption(enable: true, seconds: 0);

						return;

					default:
						if (_greeting is not null)
							_ = await socket.SendAsync(_greeting, _stop.Token).ConfigureAwait(false);

						await CountAsync(socket).ConfigureAwait(false);

						return;
				}
			}
			catch (Exception ex) when (ex is SocketException or OperationCanceledException or ObjectDisposedException)
			{
			}
		}
	}

	private async Task CountAsync(Socket socket)
	{
		byte[] buffer = new byte[1024];

		while (true)
		{
			int read = await socket.ReceiveAsync(buffer, _stop.Token).ConfigureAwait(false);

			if (read is 0)
			{
				_ = Interlocked.Increment(ref _closedByPeer);

				return;
			}

			_ = Interlocked.Add(ref _received, read);
		}
	}
}
