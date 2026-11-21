// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using FilenQ.TestSupport;

namespace FilenQ.Sftp.Tests;

/// <summary>The simulator is the instrument of the slow-link tests, so what it does is measured here: bytes pass unchanged and in order, and only time changes.</summary>
[TestClass]
public sealed class LinkSimulatorTests
{
	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[Timeout(30_000)]
	public async Task Bytes_pass_unchanged_in_both_directions_and_are_counted()
	{
		await using TcpEchoServer echo = new();
		await using LinkSimulator link = LinkSimulator.Start(echo.Port);

		// Not a multiple of the chunk size, so that the last chunk is a short one.
		byte[] data = new byte[1_000_003];
		new Random(5).NextBytes(data);

		using TcpClient client = new();
		await client.ConnectAsync(IPAddress.Loopback, link.Port, TestContext.CancellationToken);
		NetworkStream stream = client.GetStream();

		Task sending = stream.WriteAsync(data, TestContext.CancellationToken).AsTask();
		byte[] received = new byte[data.Length];
		await stream.ReadExactlyAsync(received, TestContext.CancellationToken);
		await sending;

		CollectionAssert.AreEqual(data, received);
		Assert.AreEqual(data.Length, link.BytesToServer);
		Assert.AreEqual(data.Length, link.BytesToClient);
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_limited_link_moves_data_at_about_its_limit()
	{
		await using TcpEchoServer echo = new();
		await using LinkSimulator link = LinkSimulator.Start(echo.Port, bytesPerSecond: 512 * 1024);

		byte[] data = new byte[1024 * 1024];

		using TcpClient client = new();
		await client.ConnectAsync(IPAddress.Loopback, link.Port, TestContext.CancellationToken);
		NetworkStream stream = client.GetStream();

		// A megabyte at half a megabyte per second takes two seconds to get there; the echo comes back as it arrives.
		Stopwatch watch = Stopwatch.StartNew();
		Task sending = stream.WriteAsync(data, TestContext.CancellationToken).AsTask();
		await stream.ReadExactlyAsync(new byte[data.Length], TestContext.CancellationToken);
		await sending;
		watch.Stop();

		Assert.IsGreaterThan(1_800, watch.ElapsedMilliseconds, "not faster than the limit");
		Assert.IsLessThan(8_000, watch.ElapsedMilliseconds, "and not much slower");
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_delay_is_added_in_each_direction()
	{
		await using TcpEchoServer echo = new();
		await using LinkSimulator link = LinkSimulator.Start(echo.Port, oneWayDelay: TimeSpan.FromMilliseconds(100));

		using TcpClient client = new() { NoDelay = true };
		await client.ConnectAsync(IPAddress.Loopback, link.Port, TestContext.CancellationToken);
		NetworkStream stream = client.GetStream();

		// The connection to the echo server is made as the client's is accepted, so what is measured is the round trip of a byte.
		Stopwatch watch = Stopwatch.StartNew();
		await stream.WriteAsync(new byte[] { 1 }, TestContext.CancellationToken);
		await stream.ReadExactlyAsync(new byte[1], TestContext.CancellationToken);
		watch.Stop();

		Assert.IsGreaterThan(180, watch.ElapsedMilliseconds, "a hundred milliseconds there and a hundred back");
		Assert.IsLessThan(2_000, watch.ElapsedMilliseconds);
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task Disposing_the_simulator_ends_the_connections_that_go_through_it()
	{
		await using TcpEchoServer echo = new();
		LinkSimulator link = LinkSimulator.Start(echo.Port);

		using TcpClient client = new();
		await client.ConnectAsync(IPAddress.Loopback, link.Port, TestContext.CancellationToken);
		NetworkStream stream = client.GetStream();

		await stream.WriteAsync(new byte[] { 1 }, TestContext.CancellationToken);
		await stream.ReadExactlyAsync(new byte[1], TestContext.CancellationToken);

		Stopwatch watch = Stopwatch.StartNew();
		await link.DisposeAsync();

		int read;

		try
		{
			read = await stream.ReadAsync(new byte[1], TestContext.CancellationToken);
		}
		catch (IOException)
		{
			// Closed with a reset instead of an end, which is also how a connection ends.
			read = 0;
		}

		Assert.AreEqual(0, read, "the end of the stream");
		Assert.IsLessThan(5_000, watch.ElapsedMilliseconds);
	}

	[TestMethod]
	public void A_negative_limit_or_delay_is_refused()
	{
		Assert.Throws<ArgumentOutOfRangeException>(() => LinkSimulator.Start(1, bytesPerSecond: -1));
		Assert.Throws<ArgumentOutOfRangeException>(() => LinkSimulator.Start(1, oneWayDelay: TimeSpan.FromMilliseconds(-1)));
	}
}
