// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;

namespace FilenQ.TestSupport;

/// <summary>
/// A TCP proxy on loopback that limits how fast a connection moves and delays what passes through it, in both directions, the way a poor link does. A
/// slow server is not a server that has stopped answering (<see cref="SshdFixture.FreezeServerAsync"/> makes one of those): data keeps moving, and what a
/// client does about a transfer that is slow, as against one that has stopped, is what this is for. It forwards bytes and knows nothing of the protocol, so
/// the only thing about the connection that changes is time.
/// </summary>
public sealed class LinkSimulator : IAsyncDisposable
{
	private const int ChunkSize = 8 * 1024;
	private const int QueuedChunks = 64;

	private readonly TcpListener _listener;
	private readonly IPEndPoint _target;
	private readonly long _bytesPerSecond;
	private readonly long _delayTicks;
	private readonly CancellationTokenSource _stopping = new();
	private readonly List<Task> _connections = [];
	private readonly List<TcpClient> _sockets = [];
	private readonly Lock _gate = new();
	private readonly Task _accepting;
	private long _bytesToServer;
	private long _bytesToClient;

	private LinkSimulator(int targetPort, long bytesPerSecond, TimeSpan oneWayDelay)
	{
		_target = new IPEndPoint(IPAddress.Loopback, targetPort);
		_bytesPerSecond = bytesPerSecond;
		_delayTicks = (long)(oneWayDelay.TotalSeconds * Stopwatch.Frequency);

		_listener = new TcpListener(IPAddress.Loopback, 0);
		_listener.Start();
		Port = ((IPEndPoint)_listener.LocalEndpoint).Port;

		_accepting = Task.Run(AcceptAsync);
	}

	/// <summary>The port to connect to instead of the server's.</summary>
	public int Port { get; }

	/// <summary>Bytes that the client has sent through the link so far (counted when they are taken from the client, after the pacing).</summary>
	public long BytesToServer
		=> Interlocked.Read(ref _bytesToServer);

	/// <summary>Bytes that the server has sent through the link so far.</summary>
	public long BytesToClient
		=> Interlocked.Read(ref _bytesToClient);

	/// <param name="targetPort">The server's port on loopback.</param>
	/// <param name="bytesPerSecond">The speed of the link in each direction; zero for no limit.</param>
	/// <param name="oneWayDelay">What each byte waits before it is passed on, in each direction (the round trip takes twice this).</param>
	public static LinkSimulator Start(int targetPort, long bytesPerSecond = 0, TimeSpan oneWayDelay = default)
	{
		ArgumentOutOfRangeException.ThrowIfNegative(bytesPerSecond);
		ArgumentOutOfRangeException.ThrowIfLessThan(oneWayDelay, TimeSpan.Zero);

		return new LinkSimulator(targetPort, bytesPerSecond, oneWayDelay);
	}

	/// <summary>
	/// Ends every connection that is open now the way a pulled cable does, without a word to either side. The link keeps accepting: a connection that is made
	/// afterwards passes through as before.
	/// </summary>
	public void CutConnections()
	{
		TcpClient[] open;

		lock (_gate)
			open = [.. _sockets];

		foreach (TcpClient socket in open)
		{
			try
			{
				// A connection that ended after the list was taken has disposed its client, and a disposed client has no socket any more.
				Socket? underlying = socket.Client;
				underlying?.Close(0);
			}
			catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
			{
				// Closed already.
			}
		}
	}

	public async ValueTask DisposeAsync()
	{
		await _stopping.CancelAsync().ConfigureAwait(false);
		_listener.Stop();

		await _accepting.ConfigureAwait(false);

		Task[] connections;

		lock (_gate)
			connections = [.. _connections];

		_ = await Task.WhenAny(Task.WhenAll(connections), Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false);

		_stopping.Dispose();
	}

	private async Task AcceptAsync()
	{
		try
		{
			while (!_stopping.IsCancellationRequested)
			{
				TcpClient client = await _listener.AcceptTcpClientAsync(_stopping.Token).ConfigureAwait(false);
				Task connection = RunConnectionAsync(client);

				lock (_gate)
				{
					_ = _connections.RemoveAll(static task => task.IsCompleted);
					_connections.Add(connection);
				}
			}
		}
		catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
		{
			// The simulator is being disposed.
		}
	}

	private async Task RunConnectionAsync(TcpClient client)
	{
		using (client)
		using (TcpClient server = new())
		{
			client.NoDelay = true;
			server.NoDelay = true;

			lock (_gate)
			{
				_sockets.Add(client);
				_sockets.Add(server);
			}

			Task? towardServer = null;
			Task? towardClient = null;

			try
			{
				await server.ConnectAsync(_target, _stopping.Token).ConfigureAwait(false);

				towardServer = PumpAsync(client.GetStream(), server.GetStream(), toServer: true);
				towardClient = PumpAsync(server.GetStream(), client.GetStream(), toServer: false);

				// A connection that one side ends is over for both, as with a real link.
				_ = await Task.WhenAny(towardServer, towardClient).ConfigureAwait(false);
			}
			catch (Exception ex) when (IsEndOfConnection(ex))
			{
				// The connection ended the way connections do.
			}
			finally
			{
				lock (_gate)
				{
					_ = _sockets.Remove(client);
					_ = _sockets.Remove(server);
				}

				client.Close();
				server.Close();

				foreach (Task? pump in new[] { towardServer, towardClient })
				{
					if (pump is null)
						continue;

					try
					{
						await pump.ConfigureAwait(false);
					}
					catch (Exception ex) when (IsEndOfConnection(ex))
					{
						// Closed under its feet.
					}
				}
			}
		}
	}

	private static bool IsEndOfConnection(Exception ex)
		=> ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException;

	/// <summary>
	/// Passes the bytes of one direction on. Reading is paced, so that the sender is held back by its full socket buffer like on a slow link, and delivery waits
	/// for the delay of each chunk, so that a chunk is on its way while the next is being read.
	/// </summary>
	private async Task PumpAsync(NetworkStream source, NetworkStream destination, bool toServer)
	{
		Channel<Chunk> queue = Channel.CreateBounded<Chunk>(QueuedChunks);
		Task delivering = DeliverAsync(queue.Reader, destination);
		long paced = Stopwatch.GetTimestamp();

		try
		{
			while (true)
			{
				byte[] buffer = new byte[ChunkSize];
				int count = await source.ReadAsync(buffer, _stopping.Token).ConfigureAwait(false);

				if (count is 0)
					break;

				if (_bytesPerSecond > 0)
				{
					// The link is busy for as long as these bytes take; a reader that is behind its schedule does not wait.
					long now = Stopwatch.GetTimestamp();
					paced = Math.Max(paced, now) + (count * Stopwatch.Frequency / _bytesPerSecond);
					TimeSpan wait = Stopwatch.GetElapsedTime(now, paced);

					if (wait > TimeSpan.Zero)
						await Task.Delay(wait, _stopping.Token).ConfigureAwait(false);
				}

				_ = Interlocked.Add(ref (toServer ? ref _bytesToServer : ref _bytesToClient), count);

				await queue.Writer.WriteAsync(new Chunk(buffer, count, Stopwatch.GetTimestamp() + _delayTicks), _stopping.Token).ConfigureAwait(false);
			}
		}
		finally
		{
			_ = queue.Writer.TryComplete();
		}

		await delivering.ConfigureAwait(false);

		// The end of this direction is passed on.
		destination.Socket.Shutdown(SocketShutdown.Send);
	}

	private async Task DeliverAsync(ChannelReader<Chunk> chunks, NetworkStream destination)
	{
		await foreach (Chunk chunk in chunks.ReadAllAsync(_stopping.Token).ConfigureAwait(false))
		{
			TimeSpan wait = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), chunk.Due);

			if (wait > TimeSpan.Zero)
				await Task.Delay(wait, _stopping.Token).ConfigureAwait(false);

			await destination.WriteAsync(chunk.Data.AsMemory(0, chunk.Count), _stopping.Token).ConfigureAwait(false);
		}
	}

	private readonly record struct Chunk(byte[] Data, int Count, long Due);
}
