// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;

namespace FilenQ.Remote.Tests;

/// <summary>What is remembered of a failed connection, for how long, and how much. Pure logic: a manual clock, no server.</summary>
[TestClass]
public sealed class RemoteFailureMemoryTests
{
	private static readonly TimeSpan Window = TimeSpan.FromSeconds(3);

	private static RemoteTarget Target(string host)
		=> RemoteTarget.ForUrl(RemoteUrl.CreateSftp(host, 22, "alice"));

	[TestMethod]
	public void A_failure_is_remembered_until_the_window_has_passed()
	{
		ManualTimeProvider time = new();
		RemoteFailureMemory memory = new(Window, time);
		RemoteTarget target = Target("server.example");
		IOException failure = new("refused");

		Assert.IsNull(memory.GetRecent(target), "nothing is remembered before a failure");

		memory.Record(target, failure);

		Assert.AreSame(failure, memory.GetRecent(target));

		time.Advance(Window - TimeSpan.FromMilliseconds(1));

		Assert.AreSame(failure, memory.GetRecent(target), "just before the end of the window");

		time.Advance(TimeSpan.FromMilliseconds(1));

		Assert.IsNull(memory.GetRecent(target), "at the end of the window it is forgotten");
		Assert.IsNull(memory.GetRecent(target), "and stays forgotten");
	}

	[TestMethod]
	public void Logins_are_remembered_apart()
	{
		RemoteFailureMemory memory = new(Window, new ManualTimeProvider());
		RemoteTarget first = Target("one.example");
		RemoteTarget second = Target("two.example");
		IOException failure = new("refused");

		memory.Record(first, failure);

		Assert.AreSame(failure, memory.GetRecent(first));
		Assert.IsNull(memory.GetRecent(second));
		Assert.AreSame(failure, memory.GetRecent(Target("one.example")), "a login is the same login whichever object names it");
	}

	[TestMethod]
	public void Logins_that_differ_only_in_the_case_of_the_user_name_are_remembered_apart()
	{
		RemoteFailureMemory memory = new(Window, new ManualTimeProvider());
		RemoteTarget upper = RemoteTarget.ForUrl(RemoteUrl.CreateSftp("server.example", 22, "Alice"));
		RemoteTarget lower = RemoteTarget.ForUrl(RemoteUrl.CreateSftp("server.example", 22, "alice"));
		IOException failure = new("refused");

		memory.Record(upper, failure);

		Assert.AreSame(failure, memory.GetRecent(upper));
		Assert.IsNull(memory.GetRecent(lower), "two accounts of a server that tells the case apart");
	}

	[TestMethod]
	public void A_new_failure_replaces_the_old_one_and_starts_the_window_again()
	{
		ManualTimeProvider time = new();
		RemoteFailureMemory memory = new(Window, time);
		RemoteTarget target = Target("server.example");
		IOException first = new("first");
		TimeoutException second = new("second");

		memory.Record(target, first);
		time.Advance(TimeSpan.FromSeconds(2));
		memory.Record(target, second);
		time.Advance(TimeSpan.FromSeconds(2));

		Assert.AreSame(second, memory.GetRecent(target), "two seconds after the second failure, four after the first");

		time.Advance(TimeSpan.FromSeconds(1));

		Assert.IsNull(memory.GetRecent(target));
	}

	[TestMethod]
	public void A_failure_that_is_forgotten_is_gone_and_the_others_stay()
	{
		RemoteFailureMemory memory = new(Window, new ManualTimeProvider());
		RemoteTarget first = Target("one.example");
		RemoteTarget second = Target("two.example");
		IOException failure = new("refused");

		memory.Record(first, failure);
		memory.Record(second, failure);
		memory.Forget(first);
		memory.Forget(Target("never.example"));

		Assert.IsNull(memory.GetRecent(first));
		Assert.AreSame(failure, memory.GetRecent(second));
	}

	[TestMethod]
	public void The_logins_that_are_remembered_are_bounded_and_the_oldest_goes_first()
	{
		ManualTimeProvider time = new();
		RemoteFailureMemory memory = new(Window, time);
		IOException failure = new("refused");

		for (int i = 0; i < RemoteFailureMemory.MaxLogins; i++)
		{
			memory.Record(Target($"host{i}.example"), failure);
			time.Advance(TimeSpan.FromMilliseconds(1));
		}

		Assert.AreSame(failure, memory.GetRecent(Target("host0.example")), "the memory is full and nothing was lost yet");

		memory.Record(Target("one-more.example"), failure);

		Assert.IsNull(memory.GetRecent(Target("host0.example")), "the one that was remembered longest ago makes room");
		Assert.AreSame(failure, memory.GetRecent(Target("host1.example")));
		Assert.AreSame(failure, memory.GetRecent(Target($"host{RemoteFailureMemory.MaxLogins - 1}.example")));
		Assert.AreSame(failure, memory.GetRecent(Target("one-more.example")));

		memory.Record(Target("host30.example"), failure);

		Assert.AreSame(failure, memory.GetRecent(Target("host1.example")), "a login that is remembered again takes no room from the others");
		Assert.AreSame(failure, memory.GetRecent(Target("host30.example")));
	}

	[TestMethod]
	public void A_memory_full_of_failures_that_are_too_old_takes_a_new_one()
	{
		ManualTimeProvider time = new();
		RemoteFailureMemory memory = new(Window, time);
		IOException failure = new("refused");

		for (int i = 0; i < RemoteFailureMemory.MaxLogins; i++)
			memory.Record(Target($"old{i}.example"), failure);

		time.Advance(Window);
		memory.Record(Target("new.example"), failure);

		Assert.AreSame(failure, memory.GetRecent(Target("new.example")));
		Assert.IsNull(memory.GetRecent(Target("old0.example")));
		Assert.IsNull(memory.GetRecent(Target("old1.example")), "what is too old is not returned, whether it was dropped or not");
	}

	[TestMethod]
	public void Logins_with_the_same_name_that_are_not_the_same_login_are_remembered_apart()
	{
		SshEndpoint first = new() { Id = Guid.NewGuid(), Host = "one.example", Port = 22, UserName = "alice", Authentication = SshAuthMethod.Password };
		SshEndpoint second = new() { Id = Guid.NewGuid(), Host = "two.example", Port = 22, UserName = "alice", Authentication = SshAuthMethod.Password };
		HostProfile profile = new() { Id = Guid.NewGuid(), Name = "web", Address = "one.example", Endpoints = [first, second] };
		RemoteTarget one = RemoteTarget.ForProfile(profile, first);
		RemoteTarget two = RemoteTarget.ForProfile(profile, second);
		RemoteFailureMemory memory = new(Window, new ManualTimeProvider());
		IOException failure = new("refused");

		Assert.AreEqual(one.DisplayName, two.DisplayName, "both are called the same in a list");
		Assert.AreNotEqual(one.Key, two.Key);

		memory.Record(one, failure);

		Assert.AreSame(failure, memory.GetRecent(one));
		Assert.IsNull(memory.GetRecent(two));
	}

	[TestMethod]
	public void The_window_must_be_more_than_nothing_and_at_most_the_longest()
	{
		Assert.Throws<ArgumentOutOfRangeException>(() => new RemoteFailureMemory(TimeSpan.Zero));
		Assert.Throws<ArgumentOutOfRangeException>(() => new RemoteFailureMemory(TimeSpan.FromSeconds(-1)));
		Assert.Throws<ArgumentOutOfRangeException>(() => new RemoteFailureMemory(RemoteFailureMemory.MaxWindow + TimeSpan.FromTicks(1)));

		RemoteFailureMemory longest = new(RemoteFailureMemory.MaxWindow);
		RemoteFailureMemory shortest = new(TimeSpan.FromTicks(1));

		Assert.IsNull(longest.GetRecent(Target("server.example")));
		Assert.IsNull(shortest.GetRecent(Target("server.example")));
	}

	[TestMethod]
	public void Arguments_are_checked()
	{
		RemoteFailureMemory memory = new(Window);
		RemoteTarget target = Target("server.example");

		Assert.Throws<ArgumentNullException>(() => memory.Record(null!, new IOException()));
		Assert.Throws<ArgumentNullException>(() => memory.Record(target, null!));
		Assert.Throws<ArgumentNullException>(() => memory.GetRecent(null!));
		Assert.Throws<ArgumentNullException>(() => memory.Forget(null!));
	}

	[TestMethod]
	public async Task Many_threads_may_use_it_at_the_same_time()
	{
		RemoteFailureMemory memory = new(Window);
		IOException failure = new("refused");

		await Task.WhenAll(Enumerable.Range(0, 8).Select(worker => Task.Run(
			() =>
			{
				for (int i = 0; i < 2000; i++)
				{
					RemoteTarget target = Target($"host{(worker * 31) + (i % 97)}.example");

					memory.Record(target, failure);
					_ = memory.GetRecent(target);

					if (i % 7 == 0)
						memory.Forget(target);
				}
			},
			TestContext.CancellationToken)));

		Assert.IsNull(memory.GetRecent(Target("never.example")));
	}

	public TestContext TestContext { get; set; } = null!;
}
