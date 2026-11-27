// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Sockets;
using System.Text;
using FilenQ.Connections.Ssh;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.TestSupport;
using Microsoft.Extensions.Logging;

namespace FilenQ.Remote.Tests;

/// <summary>
/// The tunnels that hosts keep, started and stopped: what the connector is asked for, what the list says at every step (starting, running, faulted, gone), that a start can be canceled or
/// stopped, that a port that listens is closed when its tunnel is stopped or lost, and that nothing is left behind. Without a server, the connector's seam fails or waits as the test needs; with
/// a real OpenSSH server and an echo server behind it, what is sent to the port arrives.
/// </summary>
[TestClass]
public sealed class TunnelManagerTests
{
	private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	// ---- What is asked of the connector, and what a failure leaves in the list ----

	[TestMethod]
	public async Task What_a_tunnel_cannot_be_started_with_is_a_failure_that_is_told_and_stays_in_the_list_and_nothing_is_connected()
	{
		Harness harness = new();
		(HostProfile gateway, SshEndpoint login) = Gateway();
		RdpEndpoint rdp = new() { Id = Guid.NewGuid(), Name = "desktop" };
		HostProfile withRdp = gateway with { Endpoints = [login, rdp] };
		EndpointRef through = new(gateway.Id, login.Id);
		int started = 0;

		harness.Connector.StartTunnelAsync = (_, _) =>
		{
			started++;

			throw new SshTunnelException(SshTunnelFailureReason.ForwardingFailed, "not reached");
		};

		TunnelManager manager = new(harness.Connector, id => id == withRdp.Id ? withRdp : null);

		await AssertInvalidAsync(manager, Holder(Tunnel(through)), Tunnel(through) with { Via = default }, "The tunnel names no SSH login to go through.");
		await AssertInvalidAsync(manager, Holder(Tunnel(through)), Tunnel(through) with { Port = 0 }, "The port of the service is not between 1 and 65535.");
		await AssertInvalidAsync(manager, Holder(Tunnel(through)), Tunnel(through) with { Port = 65536 }, "The port of the service is not between 1 and 65535.");
		await AssertInvalidAsync(manager, Holder(Tunnel(through)), Tunnel(through) with { LocalPort = -1 }, "The local port is not between 0 and 65535.");
		await AssertInvalidAsync(manager, Holder(Tunnel(through)), Tunnel(through) with { LocalPort = 65536 }, "The local port is not between 0 and 65535.");
		await AssertInvalidAsync(manager, Holder(Tunnel(through)) with { Address = "  " }, Tunnel(through) with { Host = null }, "The tunnel and its host name no service to connect to.");
		await AssertInvalidAsync(manager, Holder(Tunnel(through)) with { Address = "  " }, Tunnel(through) with { Host = "   " }, "The tunnel and its host name no service to connect to.");
		await AssertInvalidAsync(manager, Holder(Tunnel(new EndpointRef(Guid.NewGuid(), login.Id))), Tunnel(new EndpointRef(Guid.NewGuid(), login.Id)), "The SSH login that the tunnel goes through no longer exists, or is not an SSH login.");
		await AssertInvalidAsync(manager, Holder(Tunnel(new EndpointRef(gateway.Id, Guid.NewGuid()))), Tunnel(new EndpointRef(gateway.Id, Guid.NewGuid())), "The SSH login that the tunnel goes through no longer exists, or is not an SSH login.");
		await AssertInvalidAsync(manager, Holder(Tunnel(new EndpointRef(gateway.Id, rdp.Id))), Tunnel(new EndpointRef(gateway.Id, rdp.Id)), "The SSH login that the tunnel goes through no longer exists, or is not an SSH login.");

		// A tunnel that the host does not hold is not a way to reach anything, and a host that holds nothing is not asked about its endpoints.
		TunnelEndpoint stranger = Tunnel(through);
		await AssertInvalidAsync(manager, Holder(Tunnel(through)), stranger, "The tunnel does not belong to the host.", holds: false);
		await AssertInvalidAsync(manager, Holder(Tunnel(through)) with { Endpoints = default }, stranger, "The tunnel does not belong to the host.", holds: false);

		Assert.AreEqual(0, started, "nothing was connected");
		Assert.AreEqual(0, harness.Interaction.Questions, "and nothing was asked");
		Assert.HasCount(12, manager.Snapshot(), "each failure stays in the list until the tunnel is started again or stopped");
	}

	[TestMethod]
	public async Task The_connector_is_asked_for_the_service_the_tunnel_names_through_the_login_it_names_on_the_port_it_names()
	{
		Harness harness = new();
		(HostProfile gateway, SshEndpoint login) = Gateway(endpoint => endpoint with { Host = "jump.example.test", Port = 2222, UserName = "operator" });
		EndpointRef through = new(gateway.Id, login.Id);
		List<SshTunnelOptions> seen = [];

		harness.Connector.StartTunnelAsync = (options, _) =>
		{
			seen.Add(options);

			throw new SshTunnelException(SshTunnelFailureReason.ForwardingFailed, "stop here");
		};

		await using TunnelManager manager = new(harness.Connector, id => id == gateway.Id ? gateway : null);

		TunnelEndpoint named = Tunnel(through) with { Host = "  db.internal.example.test  ", Port = 5432, LocalPort = 15432 };
		HostProfile holder = Holder(named);

		_ = await Assert.ThrowsAsync<RemoteConnectionException>(() => manager.StartAsync(holder, named, Token));

		SshTunnelOptions options = Assert.ContainsSingle(seen);
		Assert.AreEqual("jump.example.test", options.Host);
		Assert.AreEqual(2222, options.Port);
		Assert.AreEqual("operator", options.UserName);
		Assert.AreEqual("db.internal.example.test", options.RemoteHost, "the name is trimmed");
		Assert.AreEqual(5432, options.RemotePort);
		Assert.AreEqual(15432, options.LocalPort, "the port that the tunnel names");
		Assert.IsTrue(IPAddress.IsLoopback(options.LocalAddress));
		Assert.IsFalse(options.AllowNonLoopbackLocalAddress, "a tunnel is for this computer alone");

		TunnelStatus status = manager.Find(new EndpointRef(holder.Id, named.Id))!;

		Assert.AreEqual("db.internal.example.test:5432", status.Target);
		Assert.AreEqual(SshLogins.Label(gateway, login), status.Through);
		Assert.AreEqual("workstation", status.HostName);
		Assert.AreEqual("desktop", status.Name);

		// Without a name of its own the service is the host that holds the tunnel; an address with colons is written in brackets.
		TunnelEndpoint unnamed = Tunnel(through) with { Id = Guid.NewGuid(), Host = null, Port = 3389 };
		HostProfile ipv6 = Holder(unnamed) with { Address = "2001:db8::10" };

		_ = await Assert.ThrowsAsync<RemoteConnectionException>(() => manager.StartAsync(ipv6, unnamed, Token));

		Assert.AreEqual("2001:db8::10", seen[1].RemoteHost);
		Assert.AreEqual("[2001:db8::10]:3389", manager.Find(new EndpointRef(ipv6.Id, unnamed.Id))!.Target);
		Assert.AreEqual(0, seen[1].LocalPort, "a free port");

		// A name that is empty or only spaces is no name.
		foreach (string blank in new[] { "", "   " })
		{
			TunnelEndpoint blankHost = Tunnel(through) with { Id = Guid.NewGuid(), Host = blank, Port = 3389 };
			HostProfile blankHolder = Holder(blankHost);
			int before = seen.Count;

			_ = await Assert.ThrowsAsync<RemoteConnectionException>(() => manager.StartAsync(blankHolder, blankHost, Token));

			Assert.HasCount(before + 1, seen, $"the connector was asked for the name '{blank}'");
			Assert.AreEqual(blankHolder.Address, seen[before].RemoteHost, $"the host that holds the tunnel, for the name '{blank}'");
		}
	}

	[TestMethod]
	[DataRow(1, 0)]
	[DataRow(1, 1)]
	[DataRow(65535, 65535)]
	public async Task The_smallest_and_the_largest_ports_are_given_to_the_connector_as_they_are(int port, int localPort)
	{
		Harness harness = new();
		(HostProfile gateway, SshEndpoint login) = Gateway();
		TunnelEndpoint tunnel = Tunnel(new EndpointRef(gateway.Id, login.Id)) with { Port = port, LocalPort = localPort };
		SshTunnelOptions? seen = null;

		harness.Connector.StartTunnelAsync = (options, _) =>
		{
			seen = options;

			throw new SshTunnelException(SshTunnelFailureReason.ForwardingFailed, "stop here");
		};

		await using TunnelManager manager = new(harness.Connector, id => id == gateway.Id ? gateway : null);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => manager.StartAsync(Holder(tunnel), tunnel, Token));

		Assert.AreEqual(RemoteConnectionFailure.TunnelFailed, failure.Reason, "the connector was reached, so nothing was refused before");
		Assert.IsNotNull(seen);
		Assert.AreEqual(port, seen.RemotePort);
		Assert.AreEqual(localPort, seen.LocalPort);
	}

	[TestMethod]
	public async Task A_tunnel_through_a_login_of_its_own_host_needs_no_saved_copy_of_the_host()
	{
		Harness harness = new();
		(HostProfile gateway, SshEndpoint login) = Gateway();
		TunnelEndpoint tunnel = Tunnel(new EndpointRef(gateway.Id, login.Id));
		HostProfile holder = gateway with { Endpoints = [login, tunnel] };
		SshTunnelOptions? seen = null;

		harness.Connector.StartTunnelAsync = (options, _) =>
		{
			seen = options;

			throw new SshTunnelException(SshTunnelFailureReason.ForwardingFailed, "stop here");
		};

		await using TunnelManager manager = new(harness.Connector, static _ => null);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => manager.StartAsync(holder, tunnel, Token));

		Assert.AreEqual(RemoteConnectionFailure.TunnelFailed, failure.Reason, "the host that was passed in was used, and the saved ones were not asked");
		Assert.IsNotNull(seen);
		Assert.AreEqual("ssh.example.test", seen.Host);
	}

	[TestMethod]
	public async Task The_log_says_which_server_a_tunnel_goes_through_and_what_it_leads_to()
	{
		Harness harness = new();
		(HostProfile gateway, SshEndpoint login) = Gateway(endpoint => endpoint with { Host = "jump.example.test", Port = 2222 });
		(HostProfile plain, SshEndpoint plainLogin) = Gateway(endpoint => endpoint with { Host = null });
		TunnelEndpoint tunnel = Tunnel(new EndpointRef(gateway.Id, login.Id)) with { Host = "db.internal.example.test", Port = 5432 };
		TunnelEndpoint viaPlain = Tunnel(new EndpointRef(plain.Id, plainLogin.Id)) with { Host = "web.internal.example.test", Port = 8080 };

		harness.Connector.StartTunnelAsync = static (_, _) => throw new SshTunnelException(SshTunnelFailureReason.ForwardingFailed, "stop here");

		await using TunnelManager manager = new(harness.Connector, id => id == gateway.Id ? gateway : id == plain.Id ? plain : null, harness.Logger);

		_ = await Assert.ThrowsAsync<RemoteConnectionException>(() => manager.StartAsync(Holder(tunnel), tunnel, Token));
		_ = await Assert.ThrowsAsync<RemoteConnectionException>(() => manager.StartAsync(Holder(viaPlain), viaPlain, Token));

		Assert.Contains("The tunnel to db.internal.example.test:5432 through jump.example.test:2222 could not be started: TunnelFailed.", harness.Logger.Messages);
		Assert.Contains("The tunnel to web.internal.example.test:8080 through ssh.example.test:22 could not be started: TunnelFailed.", harness.Logger.Messages, "a login without a server of its own is on the address of its host");

		// What was refused before a login was looked at has none to name.
		TunnelEndpoint refused = Tunnel(new EndpointRef(gateway.Id, login.Id)) with { Port = 0 };

		_ = await Assert.ThrowsAsync<RemoteConnectionException>(() => manager.StartAsync(Holder(refused), refused, Token));

		Assert.Contains("The tunnel to desktop.internal.example.test:0 through an unknown login could not be started: InvalidProfile.", harness.Logger.Messages);
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	public async Task A_start_that_ends_after_it_was_stopped_and_started_again_changes_nothing_of_the_new_start(bool endsInFailure)
	{
		Harness harness = new();
		(HostProfile gateway, SshEndpoint login) = Gateway();
		TunnelEndpoint tunnel = Tunnel(new EndpointRef(gateway.Id, login.Id));
		HostProfile holder = Holder(tunnel);
		EndpointRef key = new(holder.Id, tunnel.Id);
		int calls = 0;
		TaskCompletionSource firstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource secondStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource letTheFirstEnd = new(TaskCreationOptions.RunContinuationsAsynchronously);

		harness.Connector.StartTunnelAsync = async (_, token) =>
		{
			if (Interlocked.Increment(ref calls) == 1)
			{
				firstStarted.TrySetResult();

				try
				{
					await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
				}
				catch (OperationCanceledException)
				{
					// The first start is told to stop, and it ends when the test lets it, after the second one has begun.
					await letTheFirstEnd.Task.ConfigureAwait(false);

					if (!endsInFailure)
						throw;

					throw new SshTunnelException(SshTunnelFailureReason.ForwardingFailed, "too late");
				}
			}

			secondStarted.TrySetResult();

			await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);

			throw new InvalidOperationException("not reached");
		};

		await using TunnelManager manager = new(harness.Connector, id => id == gateway.Id ? gateway : null);
		Recorder recorder = new(manager);

		Task<TunnelStatus> first = manager.StartAsync(holder, tunnel, Token);

		await firstStarted.Task.WaitAsync(Patience, Token);

		Assert.IsTrue(await manager.StopAsync(key));

		Task<TunnelStatus> second = manager.StartAsync(holder, tunnel, Token);

		await secondStarted.Task.WaitAsync(Patience, Token);

		Assert.AreEqual("Starting,Stopped,Starting", recorder.States);

		letTheFirstEnd.SetResult();

		if (endsInFailure)
			_ = await Assert.ThrowsAsync<RemoteConnectionException>(() => first.WaitAsync(Patience, Token));
		else
			_ = await Assert.ThrowsAsync<OperationCanceledException>(() => first.WaitAsync(Patience, Token));

		TunnelStatus current = manager.Find(key) ?? throw new AssertFailedException("the new start was taken out of the list by the end of the old one");

		Assert.AreEqual(TunnelState.Starting, current.State, "the end of the old start is not the end of the new one");
		Assert.AreEqual("Starting,Stopped,Starting", recorder.States, "and it reports nothing");

		Assert.IsTrue(await manager.StopAsync(key));
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => second.WaitAsync(Patience, Token));
	}

	[TestMethod]
	public async Task A_tunnel_that_could_not_be_started_is_listed_as_faulted_with_the_words_of_the_failure_and_is_started_again_by_a_new_start()
	{
		Harness harness = new();
		(HostProfile gateway, SshEndpoint login) = Gateway();
		TunnelEndpoint tunnel = Tunnel(new EndpointRef(gateway.Id, login.Id));
		HostProfile holder = Holder(tunnel);
		EndpointRef key = new(holder.Id, tunnel.Id);
		Recorder recorder;
		string[] words = ["first failure", "second failure"];
		int calls = 0;

		harness.Connector.StartTunnelAsync = (_, _) => throw new SshTunnelException(SshTunnelFailureReason.ForwardingFailed, words[calls++]);

		await using TunnelManager manager = new(harness.Connector, id => id == gateway.Id ? gateway : null, harness.Logger);

		recorder = new Recorder(manager);

		RemoteConnectionException first = await Assert.ThrowsAsync<RemoteConnectionException>(() => manager.StartAsync(holder, tunnel, Token));

		Assert.AreEqual(RemoteConnectionFailure.TunnelFailed, first.Reason);

		TunnelStatus faulted = manager.Find(key)!;

		Assert.AreEqual(TunnelState.Faulted, faulted.State);
		Assert.AreEqual(first.Message, faulted.Problem, "the same words as the exception");
		Assert.AreEqual(RemoteConnectionFailure.TunnelFailed, faulted.Reason);
		Assert.IsNull(faulted.Local, "nothing listens");
		Assert.AreEqual(key, faulted.Tunnel);
		Assert.AreEqual("Starting,Faulted", recorder.States);
		Assert.IsTrue(harness.Logger.All.Contains("could not be started: TunnelFailed", StringComparison.Ordinal), "the reason is logged");
		Assert.IsFalse(harness.Logger.All.Contains(words[0], StringComparison.Ordinal), "and the words of the failure are not: the log has endpoints and reasons only");

		// Starting a faulted tunnel is a new try, not a report of the old one.
		RemoteConnectionException second = await Assert.ThrowsAsync<RemoteConnectionException>(() => manager.StartAsync(holder, tunnel, Token));

		Assert.AreEqual(2, calls, "the connector was asked again");
		Assert.AreEqual(second.Message, manager.Find(key)!.Problem);
		Assert.HasCount(1, manager.Snapshot());
		Assert.AreEqual("Starting,Faulted,Starting,Faulted", recorder.States);

		// A faulted tunnel is forgotten by stopping it.
		Assert.IsTrue(await manager.StopAsync(key));
		Assert.IsNull(manager.Find(key));
		Assert.IsEmpty(manager.Snapshot());
		Assert.AreEqual("Starting,Faulted,Starting,Faulted,Stopped", recorder.States);
		Assert.IsFalse(await manager.StopAsync(key), "a tunnel that is not known is not stopped");
	}

	[TestMethod]
	public async Task A_start_that_is_canceled_by_its_token_leaves_nothing_in_the_list_and_a_start_that_is_stopped_is_canceled()
	{
		Harness harness = new();
		(HostProfile gateway, SshEndpoint login) = Gateway();
		TunnelEndpoint tunnel = Tunnel(new EndpointRef(gateway.Id, login.Id));
		HostProfile holder = Holder(tunnel);
		EndpointRef key = new(holder.Id, tunnel.Id);
		int calls = 0;
		TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);

		harness.Connector.StartTunnelAsync = async (_, token) =>
		{
			calls++;
			started.TrySetResult();

			await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);

			throw new InvalidOperationException("not reached");
		};

		await using TunnelManager manager = new(harness.Connector, id => id == gateway.Id ? gateway : null);
		Recorder recorder = new(manager);

		using (CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token))
		{
			Task<TunnelStatus> start = manager.StartAsync(holder, tunnel, cancel.Token);

			await started.Task.WaitAsync(Patience, Token);

			Assert.AreEqual(TunnelState.Starting, manager.Find(key)!.State);

			await cancel.CancelAsync();
			_ = await Assert.ThrowsAsync<OperationCanceledException>(() => start.WaitAsync(Patience, Token));
		}

		Assert.IsNull(manager.Find(key), "a start that was canceled is not a state of the tunnel");
		Assert.AreEqual("Starting,Stopped", recorder.States);

		// The same through StopAsync: the person stops what is being made.
		started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

		Task<TunnelStatus> second = manager.StartAsync(holder, tunnel, Token);

		await started.Task.WaitAsync(Patience, Token);

		Assert.IsTrue(await manager.StopAsync(key));
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => second.WaitAsync(Patience, Token));

		Assert.AreEqual(2, calls);
		Assert.IsNull(manager.Find(key));
		Assert.AreEqual("Starting,Stopped,Starting,Stopped", recorder.States, "stopping reports the end once, and the canceled start adds no second report");
	}

	[TestMethod]
	public async Task Starting_a_tunnel_that_is_starting_changes_nothing_and_says_so()
	{
		Harness harness = new();
		(HostProfile gateway, SshEndpoint login) = Gateway();
		TunnelEndpoint tunnel = Tunnel(new EndpointRef(gateway.Id, login.Id));
		HostProfile holder = Holder(tunnel);
		int calls = 0;
		TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);

		harness.Connector.StartTunnelAsync = async (_, token) =>
		{
			calls++;
			started.TrySetResult();

			await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);

			throw new InvalidOperationException("not reached");
		};

		await using TunnelManager manager = new(harness.Connector, id => id == gateway.Id ? gateway : null);

		Task<TunnelStatus> first = manager.StartAsync(holder, tunnel, Token);

		await started.Task.WaitAsync(Patience, Token);

		TunnelStatus again = await manager.StartAsync(holder, tunnel, Token).WaitAsync(Patience, Token);

		Assert.AreEqual(TunnelState.Starting, again.State);
		Assert.IsNull(again.Local);
		Assert.IsNull(again.Problem);
		Assert.AreEqual(1, calls, "the second start did not connect again");
		Assert.IsFalse(first.IsCompleted);

		_ = await manager.StopAllAsync();
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => first);
	}

	[TestMethod]
	public async Task A_handler_that_throws_neither_stops_the_other_handlers_nor_the_manager_and_is_logged()
	{
		Harness harness = new();
		(HostProfile gateway, SshEndpoint login) = Gateway();
		TunnelEndpoint tunnel = Tunnel(new EndpointRef(gateway.Id, login.Id));
		HostProfile holder = Holder(tunnel);

		harness.Connector.StartTunnelAsync = (_, _) => throw new SshTunnelException(SshTunnelFailureReason.ForwardingFailed, "stop here");

		await using TunnelManager manager = new(harness.Connector, id => id == gateway.Id ? gateway : null, harness.Logger);

		manager.Changed += static (_, _) => throw new InvalidOperationException("a handler that is broken");

		Recorder recorder = new(manager);

		_ = await Assert.ThrowsAsync<RemoteConnectionException>(() => manager.StartAsync(holder, tunnel, Token));

		Assert.AreEqual("Starting,Faulted", recorder.States, "the handler after the broken one was called for each change");
		Assert.AreEqual(2, harness.Logger.Messages.Count(message => message.Contains("InvalidOperationException; it was ignored", StringComparison.Ordinal)));
		Assert.IsFalse(harness.Logger.All.Contains("a handler that is broken", StringComparison.Ordinal), "the type of the error is logged, not its text");
	}

	[TestMethod]
	public async Task What_is_asked_for_is_checked_and_a_manager_that_was_disposed_starts_nothing()
	{
		Harness harness = new();
		(HostProfile gateway, SshEndpoint login) = Gateway();
		TunnelEndpoint tunnel = Tunnel(new EndpointRef(gateway.Id, login.Id));
		HostProfile holder = Holder(tunnel);

		Assert.Throws<ArgumentNullException>(() => new TunnelManager(null!, _ => null));
		Assert.Throws<ArgumentNullException>(() => new TunnelManager(harness.Connector, null!));

		TunnelManager manager = new(harness.Connector, _ => null);

		_ = await Assert.ThrowsAsync<ArgumentNullException>(() => manager.StartAsync(null!, tunnel, Token));
		_ = await Assert.ThrowsAsync<ArgumentNullException>(() => manager.StartAsync(holder, null!, Token));

		using CancellationTokenSource canceled = new();

		await canceled.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => manager.StartAsync(holder, tunnel, canceled.Token));
		Assert.IsEmpty(manager.Snapshot(), "a token that was canceled before the start leaves nothing behind");

		await manager.DisposeAsync();
		await manager.DisposeAsync();

		_ = await Assert.ThrowsAsync<ObjectDisposedException>(() => manager.StartAsync(holder, tunnel, Token));
		Assert.IsEmpty(manager.Snapshot());
	}

	[TestMethod]
	public async Task Disposing_the_manager_cancels_what_is_being_started_and_reports_it_gone()
	{
		Harness harness = new();
		(HostProfile gateway, SshEndpoint login) = Gateway();
		TunnelEndpoint tunnel = Tunnel(new EndpointRef(gateway.Id, login.Id));
		HostProfile holder = Holder(tunnel);
		TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);

		harness.Connector.StartTunnelAsync = async (_, token) =>
		{
			started.TrySetResult();

			await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);

			throw new InvalidOperationException("not reached");
		};

		TunnelManager manager = new(harness.Connector, id => id == gateway.Id ? gateway : null);
		Recorder recorder = new(manager);
		Task<TunnelStatus> start = manager.StartAsync(holder, tunnel, Token);

		await started.Task.WaitAsync(Patience, Token);
		await manager.DisposeAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => start.WaitAsync(Patience, Token));

		Assert.IsEmpty(manager.Snapshot());
		Assert.AreEqual("Starting,Stopped", recorder.States);
	}

	// ---- Against a real server ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_tunnel_that_runs_forwards_to_the_service_is_listed_with_its_port_and_stops_listening_when_it_is_stopped()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		Harness harness = new();
		harness.Interaction.OnHostKey = _ => true;
		(HostProfile gateway, SshEndpoint login) = TestProfiles.Make(sshd);
		TunnelEndpoint tunnel = Tunnel(new EndpointRef(gateway.Id, login.Id)) with { Host = "127.0.0.1", Port = echo.Port };
		HostProfile holder = Holder(tunnel);
		EndpointRef key = new(holder.Id, tunnel.Id);

		await using TunnelManager manager = new(harness.Connector, id => id == gateway.Id ? gateway : null, harness.Logger);
		Recorder recorder = new(manager);

		TunnelStatus running = await manager.StartAsync(holder, tunnel, Token);

		Assert.AreEqual(TunnelState.Running, running.State);
		Assert.IsNotNull(running.Local);
		Assert.IsTrue(IPAddress.IsLoopback(running.Local.Address), "the port is for this computer alone");
		Assert.AreNotEqual(0, running.Local.Port);
		Assert.IsNull(running.Problem);
		Assert.IsNull(running.Reason);
		Assert.AreEqual($"127.0.0.1:{echo.Port}", running.Target);
		Assert.AreEqual(SshLogins.Label(gateway, login), running.Through);
		Assert.AreEqual(running, manager.Find(key));
		Assert.AreEqual(running, Assert.ContainsSingle(manager.Snapshot()));
		Assert.AreEqual("Starting,Running", recorder.States);
		Assert.AreEqual(running, recorder.Events[1].Status);
		Assert.HasCount(1, harness.Interaction.HostKeyPrompts, "the key of the server was decided first, as for every connection");

		Assert.AreEqual("sent through the tunnel", await EchoAsync(running.Local, "sent through the tunnel", Token));
		Assert.IsTrue(harness.Logger.All.Contains($"listens on {running.Local}", StringComparison.Ordinal), "the log says where it listens");

		Assert.IsTrue(await manager.StopAsync(key));

		Assert.IsNull(manager.Find(key));
		Assert.AreEqual("Starting,Running,Stopped", recorder.States);
		await AssertRefusedAsync(running.Local, Token);
		Assert.IsTrue(harness.Logger.All.Contains("was stopped", StringComparison.Ordinal));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Starting_a_tunnel_that_runs_opens_no_second_connection()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		(HostProfile gateway, SshEndpoint login) = TestProfiles.Make(sshd);
		TunnelEndpoint tunnel = Tunnel(new EndpointRef(gateway.Id, login.Id)) with { Host = "127.0.0.1", Port = echo.Port };
		HostProfile holder = Holder(tunnel);
		int opened = 0;
		Func<SshTunnelOptions, CancellationToken, Task<SshTunnel>> real = harness.Connector.StartTunnelAsync;

		harness.Connector.StartTunnelAsync = (options, token) =>
		{
			opened++;

			return real(options, token);
		};

		await using TunnelManager manager = new(harness.Connector, id => id == gateway.Id ? gateway : null);
		Recorder recorder = new(manager);

		TunnelStatus first = await manager.StartAsync(holder, tunnel, Token);
		TunnelStatus second = await manager.StartAsync(holder, tunnel, Token);

		Assert.AreEqual(1, opened);
		Assert.AreEqual(first, second, "the same tunnel on the same port");
		Assert.AreEqual("Starting,Running", recorder.States, "and no change was reported for the second start");
		Assert.AreEqual("again", await EchoAsync(second.Local!, "again", Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_port_that_the_tunnel_names_is_the_port_that_listens_and_stays_so_when_the_tunnel_is_started_again()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		(HostProfile gateway, SshEndpoint login) = TestProfiles.Make(sshd);
		int port = FreePort();
		TunnelEndpoint tunnel = Tunnel(new EndpointRef(gateway.Id, login.Id)) with { Host = "127.0.0.1", Port = echo.Port, LocalPort = port };
		HostProfile holder = Holder(tunnel);
		EndpointRef key = new(holder.Id, tunnel.Id);

		await using TunnelManager manager = new(harness.Connector, id => id == gateway.Id ? gateway : null);

		TunnelStatus first = await manager.StartAsync(holder, tunnel, Token);

		Assert.AreEqual(new IPEndPoint(IPAddress.Loopback, port), first.Local);
		Assert.AreEqual("on the port that was named", await EchoAsync(first.Local!, "on the port that was named", Token));

		Assert.IsTrue(await manager.StopAsync(key));

		TunnelStatus second = await manager.StartAsync(holder, tunnel, Token);

		Assert.AreEqual(first.Local, second.Local, "the port that a program was pointed at is the same after a restart");
		Assert.AreEqual("and again", await EchoAsync(second.Local!, "and again", Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_port_that_another_program_holds_is_a_failure_of_its_own_that_stays_in_the_list()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		(HostProfile gateway, SshEndpoint login) = TestProfiles.Make(sshd);
		using TcpListener holderOfThePort = new(IPAddress.Loopback, 0);

		holderOfThePort.Start();

		int port = ((IPEndPoint)holderOfThePort.LocalEndpoint).Port;
		TunnelEndpoint tunnel = Tunnel(new EndpointRef(gateway.Id, login.Id)) with { Host = "127.0.0.1", Port = echo.Port, LocalPort = port };
		HostProfile holder = Holder(tunnel);

		await using TunnelManager manager = new(harness.Connector, id => id == gateway.Id ? gateway : null);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => manager.StartAsync(holder, tunnel, Token));

		Assert.AreEqual(RemoteConnectionFailure.TunnelFailed, failure.Reason);

		TunnelStatus status = manager.Find(new EndpointRef(holder.Id, tunnel.Id))!;

		Assert.AreEqual(TunnelState.Faulted, status.State);
		Assert.AreEqual(RemoteConnectionFailure.TunnelFailed, status.Reason);
		Assert.AreEqual(failure.Message, status.Problem);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_tunnel_that_loses_its_connection_is_listed_as_faulted_closes_its_port_and_is_not_started_again_by_itself()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		Func<SshTunnelOptions, CancellationToken, Task<SshTunnel>> real = harness.Connector.StartTunnelAsync;
		int opened = 0;
		SshTunnel? made = null;
		string? said = null;

		harness.Connector.StartTunnelAsync = async (options, token) =>
		{
			opened++;

			SshTunnel tunnel = await real(WithKeepAlive(options, TimeSpan.FromSeconds(1)), token).ConfigureAwait(false);

			// Added before the manager adds its own, so what the tunnel says is known when the manager has reported it.
			tunnel.Faulted += (_, arguments) => said = arguments.Exception.Message;
			made = tunnel;

			return tunnel;
		};

		(HostProfile gateway, SshEndpoint login) = TestProfiles.Make(sshd);
		TunnelEndpoint tunnel = Tunnel(new EndpointRef(gateway.Id, login.Id)) with { Host = "127.0.0.1", Port = echo.Port };
		HostProfile holder = Holder(tunnel);
		EndpointRef key = new(holder.Id, tunnel.Id);

		await using TunnelManager manager = new(harness.Connector, id => id == gateway.Id ? gateway : null, harness.Logger);
		Recorder recorder = new(manager);

		TunnelStatus running = await manager.StartAsync(holder, tunnel, Token);

		Assert.AreEqual("echo", await EchoAsync(running.Local!, "echo", Token));

		await sshd.KillServerAsync();

		Assert.IsTrue(await TestWait.UntilAsync(() => manager.Find(key)?.State is TunnelState.Faulted, TimeSpan.FromSeconds(30)), "the loss of the connection was noticed");

		TunnelStatus lost = manager.Find(key)!;

		Assert.IsNull(lost.Local, "nothing listens any more");
		Assert.IsNull(lost.Reason, "it was not a failure to start");
		Assert.IsNotNull(said, "the tunnel said what was lost");
		Assert.AreEqual(said, lost.Problem, "the list has the words of the tunnel");
		Assert.AreEqual(running.Target, lost.Target);
		Assert.AreEqual(running.Through, lost.Through);
		Assert.AreEqual("Starting,Running,Faulted", recorder.States, "the loss was reported once");
		Assert.IsTrue(harness.Logger.All.Contains("was lost with its connection", StringComparison.Ordinal));
		await AssertRefusedAsync(running.Local!, Token, TimeSpan.FromSeconds(15));
		Assert.IsTrue(await TestWait.UntilAsync(() => made!.State is SshTunnelState.Stopped, TimeSpan.FromSeconds(30)), "the manager closed the tunnel that was lost");

		await Task.Delay(TimeSpan.FromSeconds(2), Token);

		Assert.AreEqual(1, opened, "nothing reconnected by itself");
		Assert.AreEqual(TunnelState.Faulted, manager.Find(key)!.State);
		Assert.IsTrue(await manager.StopAsync(key), "the faulted tunnel is forgotten by stopping it");
		Assert.IsFalse(harness.Logger.All.Contains("was stopped", StringComparison.Ordinal), "and nothing that was running is said to have been stopped");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_tunnel_that_lost_its_connection_before_the_manager_took_it_is_listed_as_faulted_after_its_start()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		Func<SshTunnelOptions, CancellationToken, Task<SshTunnel>> real = harness.Connector.StartTunnelAsync;
		SshTunnel? made = null;

		harness.Connector.StartTunnelAsync = async (options, token) =>
		{
			SshTunnel tunnel = await real(WithKeepAlive(options, TimeSpan.FromSeconds(1)), token).ConfigureAwait(false);

			made = tunnel;

			// The connection ends while the manager has not got the tunnel yet: nobody listens to the event.
			await sshd.KillServerAsync().ConfigureAwait(false);

			if (!await TestWait.UntilAsync(() => tunnel.State is SshTunnelState.Faulted, TimeSpan.FromSeconds(30), token).ConfigureAwait(false))
				throw new InvalidOperationException("The tunnel did not notice that its connection was lost.");

			return tunnel;
		};

		(HostProfile gateway, SshEndpoint login) = TestProfiles.Make(sshd);
		TunnelEndpoint tunnel = Tunnel(new EndpointRef(gateway.Id, login.Id)) with { Host = "127.0.0.1", Port = echo.Port };
		HostProfile holder = Holder(tunnel);
		EndpointRef key = new(holder.Id, tunnel.Id);

		await using TunnelManager manager = new(harness.Connector, id => id == gateway.Id ? gateway : null);
		Recorder recorder = new(manager);

		_ = await manager.StartAsync(holder, tunnel, Token);

		TunnelStatus lost = manager.Find(key)!;

		Assert.AreEqual(TunnelState.Faulted, lost.State);
		Assert.AreEqual("The connection to the SSH server was lost.", lost.Problem);
		Assert.IsNull(lost.Local);
		Assert.AreEqual("Starting,Running,Faulted", recorder.States, "the start is reported before the loss");
		Assert.IsTrue(await TestWait.UntilAsync(() => made!.State is SshTunnelState.Stopped, TimeSpan.FromSeconds(30)), "the tunnel that was lost is closed");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Disposing_the_manager_waits_until_the_tunnel_that_was_lost_is_closed()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		Func<SshTunnelOptions, CancellationToken, Task<SshTunnel>> real = harness.Connector.StartTunnelAsync;
		SshTunnel? made = null;

		harness.Connector.StartTunnelAsync = async (options, token) =>
		{
			made = await real(WithKeepAlive(options, TimeSpan.FromSeconds(1)), token).ConfigureAwait(false);

			return made;
		};

		(HostProfile gateway, SshEndpoint login) = TestProfiles.Make(sshd);
		TunnelEndpoint tunnel = Tunnel(new EndpointRef(gateway.Id, login.Id)) with { Host = "127.0.0.1", Port = echo.Port };
		HostProfile holder = Holder(tunnel);
		TunnelManager manager = new(harness.Connector, id => id == gateway.Id ? gateway : null);
		Recorder recorder = new(manager);

		_ = await manager.StartAsync(holder, tunnel, Token);

		await sshd.KillServerAsync();

		// The loss is reported last, when what closes the tunnel is already known to the manager.
		Assert.IsTrue(await TestWait.UntilAsync(() => recorder.States.EndsWith("Faulted", StringComparison.Ordinal), TimeSpan.FromSeconds(30)), "the loss of the connection was noticed");

		await manager.DisposeAsync();

		Assert.AreEqual(SshTunnelState.Stopped, made!.State, "disposing waited for the tunnel that was lost to be closed");
	}

	[TestMethod]
	public async Task Disposing_the_manager_waits_by_default_for_fifteen_seconds_at_most_for_the_tunnels_that_are_being_closed()
	{
		Harness harness = new();

		await using TunnelManager manager = new(harness.Connector, static _ => null);

		Assert.AreEqual(TimeSpan.FromSeconds(15), manager.DisposeWait);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Disposing_the_manager_waits_for_a_tunnel_that_is_being_closed_but_not_for_ever()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		Func<SshTunnelOptions, CancellationToken, Task<SshTunnel>> real = harness.Connector.StartTunnelAsync;

		// What the tunnel logs when it is closed is held, so that its close does not end until the test lets it.
		HoldingLogger holding = new();

		harness.Connector.StartTunnelAsync = (options, token) => real(WithKeepAlive(options, TimeSpan.FromSeconds(1), holding), token);

		(HostProfile gateway, SshEndpoint login) = TestProfiles.Make(sshd);
		TunnelEndpoint tunnel = Tunnel(new EndpointRef(gateway.Id, login.Id)) with { Host = "127.0.0.1", Port = echo.Port };
		HostProfile holder = Holder(tunnel);
		TunnelManager manager = new(harness.Connector, id => id == gateway.Id ? gateway : null) { DisposeWait = TimeSpan.FromSeconds(2) };
		Recorder recorder = new(manager);

		try
		{
			_ = await manager.StartAsync(holder, tunnel, Token);

			await sshd.KillServerAsync();

			Assert.IsTrue(await TestWait.UntilAsync(() => recorder.States.EndsWith("Faulted", StringComparison.Ordinal), TimeSpan.FromSeconds(30), Token), "the loss of the connection was noticed");

			Task disposing = manager.DisposeAsync().AsTask();

			await Task.Delay(TimeSpan.FromMilliseconds(500), Token);

			Assert.IsFalse(disposing.IsCompleted, "disposing waits for a tunnel that is being closed");

			await disposing.WaitAsync(TimeSpan.FromSeconds(15), Token);
		}
		finally
		{
			holding.Release();
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	[DataRow(false)]
	[DataRow(true)]
	public async Task A_tunnel_that_was_opened_after_its_start_was_stopped_is_closed_and_not_taken_in(bool startedAgain)
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		Func<SshTunnelOptions, CancellationToken, Task<SshTunnel>> real = harness.Connector.StartTunnelAsync;
		int calls = 0;
		SshTunnel? late = null;
		IPEndPoint? lateLocal = null;
		TaskCompletionSource opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource letItGo = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource secondStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

		harness.Connector.StartTunnelAsync = async (options, token) =>
		{
			if (Interlocked.Increment(ref calls) == 1)
			{
				// The first start does not notice that it was stopped and ends with a tunnel, as a start that was nearly done would.
				late = await real(options, CancellationToken.None).ConfigureAwait(false);
				lateLocal = late.LocalEndPoint;

				opened.TrySetResult();

				await letItGo.Task.ConfigureAwait(false);

				return late;
			}

			secondStarted.TrySetResult();

			await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);

			throw new InvalidOperationException("not reached");
		};

		(HostProfile gateway, SshEndpoint login) = TestProfiles.Make(sshd);
		TunnelEndpoint tunnel = Tunnel(new EndpointRef(gateway.Id, login.Id)) with { Host = "127.0.0.1", Port = echo.Port };
		HostProfile holder = Holder(tunnel);
		EndpointRef key = new(holder.Id, tunnel.Id);

		await using TunnelManager manager = new(harness.Connector, id => id == gateway.Id ? gateway : null);
		Recorder recorder = new(manager);
		Task<TunnelStatus> first = manager.StartAsync(holder, tunnel, Token);

		await opened.Task.WaitAsync(Patience, Token);

		Assert.IsTrue(await manager.StopAsync(key));

		Task<TunnelStatus>? second = null;

		if (startedAgain)
		{
			second = manager.StartAsync(holder, tunnel, Token);

			await secondStarted.Task.WaitAsync(Patience, Token);
		}

		letItGo.SetResult();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => first.WaitAsync(Patience, Token));

		Assert.AreEqual(SshTunnelState.Stopped, late!.State, "the tunnel that came too late was closed");

		await AssertRefusedAsync(lateLocal!, Token, TimeSpan.FromSeconds(15));

		if (second is null)
		{
			Assert.IsNull(manager.Find(key), "nothing was taken in");
			Assert.AreEqual("Starting,Stopped", recorder.States);

			return;
		}

		Assert.AreEqual(TunnelState.Starting, manager.Find(key)!.State, "the end of the old start is not the end of the new one");
		Assert.AreEqual("Starting,Stopped,Starting", recorder.States);
		Assert.IsTrue(await manager.StopAsync(key));
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => second.WaitAsync(Patience, Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Stopping_all_closes_every_port_and_disposing_does_the_same_once()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		(HostProfile gateway, SshEndpoint login) = TestProfiles.Make(sshd);
		EndpointRef through = new(gateway.Id, login.Id);
		TunnelEndpoint one = Tunnel(through) with { Id = Guid.NewGuid(), Name = "one", Host = "127.0.0.1", Port = echo.Port };
		TunnelEndpoint two = Tunnel(through) with { Id = Guid.NewGuid(), Name = "two", Host = "127.0.0.1", Port = echo.Port };
		HostProfile holder = Holder(one) with { Endpoints = [one, two] };

		TunnelManager manager = new(harness.Connector, id => id == gateway.Id ? gateway : null);
		Recorder recorder = new(manager);

		TunnelStatus first = await manager.StartAsync(holder, one, Token);
		TunnelStatus second = await manager.StartAsync(holder, two, Token);

		CollectionAssert.AreEqual(new[] { "one", "two" }, manager.Snapshot().Select(status => status.Name).ToArray(), "in the order they were started");
		Assert.AreNotEqual(first.Local, second.Local, "each tunnel has a port of its own");

		Assert.AreEqual(2, await manager.StopAllAsync());

		Assert.IsEmpty(manager.Snapshot());
		await AssertRefusedAsync(first.Local!, Token);
		await AssertRefusedAsync(second.Local!, Token);
		Assert.AreEqual("Starting,Running,Starting,Running,Stopped,Stopped", recorder.States);
		Assert.AreEqual(0, await manager.StopAllAsync(), "there was nothing left");

		_ = await manager.StartAsync(holder, one, Token);

		await manager.DisposeAsync();

		Assert.IsEmpty(manager.Snapshot());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_list_and_the_stopping_of_all_keep_the_order_of_the_starts_whatever_was_stopped_and_started_in_between()
	{
		await using TcpEchoServer echo = new();
		await using SshdFixture sshd = await Integration.RequireAsync(() => SshdFixture.StartAsync(new SshdFixtureOptions { PermitOpenPorts = [echo.Port] }));
		Harness harness = new();
		await harness.TrustAsync(sshd, Token);
		(HostProfile gateway, SshEndpoint login) = TestProfiles.Make(sshd);
		EndpointRef through = new(gateway.Id, login.Id);
		TunnelEndpoint[] tunnels = [.. Enumerable.Range(1, 4).Select(number => Tunnel(through) with { Id = Guid.NewGuid(), Name = $"t{number}", Host = "127.0.0.1", Port = echo.Port })];
		HostProfile holder = Holder(tunnels[0]) with { Endpoints = [.. tunnels] };
		await using TunnelManager manager = new(harness.Connector, id => id == gateway.Id ? gateway : null);

		_ = await manager.StartAsync(holder, tunnels[0], Token);
		_ = await manager.StartAsync(holder, tunnels[1], Token);
		_ = await manager.StartAsync(holder, tunnels[2], Token);

		Assert.IsTrue(await manager.StopAsync(new EndpointRef(holder.Id, tunnels[1].Id)));

		_ = await manager.StartAsync(holder, tunnels[3], Token);

		CollectionAssert.AreEqual(new[] { "t1", "t3", "t4" }, manager.Snapshot().Select(status => status.Name).ToArray(), "the one that was started last is last, whatever place the stopped one left");

		Recorder recorder = new(manager);

		Assert.AreEqual(3, await manager.StopAllAsync());

		CollectionAssert.AreEqual(
			new[] { tunnels[0].Id, tunnels[2].Id, tunnels[3].Id }.Select(id => new EndpointRef(holder.Id, id)).ToArray(),
			recorder.Events.Select(arguments => arguments.Tunnel).ToArray(),
			"they are reported gone in the order of the starts");
		Assert.IsTrue(recorder.Events.All(arguments => arguments.Status is null));
	}

	// ---- Helpers ----

	private async Task AssertInvalidAsync(TunnelManager manager, HostProfile holder, TunnelEndpoint tunnel, string message, bool holds = true)
	{
		HostProfile profile = holds ? holder with { Endpoints = [tunnel] } : holder;
		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => manager.StartAsync(profile, tunnel, Token));

		Assert.AreEqual(RemoteConnectionFailure.InvalidProfile, failure.Reason);
		Assert.AreEqual(message, failure.Message);

		TunnelStatus status = manager.Find(new EndpointRef(profile.Id, tunnel.Id))!;

		Assert.AreEqual(TunnelState.Faulted, status.State);
		Assert.AreEqual(message, status.Problem);
		Assert.AreEqual(RemoteConnectionFailure.InvalidProfile, status.Reason);
	}

	/// <summary>A host with one SSH login on a server that does not exist and that is never connected to: the logins pin their key, so that nothing is asked.</summary>
	private static (HostProfile Profile, SshEndpoint Login) Gateway(Func<SshEndpoint, SshEndpoint>? customize = null)
	{
		SshEndpoint login = new()
		{
			Id = Guid.NewGuid(),
			Name = "gate",
			Host = "ssh.example.test",
			UserName = "admin",
			Authentication = SshAuthMethod.PrivateKey,
			PrivateKeyPath = Path.Combine(Path.GetTempPath(), "filenq-tunnel-manager-missing-key"),
			HostKeyPin = TestKeys.Key(3).FingerprintSha256,
		};

		login = customize?.Invoke(login) ?? login;

		return (new HostProfile { Id = Guid.NewGuid(), Name = "gateway", Address = "ssh.example.test", Endpoints = [login] }, login);
	}

	private static TunnelEndpoint Tunnel(EndpointRef through)
		=> new() { Id = Guid.NewGuid(), Name = "desktop", Host = "desktop.internal.example.test", Port = 3389, Via = through };

	/// <summary>The host that holds the tunnel.</summary>
	private static HostProfile Holder(TunnelEndpoint tunnel)
		=> new() { Id = Guid.NewGuid(), Name = "workstation", Address = "workstation.example.test", Endpoints = [tunnel] };

	private static SshTunnelOptions WithKeepAlive(SshTunnelOptions options, TimeSpan keepAlive, ILogger? logger = null)
		=> new()
		{
			Host = options.Host,
			Port = options.Port,
			UserName = options.UserName,
			Authentication = options.Authentication,
			HostKeys = options.HostKeys,
			PinnedHostKeyFingerprints = options.PinnedHostKeyFingerprints,
			JumpRoute = options.JumpRoute,
			LegacyAlgorithms = options.LegacyAlgorithms,
			ConnectTimeout = options.ConnectTimeout,
			KeepAliveInterval = keepAlive,
			Logger = logger ?? options.Logger,
			RemoteHost = options.RemoteHost,
			RemotePort = options.RemotePort,
			LocalAddress = options.LocalAddress,
			LocalPort = options.LocalPort,
			AllowNonLoopbackLocalAddress = options.AllowNonLoopbackLocalAddress,
		};

	private static int FreePort()
	{
		using TcpListener listener = new(IPAddress.Loopback, 0);

		listener.Start();

		return ((IPEndPoint)listener.LocalEndpoint).Port;
	}

	private static async Task<string> EchoAsync(IPEndPoint local, string text, CancellationToken cancellationToken)
	{
		using TcpClient client = new();
		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

		timeout.CancelAfter(Patience);
		await client.ConnectAsync(local, timeout.Token);

		NetworkStream stream = client.GetStream();
		byte[] sent = Encoding.UTF8.GetBytes(text);
		byte[] received = new byte[sent.Length];

		await stream.WriteAsync(sent, timeout.Token);
		await stream.ReadExactlyAsync(received, timeout.Token);

		return Encoding.UTF8.GetString(received);
	}

	/// <summary>Waits until nothing listens at the address (a connection is refused), for at most <paramref name="limit"/>.</summary>
	private static async Task AssertRefusedAsync(IPEndPoint local, CancellationToken cancellationToken, TimeSpan? limit = null)
	{
		DateTimeOffset end = DateTimeOffset.UtcNow + (limit ?? TimeSpan.FromSeconds(10));

		while (true)
		{
			using Socket socket = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);

			try
			{
				await socket.ConnectAsync(local, cancellationToken);
			}
			catch (SocketException)
			{
				return;
			}

			Assert.IsLessThan(end, DateTimeOffset.UtcNow, $"something still listens at {local}");

			await Task.Delay(100, cancellationToken);
		}
	}

	/// <summary>Holds the thread that logs that a tunnel was closed until it is released, so that a test can keep the close of a tunnel from ending.</summary>
	private sealed class HoldingLogger : ILogger
	{
		private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public void Release()
			=> _released.TrySetResult();

		public IDisposable? BeginScope<TState>(TState state)
			where TState : notnull
			=> null;

		public bool IsEnabled(LogLevel logLevel)
			=> true;

		public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
		{
			string message = formatter(state, exception);

			if (message.StartsWith("SSH tunnel to ", StringComparison.Ordinal) && message.EndsWith(" closed.", StringComparison.Ordinal))
				_ = _released.Task.Wait(TimeSpan.FromSeconds(60));
		}
	}

	/// <summary>Records what <see cref="TunnelManager.Changed"/> reported, as the states in order (a tunnel that is gone is <c>Stopped</c>).</summary>
	private sealed class Recorder
	{
		private readonly List<TunnelChangedEventArgs> _events = [];

		public Recorder(TunnelManager manager)
			=> manager.Changed += (_, arguments) =>
			{
				lock (_events)
					_events.Add(arguments);
			};

		public TunnelChangedEventArgs[] Events
		{
			get
			{
				lock (_events)
					return [.. _events];
			}
		}

		public string States
			=> string.Join(",", Events.Select(arguments => arguments.Status?.State.ToString() ?? "Stopped"));
	}
}
