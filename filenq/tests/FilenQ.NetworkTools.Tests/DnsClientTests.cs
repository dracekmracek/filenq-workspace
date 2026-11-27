// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.ObjectModel;
using System.Net;
using FilenQ.NetworkTools.Dns;

namespace FilenQ.NetworkTools.Tests;

/// <summary>A clock that moves by the same step each time that it is read, so that the times that a query reports are known.</summary>
internal sealed class SteppingTime(TimeSpan step) : TimeProvider
{
	private long _ticks;

	public override long TimestampFrequency
		=> TimeSpan.TicksPerSecond;

	public override long GetTimestamp()
		=> Interlocked.Add(ref _ticks, step.Ticks);
}

/// <summary>The logic of the client, with a transport that does what each test says: who is asked, in which order, how often, with which question, and what a result is made of.</summary>
[TestClass]
public sealed class DnsClientTests
{
	private static readonly IPEndPoint Server1 = new(IPAddress.Parse("192.0.2.1"), 53);
	private static readonly IPEndPoint Server2 = new(IPAddress.Parse("192.0.2.2"), 53);
	private static readonly IPEndPoint Server3 = new(IPAddress.Parse("192.0.2.3"), 53);
	private static readonly DnsQuestion ExampleA = new(DnsName.Parse("example.com"), DnsRecordType.A);
	private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(10);

	public TestContext TestContext { get; set; } = null!;

	private static Func<DnsQueryInfo, byte[]> AddressAnswer(string address = "192.0.2.10")
		=> info => info.ReplyWith(1, b => b.Answer(1, 300, bb => bb.Bytes(IPAddress.Parse(address).GetAddressBytes())));

	private static Func<DnsQueryInfo, byte[]> Code(int code)
		=> info => info.ReplyCode(code);

	/// <summary>An answer that says that it did not fit (the TC bit) and holds no record.</summary>
	private static Func<DnsQueryInfo, byte[]> Cut()
		=> info => info.Reply(0x8380).ToArray();

	private static Func<DnsTransportCall, DnsExchange> Answer(Func<DnsQueryInfo, byte[]> make)
		=> ScriptedDnsTransport.Answers(make);

	private static Func<DnsTransportCall, DnsExchange> Fail(DnsAttemptOutcome outcome, string? detail = null)
		=> ScriptedDnsTransport.Fails(outcome, detail);

	private static DnsClient Client(ScriptedDnsTransport transport, IReadOnlyList<IPAddress>? system = null, TimeProvider? time = null)
	{
		int next = 0x1000;

		return new DnsClient(transport, () => system ?? [], time ?? new SteppingTime(Step), () => (ushort)Interlocked.Increment(ref next));
	}

	private static DnsQueryOptions To(IPEndPoint server)
		=> new() { Server = server };

	private static (DnsTransportKind, bool, DnsAttemptOutcome)[] Trail(DnsQueryResult result)
		=> [.. result.Attempts.Select(static attempt => (attempt.Transport, attempt.Edns, attempt.Outcome))];

	// ---- one server, one answer ------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task A_server_that_answers_gives_the_answer_over_udp_with_every_part_of_it()
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Answer(AddressAnswer()));

		DnsQueryResult result = await Client(transport).QueryAsync(ExampleA, To(Server1), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Answered, result.Outcome);
		Assert.AreEqual(Server1, result.Server);
		Assert.AreEqual(DnsTransportKind.Udp, result.Transport);
		Assert.AreEqual(ExampleA, result.Question);
		Assert.IsNotNull(result.Response);
		Assert.AreEqual(IPAddress.Parse("192.0.2.10"), ((DnsAddressData)result.Response.Answers[0].Data).Address);
		Assert.HasCount(1, result.Attempts);
		Assert.AreEqual(new DnsAttempt(Server1, DnsTransportKind.Udp, true, DnsAttemptOutcome.Answered, Step, 0, null), result.Attempts[0]);
		Assert.AreEqual(3 * Step, result.Elapsed, "The clock moves once when the query starts, twice around the exchange and once at the end.");
		Assert.HasCount(1, transport.Calls);
	}

	[TestMethod]
	public async Task The_question_is_sent_with_the_defaults_of_the_options_and_the_time_limit_of_an_attempt()
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Answer(AddressAnswer()));

		_ = await Client(transport).QueryAsync(ExampleA, To(Server1), TestContext.CancellationToken);

		DnsTransportCall call = transport.Calls[0];

		Assert.AreEqual(DnsTransportKind.Udp, call.Kind);
		Assert.AreEqual(Server1, call.Server);
		Assert.AreEqual(TimeSpan.FromSeconds(3), call.Timeout);
		Assert.IsNotNull(call.Accept);

		DnsQueryInfo info = call.Info;

		Assert.AreEqual("example.com.", info.Name);
		Assert.AreEqual(1, info.Type);
		Assert.AreEqual(1, info.Class);
		Assert.IsTrue(info.RecursionDesired);
		Assert.IsFalse(info.CheckingDisabled);
		Assert.AreEqual(1232, info.EdnsPayloadSize);
		Assert.IsFalse(info.DnssecOk);
		Assert.AreEqual(0x1001, info.Id);
	}

	[TestMethod]
	public async Task The_options_decide_what_the_question_says_and_how_long_each_part_may_take()
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Answer(Cut()), Answer(AddressAnswer()));
		DnsQueryOptions options = new()
		{
			Server = Server1,
			RecursionDesired = false,
			CheckingDisabled = true,
			DnssecOk = true,
			UdpPayloadSize = 1400,
			AttemptTimeout = TimeSpan.FromSeconds(7),
			TcpTimeout = TimeSpan.FromSeconds(9),
		};

		_ = await Client(transport).QueryAsync(ExampleA, options, TestContext.CancellationToken);

		DnsQueryInfo udp = transport.Calls[0].Info;
		DnsQueryInfo tcp = transport.Calls[1].Info;

		Assert.AreEqual(TimeSpan.FromSeconds(7), transport.Calls[0].Timeout);
		Assert.AreEqual(TimeSpan.FromSeconds(9), transport.Calls[1].Timeout);

		foreach (DnsQueryInfo info in new[] { udp, tcp })
		{
			Assert.IsFalse(info.RecursionDesired);
			Assert.IsTrue(info.CheckingDisabled);
			Assert.IsTrue(info.DnssecOk);
			Assert.AreEqual(1400, info.EdnsPayloadSize);
		}
	}

	[TestMethod]
	public async Task A_query_without_edns_has_no_additional_section()
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Answer(AddressAnswer()));

		DnsQueryResult result = await Client(transport).QueryAsync(ExampleA, new DnsQueryOptions { Server = Server1, UseEdns = false }, TestContext.CancellationToken);

		Assert.AreEqual(0, transport.Calls[0].Info.AdditionalCount);
		Assert.IsNull(transport.Calls[0].Info.EdnsPayloadSize);
		Assert.IsFalse(result.Attempts[0].Edns);
	}

	[TestMethod]
	public async Task A_name_that_does_not_exist_is_an_answer_like_any_other()
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Answer(Code(3)));

		DnsQueryResult result = await Client(transport).QueryAsync(ExampleA, To(Server1), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Answered, result.Outcome);
		Assert.AreEqual(DnsResponseCode.NameError, result.Response!.Code);
		Assert.IsEmpty(result.Response.Answers);
	}

	// ---- who is asked -----------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task Without_a_server_the_servers_of_the_system_are_asked_on_port_53_and_the_first_that_answers_ends_the_query()
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Answer(AddressAnswer()));
		IPAddress[] system = [Server1.Address, Server2.Address, Server3.Address];

		DnsQueryResult result = await Client(transport, system).QueryAsync(ExampleA, cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Answered, result.Outcome);
		Assert.AreEqual(Server1, result.Server);
		Assert.HasCount(1, transport.Calls);
		Assert.AreEqual(53, transport.Calls[0].Server.Port);
	}

	[TestMethod]
	public async Task A_server_that_answers_with_an_error_is_the_answer_and_the_next_server_is_not_asked()
	{
		foreach (int code in new[] { 1, 2, 3, 4, 5 })
		{
			ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Answer(Code(code)), Answer(AddressAnswer()));
			IPAddress[] system = [Server1.Address, Server2.Address];

			DnsQueryResult result = await Client(transport, system).QueryAsync(ExampleA, new DnsQueryOptions { UseEdns = false }, TestContext.CancellationToken);

			Assert.AreEqual(DnsOutcome.Answered, result.Outcome, $"code {code}");
			Assert.AreEqual((DnsResponseCode)code, result.Response!.Code);
			Assert.AreEqual(Server1, result.Server);
			Assert.HasCount(1, transport.Calls, $"code {code}");
		}
	}

	[TestMethod]
	public async Task A_server_that_is_silent_is_asked_again_and_then_the_next_server_is_asked()
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Fail(DnsAttemptOutcome.TimedOut), Fail(DnsAttemptOutcome.TimedOut), Answer(AddressAnswer()));
		IPAddress[] system = [Server1.Address, Server2.Address];

		DnsQueryResult result = await Client(transport, system).QueryAsync(ExampleA, cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Answered, result.Outcome);
		Assert.AreEqual(Server2, result.Server);
		CollectionAssert.AreEqual(new[] { Server1, Server1, Server2 }, transport.Calls.Select(static call => call.Server).ToArray());
		CollectionAssert.AreEqual(
			new[] { DnsAttemptOutcome.TimedOut, DnsAttemptOutcome.TimedOut, DnsAttemptOutcome.Answered },
			result.Attempts.Select(static attempt => attempt.Outcome).ToArray());
	}

	[TestMethod]
	[DataRow(DnsAttemptOutcome.Unreachable)]
	[DataRow(DnsAttemptOutcome.Malformed)]
	[DataRow(DnsAttemptOutcome.Failed)]
	public async Task A_server_that_cannot_be_reached_or_cannot_be_understood_is_not_asked_again_but_the_next_server_is(DnsAttemptOutcome failure)
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Fail(failure), Answer(AddressAnswer()));
		IPAddress[] system = [Server1.Address, Server2.Address];

		DnsQueryResult result = await Client(transport, system).QueryAsync(ExampleA, cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Answered, result.Outcome);
		Assert.AreEqual(Server2, result.Server);
		CollectionAssert.AreEqual(new[] { Server1, Server2 }, transport.Calls.Select(static call => call.Server).ToArray());
	}

	[TestMethod]
	[DataRow(DnsAttemptOutcome.TimedOut, DnsOutcome.TimedOut)]
	[DataRow(DnsAttemptOutcome.Unreachable, DnsOutcome.Unreachable)]
	[DataRow(DnsAttemptOutcome.Malformed, DnsOutcome.Malformed)]
	[DataRow(DnsAttemptOutcome.Failed, DnsOutcome.Failed)]
	public async Task When_no_server_answers_the_outcome_is_that_of_the_last_server(DnsAttemptOutcome failure, DnsOutcome expected)
	{
		// The first server is silent whatever the last one does, so that the outcome cannot be taken from the first.
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Fail(DnsAttemptOutcome.Unreachable), Fail(failure), Fail(failure), Fail(failure));
		IPAddress[] system = [Server1.Address, Server2.Address];

		DnsQueryResult result = await Client(transport, system).QueryAsync(ExampleA, new DnsQueryOptions { Attempts = 3 }, TestContext.CancellationToken);

		Assert.AreEqual(expected, result.Outcome);
		Assert.IsNull(result.Response);
		Assert.IsNull(result.Server);
		Assert.IsNull(result.Transport);
	}

	[TestMethod]
	public async Task A_system_that_has_no_servers_gives_the_outcome_no_servers_without_any_exchange()
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of();

		DnsQueryResult result = await Client(transport, []).QueryAsync(ExampleA, cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.NoServers, result.Outcome);
		Assert.IsEmpty(result.Attempts);
		Assert.IsEmpty(transport.Calls);
		Assert.IsNull(result.Response);
	}

	[TestMethod]
	public async Task The_servers_of_the_system_are_limited_and_cleaned_before_they_are_asked()
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Fail(DnsAttemptOutcome.Unreachable), Fail(DnsAttemptOutcome.Unreachable), Fail(DnsAttemptOutcome.Unreachable));
		IPAddress[] system = [IPAddress.Any, Server1.Address, Server1.Address, IPAddress.Parse("224.0.0.251"), Server2.Address, Server3.Address, IPAddress.Parse("192.0.2.4")];

		DnsQueryResult result = await Client(transport, system).QueryAsync(ExampleA, new DnsQueryOptions { MaxServers = 2 }, TestContext.CancellationToken);

		CollectionAssert.AreEqual(new[] { Server1, Server2 }, transport.Calls.Select(static call => call.Server).ToArray());
		Assert.AreEqual(DnsOutcome.Unreachable, result.Outcome);
	}

	[TestMethod]
	public async Task An_explicit_server_is_asked_even_when_the_system_has_others()
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Answer(AddressAnswer()));

		_ = await Client(transport, [Server2.Address, Server3.Address]).QueryAsync(ExampleA, To(Server1), TestContext.CancellationToken);

		Assert.AreEqual(Server1, transport.Calls[0].Server);
	}

	[TestMethod]
	public async Task The_port_of_an_explicit_server_is_kept()
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Answer(AddressAnswer()));
		IPEndPoint server = new(IPAddress.Parse("192.0.2.9"), 5353);

		DnsQueryResult result = await Client(transport).QueryAsync(ExampleA, To(server), TestContext.CancellationToken);

		Assert.AreEqual(server, transport.Calls[0].Server);
		Assert.AreEqual(server, result.Server);
	}

	// ---- how often -------------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	[DataRow(1)]
	[DataRow(2)]
	[DataRow(3)]
	[DataRow(5)]
	public async Task A_silent_server_is_asked_as_many_times_over_udp_as_the_options_say_and_never_over_tcp(int attempts)
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of([.. Enumerable.Repeat(Fail(DnsAttemptOutcome.TimedOut), attempts)]);

		DnsQueryResult result = await Client(transport).QueryAsync(ExampleA, new DnsQueryOptions { Server = Server1, Attempts = attempts }, TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.TimedOut, result.Outcome);
		Assert.HasCount(attempts, transport.Calls);
		Assert.IsTrue(transport.Calls.All(static call => call.Kind is DnsTransportKind.Udp));
		Assert.HasCount(attempts, result.Attempts);
	}

	[TestMethod]
	public async Task Every_exchange_has_an_id_of_its_own_and_the_same_question()
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Fail(DnsAttemptOutcome.TimedOut), Fail(DnsAttemptOutcome.TimedOut), Answer(Cut()), Answer(AddressAnswer()));

		_ = await Client(transport).QueryAsync(ExampleA, new DnsQueryOptions { Server = Server1, Attempts = 3 }, TestContext.CancellationToken);

		DnsQueryInfo[] infos = [.. transport.Calls.Select(static call => call.Info)];

		Assert.HasCount(4, infos);
		CollectionAssert.AreEqual(new[] { 0x1001, 0x1002, 0x1003, 0x1004 }, infos.Select(static info => info.Id).ToArray());
		Assert.IsTrue(infos.All(static info => info.Name == "example.com." && info.Type == 1));
	}

	[TestMethod]
	public async Task A_silent_attempt_followed_by_an_answer_is_a_query_that_succeeded()
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Fail(DnsAttemptOutcome.TimedOut), Answer(AddressAnswer()));

		DnsQueryResult result = await Client(transport).QueryAsync(ExampleA, To(Server1), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Answered, result.Outcome);
		CollectionAssert.AreEqual(
			new[] { (DnsTransportKind.Udp, true, DnsAttemptOutcome.TimedOut), (DnsTransportKind.Udp, true, DnsAttemptOutcome.Answered) },
			Trail(result));
	}

	[TestMethod]
	[DataRow(DnsAttemptOutcome.Unreachable)]
	[DataRow(DnsAttemptOutcome.Malformed)]
	[DataRow(DnsAttemptOutcome.Failed)]
	public async Task A_server_that_refuses_or_garbles_is_not_asked_a_second_time(DnsAttemptOutcome failure)
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Fail(failure));

		DnsQueryResult result = await Client(transport).QueryAsync(ExampleA, To(Server1), TestContext.CancellationToken);

		Assert.HasCount(1, transport.Calls);
		Assert.HasCount(1, result.Attempts);
		Assert.AreEqual(failure, result.Attempts[0].Outcome);
	}

	// ---- an answer that did not fit ------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task An_answer_that_did_not_fit_is_asked_for_again_over_tcp_with_a_new_id()
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Answer(Cut()), Answer(AddressAnswer("192.0.2.77")));

		DnsQueryResult result = await Client(transport).QueryAsync(ExampleA, To(Server1), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Answered, result.Outcome);
		Assert.AreEqual(DnsTransportKind.Tcp, result.Transport);
		Assert.AreEqual(IPAddress.Parse("192.0.2.77"), ((DnsAddressData)result.Response!.Answers[0].Data).Address);
		CollectionAssert.AreEqual(new[] { DnsTransportKind.Udp, DnsTransportKind.Tcp }, transport.Calls.Select(static call => call.Kind).ToArray());
		Assert.AreNotEqual(transport.Calls[0].Info.Id, transport.Calls[1].Info.Id);
		Assert.AreEqual(transport.Calls[0].Info.Name, transport.Calls[1].Info.Name);
		Assert.IsNull(transport.Calls[1].Accept, "A stream has no stranger's datagrams to filter.");
		CollectionAssert.AreEqual(
			new[] { (DnsTransportKind.Udp, true, DnsAttemptOutcome.Answered), (DnsTransportKind.Tcp, true, DnsAttemptOutcome.Answered) },
			Trail(result));
	}

	[TestMethod]
	[DataRow(DnsAttemptOutcome.TimedOut)]
	[DataRow(DnsAttemptOutcome.Unreachable)]
	[DataRow(DnsAttemptOutcome.Malformed)]
	[DataRow(DnsAttemptOutcome.Failed)]
	public async Task When_tcp_fails_the_answer_that_was_cut_short_is_the_result_and_says_so(DnsAttemptOutcome failure)
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Answer(Cut()), Fail(failure));

		DnsQueryResult result = await Client(transport).QueryAsync(ExampleA, To(Server1), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Truncated, result.Outcome);
		Assert.AreEqual(DnsTransportKind.Udp, result.Transport);
		Assert.IsTrue(result.Response!.IsTruncated);
		Assert.AreEqual(Server1, result.Server);
		Assert.HasCount(2, result.Attempts);
		Assert.AreEqual(failure, result.Attempts[1].Outcome);
	}

	[TestMethod]
	public async Task In_the_udp_only_mode_an_answer_that_was_cut_short_is_the_result_and_tcp_is_not_tried()
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Answer(Cut()));

		DnsQueryResult result = await Client(transport).QueryAsync(ExampleA, new DnsQueryOptions { Server = Server1, Mode = DnsTransportMode.UdpOnly }, TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Truncated, result.Outcome);
		Assert.AreEqual(DnsTransportKind.Udp, result.Transport);
		Assert.HasCount(1, transport.Calls);
	}

	[TestMethod]
	public async Task In_the_udp_only_mode_a_silent_server_is_asked_again_and_tcp_is_never_used()
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Fail(DnsAttemptOutcome.TimedOut), Fail(DnsAttemptOutcome.TimedOut));

		DnsQueryResult result = await Client(transport).QueryAsync(ExampleA, new DnsQueryOptions { Server = Server1, Mode = DnsTransportMode.UdpOnly }, TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.TimedOut, result.Outcome);
		Assert.IsTrue(transport.Calls.All(static call => call.Kind is DnsTransportKind.Udp));
		Assert.HasCount(2, transport.Calls);
	}

	[TestMethod]
	public async Task In_the_tcp_only_mode_the_question_goes_over_tcp_once_and_never_over_udp()
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Answer(AddressAnswer()));

		DnsQueryResult result = await Client(transport).QueryAsync(ExampleA, new DnsQueryOptions { Server = Server1, Mode = DnsTransportMode.TcpOnly, TcpTimeout = TimeSpan.FromSeconds(8) }, TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Answered, result.Outcome);
		Assert.AreEqual(DnsTransportKind.Tcp, result.Transport);
		Assert.HasCount(1, transport.Calls);
		Assert.AreEqual(DnsTransportKind.Tcp, transport.Calls[0].Kind);
		Assert.AreEqual(TimeSpan.FromSeconds(8), transport.Calls[0].Timeout);
	}

	[TestMethod]
	[DataRow(DnsAttemptOutcome.TimedOut, DnsOutcome.TimedOut)]
	[DataRow(DnsAttemptOutcome.Unreachable, DnsOutcome.Unreachable)]
	[DataRow(DnsAttemptOutcome.Malformed, DnsOutcome.Malformed)]
	[DataRow(DnsAttemptOutcome.Failed, DnsOutcome.Failed)]
	public async Task In_the_tcp_only_mode_a_failure_is_not_retried(DnsAttemptOutcome failure, DnsOutcome expected)
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Fail(failure));

		DnsQueryResult result = await Client(transport).QueryAsync(ExampleA, new DnsQueryOptions { Server = Server1, Mode = DnsTransportMode.TcpOnly, Attempts = 5 }, TestContext.CancellationToken);

		Assert.AreEqual(expected, result.Outcome);
		Assert.HasCount(1, transport.Calls);
	}

	[TestMethod]
	public async Task An_answer_over_tcp_that_says_it_is_cut_short_is_reported_as_such()
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Answer(Cut()), Answer(Cut()));

		DnsQueryResult result = await Client(transport).QueryAsync(ExampleA, To(Server1), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Truncated, result.Outcome);
		Assert.AreEqual(DnsTransportKind.Tcp, result.Transport);
	}

	// ---- servers that do not know edns -----------------------------------------------------------------------------------------------------------------

	[TestMethod]
	[DataRow(1)]
	[DataRow(4)]
	public async Task A_server_that_cannot_read_the_edns_record_is_asked_again_without_it(int code)
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Answer(Code(code)), Answer(AddressAnswer()));

		DnsQueryResult result = await Client(transport).QueryAsync(ExampleA, To(Server1), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Answered, result.Outcome);
		Assert.AreEqual(DnsResponseCode.NoError, result.Response!.Code);
		Assert.AreEqual(1, transport.Calls[0].Info.AdditionalCount);
		Assert.AreEqual(0, transport.Calls[1].Info.AdditionalCount);
		CollectionAssert.AreEqual(
			new[] { (DnsTransportKind.Udp, true, DnsAttemptOutcome.Answered), (DnsTransportKind.Udp, false, DnsAttemptOutcome.Answered) },
			Trail(result));
	}

	[TestMethod]
	public async Task The_fallback_happens_once_and_the_second_error_is_the_answer()
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Answer(Code(1)), Answer(Code(1)));

		DnsQueryResult result = await Client(transport).QueryAsync(ExampleA, To(Server1), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Answered, result.Outcome);
		Assert.AreEqual(DnsResponseCode.FormatError, result.Response!.Code);
		Assert.HasCount(2, transport.Calls);
	}

	[TestMethod]
	public async Task A_format_error_from_a_server_that_does_speak_edns_is_the_answer()
	{
		// The answer carries the EDNS record, so the server knows it; the question was bad for another reason.
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Answer(info => info.Reply(0x8181, additional: 1).Opt(1232).ToArray()));

		DnsQueryResult result = await Client(transport).QueryAsync(ExampleA, To(Server1), TestContext.CancellationToken);

		Assert.AreEqual(DnsResponseCode.FormatError, result.Response!.Code);
		Assert.HasCount(1, transport.Calls);
	}

	[TestMethod]
	public async Task A_format_error_is_the_answer_when_edns_was_not_sent()
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Answer(Code(1)));

		DnsQueryResult result = await Client(transport).QueryAsync(ExampleA, new DnsQueryOptions { Server = Server1, UseEdns = false }, TestContext.CancellationToken);

		Assert.AreEqual(DnsResponseCode.FormatError, result.Response!.Code);
		Assert.HasCount(1, transport.Calls);
	}

	[TestMethod]
	[DataRow(2)]
	[DataRow(3)]
	[DataRow(5)]
	public async Task The_other_errors_are_the_answer_and_do_not_lead_to_a_fallback(int code)
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Answer(Code(code)));

		DnsQueryResult result = await Client(transport).QueryAsync(ExampleA, To(Server1), TestContext.CancellationToken);

		Assert.AreEqual((DnsResponseCode)code, result.Response!.Code);
		Assert.HasCount(1, transport.Calls);
	}

	[TestMethod]
	public async Task The_fallback_does_not_use_up_an_attempt_that_is_kept_for_silence()
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Answer(Code(1)), Answer(AddressAnswer()));

		DnsQueryResult result = await Client(transport).QueryAsync(ExampleA, new DnsQueryOptions { Server = Server1, Attempts = 1 }, TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Answered, result.Outcome);
		Assert.HasCount(2, transport.Calls);
	}

	[TestMethod]
	public async Task The_fallback_is_also_made_over_tcp_and_stays_in_force_for_the_rest_of_the_query()
	{
		// UDP answers cut short with the EDNS record; TCP answers that it cannot read the record; the second question over TCP has none.
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Answer(Cut()), Answer(Code(4)), Answer(AddressAnswer()));

		DnsQueryResult result = await Client(transport).QueryAsync(ExampleA, To(Server1), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Answered, result.Outcome);
		Assert.AreEqual(DnsTransportKind.Tcp, result.Transport);
		CollectionAssert.AreEqual(
			new[] { (DnsTransportKind.Udp, true, DnsAttemptOutcome.Answered), (DnsTransportKind.Tcp, true, DnsAttemptOutcome.Answered), (DnsTransportKind.Tcp, false, DnsAttemptOutcome.Answered) },
			Trail(result));
	}

	// ---- what is not an answer -------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task A_message_that_the_transport_hands_over_but_that_does_not_answer_the_question_is_malformed()
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Answer(info => new WireBuilder().Header(info.Id + 1, 0x8180, 1, 0, 0, 0).Bytes(info.Bytes[12..info.QuestionEnd]).ToArray()));

		DnsQueryResult result = await Client(transport).QueryAsync(ExampleA, To(Server1), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Malformed, result.Outcome);
		Assert.AreEqual(DnsAttemptOutcome.Malformed, result.Attempts[0].Outcome);
		Assert.AreEqual("The message is not an answer to the question.", result.Attempts[0].Detail);
		Assert.IsNull(result.Response);
	}

	[TestMethod]
	public async Task A_message_that_answers_the_question_but_cannot_be_read_is_malformed_with_the_reason()
	{
		// It echoes the question and claims three answers that it does not hold.
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Answer(info => info.Reply(0x8180, answers: 3).ToArray()));

		DnsQueryResult result = await Client(transport).QueryAsync(ExampleA, To(Server1), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Malformed, result.Outcome);
		Assert.AreEqual("The counts in the header are larger than the message can hold.", result.Attempts[0].Detail);
		Assert.IsNull(result.Response);
		Assert.HasCount(1, transport.Calls, "A server that garbles is not asked again.");
	}

	[TestMethod]
	public async Task A_message_with_bytes_after_its_last_record_is_malformed_and_nothing_of_it_is_returned()
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Answer(info => [.. AddressAnswer()(info), 0]));

		DnsQueryResult result = await Client(transport).QueryAsync(ExampleA, To(Server1), TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Malformed, result.Outcome);
		Assert.IsNull(result.Response);
	}

	[TestMethod]
	public async Task The_filter_that_the_client_gives_for_datagrams_takes_the_answer_and_nothing_else()
	{
		bool checkedFilter = false;
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(call =>
		{
			DnsQueryInfo info = call.Info;
			byte[] good = AddressAnswer()(info);

			Assert.IsTrue(call.Accept!(good));
			Assert.IsFalse(call.Accept(new WireBuilder().Header(info.Id + 1, 0x8180, 1, 0, 0, 0).Bytes(info.Bytes[12..info.QuestionEnd]).ToArray()), "Another ID.");
			Assert.IsFalse(call.Accept(new WireBuilder().Header(info.Id, 0x8180, 1, 0, 0, 0).Question("example.org", 1).ToArray()), "Another question.");
			Assert.IsFalse(call.Accept(info.Bytes), "The question itself is not an answer.");
			Assert.IsFalse(call.Accept([]));
			checkedFilter = true;

			return DnsExchange.Answered(good, 0);
		});

		_ = await Client(transport).QueryAsync(ExampleA, To(Server1), TestContext.CancellationToken);

		Assert.IsTrue(checkedFilter);
	}

	[TestMethod]
	public async Task The_details_and_the_ignored_datagrams_of_an_exchange_are_kept_in_its_attempt()
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(call => DnsExchange.Answered(AddressAnswer()(call.Info), 7));

		DnsQueryResult result = await Client(transport).QueryAsync(ExampleA, To(Server1), TestContext.CancellationToken);

		Assert.AreEqual(7, result.Attempts[0].IgnoredPackets);

		transport = ScriptedDnsTransport.Of(Fail(DnsAttemptOutcome.Failed, "ConnectionReset"));
		result = await Client(transport).QueryAsync(ExampleA, To(Server1), TestContext.CancellationToken);

		Assert.AreEqual("ConnectionReset", result.Attempts[0].Detail);
		Assert.AreEqual(DnsAttemptOutcome.Failed, result.Attempts[0].Outcome);
	}

	// ---- time and cancellation ------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task The_times_of_the_attempts_and_of_the_query_come_from_the_clock()
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Fail(DnsAttemptOutcome.TimedOut), Answer(AddressAnswer()));

		DnsQueryResult result = await Client(transport, time: new SteppingTime(TimeSpan.FromMilliseconds(25))).QueryAsync(ExampleA, To(Server1), TestContext.CancellationToken);

		Assert.IsTrue(result.Attempts.All(static attempt => attempt.Elapsed == TimeSpan.FromMilliseconds(25)));
		Assert.AreEqual(TimeSpan.FromMilliseconds(25 * 5), result.Elapsed);
	}

	[TestMethod]
	public async Task When_the_total_time_runs_out_the_result_is_a_timeout_with_the_exchange_that_was_cut_off()
	{
		ScriptedDnsTransport transport = new([async (call, token) =>
		{
			await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);

			return DnsExchange.Failed(DnsAttemptOutcome.Failed, 0, null);
		}]);

		DnsQueryResult result = await Client(transport, time: TimeProvider.System).QueryAsync(ExampleA, new DnsQueryOptions { Server = Server1, TotalTimeout = TimeSpan.FromMilliseconds(150) }, TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.TimedOut, result.Outcome);
		Assert.HasCount(1, result.Attempts);
		Assert.AreEqual(DnsAttemptOutcome.TimedOut, result.Attempts[0].Outcome);
		Assert.AreEqual("The query ended before this exchange did.", result.Attempts[0].Detail);
		Assert.AreEqual(0, result.Attempts[0].IgnoredPackets);
		Assert.IsGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(100), result.Elapsed);
		Assert.IsLessThan(TimeSpan.FromSeconds(5), result.Elapsed);
	}

	[TestMethod]
	public async Task The_total_time_ends_the_query_between_servers_too()
	{
		// The exchange with the first server is still waiting when the total time runs out; the second server is never asked.
		int calls = 0;
		ScriptedDnsTransport transport = new(
		[
			async (call, token) =>
			{
				_ = Interlocked.Increment(ref calls);
				await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);

				return DnsExchange.Failed(DnsAttemptOutcome.Failed, 0, null);
			},
		]);

		DnsQueryResult result = await Client(transport, [Server1.Address, Server2.Address], TimeProvider.System).QueryAsync(ExampleA, new DnsQueryOptions { TotalTimeout = TimeSpan.FromMilliseconds(100) }, TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.TimedOut, result.Outcome);
		Assert.AreEqual(1, calls);
		Assert.HasCount(1, transport.Calls);
	}

	[TestMethod]
	public async Task A_token_that_is_already_canceled_throws_before_anything_is_sent()
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Answer(AddressAnswer()));
		using CancellationTokenSource canceled = new();

		await canceled.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => Client(transport).QueryAsync(ExampleA, To(Server1), canceled.Token));

		Assert.IsEmpty(transport.Calls);
	}

	[TestMethod]
	public async Task Canceling_during_an_exchange_throws_and_does_not_return_a_result()
	{
		using CancellationTokenSource source = new();
		CancellationToken seen = default;
		ScriptedDnsTransport transport = new([async (call, token) =>
		{
			seen = token;
			await source.CancelAsync().ConfigureAwait(false);
			await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);

			return DnsExchange.Failed(DnsAttemptOutcome.Failed, 0, null);
		}]);

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => Client(transport, time: TimeProvider.System).QueryAsync(ExampleA, To(Server1), source.Token));

		Assert.IsTrue(seen.IsCancellationRequested, "The transport got a token that the cancellation reaches.");
	}

	[TestMethod]
	public async Task The_transport_is_given_a_token_that_the_total_time_can_cancel()
	{
		// The total time is enforced by that token and not only by the time limit of an attempt.
		CancellationToken seen = default;
		ScriptedDnsTransport transport = new([(call, token) =>
		{
			seen = token;

			return Task.FromResult(DnsExchange.Answered(AddressAnswer()(call.Info), 0));
		}]);

		_ = await Client(transport).QueryAsync(ExampleA, To(Server1), TestContext.CancellationToken);

		Assert.IsTrue(seen.CanBeCanceled);
	}

	// ---- the options and the question have to be valid -------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task Options_that_are_not_valid_throw_before_anything_is_sent()
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Answer(AddressAnswer()));
		DnsClient client = Client(transport);

		_ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.QueryAsync(ExampleA, new DnsQueryOptions { Attempts = 0 }, TestContext.CancellationToken));
		_ = await Assert.ThrowsAsync<ArgumentException>(() => client.QueryAsync(ExampleA, new DnsQueryOptions { Server = new IPEndPoint(IPAddress.Any, 53) }, TestContext.CancellationToken));
		_ = await Assert.ThrowsAsync<ArgumentException>(() => client.QueryAsync(ExampleA, new DnsQueryOptions { DnssecOk = true, UseEdns = false }, TestContext.CancellationToken));

		Assert.IsEmpty(transport.Calls);
	}

	[TestMethod]
	public async Task A_question_is_required()
		=> _ = await Assert.ThrowsAsync<ArgumentNullException>(() => Client(ScriptedDnsTransport.Of()).QueryAsync(null!, cancellationToken: TestContext.CancellationToken));

	[TestMethod]
	public async Task Options_can_be_used_for_more_than_one_query_and_are_not_changed()
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Answer(AddressAnswer()), Answer(AddressAnswer()));
		DnsQueryOptions options = new() { Server = Server1, Attempts = 4 };
		DnsClient client = Client(transport);

		DnsQueryResult first = await client.QueryAsync(ExampleA, options, TestContext.CancellationToken);
		DnsQueryResult second = await client.QueryAsync(ExampleA, options, TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Answered, first.Outcome);
		Assert.AreEqual(DnsOutcome.Answered, second.Outcome);
		Assert.AreEqual(new DnsQueryOptions { Server = Server1, Attempts = 4 }, options);
	}

	[TestMethod]
	public async Task The_attempts_of_a_result_cannot_be_changed_by_a_caller()
	{
		ScriptedDnsTransport transport = ScriptedDnsTransport.Of(Answer(AddressAnswer()));

		DnsQueryResult result = await Client(transport).QueryAsync(ExampleA, To(Server1), TestContext.CancellationToken);

		Assert.IsInstanceOfType<ReadOnlyCollection<DnsAttempt>>(result.Attempts);
		Assert.IsTrue(((IList<DnsAttempt>)result.Attempts).IsReadOnly);
	}
}
