// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using FilenQ.Connections.Ssh;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilenQ.Remote;

/// <summary>
/// Starts and stops the tunnels that hosts keep (<see cref="TunnelEndpoint"/>) and knows which of them are running: a port of this computer that leads, through an SSH login, to a service
/// that only the SSH server can reach. What is saved is what a tunnel is; what this class holds is only what is going on, and none of it is written anywhere.
/// </summary>
/// <remarks>
/// <para>
/// A tunnel is opened by <see cref="RemoteConnector.ConnectTunnelAsync(HostProfile, SshEndpoint, string, int, int, CancellationToken)"/>, so every rule of an SSH connection holds
/// for it: the key of the server is decided before anything is sent, a password is asked for and not kept, a jump host is used when the login has one. The port listens on the loopback
/// address only. There is no automatic reconnection: a tunnel that lost its connection is shown as faulted and stays so until the person starts it again, because a connection that comes back by
/// itself would send a new login to a server that the person may no longer want to talk to.
/// </para>
/// <para>
/// A tunnel is known from the moment it is being started until it is stopped. One that failed or was lost stays known, as <see cref="TunnelState.Faulted"/>, so that nothing goes unseen.
/// Starting a tunnel that is starting or running changes nothing and says where it stands. Every public member may be called from any thread. <see cref="Changed"/> is raised on the thread that made the change,
/// which is not necessarily the caller's; whoever shows the tunnels takes <see cref="Snapshot"/> when it is raised, because two changes may be reported in the other order than they happened.
/// </para>
/// </remarks>
public sealed class TunnelManager : IAsyncDisposable
{
	private readonly RemoteConnector _connector;
	private readonly Func<Guid, HostProfile?> _findProfile;
	private readonly ILogger _logger;
	private readonly object _gate = new();
	private readonly Dictionary<EndpointRef, Entry> _entries = [];
	private readonly List<Task> _closing = [];
	private long _order;
	private bool _disposed;

	/// <param name="connector">Opens the forward through an SSH server, with its questions.</param>
	/// <param name="findProfile">Finds a profile by its identity; the SSH login that a tunnel goes through may belong to another host.</param>
	/// <param name="logger">Receives hosts, ports and failure reasons; never a name of a host that a person gave, a password or a path.</param>
	public TunnelManager(RemoteConnector connector, Func<Guid, HostProfile?> findProfile, ILogger? logger = null)
	{
		ArgumentNullException.ThrowIfNull(connector);
		ArgumentNullException.ThrowIfNull(findProfile);

		_connector = connector;
		_findProfile = findProfile;
		_logger = logger ?? NullLogger.Instance;
	}

	/// <summary>Raised when a tunnel starts being made, runs, fails, is lost or is stopped. A handler that throws is logged and ignored.</summary>
	public event EventHandler<TunnelChangedEventArgs>? Changed;

	/// <summary>How long disposing waits for tunnels that are being closed: one that is stuck must not keep the application from closing. A test sets a shorter time.</summary>
	internal TimeSpan DisposeWait { get; init; } = TimeSpan.FromSeconds(15);

	/// <summary>Everything the manager knows, in the order the tunnels were started.</summary>
	public ImmutableArray<TunnelStatus> Snapshot()
	{
		lock (_gate)
			return [.. _entries.Values.OrderBy(entry => entry.Order).Select(entry => entry.ToStatus())];
	}

	/// <summary>What the manager knows of one tunnel; <see langword="null"/> when it is not started.</summary>
	public TunnelStatus? Find(EndpointRef tunnel)
	{
		lock (_gate)
			return _entries.TryGetValue(tunnel, out Entry? entry) ? entry.ToStatus() : null;
	}

	/// <summary>
	/// Starts a tunnel and returns when it listens. A tunnel that is starting or running is left as it is and its state returned at once; one that is faulted is started again.
	/// </summary>
	/// <param name="profile">The host that holds the tunnel, as it was last read from the store.</param>
	/// <param name="tunnel">The tunnel.</param>
	/// <param name="cancellationToken">Cancels the start; the tunnel is then not known any more.</param>
	/// <exception cref="RemoteConnectionException">The tunnel could not be started (see <see cref="RemoteConnectionFailure"/>); it is known as faulted, with the same words.</exception>
	/// <exception cref="OperationCanceledException">The start was canceled, by <paramref name="cancellationToken"/>, by a person who canceled a question, or by <see cref="StopAsync"/>.</exception>
	/// <exception cref="ObjectDisposedException">The manager was disposed.</exception>
	public async Task<TunnelStatus> StartAsync(HostProfile profile, TunnelEndpoint tunnel, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(profile);
		ArgumentNullException.ThrowIfNull(tunnel);
		cancellationToken.ThrowIfCancellationRequested();

		EndpointRef key = new(profile.Id, tunnel.Id);
		using CancellationTokenSource attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		Entry entry;
		TunnelStatus starting;

		lock (_gate)
		{
			ObjectDisposedException.ThrowIf(_disposed, this);

			if (_entries.TryGetValue(key, out Entry? current) && current.State is not TunnelState.Faulted)
				return current.ToStatus();

			entry = new Entry(key, ++_order, profile.Name, tunnel.Name, Target(ServiceHost(profile, tunnel), tunnel.Port), attempt);
			_entries[key] = entry;
			starting = entry.ToStatus();
		}

		RaiseChanged(key, starting);

		try
		{
			Route route = Resolve(profile, tunnel);

			lock (_gate)
			{
				entry.Through = route.Through;
				entry.Server = route.Server;
			}

			SshTunnel opened = await _connector.ConnectTunnelAsync(route.Owner, route.Login, route.RemoteHost, tunnel.Port, tunnel.LocalPort, attempt.Token).ConfigureAwait(false);

			return await RunAsync(entry, opened, route).ConfigureAwait(false);
		}
		catch (RemoteConnectionException ex)
		{
			Fail(entry, ex);

			throw;
		}
		catch
		{
			// A cancel, or what is not a failure to connect and so not a state of the tunnel: it is not listed.
			Remove(entry);

			throw;
		}
	}

	/// <summary>
	/// Stops a tunnel: a start that is going on is canceled, a running tunnel stops listening and its connection is closed, a faulted one is forgotten. Connections that are open through the
	/// tunnel end with it.
	/// </summary>
	/// <returns><see langword="true"/> when the tunnel was known.</returns>
	public async Task<bool> StopAsync(EndpointRef tunnel)
	{
		Entry? entry;

		lock (_gate)
		{
			if (!_entries.Remove(tunnel, out entry))
				return false;
		}

		await CloseAsync(entry).ConfigureAwait(false);

		RaiseChanged(tunnel, null);

		return true;
	}

	/// <summary>Stops every tunnel that is known, as <see cref="StopAsync"/> does, and returns how many there were.</summary>
	public async Task<int> StopAllAsync()
	{
		List<Entry> entries;

		lock (_gate)
		{
			entries = [.. _entries.Values.OrderBy(entry => entry.Order)];
			_entries.Clear();
		}

		await Task.WhenAll(entries.Select(CloseAsync)).ConfigureAwait(false);

		foreach (Entry entry in entries)
			RaiseChanged(entry.Key, null);

		return entries.Count;
	}

	/// <summary>Stops every tunnel and every start that is going on; nothing can be started afterwards.</summary>
	public async ValueTask DisposeAsync()
	{
		lock (_gate)
		{
			if (_disposed)
				return;

			_disposed = true;
		}

		_ = await StopAllAsync().ConfigureAwait(false);

		List<Task> pending;

		lock (_gate)
			pending = [.. _closing];

		await WaitQuietlyAsync(pending, DisposeWait).ConfigureAwait(false);
	}

	/// <summary>The host and port of a service as one writes them: an IPv6 address in brackets.</summary>
	internal static string Target(string host, int port)
	{
		string text = host.Contains(':', StringComparison.Ordinal) ? $"[{host}]" : host;

		return string.Create(CultureInfo.InvariantCulture, $"{text}:{port}");
	}

	/// <summary>The host that the SSH server connects to: the one that the tunnel names, or else the host that holds the tunnel.</summary>
	private static string ServiceHost(HostProfile profile, TunnelEndpoint tunnel)
		=> string.IsNullOrWhiteSpace(tunnel.Host) ? profile.Address : tunnel.Host.Trim();

	/// <summary>Works out where the tunnel goes through and to; what cannot be connected as it is, is a failure and is not tried.</summary>
	private Route Resolve(HostProfile profile, TunnelEndpoint tunnel)
	{
		if (profile.Endpoints.IsDefault || !profile.Endpoints.Any(candidate => candidate.Id == tunnel.Id))
			throw Invalid("The tunnel does not belong to the host.");

		if (tunnel.Via.IsEmpty)
			throw Invalid("The tunnel names no SSH login to go through.");

		if (tunnel.Port is < 1 or > 65535)
			throw Invalid("The port of the service is not between 1 and 65535.");

		if (tunnel.LocalPort is < 0 or > 65535)
			throw Invalid("The local port is not between 0 and 65535.");

		string remoteHost = ServiceHost(profile, tunnel);

		if (string.IsNullOrWhiteSpace(remoteHost))
			throw Invalid("The tunnel and its host name no service to connect to.");

		// The host that holds the tunnel is looked at first: it may be the one that was passed in and not saved yet.
		HostProfile? owner = tunnel.Via.ProfileId == profile.Id ? profile : _findProfile(tunnel.Via.ProfileId);
		SshEndpoint? login = owner is null ? null : SshLogins.Of(owner).FirstOrDefault(candidate => candidate.Id == tunnel.Via.EndpointId);

		if (owner is null || login is null)
			throw Invalid("The SSH login that the tunnel goes through no longer exists, or is not an SSH login.");

		return new Route(owner, login, remoteHost, SshLogins.Label(owner, login), $"{login.Host ?? owner.Address}:{login.Port.ToString(CultureInfo.InvariantCulture)}");
	}

	private static RemoteConnectionException Invalid(string message)
		=> new(RemoteConnectionFailure.InvalidProfile, message);

	/// <summary>Takes the tunnel that was opened into the books, or closes it again when it was stopped while it was being made.</summary>
	private async Task<TunnelStatus> RunAsync(Entry entry, SshTunnel opened, Route route)
	{
		TunnelStatus? running = null;

		lock (_gate)
		{
			if (!_disposed && _entries.TryGetValue(entry.Key, out Entry? current) && ReferenceEquals(current, entry))
			{
				entry.State = TunnelState.Running;
				entry.Tunnel = opened;
				entry.Local = opened.LocalEndPoint;
				entry.Attempt = null;
				running = entry.ToStatus();
			}
		}

		if (running is null)
		{
			await opened.DisposeAsync().ConfigureAwait(false);

			throw new OperationCanceledException("The tunnel was stopped while it was starting.");
		}

		RemoteLog.TunnelStarted(_logger, entry.Target, route.Server, opened.LocalEndPoint);
		RaiseChanged(entry.Key, running);

		// The loss is listened to only after the start was reported, so that it is never reported before it.
		opened.Faulted += (_, arguments) => OnLost(entry, opened, arguments.Exception.Message);

		// A tunnel that lost its connection before the line above raised the event to nobody.
		if (opened.State is SshTunnelState.Faulted)
			OnLost(entry, opened, "The connection to the SSH server was lost.");

		return running;
	}

	private void Fail(Entry entry, RemoteConnectionException failure)
	{
		TunnelStatus? faulted = null;

		lock (_gate)
		{
			if (_entries.TryGetValue(entry.Key, out Entry? current) && ReferenceEquals(current, entry))
			{
				entry.State = TunnelState.Faulted;
				entry.Problem = failure.Message;
				entry.Reason = failure.Reason;
				entry.Attempt = null;
				faulted = entry.ToStatus();
			}
		}

		RemoteLog.TunnelNotStarted(_logger, entry.Target, entry.Server ?? entry.Through ?? "an unknown login", failure.Reason);

		if (faulted is not null)
			RaiseChanged(entry.Key, faulted);
	}

	private void Remove(Entry entry)
	{
		bool removed;

		lock (_gate)
		{
			removed = _entries.TryGetValue(entry.Key, out Entry? current) && ReferenceEquals(current, entry) && _entries.Remove(entry.Key);

			if (removed)
				entry.Attempt = null;
		}

		if (removed)
			RaiseChanged(entry.Key, null);
	}

	/// <summary>Runs on a thread of SSH.NET: nothing here blocks, and nothing runs under the lock that calls out.</summary>
	private void OnLost(Entry entry, SshTunnel tunnel, string problem)
	{
		TunnelStatus? faulted = null;

		lock (_gate)
		{
			if (_entries.TryGetValue(entry.Key, out Entry? current) && ReferenceEquals(current, entry) && entry.State is TunnelState.Running && ReferenceEquals(entry.Tunnel, tunnel))
			{
				entry.State = TunnelState.Faulted;
				entry.Tunnel = null;
				entry.Local = null;
				entry.Problem = problem;
				faulted = entry.ToStatus();
			}
		}

		if (faulted is null)
			return;

		RemoteLog.TunnelLost(_logger, entry.Target, entry.Server ?? entry.Through ?? "an unknown login");

		// Closing waits for the SSH library to let go of its sockets; it is not done on the thread that noticed the loss.
		Task closing = Task.Run(async () => await tunnel.DisposeAsync().ConfigureAwait(false));

		lock (_gate)
		{
			_closing.RemoveAll(task => task.IsCompleted);
			_closing.Add(closing);
		}

		RaiseChanged(entry.Key, faulted);
	}

	/// <summary>Ends what an entry that was taken out of the books holds: the start that is going on is canceled, the tunnel that runs is closed.</summary>
	private async Task CloseAsync(Entry entry)
	{
		SshTunnel? tunnel;
		CancellationTokenSource? attempt;

		lock (_gate)
		{
			tunnel = entry.Tunnel;
			attempt = entry.Attempt;
			entry.Tunnel = null;
			entry.Attempt = null;
		}

		CancelQuietly(attempt);

		if (tunnel is not null)
		{
			await tunnel.DisposeAsync().ConfigureAwait(false);

			RemoteLog.TunnelStopped(_logger, entry.Target, entry.Server ?? entry.Through ?? "an unknown login");
		}
	}

	private void RaiseChanged(EndpointRef tunnel, TunnelStatus? status)
	{
		EventHandler<TunnelChangedEventArgs>? handlers = Changed;

		if (handlers is null)
			return;

		TunnelChangedEventArgs arguments = new(tunnel, status);

		foreach (EventHandler<TunnelChangedEventArgs> handler in handlers.GetInvocationList())
		{
#pragma warning disable CA1031 // Whatever a subscriber throws must not escape on a thread that is not the subscriber's.
			try
			{
				handler(this, arguments);
			}
			catch (Exception ex)
			{
				Type errorType = ex.GetType();

				RemoteLog.TunnelHandlerFailed(_logger, errorType);
			}
#pragma warning restore CA1031
		}
	}

	private static void CancelQuietly(CancellationTokenSource? attempt)
	{
		try
		{
			attempt?.Cancel();
		}
		catch (ObjectDisposedException)
		{
			// The start finished and let go of its token already.
		}
	}

	/// <summary>Waits for work to end, for at most <paramref name="limit"/>: a tunnel that is stuck while it closes must not keep the application from closing.</summary>
	private static async Task WaitQuietlyAsync(List<Task> tasks, TimeSpan limit)
	{
#pragma warning disable CA1031 // Only the end of the work is of interest here.
		try
		{
			await Task.WhenAll(tasks).WaitAsync(limit).ConfigureAwait(false);
		}
		catch (Exception)
		{
		}
#pragma warning restore CA1031
	}

	private sealed record Route(HostProfile Owner, SshEndpoint Login, string RemoteHost, string Through, string Server);

	/// <summary>One tunnel and what is going on with it; the fields are guarded by the lock of the owner.</summary>
	private sealed class Entry(EndpointRef key, long order, string hostName, string? name, string target, CancellationTokenSource attempt)
	{
		public EndpointRef Key { get; } = key;

		public long Order { get; } = order;

		public string HostName { get; } = hostName;

		public string? Name { get; } = name;

		public string Target { get; } = target;

		public string? Through { get; set; }

		public string? Server { get; set; }

		public TunnelState State { get; set; }

		public CancellationTokenSource? Attempt { get; set; } = attempt;

		public SshTunnel? Tunnel { get; set; }

		public IPEndPoint? Local { get; set; }

		public string? Problem { get; set; }

		public RemoteConnectionFailure? Reason { get; set; }

		public TunnelStatus ToStatus()
			=> new(Key, HostName, Name, Target, Through, State, State is TunnelState.Running ? Local : null, State is TunnelState.Faulted ? Problem : null, State is TunnelState.Faulted ? Reason : null);
	}
}
