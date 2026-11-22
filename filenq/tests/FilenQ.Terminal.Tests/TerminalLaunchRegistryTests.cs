// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Terminal.Tests;

/// <summary>
/// The terminals that a person asked for and that have not started. A tab that comes back from the saved tabs, or is duplicated, carries a token that is no longer
/// (or no longer only) here, and must connect nothing: these tests look that a token works once, and that nothing else works at all.
/// </summary>
[TestClass]
public sealed class TerminalLaunchRegistryTests
{
	[TestMethod]
	public void A_request_is_taken_once()
	{
		TerminalLaunchRegistry registry = new();
		string token = registry.Register();

		Assert.IsTrue(registry.TryConsume(token));
		Assert.IsFalse(registry.TryConsume(token), "the second tab with the same text finds it used");
	}

	[TestMethod]
	public void A_token_is_the_text_that_a_target_keeps_and_every_one_is_different()
	{
		TerminalLaunchRegistry registry = new();
		string[] tokens = [.. Enumerable.Range(0, TerminalLaunchRegistry.Capacity).Select(_ => registry.Register())];

		Assert.AreEqual(TerminalLaunchRegistry.Capacity, tokens.Distinct(StringComparer.Ordinal).Count());

		foreach (string token in tokens)
		{
			Assert.AreEqual(TerminalTarget.LaunchChars, token.Length);
			Assert.IsTrue(token.All(static c => c is >= '0' and <= '9' or >= 'a' and <= 'f'), token);
			Assert.AreEqual(token, new TerminalTarget(Guid.NewGuid(), Guid.NewGuid(), null, token).Launch, "a target keeps it");
		}
	}

	[TestMethod]
	public void What_was_never_registered_is_not_taken()
	{
		TerminalLaunchRegistry registry = new();
		_ = registry.Register();

		Assert.IsFalse(registry.TryConsume(null));
		Assert.IsFalse(registry.TryConsume(string.Empty));
		Assert.IsFalse(registry.TryConsume("0123456789abcdef0123456789abcdef"), "a token of the right form that nobody gave");
		Assert.IsFalse(registry.TryConsume("not a token"));
		Assert.IsFalse(new TerminalLaunchRegistry().TryConsume(registry.Register()), "a token of another registry (another process, or the one before a restart)");
	}

	[TestMethod]
	public void A_token_in_another_letter_case_is_not_the_token()
	{
		TerminalLaunchRegistry registry = new();
		string token = registry.Register();

		Assert.IsFalse(registry.TryConsume(token.ToUpperInvariant()));
		Assert.IsTrue(registry.TryConsume(token), "and the token is still there for its own tab");
	}

	[TestMethod]
	public void Taking_one_request_leaves_the_others()
	{
		TerminalLaunchRegistry registry = new();
		string first = registry.Register();
		string second = registry.Register();
		string third = registry.Register();

		Assert.IsTrue(registry.TryConsume(second));

		Assert.IsTrue(registry.TryConsume(third));
		Assert.IsTrue(registry.TryConsume(first));
	}

	[TestMethod]
	public void The_oldest_request_is_forgotten_when_there_are_more_than_the_registry_keeps()
	{
		TerminalLaunchRegistry registry = new();
		string oldest = registry.Register();
		string[] kept = [.. Enumerable.Range(0, TerminalLaunchRegistry.Capacity - 1).Select(_ => registry.Register())];

		// The registry is full now, and nothing was forgotten.
		string newest = registry.Register();

		Assert.IsFalse(registry.TryConsume(oldest), "the oldest one made room");

		foreach (string token in kept)
			Assert.IsTrue(registry.TryConsume(token));

		Assert.IsTrue(registry.TryConsume(newest));
	}

	[TestMethod]
	public void A_full_registry_forgets_one_request_for_each_new_one_and_a_taken_request_leaves_room()
	{
		TerminalLaunchRegistry registry = new();
		string[] first = [.. Enumerable.Range(0, TerminalLaunchRegistry.Capacity).Select(_ => registry.Register())];

		Assert.IsTrue(registry.TryConsume(first[10]));

		string added = registry.Register();

		// Room was left by the request that was taken, so that the oldest is still there.
		Assert.IsTrue(registry.TryConsume(first[0]), "nothing was forgotten while there was room");
		Assert.IsTrue(registry.TryConsume(added));

		string[] more = [.. Enumerable.Range(0, TerminalLaunchRegistry.Capacity).Select(_ => registry.Register())];

		Assert.IsFalse(registry.TryConsume(first[1]), "a registry that was filled again has forgotten the old ones");

		foreach (string token in more)
			Assert.IsTrue(registry.TryConsume(token));
	}

	[TestMethod]
	public void The_registry_of_the_process_is_one_that_works_for_everyone_who_asks_for_it()
	{
		TerminalLaunchRegistry taker = TerminalLaunchRegistry.Shared;
		string token = TerminalLaunchRegistry.Shared.Register();

		Assert.IsTrue(taker.TryConsume(token));
		Assert.IsFalse(TerminalLaunchRegistry.Shared.TryConsume(token));
	}

	[TestMethod]
	public async Task Requests_made_and_taken_at_the_same_time_are_each_taken_once()
	{
		TerminalLaunchRegistry registry = new();
		string[] tokens = [.. Enumerable.Range(0, TerminalLaunchRegistry.Capacity).Select(_ => registry.Register())];
		int taken = 0;

		Task[] workers =
		[
			.. Enumerable.Range(0, 8).Select(_ => Task.Run(
				() =>
				{
					foreach (string token in tokens)
					{
						if (registry.TryConsume(token))
							_ = Interlocked.Increment(ref taken);
					}
				},
				TestContext.CancellationToken)),
		];

		await Task.WhenAll(workers).WaitAsync(TimeSpan.FromSeconds(30), TestContext.CancellationToken);

		Assert.AreEqual(tokens.Length, taken, "eight threads asked for each token, and each token was given once");
	}

	[TestMethod]
	public void The_registry_keeps_sixty_four_requests_and_forgets_the_oldest_at_the_sixty_fifth()
	{
		Assert.AreEqual(64, TerminalLaunchRegistry.Capacity, "the number that the documentation of the type says");

		TerminalLaunchRegistry full = new();
		string[] fitting = [.. Enumerable.Range(0, 64).Select(_ => full.Register())];

		foreach (string token in fitting)
			Assert.IsTrue(full.TryConsume(token), "sixty-four requests all fit");

		TerminalLaunchRegistry over = new();
		string[] tokens = [.. Enumerable.Range(0, 65).Select(_ => over.Register())];

		Assert.IsFalse(over.TryConsume(tokens[0]), "the sixty-fifth made room by forgetting the oldest");

		foreach (string token in tokens.Skip(1))
			Assert.IsTrue(over.TryConsume(token), "and nothing else was forgotten");
	}

	[TestMethod]
	public void Every_position_of_a_token_is_random()
	{
		TerminalLaunchRegistry registry = new();
		string[] tokens = [.. Enumerable.Range(0, 48).Select(_ => registry.Register())];

		for (int position = 0; position < TerminalTarget.LaunchChars; position++)
		{
			int at = position;

			Assert.IsGreaterThan(1, tokens.Select(token => token[at]).Distinct().Count(), $"position {position} of 48 tokens takes more than one value");
		}
	}

	[TestMethod]
	public async Task Threads_that_register_and_take_in_turn_never_lose_a_request()
	{
		TerminalLaunchRegistry registry = new();
		int lost = 0;

		Task[] workers =
		[
			.. Enumerable.Range(0, 8).Select(_ => Task.Run(
				() =>
				{
					for (int round = 0; round < 20_000; round++)
					{
						if (!registry.TryConsume(registry.Register()))
							_ = Interlocked.Increment(ref lost);
					}
				},
				TestContext.CancellationToken)),
		];

		await Task.WhenAll(workers).WaitAsync(TimeSpan.FromSeconds(60), TestContext.CancellationToken);

		Assert.AreEqual(0, lost, "eight threads hold one request each at most, far fewer than the registry keeps, so none may be forgotten or damaged");
	}

	public TestContext TestContext { get; set; } = null!;
}
