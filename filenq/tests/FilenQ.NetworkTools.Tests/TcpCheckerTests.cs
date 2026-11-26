// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FilenQ.NetworkTools.Tests;

[TestClass]
public sealed class TcpCheckerTests
{
	private static readonly IPAddress First = IPAddress.Parse("192.0.2.1");
	private static readonly IPAddress Second = IPAddress.Parse("192.0.2.2");
	private static readonly IPAddress Third = IPAddress.Parse("2001:db8::3");

	public TestContext TestContext { get; set; } = null!;

	private static TcpChecker Checker(ScriptedResolver resolver, ScriptedConnector connector)
		=> new(resolver, connector, TimeProvider.System);

	private static TcpCheckOptions Quick()
		=> new() { ConnectTimeout = TimeSpan.FromSeconds(10), TotalTimeout = TimeSpan.FromSeconds(30), BannerTimeout = TimeSpan.FromSeconds(5) };

	private async Task<TcpCheckResult> ListenAsync(ScriptedStream stream, TcpCheckOptions? options = null)
		=> await Checker(ScriptedResolver.Answering(First), new ScriptedConnector((_, _) => ValueTask.FromResult<Stream>(stream))).CheckAsync(
			new NetworkTarget("x.example", 25),
			options ?? new TcpCheckOptions { ReadBanner = true },
			TestContext.CancellationToken);

	// ---- real sockets -------------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task A_port_that_is_listening_is_reachable_and_nothing_is_sent_to_it()
	{
		await using LoopbackServer server = new();

		TcpCheckResult result = await new TcpChecker().CheckAsync(new NetworkTarget("127.0.0.1", server.Port), cancellationToken: TestContext.CancellationToken);

		Assert.IsTrue(result.Reachable);
		Assert.AreEqual(NameResolution.NotNeeded, result.Resolution);
		Assert.AreEqual(TimeSpan.Zero, result.ResolveElapsed);
		Assert.AreEqual(1, result.Attempts.Count);
		Assert.AreEqual(IPAddress.Loopback, result.Attempts[0].Address);
		Assert.AreEqual(TcpAttemptOutcome.Connected, result.Attempts[0].Outcome);
		Assert.IsNull(result.Attempts[0].Detail);
		Assert.IsGreaterThanOrEqualTo(TimeSpan.Zero, result.Attempts[0].Elapsed);
		Assert.AreEqual(TcpBannerOutcome.NotRequested, result.Banner.Outcome);

		Assert.IsTrue(await server.WaitForClosedAsync(1, TimeSpan.FromSeconds(10), TestContext.CancellationToken), "The connection was not closed again.");
		Assert.AreEqual(1, server.Accepted);
		Assert.AreEqual(0L, server.Received, "The check sent something to the server.");
	}

	[TestMethod]
	public async Task A_port_that_nothing_listens_on_is_refused()
	{
		int port = LoopbackServer.ClosedPort();

		TcpCheckResult result = await new TcpChecker().CheckAsync(new NetworkTarget("127.0.0.1", port), cancellationToken: TestContext.CancellationToken);

		Assert.IsFalse(result.Reachable);
		Assert.AreEqual(1, result.Attempts.Count);
		Assert.AreEqual(TcpAttemptOutcome.Refused, result.Attempts[0].Outcome);
		Assert.IsNull(result.Attempts[0].Detail);
	}

	[TestMethod]
	public async Task An_ipv6_address_is_checked_the_same_way()
	{
		if (!Socket.OSSupportsIPv6)
			Assert.Inconclusive("This computer has no IPv6.");

		LoopbackServer server;

		try
		{
			server = new LoopbackServer(IPAddress.IPv6Loopback);
		}
		catch (SocketException ex)
		{
			Assert.Inconclusive($"IPv6 loopback cannot be used here: {ex.SocketErrorCode}.");

			return;
		}

		await using (server)
		{
			TcpCheckResult result = await new TcpChecker().CheckAsync(new NetworkTarget("::1", server.Port), cancellationToken: TestContext.CancellationToken);

			Assert.IsTrue(result.Reachable);
			Assert.AreEqual(IPAddress.IPv6Loopback, result.Attempts[0].Address);
		}
	}

	[TestMethod]
	public async Task The_resolver_of_the_system_gives_localhost_its_addresses_and_each_is_tried()
	{
		await using LoopbackServer server = new();

		TcpCheckResult result = await new TcpChecker().CheckAsync(new NetworkTarget("localhost", server.Port), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(NameResolution.Resolved, result.Resolution);
		Assert.IsNotEmpty(result.Addresses);
		Assert.IsTrue(result.Addresses.All(IPAddress.IsLoopback));
		Assert.AreEqual(result.Addresses.Count, result.Attempts.Count);
		CollectionAssert.AreEqual(result.Addresses.ToArray(), result.Attempts.Select(static attempt => attempt.Address).ToArray());
		Assert.IsGreaterThanOrEqualTo(TimeSpan.Zero, result.ResolveElapsed);

		// The server listens on the IPv4 loopback only: whichever way localhost is spelled, that address answers and an IPv6 one does not.
		Assert.IsTrue(result.Reachable);
	}

	[TestMethod]
	public async Task A_name_that_does_not_exist_is_a_result_and_not_an_exception()
	{
		// ".invalid" can never exist (RFC 6761). A computer without a resolver may say "try again" instead, which is the other honest answer.
		TcpCheckResult result = await new TcpChecker().CheckAsync(new NetworkTarget("no-such-name.invalid", 443), new TcpCheckOptions { ResolveTimeout = TimeSpan.FromSeconds(20) }, TestContext.CancellationToken);

		Assert.IsTrue(result.Resolution is NameResolution.NotFound or NameResolution.TemporaryFailure or NameResolution.TimedOut, result.Resolution.ToString());
		Assert.IsFalse(result.Reachable);
		Assert.IsEmpty(result.Addresses);
		Assert.IsEmpty(result.Attempts);
	}

	[TestMethod]
	public async Task A_greeting_that_the_server_sends_first_is_read_and_nothing_is_sent_back()
	{
		await using LoopbackServer server = new(greeting: Encoding.ASCII.GetBytes("SSH-2.0-TestServer_1.0\r\n"));

		TcpCheckResult result = await new TcpChecker().CheckAsync(new NetworkTarget("127.0.0.1", server.Port), new TcpCheckOptions { ReadBanner = true }, TestContext.CancellationToken);

		Assert.IsTrue(result.Reachable);
		Assert.AreEqual(TcpBannerOutcome.Received, result.Banner.Outcome);
		CollectionAssert.AreEqual(new[] { "SSH-2.0-TestServer_1.0" }, result.Banner.Lines.ToArray());
		Assert.IsFalse(result.Banner.Truncated);
		Assert.AreEqual(IPAddress.Loopback, result.Banner.Address);

		Assert.IsTrue(await server.WaitForClosedAsync(1, TimeSpan.FromSeconds(10), TestContext.CancellationToken));
		Assert.AreEqual(0L, server.Received);
	}

	[TestMethod]
	public async Task A_server_that_waits_for_the_client_has_no_banner_and_the_port_is_still_reachable()
	{
		await using LoopbackServer server = new();

		TcpCheckResult result = await new TcpChecker().CheckAsync(new NetworkTarget("127.0.0.1", server.Port), new TcpCheckOptions { ReadBanner = true, BannerTimeout = TimeSpan.FromMilliseconds(200) }, TestContext.CancellationToken);

		Assert.IsTrue(result.Reachable);
		Assert.AreEqual(TcpBannerOutcome.NotSent, result.Banner.Outcome);
		Assert.IsEmpty(result.Banner.Lines);
		Assert.AreEqual(IPAddress.Loopback, result.Banner.Address);
		Assert.AreEqual(0L, server.Received);
	}

	[TestMethod]
	public async Task A_server_that_closes_the_connection_at_once_is_told_from_one_that_is_silent()
	{
		await using LoopbackServer server = new(behavior: LoopbackBehavior.CloseAtOnce);

		TcpCheckResult result = await new TcpChecker().CheckAsync(new NetworkTarget("127.0.0.1", server.Port), new TcpCheckOptions { ReadBanner = true, BannerTimeout = TimeSpan.FromSeconds(10) }, TestContext.CancellationToken);

		Assert.IsTrue(result.Reachable);
		Assert.AreEqual(TcpBannerOutcome.ClosedByServer, result.Banner.Outcome);
		Assert.IsEmpty(result.Banner.Lines);
	}

	[TestMethod]
	public async Task A_server_that_resets_the_connection_is_told_from_one_that_is_silent_too()
	{
		await using LoopbackServer server = new(behavior: LoopbackBehavior.ResetAtOnce);

		TcpCheckResult result = await new TcpChecker().CheckAsync(new NetworkTarget("127.0.0.1", server.Port), new TcpCheckOptions { ReadBanner = true, BannerTimeout = TimeSpan.FromSeconds(10) }, TestContext.CancellationToken);

		Assert.IsTrue(result.Reachable);
		Assert.AreEqual(TcpBannerOutcome.ClosedByServer, result.Banner.Outcome);
	}

	// ---- scripted: what is tried, and in which order -----------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task Every_address_of_a_name_is_tried_in_the_order_given_and_each_has_its_own_outcome()
	{
		ScriptedResolver resolver = ScriptedResolver.Answering(Third, First, Second);
		ScriptedConnector connector = new((endpoint, _) => endpoint.Address.Equals(First)
			? ValueTask.FromResult<Stream>(new ScriptedStream([], endsAtEnd: true))
			: throw new SocketException((int)(endpoint.Address.Equals(Third) ? SocketError.NetworkUnreachable : SocketError.ConnectionRefused)));

		TcpCheckResult result = await Checker(resolver, connector).CheckAsync(new NetworkTarget("multi.example", 443), Quick(), TestContext.CancellationToken);

		Assert.AreEqual(NameResolution.Resolved, result.Resolution);
		CollectionAssert.AreEqual(new[] { Third, First, Second }, result.Addresses.ToArray());
		CollectionAssert.AreEqual(new[] { Third, First, Second }, connector.Endpoints.Select(static endpoint => endpoint.Address).ToArray());
		Assert.IsTrue(connector.Endpoints.All(static endpoint => endpoint.Port is 443));
		CollectionAssert.AreEqual(
			new[] { TcpAttemptOutcome.Unreachable, TcpAttemptOutcome.Connected, TcpAttemptOutcome.Refused },
			result.Attempts.Select(static attempt => attempt.Outcome).ToArray());
		Assert.IsTrue(result.Reachable);
		Assert.AreEqual(1, resolver.Calls);
	}

	[TestMethod]
	public async Task An_address_that_is_given_is_not_resolved_and_is_the_only_one_tried()
	{
		ScriptedResolver resolver = ScriptedResolver.Answering(First, Second);
		ScriptedConnector connector = new((_, _) => ValueTask.FromResult<Stream>(new ScriptedStream([])));

		TcpCheckResult result = await Checker(resolver, connector).CheckAsync(new NetworkTarget("198.51.100.9", 22), Quick(), TestContext.CancellationToken);

		Assert.AreEqual(0, resolver.Calls);
		Assert.AreEqual(NameResolution.NotNeeded, result.Resolution);
		CollectionAssert.AreEqual(new[] { IPAddress.Parse("198.51.100.9") }, connector.Endpoints.Select(static endpoint => endpoint.Address).ToArray());
	}

	[TestMethod]
	public async Task Only_as_many_addresses_as_asked_for_are_tried()
	{
		ScriptedResolver resolver = ScriptedResolver.Answering(First, Second, Third, IPAddress.Parse("192.0.2.4"), IPAddress.Parse("192.0.2.5"));
		ScriptedConnector connector = new((_, _) => ValueTask.FromResult<Stream>(new ScriptedStream([])));

		TcpCheckResult result = await Checker(resolver, connector).CheckAsync(new NetworkTarget("many.example", 80), new TcpCheckOptions { MaxAddresses = 2 }, TestContext.CancellationToken);

		CollectionAssert.AreEqual(new[] { First, Second }, result.Addresses.ToArray());
		Assert.AreEqual(2, result.Attempts.Count);
		Assert.AreEqual(2, connector.Endpoints.Count);
	}

	[TestMethod]
	[DataRow(NameResolution.NotFound)]
	[DataRow(NameResolution.NoAddresses)]
	[DataRow(NameResolution.TemporaryFailure)]
	[DataRow(NameResolution.Failed)]
	public async Task A_name_that_does_not_resolve_is_reported_as_it_is_and_nothing_is_connected(NameResolution outcome)
	{
		ScriptedConnector connector = new((_, _) => ValueTask.FromResult<Stream>(new ScriptedStream([])));

		TcpCheckResult result = await Checker(ScriptedResolver.Failing(outcome), connector).CheckAsync(new NetworkTarget("gone.example", 80), Quick(), TestContext.CancellationToken);

		Assert.AreEqual(outcome, result.Resolution);
		Assert.IsFalse(result.Reachable);
		Assert.IsEmpty(result.Attempts);
		Assert.IsEmpty(connector.Endpoints);
	}

	[TestMethod]
	[DataRow(SocketError.ConnectionRefused, TcpAttemptOutcome.Refused, null)]
	[DataRow(SocketError.TimedOut, TcpAttemptOutcome.TimedOut, null)]
	[DataRow(SocketError.HostUnreachable, TcpAttemptOutcome.Unreachable, null)]
	[DataRow(SocketError.NetworkUnreachable, TcpAttemptOutcome.Unreachable, null)]
	[DataRow(SocketError.NetworkDown, TcpAttemptOutcome.Unreachable, null)]
	[DataRow(SocketError.HostDown, TcpAttemptOutcome.Unreachable, null)]
	[DataRow(SocketError.AccessDenied, TcpAttemptOutcome.Failed, "AccessDenied")]
	[DataRow(SocketError.AddressFamilyNotSupported, TcpAttemptOutcome.Failed, "AddressFamilyNotSupported")]
	[DataRow(SocketError.ConnectionReset, TcpAttemptOutcome.Failed, "ConnectionReset")]
	public async Task The_error_of_a_connection_becomes_the_outcome_a_person_understands(SocketError error, TcpAttemptOutcome outcome, string? detail)
	{
		TcpCheckResult result = await Checker(ScriptedResolver.Answering(First), ScriptedConnector.Failing(error)).CheckAsync(new NetworkTarget("x.example", 80), Quick(), TestContext.CancellationToken);

		Assert.AreEqual(outcome, result.Attempts[0].Outcome);
		Assert.AreEqual(detail, result.Attempts[0].Detail);
	}

	// ---- scripted: time -----------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task A_connection_that_takes_too_long_times_out_and_the_next_address_is_still_tried()
	{
		ScriptedConnector connector = ScriptedConnector.Hanging();

		TcpCheckResult result = await Checker(ScriptedResolver.Answering(First, Second), connector).CheckAsync(
			new NetworkTarget("slow.example", 80),
			new TcpCheckOptions { ConnectTimeout = TimeSpan.FromMilliseconds(100), TotalTimeout = TimeSpan.FromSeconds(30) },
			TestContext.CancellationToken);

		Assert.AreEqual(2, result.Attempts.Count);
		Assert.IsTrue(result.Attempts.All(static attempt => attempt.Outcome is TcpAttemptOutcome.TimedOut));
		Assert.IsTrue(result.Attempts.All(static attempt => attempt.Elapsed >= TimeSpan.FromMilliseconds(50)), "A timeout that came much too early.");
		Assert.IsTrue(connector.Tokens.All(static token => token.IsCancellationRequested), "A connection was left running.");
		Assert.IsFalse(result.Reachable);
	}

	[TestMethod]
	public async Task When_the_time_for_the_whole_check_is_used_up_the_rest_of_the_addresses_are_not_tried()
	{
		ScriptedConnector connector = ScriptedConnector.Hanging();

		TcpCheckResult result = await Checker(ScriptedResolver.Answering(First, Second, Third), connector).CheckAsync(
			new NetworkTarget("slower.example", 80),
			new TcpCheckOptions { ConnectTimeout = TimeSpan.FromSeconds(30), TotalTimeout = TimeSpan.FromMilliseconds(150) },
			TestContext.CancellationToken);

		CollectionAssert.AreEqual(
			new[] { TcpAttemptOutcome.TimedOut, TcpAttemptOutcome.NotTried, TcpAttemptOutcome.NotTried },
			result.Attempts.Select(static attempt => attempt.Outcome).ToArray());
		Assert.AreEqual(1, connector.Endpoints.Count, "An address was tried after the time was up.");
		Assert.AreEqual(TimeSpan.Zero, result.Attempts[1].Elapsed);
		Assert.IsNotNull(result.Attempts[1].Detail);
		CollectionAssert.AreEqual(new[] { First, Second, Third }, result.Attempts.Select(static attempt => attempt.Address).ToArray());
	}

	[TestMethod]
	public async Task A_resolver_that_does_not_answer_in_time_is_a_timeout_and_nothing_is_connected()
	{
		ScriptedConnector connector = ScriptedConnector.Hanging();
		ScriptedResolver resolver = ScriptedResolver.Silent();

		TcpCheckResult result = await Checker(resolver, connector).CheckAsync(
			new NetworkTarget("nowhere.example", 80),
			new TcpCheckOptions { ResolveTimeout = TimeSpan.FromMilliseconds(100), TotalTimeout = TimeSpan.FromSeconds(10) },
			TestContext.CancellationToken);

		Assert.AreEqual(NameResolution.TimedOut, result.Resolution);
		Assert.IsGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(50), result.ResolveElapsed);
		Assert.IsLessThan(TimeSpan.FromSeconds(5), result.ResolveElapsed, "The wait for the resolver ended with the time of the whole check, not with its own.");
		Assert.IsEmpty(result.Attempts);
		Assert.IsEmpty(connector.Endpoints);
	}

	[TestMethod]
	public async Task Canceling_ends_the_check_with_an_exception_and_leaves_nothing_running()
	{
		ScriptedConnector connector = ScriptedConnector.Hanging();
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);

		Task<TcpCheckResult> check = Checker(ScriptedResolver.Answering(First, Second), connector).CheckAsync(new NetworkTarget("cancel.example", 80), Quick(), cancel.Token);

		Assert.IsTrue(await TestSupport.TestWait.UntilAsync(() => connector.Endpoints.Count > 0, TimeSpan.FromSeconds(10), TestContext.CancellationToken));

		await cancel.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(() => check);

		Assert.AreEqual(1, connector.Endpoints.Count, "The second address was tried after the cancellation.");
		Assert.IsTrue(connector.Tokens[0].IsCancellationRequested);
	}

	[TestMethod]
	public async Task Canceling_while_the_resolver_is_asked_ends_the_check_with_an_exception()
	{
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		ScriptedResolver resolver = ScriptedResolver.Silent();

		Task<TcpCheckResult> check = Checker(resolver, ScriptedConnector.Hanging()).CheckAsync(new NetworkTarget("cancel.example", 80), Quick(), cancel.Token);

		Assert.IsTrue(await TestSupport.TestWait.UntilAsync(() => resolver.Calls > 0, TimeSpan.FromSeconds(10), TestContext.CancellationToken));

		await cancel.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(() => check);
	}

	[TestMethod]
	public async Task A_token_that_is_canceled_before_the_check_starts_connects_to_nothing()
	{
		ScriptedConnector connector = ScriptedConnector.Hanging();
		using CancellationTokenSource cancel = new();

		await cancel.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(() => Checker(ScriptedResolver.Answering(First), connector).CheckAsync(new NetworkTarget("x.example", 80), Quick(), cancel.Token));

		Assert.IsEmpty(connector.Endpoints);
	}

	[TestMethod]
	public async Task Canceling_while_a_banner_is_awaited_ends_the_check_with_an_exception_and_closes_the_connection()
	{
		ScriptedStream stream = ScriptedStream.Silent();
		ScriptedConnector connector = new((_, _) => ValueTask.FromResult<Stream>(stream));
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);

		Task<TcpCheckResult> check = Checker(ScriptedResolver.Answering(First), connector).CheckAsync(new NetworkTarget("x.example", 80), new TcpCheckOptions { ReadBanner = true, BannerTimeout = TimeSpan.FromSeconds(60) }, cancel.Token);

		Assert.IsTrue(await TestSupport.TestWait.UntilAsync(() => stream.Reads > 0, TimeSpan.FromSeconds(10), TestContext.CancellationToken));

		await cancel.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(() => check);

		Assert.IsTrue(stream.Disposed);
	}

	// ---- scripted: the banner -----------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task A_greeting_that_comes_in_pieces_is_read_as_a_whole_as_long_as_the_pieces_follow_each_other_closely()
	{
		ScriptedStream stream = new([(TimeSpan.Zero, "220-first\r\n"u8.ToArray()), (TimeSpan.FromMilliseconds(40), "220 second\r\n"u8.ToArray())], endsAtEnd: false);

		TcpCheckResult result = await Checker(ScriptedResolver.Answering(First), new ScriptedConnector((_, _) => ValueTask.FromResult<Stream>(stream))).CheckAsync(
			new NetworkTarget("x.example", 25),
			new TcpCheckOptions { ReadBanner = true },
			TestContext.CancellationToken);

		CollectionAssert.AreEqual(new[] { "220-first", "220 second" }, result.Banner.Lines.ToArray());
		Assert.AreEqual(TcpBannerOutcome.Received, result.Banner.Outcome);
		Assert.IsTrue(stream.Disposed);
		Assert.AreEqual(0, stream.BytesWritten);
	}

	[TestMethod]
	public async Task The_banner_is_made_safe_to_show()
	{
		ScriptedStream stream = ScriptedStream.Saying("\u001B[31mred\u001B[0m\r\nok\u202Eevil\r\n");

		TcpCheckResult result = await Checker(ScriptedResolver.Answering(First), new ScriptedConnector((_, _) => ValueTask.FromResult<Stream>(stream))).CheckAsync(
			new NetworkTarget("x.example", 25),
			new TcpCheckOptions { ReadBanner = true },
			TestContext.CancellationToken);

		CollectionAssert.AreEqual(new[] { "?[31mred?[0m", "ok?evil" }, result.Banner.Lines.ToArray());
	}

	[TestMethod]
	public async Task A_greeting_without_a_final_line_break_is_read_to_its_last_character()
	{
		TcpCheckResult result = await ListenAsync(ScriptedStream.Saying("220 ready"));

		CollectionAssert.AreEqual(new[] { "220 ready" }, result.Banner.Lines.ToArray());
		Assert.IsFalse(result.Banner.Truncated);
	}

	[TestMethod]
	public async Task A_banner_ends_exactly_at_the_limit_that_was_asked_for()
	{
		ScriptedStream stream = ScriptedStream.Saying(string.Concat(Enumerable.Repeat("0123456789\n", 3)), endsAtEnd: false);

		TcpCheckResult result = await ListenAsync(stream, new TcpCheckOptions { ReadBanner = true, MaxBannerBytes = 25 });

		CollectionAssert.AreEqual(new[] { "0123456789", "0123456789", "012" }, result.Banner.Lines.ToArray());
		Assert.IsTrue(result.Banner.Truncated);
		Assert.AreEqual(1, stream.Reads, "A read was made into a buffer that was already full.");
	}

	[TestMethod]
	public async Task A_greeting_that_starts_late_is_still_a_greeting_as_long_as_the_banner_time_lasts()
	{
		ScriptedStream stream = new([(TimeSpan.FromMilliseconds(700), "hello\n"u8.ToArray())], endsAtEnd: false);

		TcpCheckResult result = await ListenAsync(stream, new TcpCheckOptions { ReadBanner = true, BannerTimeout = TimeSpan.FromSeconds(10) });

		CollectionAssert.AreEqual(new[] { "hello" }, result.Banner.Lines.ToArray());
		Assert.AreEqual(TcpBannerOutcome.Received, result.Banner.Outcome);
	}

	[TestMethod]
	public async Task A_greeting_is_not_waited_for_longer_than_a_moment_after_it_was_said()
	{
		long started = Stopwatch.GetTimestamp();

		TcpCheckResult result = await ListenAsync(
			ScriptedStream.Saying("hello\n", endsAtEnd: false),
			new TcpCheckOptions { ReadBanner = true, BannerTimeout = TimeSpan.FromSeconds(20), TotalTimeout = TimeSpan.FromMinutes(2) });

		Assert.AreEqual(TcpBannerOutcome.Received, result.Banner.Outcome);
		Assert.IsLessThan(TimeSpan.FromSeconds(10), Stopwatch.GetElapsedTime(started), "The wait for more of the greeting lasted as long as the wait for its start.");
	}

	[TestMethod]
	public async Task The_wait_for_more_of_a_greeting_lasts_a_moment_and_not_seconds()
	{
		// The moment is 150 ms; a second is far from it and far enough from a stall of a busy machine, which a second try covers.
		TimeSpan shortest = TimeSpan.MaxValue;

		for (int attempt = 0; attempt < 3 && shortest >= TimeSpan.FromSeconds(1); attempt++)
		{
			long started = Stopwatch.GetTimestamp();

			TcpCheckResult result = await ListenAsync(
				ScriptedStream.Saying("hello\n", endsAtEnd: false),
				new TcpCheckOptions { ReadBanner = true, BannerTimeout = TimeSpan.FromSeconds(20), TotalTimeout = TimeSpan.FromMinutes(2) });

			Assert.AreEqual(TcpBannerOutcome.Received, result.Banner.Outcome);

			TimeSpan elapsed = Stopwatch.GetElapsedTime(started);

			if (elapsed < shortest)
				shortest = elapsed;
		}

		Assert.IsLessThan(TimeSpan.FromSeconds(1), shortest, "The wait for more of the greeting was not a moment.");
	}

	[TestMethod]
	public async Task A_connection_that_fails_while_the_banner_is_read_is_one_that_the_server_closed()
	{
		foreach (Exception failure in new Exception[] { new SocketException((int)SocketError.ConnectionReset), new IOException("The connection was lost.") })
		{
			TcpCheckResult result = await ListenAsync(ScriptedStream.Failing(failure));

			Assert.AreEqual(TcpBannerOutcome.ClosedByServer, result.Banner.Outcome, failure.GetType().Name);
			Assert.IsEmpty(result.Banner.Lines);
			Assert.AreEqual(TcpAttemptOutcome.Connected, result.Attempts[0].Outcome);
		}
	}

	[TestMethod]
	public async Task A_cancellation_that_comes_with_the_end_of_the_stream_is_not_lost()
	{
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		ScriptedStream stream = new([], endsAtEnd: true) { OnRead = () => cancel.Cancel() };

		await Assert.ThrowsAsync<OperationCanceledException>(() => Checker(ScriptedResolver.Answering(First), new ScriptedConnector((_, _) => ValueTask.FromResult<Stream>(stream))).CheckAsync(
			new NetworkTarget("x.example", 25),
			new TcpCheckOptions { ReadBanner = true },
			cancel.Token));

		Assert.IsTrue(stream.Disposed);
	}

	// ---- scripted: what is measured -----------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task The_time_of_a_connection_is_the_time_until_it_was_made_and_not_the_time_of_the_banner()
	{
		SteppedClock clock = new();
		ScriptedStream stream = new([(TimeSpan.Zero, "hello\n"u8.ToArray())], endsAtEnd: true) { OnRead = () => clock.Advance(TimeSpan.FromSeconds(3)) };
		ScriptedConnector connector = new((_, _) =>
		{
			clock.Advance(TimeSpan.FromMilliseconds(250));

			return ValueTask.FromResult<Stream>(stream);
		});

		TcpCheckResult result = await new TcpChecker(ScriptedResolver.Answering(First), connector, clock).CheckAsync(
			new NetworkTarget("x.example", 25),
			new TcpCheckOptions { ReadBanner = true },
			TestContext.CancellationToken);

		Assert.AreEqual(TimeSpan.FromMilliseconds(250), result.Attempts[0].Elapsed);
		Assert.AreEqual(TcpBannerOutcome.Received, result.Banner.Outcome);
	}

	[TestMethod]
	public async Task The_time_of_a_refused_connection_and_of_the_lookup_are_what_they_took()
	{
		SteppedClock clock = new();
		ScriptedResolver resolver = new((_, _) =>
		{
			clock.Advance(TimeSpan.FromMilliseconds(30));

			return ValueTask.FromResult(new Resolution(NameResolution.Resolved, [First], null));
		});
		ScriptedConnector connector = new((_, _) =>
		{
			clock.Advance(TimeSpan.FromMilliseconds(40));

			throw new SocketException((int)SocketError.ConnectionRefused);
		});

		TcpCheckResult result = await new TcpChecker(resolver, connector, clock).CheckAsync(new NetworkTarget("x.example", 25), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(TimeSpan.FromMilliseconds(30), result.ResolveElapsed);
		Assert.AreEqual(TcpAttemptOutcome.Refused, result.Attempts[0].Outcome);
		Assert.AreEqual(TimeSpan.FromMilliseconds(40), result.Attempts[0].Elapsed);
	}

	[TestMethod]
	public async Task A_banner_is_read_up_to_the_limit_and_says_when_it_was_reached()
	{
		ScriptedStream stream = ScriptedStream.Saying(string.Concat(Enumerable.Repeat("0123456789\n", 400)), endsAtEnd: false);

		TcpCheckResult result = await Checker(ScriptedResolver.Answering(First), new ScriptedConnector((_, _) => ValueTask.FromResult<Stream>(stream))).CheckAsync(
			new NetworkTarget("x.example", 25),
			new TcpCheckOptions { ReadBanner = true, MaxBannerBytes = 100 },
			TestContext.CancellationToken);

		Assert.IsTrue(result.Banner.Truncated);
		Assert.AreEqual(8, result.Banner.Lines.Count, "100 bytes of eleven-byte lines are ten lines, of which eight are kept.");
		Assert.IsTrue(result.Banner.Lines.All(static line => line == "0123456789"));
	}

	[TestMethod]
	public async Task A_long_line_and_many_lines_are_cut_to_what_can_be_shown()
	{
		string text = new string('x', 1_000) + "\n" + string.Concat(Enumerable.Range(0, 30).Select(static i => $"line {i}\n"));
		ScriptedStream stream = ScriptedStream.Saying(text);

		TcpCheckResult result = await Checker(ScriptedResolver.Answering(First), new ScriptedConnector((_, _) => ValueTask.FromResult<Stream>(stream))).CheckAsync(
			new NetworkTarget("x.example", 25),
			new TcpCheckOptions { ReadBanner = true, MaxBannerBytes = TcpCheckOptions.MaxBannerBytesLimit },
			TestContext.CancellationToken);

		Assert.AreEqual(8, result.Banner.Lines.Count);
		Assert.AreEqual(200, result.Banner.Lines[0].Length);
		Assert.IsTrue(result.Banner.Lines[0].EndsWith('\u2026'));
		Assert.AreEqual("line 6", result.Banner.Lines[^1]);
	}

	[TestMethod]
	public async Task Only_the_first_connection_that_is_made_is_listened_to()
	{
		ScriptedStream firstStream = ScriptedStream.Saying("first\n");
		ScriptedStream secondStream = ScriptedStream.Saying("second\n");
		ScriptedConnector connector = new((endpoint, _) => ValueTask.FromResult<Stream>(endpoint.Address.Equals(First) ? firstStream : secondStream));

		TcpCheckResult result = await Checker(ScriptedResolver.Answering(First, Second), connector).CheckAsync(
			new NetworkTarget("x.example", 25),
			new TcpCheckOptions { ReadBanner = true },
			TestContext.CancellationToken);

		CollectionAssert.AreEqual(new[] { "first" }, result.Banner.Lines.ToArray());
		Assert.AreEqual(First, result.Banner.Address);
		Assert.AreEqual(0, secondStream.Reads);
		Assert.IsTrue(firstStream.Disposed);
		Assert.IsTrue(secondStream.Disposed);
		Assert.IsTrue(result.Attempts.All(static attempt => attempt.Outcome is TcpAttemptOutcome.Connected));
	}

	[TestMethod]
	public async Task The_banner_comes_from_the_first_connection_that_succeeded_when_an_earlier_address_failed()
	{
		ScriptedStream stream = ScriptedStream.Saying("hello\n");
		ScriptedConnector connector = new((endpoint, _) => endpoint.Address.Equals(First) ? throw new SocketException((int)SocketError.ConnectionRefused) : ValueTask.FromResult<Stream>(stream));

		TcpCheckResult result = await Checker(ScriptedResolver.Answering(First, Second), connector).CheckAsync(
			new NetworkTarget("x.example", 25),
			new TcpCheckOptions { ReadBanner = true },
			TestContext.CancellationToken);

		CollectionAssert.AreEqual(new[] { "hello" }, result.Banner.Lines.ToArray());
		Assert.AreEqual(Second, result.Banner.Address);
	}

	[TestMethod]
	public async Task No_banner_is_read_when_none_was_asked_for_and_the_stream_is_still_closed()
	{
		ScriptedStream stream = ScriptedStream.Saying("never read\n");

		TcpCheckResult result = await Checker(ScriptedResolver.Answering(First), new ScriptedConnector((_, _) => ValueTask.FromResult<Stream>(stream))).CheckAsync(
			new NetworkTarget("x.example", 25),
			new TcpCheckOptions(),
			TestContext.CancellationToken);

		Assert.AreEqual(0, stream.Reads);
		Assert.IsTrue(stream.Disposed);
		Assert.AreEqual(TcpBannerOutcome.NotRequested, result.Banner.Outcome);
		Assert.IsNull(result.Banner.Address);
	}

	[TestMethod]
	public async Task No_banner_is_reported_when_no_connection_was_made()
	{
		TcpCheckResult result = await Checker(ScriptedResolver.Answering(First), ScriptedConnector.Failing(SocketError.ConnectionRefused)).CheckAsync(
			new NetworkTarget("x.example", 25),
			new TcpCheckOptions { ReadBanner = true },
			TestContext.CancellationToken);

		Assert.AreEqual(TcpBannerOutcome.NotRequested, result.Banner.Outcome);
		Assert.IsNull(result.Banner.Address);
	}

	// ---- limits -------------------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task A_limit_outside_what_is_allowed_is_an_argument_error_before_anything_is_done()
	{
		ScriptedResolver resolver = ScriptedResolver.Answering(First);
		TcpChecker checker = Checker(resolver, ScriptedConnector.Hanging());
		NetworkTarget target = new("x.example", 80);
		TimeSpan tooLong = TcpCheckOptions.MaxTimeout + TimeSpan.FromTicks(1);

		TcpCheckOptions[] bad =
		[
			new() { ResolveTimeout = TimeSpan.Zero },
			new() { ConnectTimeout = TimeSpan.Zero },
			new() { TotalTimeout = TimeSpan.Zero },
			new() { BannerTimeout = TimeSpan.Zero },
			new() { ResolveTimeout = TimeSpan.FromSeconds(-1) },
			new() { ConnectTimeout = tooLong },
			new() { TotalTimeout = tooLong },
			new() { MaxAddresses = 0 },
			new() { MaxAddresses = TcpCheckOptions.MaxAddressesLimit + 1 },
			new() { MaxBannerBytes = 0 },
			new() { MaxBannerBytes = TcpCheckOptions.MaxBannerBytesLimit + 1 },
		];

		foreach (TcpCheckOptions options in bad)
			await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => checker.CheckAsync(target, options, TestContext.CancellationToken));

		Assert.AreEqual(0, resolver.Calls);
	}

	[TestMethod]
	public async Task The_largest_limits_that_are_allowed_are_accepted()
	{
		TcpCheckResult result = await Checker(ScriptedResolver.Answering(First), new ScriptedConnector((_, _) => ValueTask.FromResult<Stream>(new ScriptedStream([])))).CheckAsync(
			new NetworkTarget("x.example", 80),
			new TcpCheckOptions
			{
				ResolveTimeout = TcpCheckOptions.MaxTimeout,
				ConnectTimeout = TcpCheckOptions.MaxTimeout,
				TotalTimeout = TcpCheckOptions.MaxTimeout,
				BannerTimeout = TcpCheckOptions.MaxTimeout,
				MaxAddresses = TcpCheckOptions.MaxAddressesLimit,
				MaxBannerBytes = TcpCheckOptions.MaxBannerBytesLimit,
			},
			TestContext.CancellationToken);

		Assert.IsTrue(result.Reachable);
	}

	[TestMethod]
	public async Task A_missing_target_is_an_argument_error()
		=> await Assert.ThrowsAsync<ArgumentNullException>(() => new TcpChecker().CheckAsync(null!, cancellationToken: TestContext.CancellationToken));
}
