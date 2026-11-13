// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Sockets;

namespace FilenQ.TestSupport;

public static class TestPorts
{
	/// <summary>Reserves and releases a free loopback port. A small race with other processes is inherent; callers retry on bind failure.</summary>
	public static int GetFreeTcpPort()
	{
		using TcpListener listener = new(IPAddress.Loopback, 0);
		listener.Start();
		return ((IPEndPoint)listener.LocalEndpoint).Port;
	}

	/// <summary>Waits until something accepts TCP connections on <paramref name="endpoint"/>, or the process died / the timeout elapsed.</summary>
	public static async Task WaitForListenerAsync(IPEndPoint endpoint, TimeSpan timeout, Func<bool>? hasFailed = null)
	{
		using CancellationTokenSource cts = new(timeout);
		while (true)
		{
			if (hasFailed?.Invoke() is true)
				throw new InvalidOperationException($"The server for {endpoint} exited before it started listening.");

			using Socket socket = new(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
			try
			{
				await socket.ConnectAsync(endpoint, cts.Token).ConfigureAwait(false);
				return;
			}
			catch (SocketException)
			{
				try
				{
					await Task.Delay(50, cts.Token).ConfigureAwait(false);
				}
				catch (OperationCanceledException)
				{
					throw new TimeoutException($"Nothing listened on {endpoint} within {timeout}.");
				}
			}
			catch (OperationCanceledException)
			{
				throw new TimeoutException($"Nothing listened on {endpoint} within {timeout}.");
			}
		}
	}
}

/// <summary>Bounded polling for conditions that become true asynchronously. Prefer it over fixed sleeps.</summary>
public static class TestWait
{
	public static async Task<bool> UntilAsync(Func<bool> condition, TimeSpan timeout, CancellationToken cancellationToken = default)
	{
		using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		cts.CancelAfter(timeout);
		try
		{
			while (!condition())
				await Task.Delay(TimeSpan.FromMilliseconds(5), cts.Token).ConfigureAwait(false);

			return true;
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
		{
			return condition();
		}
	}
}

/// <summary>Loopback TCP server that echoes every byte back. Used as the tunnel destination.</summary>
public sealed class TcpEchoServer : IAsyncDisposable
{
	private readonly TcpListener _listener;
	private readonly CancellationTokenSource _cts = new();
	private readonly Task _acceptLoop;
	private int _acceptedConnections;

	public TcpEchoServer()
	{
		_listener = new TcpListener(IPAddress.Loopback, 0);
		_listener.Start();
		Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
		_acceptLoop = AcceptLoopAsync();
	}

	public int Port { get; }

	public int AcceptedConnections
		=> Volatile.Read(ref _acceptedConnections);

	/// <summary>A client's connect can complete (kernel backlog) before this server's accept loop runs; wait for the accept.</summary>
	public Task<bool> WaitForAcceptedAsync(int minimumCount, TimeSpan timeout)
		=> TestWait.UntilAsync(() => AcceptedConnections >= minimumCount, timeout);

	private async Task AcceptLoopAsync()
	{
		try
		{
			while (!_cts.IsCancellationRequested)
			{
				TcpClient client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
				Interlocked.Increment(ref _acceptedConnections);
				_ = EchoAsync(client);
			}
		}
		catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
		{
			// Shutting down.
		}
	}

	private async Task EchoAsync(TcpClient client)
	{
		using (client)
		{
			try
			{
				NetworkStream stream = client.GetStream();
				byte[] buffer = new byte[4096];
				int read;
				while ((read = await stream.ReadAsync(buffer, _cts.Token).ConfigureAwait(false)) > 0)
					await stream.WriteAsync(buffer.AsMemory(0, read), _cts.Token).ConfigureAwait(false);
			}
			catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or SocketException)
			{
				// Client went away or the server is stopping.
			}
		}
	}

	public async ValueTask DisposeAsync()
	{
		await _cts.CancelAsync().ConfigureAwait(false);
		_listener.Stop();
		await _acceptLoop.ConfigureAwait(false);
		_cts.Dispose();
	}
}

/// <summary>Accepts TCP connections and never sends a byte, like a server stuck before its SSH identification banner.</summary>
public sealed class SilentTcpServer : IAsyncDisposable
{
	private readonly TcpListener _listener;
	private readonly CancellationTokenSource _cts = new();
	private readonly List<TcpClient> _clients = [];
	private readonly Task _acceptLoop;

	public SilentTcpServer()
	{
		_listener = new TcpListener(IPAddress.Loopback, 0);
		_listener.Start();
		Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
		_acceptLoop = AcceptLoopAsync();
	}

	public int Port { get; }

	public int AcceptedConnections
	{
		get
		{
			lock (_clients)
				return _clients.Count;
		}
	}

	/// <summary>
	/// True once at least one client connected and every connected client has closed its end. "Closed" means this
	/// server reads end-of-stream (graceful FIN) or a reset. Data the client sent before closing is read and discarded:
	/// SSH clients send their identification banner immediately, and unread bytes must not mask a close.
	/// </summary>
	public async Task<bool> AllClientsClosedAsync(TimeSpan timeout)
	{
		using CancellationTokenSource cts = new(timeout);

		try
		{
			// A client's connect can complete (kernel backlog) before the accept loop has run; wait for at least one accept
			// inside the same time budget, otherwise an empty snapshot would be mistaken for "nothing to close".
			if (!await TestWait.UntilAsync(() => AcceptedConnections > 0, timeout, cts.Token).ConfigureAwait(false))
				return false;

			TcpClient[] snapshot;
			lock (_clients)
				snapshot = [.. _clients];

			foreach (TcpClient client in snapshot)
				await DrainUntilClosedAsync(client, cts.Token).ConfigureAwait(false);

			return true;
		}
		catch (OperationCanceledException)
		{
			return false;
		}
	}

	/// <summary>A client's connect can complete (kernel backlog) before this server's accept loop runs; wait for the accept.</summary>
	public Task<bool> WaitForAcceptedAsync(int minimumCount, TimeSpan timeout)
		=> TestWait.UntilAsync(() => AcceptedConnections >= minimumCount, timeout);

	private static async Task DrainUntilClosedAsync(TcpClient client, CancellationToken cancellationToken)
	{
		byte[] buffer = new byte[1024];
		try
		{
			NetworkStream stream = client.GetStream();
			while (await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false) > 0)
			{
				// Discard whatever the client sent before it closed.
			}
		}
		catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or InvalidOperationException)
		{
			// Reset by the peer, or already disposed: the connection is gone.
		}
	}

	private async Task AcceptLoopAsync()
	{
		try
		{
			while (!_cts.IsCancellationRequested)
			{
				TcpClient client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
				lock (_clients)
					_clients.Add(client);
			}
		}
		catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
		{
			// Shutting down.
		}
	}

	public async ValueTask DisposeAsync()
	{
		await _cts.CancelAsync().ConfigureAwait(false);
		_listener.Stop();
		await _acceptLoop.ConfigureAwait(false);

		lock (_clients)
		{
			foreach (TcpClient client in _clients)
				client.Dispose();
		}

		_cts.Dispose();
	}
}
