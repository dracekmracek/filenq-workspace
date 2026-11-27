// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using FilenQ.Connections.Ssh;
using FilenQ.TestSupport;
using Renci.SshNet;
using static FilenQ.Connections.Tests.SshOracleTestHelpers;

namespace FilenQ.Connections.Tests;

/// <summary>
/// Login in which the server asks questions (keyboard-interactive), against the throwaway SSH server of <see cref="SshOracleFixture"/>: a password that PAM checks, a code, several rounds,
/// a round that only informs, texts that a server must not be trusted with, and the ways in which the attempt can end while a person is being asked.
/// </summary>
[TestClass]
public sealed class SshKeyboardInteractiveLoginTests
{
	private const string Secret = "tr0ub4dor&3-canary";
	private const string Wrong = "wrong-canary-91b2";

	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_password_asked_as_a_question_logs_in()
	{
		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(KeyboardInteractive(Round(string.Empty, string.Empty, new SshOraclePrompt("Password: ", false, Secret)))));
		List<KeyboardInteractiveRequest> seen = [];

		using SshConnection<SshClient> connection = await ConnectAsync(Options(oracle, Responding(seen, [Secret])), TestContext.CancellationToken);

		Assert.AreEqual("ran:hi\n", Run(connection, "hi"));

		KeyboardInteractiveRequest request = Assert.ContainsSingle(seen);
		Assert.AreEqual(1, request.Round);
		Assert.AreEqual(string.Empty, request.Instruction);
		CollectionAssert.AreEqual(new[] { new KeyboardInteractivePrompt("Password: ", false) }, request.Prompts.ToArray());

		Assert.AreEqual(true, Assert.ContainsSingle(oracle.ReadEvents().Where(static e => e.Event == "answer")).Accepted);
		Assert.AreEqual(true, Assert.ContainsSingle(oracle.ReadAttempts().Where(static e => e.Method == "keyboard-interactive")).Accepted);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Questions_with_and_without_echo_and_the_instruction_arrive_as_the_server_sent_them()
	{
		SshOracleOptions server = KeyboardInteractive(Round(
			"Second factor",
			"Enter the code that your device shows.",
			new SshOraclePrompt("Verification code: ", true, "123456"),
			new SshOraclePrompt("PIN: ", false, "9988")));

		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(server));
		List<KeyboardInteractiveRequest> seen = [];

		using SshConnection<SshClient> connection = await ConnectAsync(Options(oracle, Responding(seen, ["123456", "9988"])), TestContext.CancellationToken);

		Assert.IsTrue(connection.Client.IsConnected);

		KeyboardInteractiveRequest request = Assert.ContainsSingle(seen);
		Assert.AreEqual("Enter the code that your device shows.", request.Instruction);
		CollectionAssert.AreEqual(new[] { new KeyboardInteractivePrompt("Verification code: ", true), new KeyboardInteractivePrompt("PIN: ", false) }, request.Prompts.ToArray());
		Assert.AreEqual(2, Assert.ContainsSingle(oracle.ReadEvents().Where(static e => e.Event == "answer")).Count);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_password_and_then_a_code_are_two_rounds_and_two_calls_of_the_responder()
	{
		SshOracleOptions server = KeyboardInteractive(
			Round(string.Empty, string.Empty, new SshOraclePrompt("Password: ", false, Secret)),
			Round(string.Empty, "Two-factor authentication", new SshOraclePrompt("Code: ", true, "424242")));

		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(server));
		List<KeyboardInteractiveRequest> seen = [];

		using SshConnection<SshClient> connection = await ConnectAsync(Options(oracle, Responding(seen, [Secret], ["424242"])), TestContext.CancellationToken);

		Assert.IsTrue(connection.Client.IsConnected);
		CollectionAssert.AreEqual(new[] { 1, 2 }, seen.Select(static request => request.Round).ToArray());
		Assert.AreEqual("Two-factor authentication", seen[1].Instruction);
		CollectionAssert.AreEqual(new[] { true, true }, oracle.ReadEvents().Where(static e => e.Event == "answer").Select(static e => e.Accepted ?? false).ToArray());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_wrong_answer_is_an_authentication_failure_and_no_answer_is_logged_or_put_in_the_exception()
	{
		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(KeyboardInteractive(Round(string.Empty, string.Empty, new SshOraclePrompt("Password: ", false, Secret)))));
		CapturingLogger logger = new();

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => ConnectAsync(Options(oracle, Responding([], [Wrong]), logger), TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.AuthenticationFailed, failure.Reason);
		Assert.IsNotInstanceOfType<SshHostKeyVerificationException>(failure);

		string everything = failure + "\n" + string.Join('\n', logger.Messages);
		Assert.DoesNotContain(Wrong, everything, StringComparison.Ordinal);
		Assert.DoesNotContain(Secret, everything, StringComparison.Ordinal);

		Assert.AreEqual(false, Assert.ContainsSingle(oracle.ReadEvents().Where(static e => e.Event == "answer")).Accepted);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_wrong_second_answer_fails_the_login_after_a_right_first_one()
	{
		SshOracleOptions server = KeyboardInteractive(
			Round(string.Empty, string.Empty, new SshOraclePrompt("Password: ", false, Secret)),
			Round(string.Empty, string.Empty, new SshOraclePrompt("Code: ", true, "424242")));

		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(server));

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => ConnectAsync(Options(oracle, Responding([], [Secret], ["000000"])), TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.AuthenticationFailed, failure.Reason);
		CollectionAssert.AreEqual(new[] { true, false }, oracle.ReadEvents().Where(static e => e.Event == "answer").Select(static e => e.Accepted ?? false).ToArray());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_user_that_the_server_does_not_know_is_refused_before_any_question()
	{
		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(KeyboardInteractive(Round(string.Empty, string.Empty, new SshOraclePrompt("Password: ", false, Secret)))));
		List<KeyboardInteractiveRequest> seen = [];

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => ConnectAsync(Options(oracle, Responding(seen, [Secret]), userName: "somebody-else"), TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.AuthenticationFailed, failure.Reason);
		Assert.IsEmpty(seen, "nobody is asked anything when the server refuses the user");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task No_answer_ends_the_login_and_nothing_is_sent_to_the_server()
	{
		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(KeyboardInteractive(Round(string.Empty, string.Empty, new SshOraclePrompt("Password: ", false, Secret)))));
		int asked = 0;

		KeyboardInteractiveAuthentication authentication = new((_, _) =>
		{
			asked++;

			return ValueTask.FromResult<IReadOnlyList<string>?>(null);
		});

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(() => ConnectAsync(Options(oracle, authentication), TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.AuthenticationFailed, failure.Reason);
		Assert.Contains("No answer was given", failure.Message, StringComparison.Ordinal, "the reason that the login raised must reach the caller, not a refusal of the server");
		Assert.AreEqual(1, asked);

		Assert.IsTrue(await oracle.WaitForDisconnectsAsync(1, TimeSpan.FromSeconds(10)), "the server never saw the connection end");
		Assert.IsNotEmpty(oracle.ReadEvents().Where(static e => e.Event == "query"), "the server did ask");
		Assert.DoesNotContain(static e => e.Event == "answer", oracle.ReadEvents(), "the server must not hear of a question that was not answered, so that no wrong attempt is counted against the account");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_round_that_only_informs_is_shown_and_the_login_goes_on()
	{
		SshOracleOptions server = KeyboardInteractive(
			Round(string.Empty, "Your password expires in 3 days."),
			Round(string.Empty, string.Empty, new SshOraclePrompt("Password: ", false, Secret)));

		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(server));
		List<KeyboardInteractiveRequest> seen = [];

		using SshConnection<SshClient> connection = await ConnectAsync(Options(oracle, Responding(seen, [], [Secret])), TestContext.CancellationToken);

		Assert.IsTrue(connection.Client.IsConnected);
		Assert.HasCount(2, seen);
		Assert.AreEqual("Your password expires in 3 days.", seen[0].Instruction);
		Assert.IsEmpty(seen[0].Prompts);
		Assert.HasCount(1, seen[1].Prompts);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_asks_nothing_logs_in_without_a_question()
	{
		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(KeyboardInteractive()));
		List<KeyboardInteractiveRequest> seen = [];

		using SshConnection<SshClient> connection = await ConnectAsync(Options(oracle, Responding(seen)), TestContext.CancellationToken);

		Assert.IsTrue(connection.Client.IsConnected);
		Assert.IsEmpty(seen);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_asks_too_many_questions_in_a_round_is_refused_before_the_responder_is_asked()
	{
		SshOraclePrompt[] prompts = [.. Enumerable.Range(0, KeyboardInteractiveAuthentication.MaxPrompts + 1).Select(static i => new SshOraclePrompt($"Question {i}: ", false, "x"))];

		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(KeyboardInteractive(Round(string.Empty, string.Empty, prompts))));
		List<KeyboardInteractiveRequest> seen = [];

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => ConnectAsync(Options(oracle, Responding(seen, [.. Enumerable.Repeat("x", prompts.Length)])), TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.ConnectionFailed, failure.Reason);
		Assert.Contains("questions", failure.Message, StringComparison.Ordinal);
		Assert.IsEmpty(seen);
		Assert.DoesNotContain(static e => e.Event == "answer", oracle.ReadEvents());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_keeps_asking_is_stopped_after_the_allowed_number_of_rounds()
	{
		SshOracleRound[] rounds = [.. Enumerable.Range(0, KeyboardInteractiveAuthentication.MaxRounds + 1).Select(static i => new SshOracleRound(string.Empty, string.Empty, [new SshOraclePrompt($"Round {i}: ", false, "x")]))];

		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(KeyboardInteractive(rounds)));
		List<KeyboardInteractiveRequest> seen = [];

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => ConnectAsync(Options(oracle, Responding(seen, [.. Enumerable.Repeat(new[] { "x" }, rounds.Length)])), TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.ConnectionFailed, failure.Reason);
		Assert.HasCount(KeyboardInteractiveAuthentication.MaxRounds, seen);
		Assert.HasCount(KeyboardInteractiveAuthentication.MaxRounds, oracle.ReadEvents().Where(static e => e.Event == "answer"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Text_that_the_server_sends_is_cleaned_before_it_is_shown()
	{
		SshOracleOptions server = KeyboardInteractive(Round(
			string.Empty,
			"Welcome\u202E!\u0007\r\nSecond line\u001B[2J",
			new SshOraclePrompt("Pass\u200Bword\u001B[31m: ", false, Secret)));

		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(server));
		List<KeyboardInteractiveRequest> seen = [];

		using SshConnection<SshClient> connection = await ConnectAsync(Options(oracle, Responding(seen, [Secret])), TestContext.CancellationToken);

		Assert.IsTrue(connection.Client.IsConnected);

		KeyboardInteractiveRequest request = Assert.ContainsSingle(seen);
		Assert.AreEqual("Welcome!\nSecond line[2J", request.Instruction);
		Assert.AreEqual("Password[31m: ", request.Prompts[0].Text);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_very_long_text_is_cut_before_it_is_shown()
	{
		SshOracleOptions server = KeyboardInteractive(Round(string.Empty, new string('i', 20_000), new SshOraclePrompt(new string('p', 3_000), false, Secret)));

		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(server));
		List<KeyboardInteractiveRequest> seen = [];

		using SshConnection<SshClient> connection = await ConnectAsync(Options(oracle, Responding(seen, [Secret])), TestContext.CancellationToken);

		Assert.IsTrue(connection.Client.IsConnected);

		KeyboardInteractiveRequest request = Assert.ContainsSingle(seen);
		Assert.AreEqual(KeyboardInteractiveAuthentication.MaxInstructionLength, request.Instruction.Length);
		Assert.AreEqual(KeyboardInteractiveAuthentication.MaxPromptLength, request.Prompts[0].Text.Length);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_responder_runs_without_a_context_and_a_caller_whose_context_never_runs_is_not_blocked()
	{
		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(KeyboardInteractive(Round(string.Empty, string.Empty, new SshOraclePrompt("Password: ", false, Secret)))));
		SynchronizationContext? contextOfResponder = new NeverRunsContext();
		bool asked = false;

		KeyboardInteractiveAuthentication authentication = new((_, _) =>
		{
			contextOfResponder = SynchronizationContext.Current;
			asked = true;

			return ValueTask.FromResult<IReadOnlyList<string>?>([Secret]);
		});

		SshConnectionOptions options = Options(oracle, authentication);

		// The caller has a context that would hold every continuation for ever, like a window whose thread is busy: the connection must not need it.
		Task<SshConnection<SshClient>> connecting = Task.Run(
			() =>
			{
				SynchronizationContext.SetSynchronizationContext(new NeverRunsContext());

				return ConnectAsync(options, TestContext.CancellationToken);
			},
			TestContext.CancellationToken);

		using SshConnection<SshClient> connection = await connecting.WaitAsync(TimeSpan.FromSeconds(30), TestContext.CancellationToken);

		Assert.IsTrue(connection.Client.IsConnected);
		Assert.IsTrue(asked);

		// Which thread asks is not part of the contract (the SSH library uses a thread-pool thread, which may be the very one that started the connect), but the context of the caller is never it.
		Assert.IsNull(contextOfResponder, "the responder must not run on the context of the caller");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Canceling_while_the_person_is_being_asked_ends_the_attempt_and_tells_the_responder()
	{
		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(KeyboardInteractive(Round(string.Empty, string.Empty, new SshOraclePrompt("Password: ", false, Secret)))));
		TaskCompletionSource asking = new(TaskCreationOptions.RunContinuationsAsynchronously);
		CancellationToken seenToken = default;

		KeyboardInteractiveAuthentication authentication = new(async (_, token) =>
		{
			seenToken = token;
			asking.SetResult();
			await Task.Delay(Timeout.Infinite, token);

			return null;
		});

		SshConnectionOptions options = Options(oracle, authentication, connectTimeout: TimeSpan.FromSeconds(120));
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);

		Task<SshConnection<SshClient>> connecting = ConnectAsync(options, cancel.Token);
		await asking.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.CancellationToken);

		Stopwatch watch = Stopwatch.StartNew();
		await cancel.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(() => connecting);

		Assert.IsLessThan(TimeSpan.FromSeconds(10), watch.Elapsed, "canceling did not end the wait for the person");
		Assert.IsTrue(await TestWait.UntilAsync(() => seenToken.IsCancellationRequested, TimeSpan.FromSeconds(10)), "the responder was not told that nobody waits for it any more");
		Assert.IsTrue(await oracle.WaitForDisconnectsAsync(1, TimeSpan.FromSeconds(10)), "the connection to the server was not closed");
		Assert.DoesNotContain(static e => e.Event == "answer", oracle.ReadEvents());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_time_that_a_person_needs_counts_toward_the_connect_timeout()
	{
		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(KeyboardInteractive(Round(string.Empty, string.Empty, new SshOraclePrompt("Password: ", false, Secret)))));
		CancellationToken seenToken = default;

		KeyboardInteractiveAuthentication authentication = new(async (_, token) =>
		{
			seenToken = token;
			await Task.Delay(Timeout.Infinite, token);

			return null;
		});

		Stopwatch watch = Stopwatch.StartNew();
		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => ConnectAsync(Options(oracle, authentication, connectTimeout: TimeSpan.FromSeconds(2)), TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.ConnectTimeout, failure.Reason);
		Assert.IsLessThan(TimeSpan.FromSeconds(30), watch.Elapsed);
		Assert.IsTrue(await TestWait.UntilAsync(() => seenToken.IsCancellationRequested, TimeSpan.FromSeconds(10)), "the responder was not told that the attempt was over");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_is_not_the_pinned_one_is_asked_nothing_and_hears_nothing()
	{
		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(KeyboardInteractive(Round(string.Empty, string.Empty, new SshOraclePrompt("Password: ", false, Secret)))));
		List<KeyboardInteractiveRequest> seen = [];

		SshConnectionOptions options = Options(oracle, Responding(seen, [Secret]), pins: ["SHA256:" + new string('A', 43)]);

		await Assert.ThrowsAsync<SshHostKeyVerificationException>(() => ConnectAsync(options, TestContext.CancellationToken));

		Assert.IsTrue(await oracle.WaitForDisconnectsAsync(1, TimeSpan.FromSeconds(10)), "the server never saw the connection end");
		Assert.IsEmpty(seen, "a person must not be asked for a secret on behalf of a server whose identity is not established");
		Assert.IsEmpty(oracle.ReadEvents().Where(static e => e.Event is "query" or "answer"));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task One_login_serves_several_connections_and_numbers_the_rounds_from_one_each_time()
	{
		await using SshOracleFixture oracle = await Integration.RequireAsync(() => SshOracleFixture.StartAsync(KeyboardInteractive(Round(string.Empty, string.Empty, new SshOraclePrompt("Password: ", false, Secret)))));
		List<KeyboardInteractiveRequest> seen = [];
		SshConnectionOptions options = Options(oracle, Responding(seen, [Secret], [Secret]));

		using (SshConnection<SshClient> first = await ConnectAsync(options, TestContext.CancellationToken))
			Assert.IsTrue(first.Client.IsConnected);

		using (SshConnection<SshClient> second = await ConnectAsync(options, TestContext.CancellationToken))
			Assert.IsTrue(second.Client.IsConnected);

		CollectionAssert.AreEqual(new[] { 1, 1 }, seen.Select(static request => request.Round).ToArray());
	}

	/// <summary>A login whose responder gives the answers of each round (the list of a round is the answer to the questions of that round) and records what it was asked.</summary>
	private static KeyboardInteractiveAuthentication Responding(List<KeyboardInteractiveRequest> seen, params string[][] answersOfRounds)
	{
		return new KeyboardInteractiveAuthentication((request, _) =>
		{
			seen.Add(request);

			return ValueTask.FromResult<IReadOnlyList<string>?>(request.Round <= answersOfRounds.Length ? answersOfRounds[request.Round - 1] : null);
		});
	}

	/// <summary>A context that keeps everything that is posted to it and never runs it, like a window thread that is blocked.</summary>
	private sealed class NeverRunsContext : SynchronizationContext
	{
		public override void Post(SendOrPostCallback d, object? state)
		{
		}

		public override void Send(SendOrPostCallback d, object? state)
		{
		}
	}
}
