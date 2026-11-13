// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Sockets;
using FilenQ.TestSupport;

namespace FilenQ.Connections.Tests;

/// <summary>Tests of the test instruments themselves. A measuring tool that cannot fail would make other tests meaningless.</summary>
[TestClass]
public sealed class TestSupportTests
{
	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	public async Task The_silent_server_distinguishes_an_open_client_from_a_closed_one()
	{
		await using SilentTcpServer server = new();
		using TcpClient client = new();
		await client.ConnectAsync(new IPEndPoint(IPAddress.Loopback, server.Port), TestContext.CancellationToken);

		Assert.IsTrue(await server.WaitForAcceptedAsync(1, TimeSpan.FromSeconds(5)), "the server must have accepted the connection");
		Assert.IsFalse(await server.AllClientsClosedAsync(TimeSpan.FromMilliseconds(300)), "a client that is still connected must not be reported closed");

		client.Dispose();

		Assert.IsTrue(await server.AllClientsClosedAsync(TimeSpan.FromSeconds(5)), "a client that closed must be reported closed");
	}

	[TestMethod]
	public async Task The_silent_server_reports_a_reset_connection_as_closed()
	{
		await using SilentTcpServer server = new();
		using TcpClient client = new();
		await client.ConnectAsync(new IPEndPoint(IPAddress.Loopback, server.Port), TestContext.CancellationToken);
		Assert.IsFalse(await server.AllClientsClosedAsync(TimeSpan.FromMilliseconds(200)));

		// Linger with a zero timeout turns Close into a TCP RST instead of a graceful FIN.
		client.LingerState = new LingerOption(enable: true, seconds: 0);
		client.Dispose();

		Assert.IsTrue(await server.AllClientsClosedAsync(TimeSpan.FromSeconds(5)));
	}

	[TestMethod]
	public async Task Unread_data_from_the_client_does_not_hide_that_it_closed()
	{
		// Regression: SSH clients send their banner immediately. The server never reads it, so a naive
		// "no data available" check wrongly reported such a client as still connected after it closed.
		await using SilentTcpServer server = new();
		using TcpClient client = new();
		await client.ConnectAsync(new IPEndPoint(IPAddress.Loopback, server.Port), TestContext.CancellationToken);
		await client.GetStream().WriteAsync("SSH-2.0-test\r\n"u8.ToArray(), TestContext.CancellationToken);

		Assert.IsFalse(await server.AllClientsClosedAsync(TimeSpan.FromMilliseconds(300)), "an open client that sent data must not be reported closed");

		client.Dispose();

		Assert.IsTrue(await server.AllClientsClosedAsync(TimeSpan.FromSeconds(5)), "a client that sent data and then closed must be reported closed");
	}

	[TestMethod]
	public async Task Waiting_for_a_listener_succeeds_and_times_out_correctly()
	{
		await using SilentTcpServer server = new();
		await TestPorts.WaitForListenerAsync(new IPEndPoint(IPAddress.Loopback, server.Port), TimeSpan.FromSeconds(5));

		int freePort = TestPorts.GetFreeTcpPort();
		await Assert.ThrowsAsync<TimeoutException>(
			() => TestPorts.WaitForListenerAsync(new IPEndPoint(IPAddress.Loopback, freePort), TimeSpan.FromMilliseconds(300)));
	}
}
