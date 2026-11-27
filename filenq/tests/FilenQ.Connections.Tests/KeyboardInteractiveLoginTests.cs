// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Runtime.CompilerServices;
using FilenQ.Connections.Ssh;
using Renci.SshNet.Common;

namespace FilenQ.Connections.Tests;

/// <summary>
/// The rules for the questions of an SSH server, without a server: the rounds of questions are built as the SSH library builds them and put to the login. What the server asks is not
/// trusted (limits, cleaned texts), what the person answers is not kept or told, and a login that is over asks nobody anything.
/// </summary>
[TestClass]
public sealed class KeyboardInteractiveLoginTests
{
	private const string Canary = "canary-answer-7f3a91c2";

	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	public void The_responder_gets_the_cleaned_round_and_its_answers_are_put_in_the_questions()
	{
		List<KeyboardInteractiveRequest> seen = [];
		using KeyboardInteractiveLogin login = new(Answering(seen, "pw", "123456"), CancellationToken.None);
		AuthenticationPromptEventArgs round = Round("Hello\u202E there\u0007", ("Password: ", false), ("Code\u200B: ", true));

		login.Answer(round);

		KeyboardInteractiveRequest request = Assert.ContainsSingle(seen);
		Assert.AreEqual(1, request.Round);
		Assert.AreEqual("Hello there", request.Instruction);
		CollectionAssert.AreEqual(new[] { new KeyboardInteractivePrompt("Password: ", false), new KeyboardInteractivePrompt("Code: ", true) }, request.Prompts.ToArray());
		Assert.AreEqual("pw", round.Prompts[0].Response);
		Assert.AreEqual("123456", round.Prompts[1].Response);
	}

	[TestMethod]
	public void The_texts_are_cut_at_the_limits()
	{
		List<KeyboardInteractiveRequest> seen = [];
		using KeyboardInteractiveLogin login = new(Answering(seen, "x"), CancellationToken.None);

		login.Answer(Round(new string('i', 10_000), (new string('p', 5_000), false)));

		KeyboardInteractiveRequest request = Assert.ContainsSingle(seen);
		Assert.AreEqual(KeyboardInteractiveAuthentication.MaxInstructionLength, request.Instruction.Length);
		Assert.AreEqual(KeyboardInteractiveAuthentication.MaxPromptLength, request.Prompts[0].Text.Length);
		Assert.EndsWith("\u2026", request.Instruction, StringComparison.Ordinal);
		Assert.EndsWith("\u2026", request.Prompts[0].Text, StringComparison.Ordinal);
	}

	[TestMethod]
	public void Rounds_are_numbered_from_one_and_count_up()
	{
		List<KeyboardInteractiveRequest> seen = [];
		using KeyboardInteractiveLogin login = new(Answering(seen, "x"), CancellationToken.None);

		for (int round = 0; round < 3; round++)
			login.Answer(Round(string.Empty, ("Password: ", false)));

		CollectionAssert.AreEqual(new[] { 1, 2, 3 }, seen.Select(static request => request.Round).ToArray());
	}

	[TestMethod]
	public void The_most_that_is_allowed_is_accepted()
	{
		List<KeyboardInteractiveRequest> seen = [];
		using KeyboardInteractiveLogin login = new(AnsweringEverything(seen), CancellationToken.None);

		for (int round = 0; round < KeyboardInteractiveAuthentication.MaxRounds; round++)
			login.Answer(Round(string.Empty, [.. Enumerable.Range(0, KeyboardInteractiveAuthentication.MaxPrompts).Select(static i => ($"Question {i}: ", false))]));

		Assert.HasCount(KeyboardInteractiveAuthentication.MaxRounds, seen);
		Assert.IsTrue(seen.All(static request => request.Prompts.Count == KeyboardInteractiveAuthentication.MaxPrompts));
	}

	[TestMethod]
	public void A_round_beyond_the_limit_stops_the_login_and_is_not_put_to_the_responder()
	{
		List<KeyboardInteractiveRequest> seen = [];
		using KeyboardInteractiveLogin login = new(Answering(seen, "x"), CancellationToken.None);

		for (int round = 0; round < KeyboardInteractiveAuthentication.MaxRounds; round++)
			login.Answer(Round(string.Empty, ("Password: ", false)));

		SshConnectionFailedException failure = Assert.ThrowsExactly<SshConnectionFailedException>(() => login.Answer(Round(string.Empty, ("Password: ", false))));

		Assert.AreEqual(SshConnectionFailureReason.ConnectionFailed, failure.Reason);
		Assert.HasCount(KeyboardInteractiveAuthentication.MaxRounds, seen);
	}

	[TestMethod]
	public void More_questions_than_the_limit_stop_the_login_before_the_responder_is_asked()
	{
		List<KeyboardInteractiveRequest> seen = [];
		using KeyboardInteractiveLogin login = new(AnsweringEverything(seen), CancellationToken.None);
		AuthenticationPromptEventArgs round = Round(string.Empty, [.. Enumerable.Range(0, KeyboardInteractiveAuthentication.MaxPrompts + 1).Select(static i => ($"Question {i}: ", false))]);

		SshConnectionFailedException failure = Assert.ThrowsExactly<SshConnectionFailedException>(() => login.Answer(round));

		Assert.AreEqual(SshConnectionFailureReason.ConnectionFailed, failure.Reason);
		Assert.IsEmpty(seen);
		Assert.IsTrue(round.Prompts.All(static prompt => prompt.Response is null), "no question was answered");
	}

	[TestMethod]
	public void No_answer_stops_the_login_and_leaves_the_questions_unanswered()
	{
		using KeyboardInteractiveLogin login = new((_, _) => ValueTask.FromResult<IReadOnlyList<string>?>(null), CancellationToken.None);
		AuthenticationPromptEventArgs round = Round(string.Empty, ("Password: ", false));

		SshConnectionFailedException failure = Assert.ThrowsExactly<SshConnectionFailedException>(() => login.Answer(round));

		Assert.AreEqual(SshConnectionFailureReason.AuthenticationFailed, failure.Reason);
		Assert.IsNull(round.Prompts[0].Response);
	}

	[TestMethod]
	[DataRow(0)]
	[DataRow(2)]
	[DataRow(5)]
	public void A_wrong_number_of_answers_stops_the_login_and_the_answers_are_not_repeated(int given)
	{
		string[] answers = [.. Enumerable.Repeat(Canary, given)];
		using KeyboardInteractiveLogin login = new((_, _) => ValueTask.FromResult<IReadOnlyList<string>?>(answers), CancellationToken.None);
		AuthenticationPromptEventArgs round = Round(string.Empty, ("Password: ", false));

		SshConnectionFailedException failure = Assert.ThrowsExactly<SshConnectionFailedException>(() => login.Answer(round));

		Assert.AreEqual(SshConnectionFailureReason.AuthenticationFailed, failure.Reason);
		Assert.DoesNotContain(Canary, failure.ToString(), StringComparison.Ordinal);
		Assert.IsNull(round.Prompts[0].Response, "an answer that does not fit the questions must not be sent");
	}

	[TestMethod]
	public void A_responder_that_fails_stops_the_login_and_only_the_kind_of_failure_is_named()
	{
		InvalidOperationException cause = new($"the code {Canary} was refused");
		using KeyboardInteractiveLogin login = new((_, _) => throw cause, CancellationToken.None);

		SshConnectionFailedException failure = Assert.ThrowsExactly<SshConnectionFailedException>(() => login.Answer(Round(string.Empty, ("Password: ", false))));

		Assert.AreEqual(SshConnectionFailureReason.AuthenticationFailed, failure.Reason);
		Assert.Contains(nameof(InvalidOperationException), failure.Message, StringComparison.Ordinal);
		Assert.DoesNotContain(Canary, failure.Message, StringComparison.Ordinal);
		Assert.AreSame(cause, failure.InnerException);
	}

	[TestMethod]
	public void A_responder_that_fails_asynchronously_stops_the_login_too()
	{
		using KeyboardInteractiveLogin login = new(async (_, token) =>
		{
			await Task.Delay(10, token);
			throw new FormatException("late");
		}, CancellationToken.None);

		SshConnectionFailedException failure = Assert.ThrowsExactly<SshConnectionFailedException>(() => login.Answer(Round(string.Empty, ("Password: ", false))));

		Assert.AreEqual(SshConnectionFailureReason.AuthenticationFailed, failure.Reason);
		Assert.IsInstanceOfType<FormatException>(failure.InnerException);
	}

	[TestMethod]
	public void A_null_answer_is_sent_as_an_empty_answer()
	{
		using KeyboardInteractiveLogin login = new((_, _) => ValueTask.FromResult<IReadOnlyList<string>?>(new string[] { null! }), CancellationToken.None);
		AuthenticationPromptEventArgs round = Round(string.Empty, ("Password: ", false));

		login.Answer(round);

		Assert.AreEqual(string.Empty, round.Prompts[0].Response);
	}

	[TestMethod]
	public void A_round_that_only_informs_is_put_to_the_responder_with_no_questions()
	{
		List<KeyboardInteractiveRequest> seen = [];
		using KeyboardInteractiveLogin login = new(AnsweringEverything(seen), CancellationToken.None);

		login.Answer(Round("Your password expires in 3 days."));

		KeyboardInteractiveRequest request = Assert.ContainsSingle(seen);
		Assert.AreEqual("Your password expires in 3 days.", request.Instruction);
		Assert.IsEmpty(request.Prompts);
	}

	[TestMethod]
	public async Task Ending_the_login_cancels_a_responder_that_is_waiting_and_ends_the_round()
	{
		TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
		CancellationToken seenToken = default;

		using KeyboardInteractiveLogin login = new(async (_, token) =>
		{
			seenToken = token;
			started.SetResult();
			await Task.Delay(Timeout.Infinite, token);

			return null;
		}, CancellationToken.None);

		Task<SshConnectionFailedException> waiting = Task.Run(() => Assert.ThrowsExactly<SshConnectionFailedException>(() => login.Answer(Round(string.Empty, ("Password: ", false)))), TestContext.CancellationToken);

		await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.CancellationToken);
		Assert.IsFalse(seenToken.IsCancellationRequested, "the person has not been asked in vain");

		login.Dispose();

		SshConnectionFailedException failure = await waiting.WaitAsync(TimeSpan.FromSeconds(10), TestContext.CancellationToken);

		Assert.AreEqual(SshConnectionFailureReason.AuthenticationFailed, failure.Reason);
		Assert.Contains("was stopped while", failure.Message, StringComparison.Ordinal, "an end that the login asked for is described as that, not as a failure of the responder");
		Assert.IsTrue(seenToken.IsCancellationRequested, "the responder must be told that nobody waits for it any more");
	}

	[TestMethod]
	public async Task A_responder_that_takes_no_notice_of_its_token_does_not_keep_the_thread_after_the_login_ended()
	{
		TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource finish = new(TaskCreationOptions.RunContinuationsAsynchronously);

		using KeyboardInteractiveLogin login = new(async (_, _) =>
		{
			started.SetResult();
			await finish.Task;

			throw new InvalidOperationException("ends in a failure that nobody is waiting for");
		}, CancellationToken.None);

		Task<SshConnectionFailedException> waiting = Task.Run(() => Assert.ThrowsExactly<SshConnectionFailedException>(() => login.Answer(Round(string.Empty, ("Password: ", false)))), TestContext.CancellationToken);

		await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.CancellationToken);
		login.Dispose();

		// The responder is still waiting, and the thread that asked it is free again.
		SshConnectionFailedException failure = await waiting.WaitAsync(TimeSpan.FromSeconds(10), TestContext.CancellationToken);

		Assert.AreEqual(SshConnectionFailureReason.AuthenticationFailed, failure.Reason);
		Assert.IsFalse(finish.Task.IsCompleted);

		finish.SetResult();
	}

	[TestMethod]
	public async Task A_responder_that_fails_after_it_was_abandoned_leaves_no_failure_unobserved()
	{
		string marker = $"abandoned-{Guid.NewGuid():N}";
		int reported = 0;

		void OnUnobserved(object? sender, UnobservedTaskExceptionEventArgs e)
		{
			if (e.Exception.ToString().Contains(marker, StringComparison.Ordinal))
				Interlocked.Exchange(ref reported, 1);
		}

		TaskScheduler.UnobservedTaskException += OnUnobserved;

		try
		{
			TaskCompletionSource finish = await AbandonAResponderAsync();

			finish.SetException(new InvalidOperationException(marker));

			// The failed task is garbage now, and a task whose failure nobody asked for reports it when it is finalized.
			await Task.Delay(100, TestContext.CancellationToken);

			for (int pass = 0; pass < 3; pass++)
			{
				GC.Collect();
				GC.WaitForPendingFinalizers();
			}

			Assert.AreEqual(0, Volatile.Read(ref reported), "the failure of a responder that nobody waits for must have been observed");
		}
		finally
		{
			TaskScheduler.UnobservedTaskException -= OnUnobserved;
		}
	}

	/// <summary>Leaves a responder that goes on after the login that asked it has ended; kept out of line so that nothing here holds on to what the responder returns.</summary>
	[MethodImpl(MethodImplOptions.NoInlining)]
	private async Task<TaskCompletionSource> AbandonAResponderAsync()
	{
		TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource finish = new(TaskCreationOptions.RunContinuationsAsynchronously);

		KeyboardInteractiveLogin login = new(async (_, _) =>
		{
			started.SetResult();
			await finish.Task;

			return null;
		}, CancellationToken.None);

		Task<SshConnectionFailedException> waiting = Task.Run(() => Assert.ThrowsExactly<SshConnectionFailedException>(() => login.Answer(Round(string.Empty, ("Password: ", false)))), TestContext.CancellationToken);

		await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.CancellationToken);
		login.Dispose();

		_ = await waiting.WaitAsync(TimeSpan.FromSeconds(10), TestContext.CancellationToken);

		return finish;
	}

	[TestMethod]
	public async Task The_token_of_the_connection_is_the_token_of_the_responder()
	{
		using CancellationTokenSource connect = new();
		TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);

		using KeyboardInteractiveLogin login = new(async (_, token) =>
		{
			started.SetResult();
			await Task.Delay(Timeout.Infinite, token);

			return null;
		}, connect.Token);

		Task<SshConnectionFailedException> waiting = Task.Run(() => Assert.ThrowsExactly<SshConnectionFailedException>(() => login.Answer(Round(string.Empty, ("Password: ", false)))), TestContext.CancellationToken);

		await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.CancellationToken);
		await connect.CancelAsync();

		SshConnectionFailedException failure = await waiting.WaitAsync(TimeSpan.FromSeconds(10), TestContext.CancellationToken);

		Assert.AreEqual(SshConnectionFailureReason.AuthenticationFailed, failure.Reason);
		Assert.Contains("was stopped while", failure.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void A_round_that_arrives_after_the_login_ended_is_not_put_to_anyone()
	{
		List<KeyboardInteractiveRequest> seen = [];
		KeyboardInteractiveLogin login = new(AnsweringEverything(seen), CancellationToken.None);
		login.Dispose();
		login.Dispose();

		SshConnectionFailedException failure = Assert.ThrowsExactly<SshConnectionFailedException>(() => login.Answer(Round(string.Empty, ("Password: ", false))));

		Assert.AreEqual(SshConnectionFailureReason.AuthenticationFailed, failure.Reason);
		Assert.Contains("stopped before the server asked", failure.Message, StringComparison.Ordinal, "the refusal is the login's own, not a failure that came from using what was disposed");
		Assert.IsEmpty(seen);
	}

	[TestMethod]
	public void A_round_is_required()
	{
		using KeyboardInteractiveLogin login = new(AnsweringEverything([]), CancellationToken.None);

		Assert.ThrowsExactly<ArgumentNullException>(() => login.Answer(null!));
	}

	[TestMethod]
	public async Task The_login_is_a_keyboard_interactive_method_and_a_canceled_token_prepares_nothing()
	{
		int asked = 0;
		KeyboardInteractiveAuthentication authentication = new((_, _) =>
		{
			asked++;

			return ValueTask.FromResult<IReadOnlyList<string>?>([]);
		});

		using PreparedAuthentication prepared = await authentication.PrepareAsync("user", TestContext.CancellationToken);

		Assert.HasCount(1, prepared.Methods);
		Assert.AreEqual("keyboard-interactive", prepared.Method.Name);
		Assert.AreEqual("keyboard-interactive", authentication.WireName);
		Assert.AreEqual(0, asked, "preparing the login asks nothing");

		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(async () => await authentication.PrepareAsync("user", canceled.Token));
	}

	[TestMethod]
	public void A_responder_is_required()
		=> Assert.ThrowsExactly<ArgumentNullException>(() => _ = new KeyboardInteractiveAuthentication(null!));

	private static AuthenticationPromptEventArgs Round(string instruction, params (string Text, bool Echo)[] prompts)
		=> new("user", instruction, "en", [.. prompts.Select(static (prompt, index) => new AuthenticationPrompt(index, prompt.Echo, prompt.Text))]);

	/// <summary>Answers every round with the given answers and records what it was asked.</summary>
	private static Func<KeyboardInteractiveRequest, CancellationToken, ValueTask<IReadOnlyList<string>?>> Answering(List<KeyboardInteractiveRequest> seen, params string[] answers)
	{
		return (request, _) =>
		{
			seen.Add(request);

			return ValueTask.FromResult<IReadOnlyList<string>?>(answers.Length == request.Prompts.Count ? answers : [.. request.Prompts.Select(static _ => "answer")]);
		};
	}

	/// <summary>Answers every question of every round with the same text and records what it was asked.</summary>
	private static Func<KeyboardInteractiveRequest, CancellationToken, ValueTask<IReadOnlyList<string>?>> AnsweringEverything(List<KeyboardInteractiveRequest> seen)
	{
		return (request, _) =>
		{
			seen.Add(request);

			return ValueTask.FromResult<IReadOnlyList<string>?>([.. request.Prompts.Select(static _ => "answer")]);
		};
	}
}
