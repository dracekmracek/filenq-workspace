// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Net;
using FilenQ.TestSupport;
using FluentFTP;
using static FilenQ.Ftp.Tests.FtpTestHelpers;

namespace FilenQ.Ftp.Tests;

/// <summary>
/// Where the data connections of a session go. A server can name any address in its reply to <c>PASV</c> (a server behind a NAT that is badly configured names its private one, a hostile one
/// names a machine of its own choosing), and a client that connects to it can be made to reach a host that the user never asked for.
/// </summary>
[TestClass]
public sealed class FtpDataConnectionTests
{
	/// <summary>An address of the documentation range (RFC 5737): never routed, so a client that connects to it waits until its connect timeout runs out.</summary>
	private const string Unreachable = "203.0.113.5";

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_offers_epsv_gets_its_data_connections_without_an_address_to_follow()
	{
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Plain, MasqueradeAddress = Unreachable }));
		await File.WriteAllTextAsync(server.Path("a.txt"), "x", Token);
		await using FtpSession session = await FtpSession.ConnectAsync(server.Connection(connectTimeout: TimeSpan.FromSeconds(4)), FtpTestServer.QuietOptions, Token);

		List<FtpEntry> entries = await session.ListAsync("/", Token).ReadAsync(Token);

		CollectionAssert.AreEqual(new[] { "a.txt" }, Names(entries));
		Assert.IsNotEmpty(Received(server.Fixture, "EPSV"), string.Join(" | ", server.Fixture.ReadCommands()));
		Assert.IsEmpty(Received(server.Fixture, "PASV"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_address_in_a_reply_to_pasv_is_not_followed()
	{
		// The server does not know EPSV and names an address that it is not reachable at.
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Plain, DisabledCommands = ["EPSV"], MasqueradeAddress = Unreachable }));
		await File.WriteAllTextAsync(server.Path("a.txt"), "x", Token);
		await using FtpSession session = await FtpSession.ConnectAsync(server.Connection(connectTimeout: TimeSpan.FromSeconds(4)), FtpTestServer.QuietOptions, Token);

		Stopwatch watch = Stopwatch.StartNew();
		List<FtpEntry> entries = await session.ListAsync("/", Token).ReadAsync(Token);

		CollectionAssert.AreEqual(new[] { "a.txt" }, Names(entries), string.Join(" | ", server.Fixture.ReadCommands()));
		Assert.IsLessThan(3_000L, watch.ElapsedMilliseconds, "The session waited for a connection that it should never have tried to make.");
		Assert.IsNotEmpty(Received(server.Fixture, "PASV"), string.Join(" | ", server.Fixture.ReadCommands()));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_client_with_the_defaults_of_the_library_does_follow_it_which_is_why_the_session_does_not()
	{
		// The control experiment of the test above: the same server, the library as it comes. If this did not fail, the test above would prove nothing.
		await using FtpTestServer server = await Integration.RequireAsync(() => FtpTestServer.StartAsync(new FtpServerOptions { Mode = FtpServerMode.Plain, DisabledCommands = ["EPSV"], MasqueradeAddress = Unreachable }));
		await File.WriteAllTextAsync(server.Path("a.txt"), "x", Token);

		using AsyncFtpClient plain = new(FtpServerFixture.Host, new NetworkCredential(FtpServerFixture.UserName, server.Fixture.Password), server.Fixture.Port);
		plain.Config.DataConnectionConnectTimeout = 1_500;
		plain.Config.ConnectTimeout = 5_000;
		plain.Config.RetryAttempts = 1;
		await plain.Connect(Token);

		Stopwatch watch = Stopwatch.StartNew();
		bool listed;

		try
		{
			listed = (await plain.GetListing("/", Token)).Length > 0;
		}
		catch (Exception ex) when (ex is FluentFTP.Exceptions.FtpException or TimeoutException or IOException or System.Net.Sockets.SocketException)
		{
			listed = false;
		}

		Assert.IsFalse(listed, "The library did not follow the address of the reply: this experiment shows nothing then.");
		Assert.IsGreaterThanOrEqualTo(1_000L, watch.ElapsedMilliseconds);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_connection_over_IPv6_gets_its_data_connections_with_EPSV_even_when_the_server_does_not_list_it()
	{
		// PASV cannot carry an IPv6 address, and this server refuses it: only a session that asks for EPSV gets its data.
		await using FakeFtpServer server = await Integration.RequireAsync(() => Task.FromResult(FakeFtpServer.StartOnIpv6()));
		server.AdvertiseEpsv = false;
		byte[] content = [1, 2, 3, 4, 5, 6, 7, 8];
		server.Add("/a.bin", content);
		using TempDirectory local = new("filenq-ftp-local");
		await using FtpSession session = await server.ConnectAsync(Token);

		_ = await session.DownloadFileAsync("/a.bin", local.Combine("a.bin"), cancellationToken: Token);

		string commands = string.Join(" | ", server.Commands);

		CollectionAssert.AreEqual(content, await File.ReadAllBytesAsync(local.Combine("a.bin"), Token), commands);
		Assert.IsTrue(server.Commands.Any(static line => line.StartsWith("EPSV", StringComparison.Ordinal)), commands);
		Assert.IsFalse(server.Commands.Any(static line => line.StartsWith("PASV", StringComparison.Ordinal)), commands);
	}
}
