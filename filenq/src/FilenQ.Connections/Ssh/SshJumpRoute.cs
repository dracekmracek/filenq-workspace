// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Sockets;
using FilenQ.Connections.HostKeys;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace FilenQ.Connections.Ssh;

/// <summary>
/// An open, verified and authenticated connection to a jump host (<c>ssh -J</c>). Another connection reaches its server through it by setting
/// <see cref="SshConnectionOptions.JumpRoute"/>; a route that was opened through another route is the second jump host of a chain, and so on, up to
/// <see cref="SshConnectionOptions.MaxJumpHosts"/>.
/// </summary>
/// <remarks>
/// <para>
/// The jump host is connected like any other server: its host key is verified before a credential is sent, with its own store, pins and old-algorithm opt-ins, and
/// nothing is added to the store here. A connection through the route is made over a forward that the jump host opens to the server, so the server is verified
/// as itself: the key that it presents is compared with the keys trusted for its own address and port, and the jump host is never asked to vouch for it.
/// </para>
/// <para>
/// Lifetime: <see cref="OpenAsync"/> hands the caller one handle. Every connection that was made through the route holds one more until it ends, and the
/// jump host is disconnected when the last handle is let go, so the caller can dispose its own handle as soon as the connections that it wants have been made.
/// </para>
/// <para>
/// Known limitation of SSH.NET, which cannot take a stream as the transport of a connection (documented in <c>docs/KNOWN_LIMITATIONS.md</c>): each connection through
/// a route is reached over a TCP listener on this computer's loopback address, on a port that the operating system chose, for as long as the connection lives. Any
/// program of this computer can connect to it, and what it reaches is the server of that connection only, through the jump host and as the person who opened
/// the route; it cannot choose another destination, and it still has to authenticate to the server.
/// </para>
/// </remarks>
public sealed class SshJumpRoute : IAsyncDisposable
{
	private readonly SshConnection<SshClient> _connection;
	private readonly LostFlag _lost;
	private readonly object _forwardsGate = new();
	private int _leases = 1;
	private int _disposed;

	private SshJumpRoute(SshConnection<SshClient> connection, int depth, LostFlag lost)
	{
		_connection = connection;
		_lost = lost;
		Depth = depth;
	}

	/// <summary>The jump host.</summary>
	public HostEndpoint Endpoint
		=> _connection.Endpoint;

	/// <summary>How many jump hosts a connection through this route goes through: 1 for a route that was opened directly, 2 for one that was opened through another, and so on.</summary>
	public int Depth { get; }

	/// <summary>Whether the connection to the jump host is up. A route that is not cannot carry a new connection; the connections that were made through it fail on their own.</summary>
	public bool IsConnected
		=> !_lost.IsLost && _connection.Client.IsConnected;

	/// <summary>Connects to a jump host, verifies its host key and authenticates; <see cref="SshConnectionOptions.JumpRoute"/> of <paramref name="jumpHost"/> is the jump host before it, if there is one.</summary>
	/// <param name="jumpHost">The jump host. Only the settings of a connection are used: a tunnel's own settings are not.</param>
	/// <exception cref="ArgumentException">The options are not valid, or the chain would be longer than <see cref="SshConnectionOptions.MaxJumpHosts"/>.</exception>
	/// <exception cref="SshHostKeyVerificationException">The host key of the jump host is unknown, changed or not pinned. No credential was sent to it.</exception>
	/// <exception cref="SshConnectionFailedException">The jump host could not be reached or refused the credentials; <see cref="SshConnectionFailedException.Server"/> says which server it was.</exception>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled. Everything is released.</exception>
	public static async Task<SshJumpRoute> OpenAsync(SshConnectionOptions jumpHost, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(jumpHost);
		jumpHost.Validate();

		int depth = (jumpHost.JumpRoute?.Depth ?? 0) + 1;

		if (depth > SshConnectionOptions.MaxJumpHosts)
			throw new ArgumentException($"A connection goes through at most {SshConnectionOptions.MaxJumpHosts} jump hosts.", nameof(jumpHost));

		LostFlag lost = new();
		SshConnection<SshClient> connection = await SshConnector.ConnectAsync(jumpHost, static info => new SshClient(info), lost.Raise, cancellationToken).ConfigureAwait(false);

		return new SshJumpRoute(connection, depth, lost);
	}

	/// <summary>Lets go of the caller's handle. The jump host is disconnected when the connections that were made through the route have ended as well. Blocks on socket shutdown only off the caller's context.</summary>
	public async ValueTask DisposeAsync()
	{
		if (Interlocked.Exchange(ref _disposed, 1) is 1)
			return;

		if (ReleaseLease())
			await Task.Run(Teardown).ConfigureAwait(false);
	}

	/// <summary>Opens a listener on the loopback address that leads through the jump host to <paramref name="destination"/>. The forward holds the route open until it is disposed.</summary>
	/// <exception cref="SshConnectionFailedException">The route is lost, or the listener could not be started.</exception>
	/// <exception cref="ObjectDisposedException">The route has been disposed and nothing holds it any longer.</exception>
	internal SshRouteForward OpenForward(HostEndpoint destination)
	{
		ObjectDisposedException.ThrowIf(!TryLease(), this);

		ForwardedPortLocal? port = null;
		bool added = false;

		try
		{
			if (!IsConnected)
				throw new SshConnectionFailedException(SshConnectionFailureReason.ConnectionFailed, $"The connection to the jump host {Endpoint} was lost.", server: Endpoint);

			port = new ForwardedPortLocal(IPAddress.Loopback.ToString(), 0, destination.Host, (uint)destination.Port);

			lock (_forwardsGate)
			{
				_connection.Client.AddForwardedPort(port);
				added = true;
			}

			port.Start();

			return new SshRouteForward(this, port);
		}
		catch (Exception ex) when (ex is SocketException or SshException or InvalidOperationException)
		{
			Abandon(port, added);

			throw new SshConnectionFailedException(
				SshConnectionFailureReason.ConnectionFailed,
				$"The jump host {Endpoint} could not open a connection towards {destination}: {ex.GetType().Name}.",
				ex,
				Endpoint);
		}
		catch
		{
			Abandon(port, added);

			throw;
		}
	}

	/// <summary>Ends a forward that was opened: stops the listener and any connection that still goes through it, and lets go of the route.</summary>
	internal void CloseForward(ForwardedPortLocal port)
	{
		Abandon(port, added: true);
	}

	private void Abandon(ForwardedPortLocal? port, bool added)
	{
		if (port is not null)
		{
			try
			{
				port.Stop();
			}
			catch (Exception ex) when (ex is SshException or ObjectDisposedException or InvalidOperationException or SocketException)
			{
				// The jump host may be gone already; nothing is left to stop.
			}

			if (added)
			{
				try
				{
					lock (_forwardsGate)
					{
						_connection.Client.RemoveForwardedPort(port);
					}
				}
				catch (Exception ex) when (ex is SshException or ObjectDisposedException or InvalidOperationException)
				{
					// Same: a client that has been disposed no longer lists its forwards.
				}
			}

			port.Dispose();
		}

		if (ReleaseLease())
			Teardown();
	}

	private bool TryLease()
	{
		int current = Volatile.Read(ref _leases);

		while (current > 0)
		{
			int seen = Interlocked.CompareExchange(ref _leases, current + 1, current);

			if (seen == current)
				return true;

			current = seen;
		}

		return false;
	}

	/// <summary>Lets go of one handle; true when it was the last, and the caller must tear the connection down.</summary>
	private bool ReleaseLease()
		=> Interlocked.Decrement(ref _leases) is 0;

	private void Teardown()
	{
		_lost.Raise(null);
		_connection.Dispose();
	}

	private sealed class LostFlag
	{
		private int _lost;

		public bool IsLost
			=> Volatile.Read(ref _lost) is 1;

		public void Raise(Exception? cause)
			=> Volatile.Write(ref _lost, 1);
	}
}

/// <summary>A listener on the loopback address that leads through a jump host to one server. Holds the route open until it is disposed.</summary>
internal sealed class SshRouteForward : IDisposable
{
	private readonly SshJumpRoute _route;
	private readonly ForwardedPortLocal _port;
	private int _disposed;

	internal SshRouteForward(SshJumpRoute route, ForwardedPortLocal port)
	{
		_route = route;
		_port = port;
		Host = port.BoundHost;
		Port = (int)port.BoundPort;
	}

	/// <summary>The address to connect to: the loopback address.</summary>
	public string Host { get; }

	/// <summary>The port that the operating system chose.</summary>
	public int Port { get; }

	/// <summary>Stops the listener. Blocks on channel shutdown: call it off the UI thread.</summary>
	public void Dispose()
	{
		if (Interlocked.Exchange(ref _disposed, 1) is 1)
			return;

		_route.CloseForward(_port);
	}
}
