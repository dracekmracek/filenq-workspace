// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using FilenQ.NetworkTools.Dns;

namespace FilenQ.NetworkTools.Tests;

/// <summary>
/// A query that is started on a thread that has a synchronization context (the thread of a window) must not need that thread to go on: a program that waits for the result on that thread would never get it. The
/// context in these tests is one that never runs what is posted to it, as the thread of a window is that is busy waiting for the result. The code of the library stays on the thread that started it up to the first
/// wait that really takes time, so those are the waits that these tests can see; what comes after them is continued on a thread of the pool whatever the code of the wait says.
/// </summary>
[TestClass]
public sealed class DnsContextTests
{
	private static readonly DnsQuestion ExampleA = new(DnsName.Parse("example.com"), DnsRecordType.A);

	public TestContext TestContext { get; set; } = null!;

	/// <summary>The context of a thread that is busy: what is posted to it is counted and never run.</summary>
	private sealed class BusyThreadContext : SynchronizationContext
	{
		private int _posted;

		public int Posted
			=> Volatile.Read(ref _posted);

		public override void Post(SendOrPostCallback d, object? state)
			=> _ = Interlocked.Increment(ref _posted);

		public override void Send(SendOrPostCallback d, object? state)
			=> throw new InvalidOperationException("Nothing may wait for this thread.");
	}

	private static Task<DnsQueryResult> StartOnBusyThread(BusyThreadContext context, DnsQueryOptions options, CancellationToken cancellationToken)
	{
		SynchronizationContext? before = SynchronizationContext.Current;

		SynchronizationContext.SetSynchronizationContext(context);

		try
		{
			return new DnsClient().QueryAsync(ExampleA, options, cancellationToken);
		}
		finally
		{
			SynchronizationContext.SetSynchronizationContext(before);
		}
	}

	[TestMethod]
	[DataRow(DnsTransportMode.UdpOnly, false)]
	[DataRow(DnsTransportMode.TcpOnly, false)]
	[DataRow(DnsTransportMode.UdpThenTcp, true)]
	public async Task A_query_that_was_started_on_a_busy_thread_does_not_need_that_thread_to_finish(DnsTransportMode mode, bool cutOverUdp)
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(request =>
		{
			if (cutOverUdp && request.Transport is DnsTransportKind.Udp)
				return DnsServerAction.Reply(request.Query.Reply(0x8380).ToArray());

			return DnsServerAction.Reply(request.Query.ReplyWith(1, static b => b.Answer(1, 300, static r => r.Bytes(192, 0, 2, 7))));
		});
		BusyThreadContext context = new();
		DnsQueryOptions options = new() { Server = server.Endpoint, Mode = mode, AttemptTimeout = TimeSpan.FromSeconds(5), TcpTimeout = TimeSpan.FromSeconds(5), TotalTimeout = TimeSpan.FromSeconds(20) };

		Task<DnsQueryResult> query = StartOnBusyThread(context, options, TestContext.CancellationToken);
		DnsQueryResult result = await query.WaitAsync(TimeSpan.FromSeconds(10), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Answered, result.Outcome);
		Assert.AreEqual(IPAddress.Parse("192.0.2.7"), ((DnsAddressData)result.Response!.Answers[0].Data).Address);
		Assert.AreEqual(0, context.Posted, "No part of the query went back to the thread that started it.");
	}
}
