// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FilenQ.Ftp.Tests;

/// <summary>
/// A loopback proxy for the control connection that records every byte in both directions: what is on the wire, as a network observer would see it. The tests of the encryption use it to prove
/// that no password and no command that carries a secret travels in the clear, and they always run a control experiment with an unencrypted session to prove that the recording would show one.
/// </summary>
/// <remarks>Only the control connection goes through it. A data connection is made to the port the server names, which is not the port of the proxy.</remarks>
internal sealed class TcpRecordingProxy : IAsyncDisposable
{
	private readonly TcpListener _listener;
	private readonly int _targetPort;
	private readonly CancellationTokenSource _stopping = new();
	private readonly Lock _gate = new();
	private readonly MemoryStream _toServer = new();
	private readonly MemoryStream _toClient = new();
	private readonly List<Socket> _sockets = [];
	private readonly List<Task> _pumps = [];
	private readonly Task _accepting;
	private readonly TaskCompletionSource _clientClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private bool _stalled;

	public TcpRecordingProxy(int targetPort)
	{
		_targetPort = targetPort;
		_listener = new TcpListener(IPAddress.Loopback, 0);
		_listener.Start();
		Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
		_accepting = Task.Run(AcceptAsync);
	}

	public int Port { get; }

	/// <summary>From now on the answers of the server are swallowed: the connection stays open and the client keeps waiting, as for a server that hangs.</summary>
	public void StallReplies()
		=> Volatile.Write(ref _stalled, true);

	/// <summary>Completes when the client has closed its connection to the proxy, or it broke: the way a test sees that a session has shut its connection down.</summary>
	public Task ClientClosed => _clientClosed.Task;

	/// <summary>Everything the client sent, in the order it was sent.</summary>
	public byte[] ClientToServer
	{
		get
		{
			lock (_gate)
				return _toServer.ToArray();
		}
	}

	/// <summary>Everything the server sent.</summary>
	public byte[] ServerToClient
	{
		get
		{
			lock (_gate)
				return _toClient.ToArray();
		}
	}

	/// <summary>What the client sent as text, with every byte that is not printable ASCII kept as it is (the clear text of a protocol, or what looks like noise for an encrypted one).</summary>
	public string ClientText
		=> Encoding.Latin1.GetString(ClientToServer);

	public string ServerText
		=> Encoding.Latin1.GetString(ServerToClient);

	private async Task AcceptAsync()
	{
		try
		{
			while (!_stopping.IsCancellationRequested)
			{
				Socket client = await _listener.AcceptSocketAsync(_stopping.Token).ConfigureAwait(false);
				Socket server = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);

				lock (_gate)
				{
					_sockets.Add(client);
					_sockets.Add(server);
				}

				await server.ConnectAsync(IPAddress.Loopback, _targetPort, _stopping.Token).ConfigureAwait(false);

				lock (_gate)
				{
					_pumps.Add(Task.Run(() => PumpAsync(client, server, _toServer)));
					_pumps.Add(Task.Run(() => PumpAsync(server, client, _toClient)));
				}
			}
		}
		catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
		{
			// Stopping.
		}
	}

	private async Task PumpAsync(Socket source, Socket destination, MemoryStream record)
	{
		byte[] buffer = new byte[16 * 1024];

		try
		{
			while (true)
			{
				int read = await source.ReceiveAsync(buffer, SocketFlags.None, _stopping.Token).ConfigureAwait(false);

				if (read is 0)
					break;

				lock (_gate)
					record.Write(buffer, 0, read);

				if (ReferenceEquals(record, _toClient) && Volatile.Read(ref _stalled))
					continue;

				await destination.SendAsync(buffer.AsMemory(0, read), SocketFlags.None, _stopping.Token).ConfigureAwait(false);
			}

			destination.Shutdown(SocketShutdown.Send);
		}
		catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
		{
			// The other side went away, or the proxy is stopping.
		}
		finally
		{
			// The pump from the client ends when the client closes its end, whichever way it does.
			if (ReferenceEquals(record, _toServer) && !_stopping.IsCancellationRequested)
				_clientClosed.TrySetResult();
		}
	}

	public async ValueTask DisposeAsync()
	{
		await _stopping.CancelAsync().ConfigureAwait(false);
		_listener.Stop();

		Socket[] sockets;
		Task[] pumps;

		lock (_gate)
		{
			sockets = [.. _sockets];
			pumps = [.. _pumps];
		}

		foreach (Socket socket in sockets)
			socket.Dispose();

		await Task.WhenAll([_accepting, .. pumps]).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
		_stopping.Dispose();
	}
}
