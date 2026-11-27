// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using FilenQ.NetworkTools.Dns;

namespace FilenQ.NetworkTools.Tests;

/// <summary>
/// The client against real sockets: a name server on the loopback address that answers as each test says, over UDP and over TCP, with the bytes written by the test. What is checked here is what the
/// scripted transport cannot show: that the datagrams and the stream really carry the question, that an answer that does not belong to it is not taken for it, that time limits and cancellation end a wait
/// that is really going on, and that a closed port is told from a silent one.
/// </summary>
[TestClass]
public sealed class DnsServerTests
{
	private static readonly DnsQuestion ExampleA = new(DnsName.Parse("example.com"), DnsRecordType.A);

	// A server that is meant to answer gets far longer than an answer takes, so that a machine under load does not turn a test of the answer into a test of the limit.
	private static readonly TimeSpan Patient = TimeSpan.FromSeconds(10);

	// A test whose point is that the limit runs out gets a short one, because the test waits for it.
	private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(400);

	public TestContext TestContext { get; set; } = null!;

	private static byte[] Addresses(DnsQueryInfo query, params string[] addresses)
		=> query.ReplyWith(
			addresses.Length,
			b =>
			{
				foreach (string address in addresses)
					_ = b.Answer(1, 300, r => r.Bytes(IPAddress.Parse(address).GetAddressBytes()));
			});

	private static byte[] Cut(DnsQueryInfo query)
		=> query.Reply(0x8380).ToArray();

	private static DnsServerAction Reply(DnsServerRequest request, params string[] addresses)
		=> DnsServerAction.Reply(Addresses(request.Query, addresses));

	private static byte[] Echo(DnsQueryInfo query, int id, string? name = null, int flags = 0x8180, string address = "6.6.6.6")
	{
		string asked = name ?? query.Name;

		return new WireBuilder()
			.Header(id, flags, 1, 1, 0, 0)
			.Question(asked, query.Type)
			.Record(static b => b.Pointer(12), 1, 1, 300, b => b.Bytes(IPAddress.Parse(address).GetAddressBytes()))
			.ToArray();
	}

	private static DnsQueryOptions To(ScriptedDnsServer server, DnsTransportMode mode = DnsTransportMode.UdpThenTcp)
		=> new() { Server = server.Endpoint, Mode = mode, AttemptTimeout = Patient, TcpTimeout = Patient, TotalTimeout = TimeSpan.FromSeconds(30) };

	private static DnsQueryOptions Quickly(ScriptedDnsServer server, DnsTransportMode mode = DnsTransportMode.UdpThenTcp)
		=> To(server, mode) with { AttemptTimeout = Short, TcpTimeout = Short, TotalTimeout = TimeSpan.FromSeconds(10) };

	private static IPAddress AddressOf(DnsQueryResult result, int index = 0)
		=> ((DnsAddressData)result.Response!.Answers[index].Data).Address;

	// ---- the ordinary exchange -----------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task A_question_over_udp_is_answered_and_the_server_sees_what_the_client_means_to_say()
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(request => Reply(request, "192.0.2.7"));

		DnsQueryResult result = await new DnsClient().QueryAsync(ExampleA, To(server), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Answered, result.Outcome);
		Assert.AreEqual(DnsTransportKind.Udp, result.Transport);
		Assert.AreEqual(server.Endpoint, result.Server);
		Assert.AreEqual(IPAddress.Parse("192.0.2.7"), AddressOf(result));
		Assert.AreEqual(DnsResponseCode.NoError, result.Response!.Code);
		Assert.HasCount(1, result.Attempts);
		Assert.AreEqual(DnsAttemptOutcome.Answered, result.Attempts[0].Outcome);
		Assert.AreEqual(0, result.Attempts[0].IgnoredPackets);
		Assert.IsGreaterThan(TimeSpan.Zero, result.Elapsed);

		DnsServerRequest seen = server.Requests.Single();

		Assert.AreEqual(DnsTransportKind.Udp, seen.Transport);
		Assert.AreEqual("example.com.", seen.Query.Name);
		Assert.AreEqual(1, seen.Query.Type);
		Assert.AreEqual(1, seen.Query.Class);
		Assert.IsTrue(seen.Query.RecursionDesired);
		Assert.IsFalse(seen.Query.CheckingDisabled);
		Assert.AreEqual(1232, seen.Query.EdnsPayloadSize);
		Assert.IsFalse(seen.Query.DnssecOk);
		Assert.AreEqual(seen.Query.Id, result.Response.Id);
	}

	[TestMethod]
	public async Task The_flags_and_the_size_of_datagram_of_the_options_reach_the_server()
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(request => Reply(request, "192.0.2.7"));
		DnsQueryOptions options = To(server) with { RecursionDesired = false, CheckingDisabled = true, DnssecOk = true, UdpPayloadSize = 1400 };

		_ = await new DnsClient().QueryAsync(ExampleA, options, TestContext.CancellationToken);

		DnsQueryInfo seen = server.Requests.Single().Query;

		Assert.IsFalse(seen.RecursionDesired);
		Assert.IsTrue(seen.CheckingDisabled);
		Assert.IsTrue(seen.DnssecOk);
		Assert.AreEqual(1400, seen.EdnsPayloadSize);
	}

	[TestMethod]
	public async Task A_question_without_edns_has_no_record_of_it_on_the_wire()
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(request => Reply(request, "192.0.2.7"));

		_ = await new DnsClient().QueryAsync(ExampleA, To(server) with { UseEdns = false }, TestContext.CancellationToken);

		Assert.IsNull(server.Requests.Single().Query.EdnsPayloadSize);
		Assert.AreEqual(0, server.Requests.Single().Query.AdditionalCount);
	}

	[TestMethod]
	public async Task A_large_answer_that_fits_in_one_datagram_is_read_whole_over_udp()
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(request => Reply(request, [.. Enumerable.Range(1, 250).Select(static i => $"10.1.{i / 256}.{i % 256}")]));

		DnsQueryResult result = await new DnsClient().QueryAsync(ExampleA, To(server), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Answered, result.Outcome);
		Assert.AreEqual(DnsTransportKind.Udp, result.Transport);
		Assert.HasCount(250, result.Response!.Answers);
		Assert.IsGreaterThan(4000, result.Response.Size);
		Assert.AreEqual(1, server.Requests.Count);
	}

	[TestMethod]
	public async Task A_server_on_the_ipv6_loopback_address_is_asked_over_udp_and_tcp()
	{
		await using ScriptedDnsServer server = Integration.Require(static () => ScriptedDnsServer.Start(
			static request => request.Transport is DnsTransportKind.Udp ? DnsServerAction.Reply(Cut(request.Query)) : Reply(request, "192.0.2.7"),
			ipv6: true));

		DnsQueryResult result = await new DnsClient().QueryAsync(ExampleA, To(server), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Answered, result.Outcome);
		Assert.AreEqual(DnsTransportKind.Tcp, result.Transport);
		Assert.AreEqual(IPAddress.IPv6Loopback, server.Endpoint.Address);
		Assert.AreEqual(1, server.Count(DnsTransportKind.Udp));
		Assert.AreEqual(1, server.Count(DnsTransportKind.Tcp));
	}

	// ---- an answer that did not fit ------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task An_answer_that_was_cut_short_is_asked_for_again_over_tcp_with_a_new_id_and_the_same_question()
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(request => request.Transport is DnsTransportKind.Udp
			? DnsServerAction.Reply(Cut(request.Query))
			: Reply(request, [.. Enumerable.Range(1, 300).Select(static i => $"10.2.{i / 256}.{i % 256}")]));

		DnsQueryResult result = await new DnsClient().QueryAsync(ExampleA, To(server), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Answered, result.Outcome);
		Assert.AreEqual(DnsTransportKind.Tcp, result.Transport);
		Assert.HasCount(300, result.Response!.Answers);
		Assert.IsGreaterThan(4000, result.Response.Size);
		Assert.AreEqual(0, result.Attempts[^1].IgnoredPackets, "Nothing is thrown away over TCP.");

		IReadOnlyList<DnsServerRequest> seen = server.Requests;

		Assert.HasCount(2, seen);
		Assert.AreEqual(DnsTransportKind.Udp, seen[0].Transport);
		Assert.AreEqual(DnsTransportKind.Tcp, seen[1].Transport);
		Assert.AreEqual(0, seen[0].TrailingBytes);
		Assert.AreEqual(0, seen[1].TrailingBytes, "The query over TCP is its length and the message and nothing after them.");
		Assert.AreNotEqual(seen[0].Query.Id, seen[1].Query.Id);
		Assert.AreEqual(seen[0].Query.Name, seen[1].Query.Name);
		Assert.AreEqual(seen[0].Query.Type, seen[1].Query.Type);
		Assert.AreEqual(seen[1].Query.Id, result.Response.Id);
	}

	[TestMethod]
	public async Task An_answer_over_tcp_that_arrives_one_byte_at_a_time_is_read_whole()
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(request => DnsServerAction.Trickle(1, Addresses(request.Query, "192.0.2.1", "192.0.2.2", "192.0.2.3")));

		DnsQueryResult result = await new DnsClient().QueryAsync(ExampleA, To(server, DnsTransportMode.TcpOnly) with { TcpTimeout = TimeSpan.FromSeconds(10) }, TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Answered, result.Outcome);
		Assert.AreEqual(DnsTransportKind.Tcp, result.Transport);
		Assert.AreEqual(0, result.Attempts[0].IgnoredPackets);
		CollectionAssert.AreEqual(
			new[] { IPAddress.Parse("192.0.2.1"), IPAddress.Parse("192.0.2.2"), IPAddress.Parse("192.0.2.3") },
			result.Response!.Answers.Select(static record => ((DnsAddressData)record.Data).Address).ToArray());
	}

	[TestMethod]
	public async Task When_the_server_closes_the_connection_instead_of_answering_over_tcp_the_cut_answer_is_the_result()
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(request => request.Transport is DnsTransportKind.Udp ? DnsServerAction.Reply(Cut(request.Query)) : DnsServerAction.Close);

		DnsQueryResult result = await new DnsClient().QueryAsync(ExampleA, To(server), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Truncated, result.Outcome);
		Assert.AreEqual(DnsTransportKind.Udp, result.Transport);
		Assert.IsTrue(result.Response!.IsTruncated);
		Assert.HasCount(2, result.Attempts);
		Assert.AreEqual(DnsAttemptOutcome.Failed, result.Attempts[1].Outcome);
		Assert.AreEqual("ConnectionClosed", result.Attempts[1].Detail);
	}

	[TestMethod]
	public async Task In_the_tcp_only_mode_a_connection_that_is_closed_without_an_answer_is_a_failure()
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(static _ => DnsServerAction.Close);

		DnsQueryResult result = await new DnsClient().QueryAsync(ExampleA, To(server, DnsTransportMode.TcpOnly), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Failed, result.Outcome);
		Assert.AreEqual(DnsAttemptOutcome.Failed, result.Attempts[0].Outcome);
		Assert.AreEqual("ConnectionClosed", result.Attempts[0].Detail);
		Assert.AreEqual(0, result.Attempts[0].IgnoredPackets);
		Assert.AreEqual(0, server.Count(DnsTransportKind.Udp));
	}

	[TestMethod]
	public async Task A_stream_that_ends_in_the_middle_of_the_message_is_a_failure()
	{
		// The length says 100 bytes and 20 come before the connection is closed.
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(static request => DnsServerAction.Raw([0, 100, .. request.Query.Bytes[..20]]));

		DnsQueryResult result = await new DnsClient().QueryAsync(ExampleA, To(server, DnsTransportMode.TcpOnly), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Failed, result.Outcome);
		Assert.AreEqual(DnsAttemptOutcome.Failed, result.Attempts[0].Outcome);
		Assert.AreEqual("ConnectionClosed", result.Attempts[0].Detail);
		Assert.AreEqual(0, result.Attempts[0].IgnoredPackets);
	}

	[TestMethod]
	public async Task A_connection_that_the_server_resets_is_a_failure_of_the_exchange_and_not_an_unreachable_server()
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(static request => request.Transport is DnsTransportKind.Tcp ? DnsServerAction.Abort : DnsServerAction.Silence);

		DnsQueryResult result = await new DnsClient().QueryAsync(ExampleA, To(server, DnsTransportMode.TcpOnly), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Failed, result.Outcome, "A server that answers with a reset over TCP was reached: it is not unreachable.");
		Assert.AreEqual(DnsAttemptOutcome.Failed, result.Attempts[0].Outcome);
		Assert.IsNotNull(result.Attempts[0].Detail);
		Assert.AreEqual(0, result.Attempts[0].IgnoredPackets);
	}

	[TestMethod]
	public async Task A_length_that_is_shorter_than_a_header_is_a_message_that_cannot_be_read()
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(static _ => DnsServerAction.Raw([0, 5, 1, 2, 3, 4, 5]));

		DnsQueryResult result = await new DnsClient().QueryAsync(ExampleA, To(server, DnsTransportMode.TcpOnly), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Malformed, result.Outcome);
		Assert.AreEqual("The message is not an answer to the question.", result.Attempts[0].Detail);
	}

	[TestMethod]
	public async Task A_length_that_promises_more_than_the_server_sends_ends_with_the_time_limit()
	{
		// 65535 bytes are promised, a few come, and the server keeps the connection open.
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(static request => DnsServerAction.Raw([0xFF, 0xFF, .. request.Query.Bytes[..20]]).ThenHold());
		Stopwatch clock = Stopwatch.StartNew();

		DnsQueryResult result = await new DnsClient().QueryAsync(ExampleA, Quickly(server, DnsTransportMode.TcpOnly), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.TimedOut, result.Outcome);
		Assert.IsLessThan(5000, clock.ElapsedMilliseconds);
		Assert.IsGreaterThanOrEqualTo(300, clock.ElapsedMilliseconds);
		Assert.HasCount(1, result.Attempts);
		Assert.AreEqual(DnsAttemptOutcome.TimedOut, result.Attempts[0].Outcome);
		Assert.IsNull(result.Attempts[0].Detail, "The time limit of the exchange ran out and the query did not: the exchange says so itself.");
		Assert.AreEqual(0, result.Attempts[0].IgnoredPackets);
	}

	[TestMethod]
	public async Task A_message_over_tcp_with_another_id_is_not_taken_for_the_answer()
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(static request => DnsServerAction.Reply(Echo(request.Query, (request.Query.Id + 1) & 0xFFFF)));

		DnsQueryResult result = await new DnsClient().QueryAsync(ExampleA, To(server, DnsTransportMode.TcpOnly), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Malformed, result.Outcome);
		Assert.IsNull(result.Response);
	}

	// ---- datagrams that are not the answer -------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task A_datagram_with_another_id_is_thrown_away_and_the_answer_after_it_is_taken()
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(request => DnsServerAction.Reply(
			Echo(request.Query, (request.Query.Id + 1) & 0xFFFF),
			Addresses(request.Query, "192.0.2.7")));

		DnsQueryResult result = await new DnsClient().QueryAsync(ExampleA, To(server), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Answered, result.Outcome);
		Assert.AreEqual(IPAddress.Parse("192.0.2.7"), AddressOf(result));
		Assert.AreEqual(1, result.Attempts[0].IgnoredPackets);
	}

	[TestMethod]
	public async Task A_datagram_that_answers_another_question_is_thrown_away()
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(request => DnsServerAction.Reply(
			Echo(request.Query, request.Query.Id, name: "example.org"),
			Echo(request.Query, request.Query.Id, name: "www.example.com"),
			Addresses(request.Query, "192.0.2.7")));

		DnsQueryResult result = await new DnsClient().QueryAsync(ExampleA, To(server), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Answered, result.Outcome);
		Assert.AreEqual(IPAddress.Parse("192.0.2.7"), AddressOf(result));
		Assert.AreEqual(2, result.Attempts[0].IgnoredPackets);
	}

	[TestMethod]
	public async Task A_datagram_that_is_a_question_and_not_a_response_is_thrown_away()
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(request => DnsServerAction.Reply(
			Echo(request.Query, request.Query.Id, flags: 0x0100),
			Addresses(request.Query, "192.0.2.7")));

		DnsQueryResult result = await new DnsClient().QueryAsync(ExampleA, To(server), TestContext.CancellationToken);

		Assert.AreEqual(IPAddress.Parse("192.0.2.7"), AddressOf(result));
		Assert.AreEqual(1, result.Attempts[0].IgnoredPackets);
	}

	[TestMethod]
	public async Task An_answer_that_writes_the_name_in_capitals_is_the_answer_to_the_question_that_was_asked()
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(request => DnsServerAction.Reply(Echo(request.Query, request.Query.Id, name: "EXAMPLE.COM", address: "192.0.2.7")));

		DnsQueryResult result = await new DnsClient().QueryAsync(ExampleA, To(server), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Answered, result.Outcome);
		Assert.AreEqual("EXAMPLE.COM.", result.Response!.Question!.Name);
		Assert.AreEqual(0, result.Attempts[0].IgnoredPackets);
	}

	[TestMethod]
	public async Task Thirty_datagrams_that_are_not_the_answer_are_waited_past()
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(request => DnsServerAction.Reply([.. Enumerable.Range(1, 30).Select(i => Echo(request.Query, (request.Query.Id + i) & 0xFFFF)), Addresses(request.Query, "192.0.2.7")]));

		DnsQueryResult result = await new DnsClient().QueryAsync(ExampleA, To(server), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Answered, result.Outcome);
		Assert.AreEqual(30, result.Attempts[0].IgnoredPackets);
	}

	[TestMethod]
	public async Task A_flood_of_datagrams_that_are_not_the_answer_ends_the_exchange_instead_of_holding_it()
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(request => DnsServerAction.Reply([.. Enumerable.Range(1, 60).Select(i => Echo(request.Query, (request.Query.Id + i) & 0xFFFF)), Addresses(request.Query, "192.0.2.7")]));

		DnsQueryResult result = await new DnsClient().QueryAsync(ExampleA, To(server), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Malformed, result.Outcome);
		Assert.IsNull(result.Response);
		Assert.AreEqual(DnsAttemptOutcome.Malformed, result.Attempts[0].Outcome);
		Assert.AreEqual(33, result.Attempts[0].IgnoredPackets);
		Assert.AreEqual(1, server.Requests.Count, "A flood is not asked again.");
	}

	[TestMethod]
	public async Task An_answer_from_another_port_is_never_seen_because_the_socket_is_connected_to_the_server()
	{
		using Socket forger = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);

		forger.Bind(new IPEndPoint(IPAddress.Loopback, 0));

		await using ScriptedDnsServer server = ScriptedDnsServer.Start(request =>
		{
			// A valid answer, with the right ID and the right question, from a port that the client did not ask.
			_ = forger.SendTo(Echo(request.Query, request.Query.Id, address: "6.6.6.6"), request.Remote);

			return Reply(request, "192.0.2.7");
		});

		DnsQueryResult result = await new DnsClient().QueryAsync(ExampleA, To(server), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Answered, result.Outcome);
		Assert.AreEqual(IPAddress.Parse("192.0.2.7"), AddressOf(result));
		Assert.AreEqual(0, result.Attempts[0].IgnoredPackets, "The system dropped it before the client could see it.");
	}

	// ---- silence, closed ports and time -------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task A_server_that_is_silent_is_asked_twice_with_different_ids_and_the_query_times_out()
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(static _ => DnsServerAction.Silence);
		Stopwatch clock = Stopwatch.StartNew();

		DnsQueryResult result = await new DnsClient().QueryAsync(ExampleA, Quickly(server), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.TimedOut, result.Outcome);
		Assert.HasCount(2, result.Attempts);
		Assert.IsTrue(result.Attempts.All(static attempt => attempt.Outcome is DnsAttemptOutcome.TimedOut));
		Assert.IsGreaterThanOrEqualTo(700, clock.ElapsedMilliseconds, "Two attempts of 400 milliseconds.");
		Assert.IsLessThan(8000, clock.ElapsedMilliseconds);

		IReadOnlyList<DnsServerRequest> seen = server.Requests;

		Assert.HasCount(2, seen);
		Assert.AreNotEqual(seen[0].Query.Id, seen[1].Query.Id);
		Assert.IsTrue(seen.All(static request => request.Transport is DnsTransportKind.Udp && request.Query.Name == "example.com."));
		Assert.AreEqual(0, server.Count(DnsTransportKind.Tcp), "Silence is not a reason to use TCP.");
		Assert.AreNotEqual(seen[0].Remote.Port, seen[1].Remote.Port, "Every attempt has a socket of its own.");
	}

	[TestMethod]
	public async Task A_question_that_the_first_try_did_not_get_an_answer_to_is_answered_on_the_second()
	{
		int seen = 0;

		await using ScriptedDnsServer server = ScriptedDnsServer.Start(request => Interlocked.Increment(ref seen) is 1 ? DnsServerAction.Silence : Reply(request, "192.0.2.7"));

		// The limit of the lost first try has to run out; the second try must not run out in turn on a machine under load, so the limit is longer than a short one and shorter than a patient one.
		DnsQueryResult result = await new DnsClient().QueryAsync(ExampleA, To(server) with { AttemptTimeout = TimeSpan.FromMilliseconds(1500) }, TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Answered, result.Outcome);
		Assert.AreEqual(IPAddress.Parse("192.0.2.7"), AddressOf(result));
		CollectionAssert.AreEqual(new[] { DnsAttemptOutcome.TimedOut, DnsAttemptOutcome.Answered }, result.Attempts.Select(static attempt => attempt.Outcome).ToArray());
	}

	[TestMethod]
	public async Task An_answer_that_comes_after_a_pause_but_within_the_time_limit_is_taken_without_a_second_try()
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(request => DnsServerAction.After(TimeSpan.FromMilliseconds(150), Addresses(request.Query, "192.0.2.7")));

		DnsQueryResult result = await new DnsClient().QueryAsync(ExampleA, To(server) with { AttemptTimeout = TimeSpan.FromSeconds(5) }, TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Answered, result.Outcome);
		Assert.AreEqual(1, server.Requests.Count);
		Assert.IsGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(100), result.Attempts[0].Elapsed);
	}

	[TestMethod]
	public async Task A_closed_udp_port_is_unreachable_at_once_and_not_a_timeout()
	{
		int port;

		using (Socket probe = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
		{
			probe.Bind(new IPEndPoint(IPAddress.Loopback, 0));
			port = ((IPEndPoint)probe.LocalEndPoint!).Port;
		}

		Stopwatch clock = Stopwatch.StartNew();

		DnsQueryResult result = await new DnsClient().QueryAsync(ExampleA, new DnsQueryOptions { Server = new IPEndPoint(IPAddress.Loopback, port), AttemptTimeout = TimeSpan.FromSeconds(5) }, TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Unreachable, result.Outcome);
		Assert.HasCount(1, result.Attempts, "A refusal is not asked again.");
		Assert.AreEqual(DnsAttemptOutcome.Unreachable, result.Attempts[0].Outcome);
		Assert.IsLessThan(4000, clock.ElapsedMilliseconds);
		Assert.IsFalse(string.IsNullOrEmpty(result.Attempts[0].Detail), "The words of the system say why.");
	}

	[TestMethod]
	public async Task A_closed_tcp_port_is_unreachable_at_once()
	{
		TcpListener probe = new(IPAddress.Loopback, 0);

		probe.Start();

		int port = ((IPEndPoint)probe.LocalEndpoint).Port;

		probe.Stop();

		DnsQueryResult result = await new DnsClient().QueryAsync(ExampleA, new DnsQueryOptions { Server = new IPEndPoint(IPAddress.Loopback, port), Mode = DnsTransportMode.TcpOnly }, TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Unreachable, result.Outcome);
		Assert.AreEqual("ConnectionRefused", result.Attempts[0].Detail);
	}

	[TestMethod]
	public async Task The_total_time_ends_a_wait_that_the_time_limit_of_an_attempt_would_have_made_much_longer()
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(static _ => DnsServerAction.Silence);
		Stopwatch clock = Stopwatch.StartNew();

		DnsQueryResult result = await new DnsClient().QueryAsync(ExampleA, To(server) with { AttemptTimeout = TimeSpan.FromSeconds(60), TotalTimeout = TimeSpan.FromMilliseconds(300) }, TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.TimedOut, result.Outcome);
		Assert.IsLessThan(5000, clock.ElapsedMilliseconds);
		Assert.IsGreaterThanOrEqualTo(250, clock.ElapsedMilliseconds);
	}

	[TestMethod]
	public async Task Cancellation_ends_a_wait_that_is_going_on_and_throws()
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(static _ => DnsServerAction.Silence);
		using CancellationTokenSource source = new();
		Stopwatch clock = Stopwatch.StartNew();

		source.CancelAfter(150);

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => new DnsClient().QueryAsync(ExampleA, To(server) with { AttemptTimeout = TimeSpan.FromSeconds(60) }, source.Token));

		Assert.IsLessThan(5000, clock.ElapsedMilliseconds);
	}

	// ---- what a server may answer ---------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	[DataRow(2, DnsResponseCode.ServerFailure)]
	[DataRow(3, DnsResponseCode.NameError)]
	[DataRow(5, DnsResponseCode.Refused)]
	public async Task An_error_of_the_server_is_the_answer_and_is_not_asked_again(int code, DnsResponseCode expected)
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(request => DnsServerAction.Reply(request.Query.ReplyCode(code)));

		DnsQueryResult result = await new DnsClient().QueryAsync(ExampleA, To(server), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Answered, result.Outcome);
		Assert.AreEqual(expected, result.Response!.Code);
		Assert.AreEqual(1, server.Requests.Count);
	}

	[TestMethod]
	public async Task A_name_that_does_not_exist_comes_with_the_start_of_authority_that_the_server_sent()
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(request => DnsServerAction.Reply(
			request.Query.Reply(0x8583, authority: 1)
				.Record(static b => b.Name("example.com"), 6, 1, 900, static b => b.Name("ns.example.com").Name("hostmaster.example.com").U32(7).U32(7200).U32(3600).U32(1209600).U32(900))
				.ToArray()));

		DnsQueryResult result = await new DnsClient().QueryAsync(ExampleA, To(server), TestContext.CancellationToken);

		Assert.AreEqual(DnsResponseCode.NameError, result.Response!.Code);
		Assert.IsTrue(result.Response.IsAuthoritative);
		Assert.IsEmpty(result.Response.Answers);
		Assert.AreEqual("ns.example.com. hostmaster.example.com. 7 7200 3600 1209600 900", result.Response.Authority.Single().Data.ToString());
		Assert.AreEqual(900u, result.Response.Authority.Single().Ttl);
	}

	[TestMethod]
	public async Task A_server_that_does_not_know_edns_is_asked_again_without_it_and_the_second_answer_is_the_result()
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(request => request.Query.EdnsPayloadSize is not null
			? DnsServerAction.Reply(request.Query.ReplyCode(1))
			: Reply(request, "192.0.2.7"));

		DnsQueryResult result = await new DnsClient().QueryAsync(ExampleA, To(server), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Answered, result.Outcome);
		Assert.AreEqual(DnsResponseCode.NoError, result.Response!.Code);
		Assert.AreEqual(IPAddress.Parse("192.0.2.7"), AddressOf(result));
		CollectionAssert.AreEqual(new[] { 1232, -1 }, server.Requests.Select(static request => request.Query.EdnsPayloadSize ?? -1).ToArray());
		CollectionAssert.AreEqual(new[] { true, false }, result.Attempts.Select(static attempt => attempt.Edns).ToArray());
	}

	[TestMethod]
	public async Task The_records_of_a_response_are_read_from_the_bytes_that_a_server_sent_for_every_kind_of_record()
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(request => DnsServerAction.Reply(request.Query.ReplyWith(
			3,
			b =>
			{
				_ = b.Answer(1, 60, static r => r.Bytes(192, 0, 2, 1));
				_ = b.Answer(15, 60, static r => r.U16(10).Label("mail").Pointer(12));
				_ = b.Answer(16, 60, static r => r.U8(2).Bytes("hi"u8.ToArray()));
			})));

		DnsQueryResult result = await new DnsClient().QueryAsync(ExampleA, To(server), TestContext.CancellationToken);

		CollectionAssert.AreEqual(
			new[] { "example.com.\t60\tIN\tA\t192.0.2.1", "example.com.\t60\tIN\tMX\t10 mail.example.com.", "example.com.\t60\tIN\tTXT\t\"hi\"" },
			result.Response!.Answers.Select(static record => record.ToString()).ToArray());
	}

	[TestMethod]
	public async Task A_question_about_an_address_is_sent_as_the_name_of_the_pointer_record()
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(request => DnsServerAction.Reply(request.Query.ReplyWith(1, static b => b.Answer(12, 60, static r => r.Name("host.example.com")), 0x8180)));

		DnsQueryResult result = await new DnsClient().QueryAsync(DnsQuestion.Reverse(IPAddress.Parse("192.0.2.10")), To(server), TestContext.CancellationToken);

		Assert.AreEqual("10.2.0.192.in-addr.arpa.", server.Requests.Single().Query.Name);
		Assert.AreEqual(12, server.Requests.Single().Query.Type);
		Assert.AreEqual("host.example.com.", ((DnsNameData)result.Response!.Answers[0].Data).Name);
	}

	// ---- more than one query ---------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task The_ids_of_queries_are_not_the_same_every_time()
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(request => Reply(request, "192.0.2.7"));
		DnsClient client = new();

		for (int i = 0; i < 30; i++)
			_ = await client.QueryAsync(ExampleA, To(server), TestContext.CancellationToken);

		int distinct = server.Requests.Select(static request => request.Query.Id).Distinct().Count();

		Assert.HasCount(30, server.Requests);
		Assert.IsGreaterThanOrEqualTo(25, distinct, "Thirty draws of sixteen bits are almost never the same.");
	}

	[TestMethod]
	public async Task Queries_that_run_at_the_same_time_each_get_the_answer_to_their_own_question()
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(request =>
		{
			// q7.example.com is answered with 10.0.0.7.
			string label = request.Query.Name.Split('.')[0];

			return Reply(request, $"10.0.0.{label[1..]}");
		});
		DnsClient client = new();

		DnsQueryResult[] results = await Task.WhenAll(Enumerable.Range(1, 40).Select(i => client.QueryAsync(new DnsQuestion(DnsName.Parse($"q{i}.example.com"), DnsRecordType.A), To(server), TestContext.CancellationToken)));

		for (int i = 1; i <= 40; i++)
		{
			Assert.AreEqual(DnsOutcome.Answered, results[i - 1].Outcome, $"q{i}");
			Assert.AreEqual(IPAddress.Parse($"10.0.0.{i}"), AddressOf(results[i - 1]), $"q{i}");
		}
	}
}
