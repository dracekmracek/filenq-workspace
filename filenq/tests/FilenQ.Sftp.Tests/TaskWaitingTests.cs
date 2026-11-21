// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Runtime.CompilerServices;

namespace FilenQ.Sftp.Tests;

[TestClass]
public sealed class TaskWaitingTests
{
	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[Timeout(10_000)]
	public async Task The_result_of_a_task_that_finishes_is_returned()
	{
		TaskCompletionSource<int> source = new(TaskCreationOptions.RunContinuationsAsynchronously);
		using CancellationTokenSource cancel = new();

		Task<int> wait = source.Task.WaitUnlessCanceledAsync(cancel.Token);
		source.SetResult(42);

		Assert.AreEqual(42, await wait);
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task The_failure_of_a_task_is_thrown_as_it_is()
	{
		TaskCompletionSource<int> source = new(TaskCreationOptions.RunContinuationsAsynchronously);
		using CancellationTokenSource cancel = new();

		Task<int> wait = source.Task.WaitUnlessCanceledAsync(cancel.Token);
		source.SetException(new IOException("its own"));

		IOException failure = await Assert.ThrowsAsync<IOException>(() => wait);
		Assert.AreEqual("its own", failure.Message);
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task A_cancellation_ends_the_wait_at_once_while_the_task_goes_on()
	{
		TaskCompletionSource<int> source = new(TaskCreationOptions.RunContinuationsAsynchronously);
		using CancellationTokenSource cancel = new();

		Task<int> wait = source.Task.WaitUnlessCanceledAsync(cancel.Token);
		Assert.IsFalse(wait.IsCompleted);

		await cancel.CancelAsync();
		await Assert.ThrowsAsync<OperationCanceledException>(() => wait);

		Assert.IsFalse(source.Task.IsCompleted, "the task itself was not touched");

		// It ends later, however it ends: nobody waits for it, and nothing may come of it.
		source.SetException(new IOException("much later"));
		await Task.Yield();
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task A_cancellation_ends_the_wait_for_a_task_without_a_result_too()
	{
		TaskCompletionSource source = new(TaskCreationOptions.RunContinuationsAsynchronously);
		using CancellationTokenSource cancel = new();

		Task wait = ((Task)source.Task).WaitUnlessCanceledAsync(cancel.Token);

		await cancel.CancelAsync();
		await Assert.ThrowsAsync<OperationCanceledException>(() => wait);

		Assert.IsFalse(source.Task.IsCompleted);
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task A_result_that_is_ready_is_not_hidden_by_a_token_that_is_canceled()
	{
		using CancellationTokenSource cancel = new();
		await cancel.CancelAsync();

		Assert.AreEqual(7, await Task.FromResult(7).WaitUnlessCanceledAsync(cancel.Token));
		await ((Task)Task.CompletedTask).WaitUnlessCanceledAsync(cancel.Token);
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task A_task_that_is_canceled_by_the_same_token_ends_the_wait_with_that_cancellation()
	{
		using CancellationTokenSource cancel = new();
		Task<int> task = Task.Delay(Timeout.InfiniteTimeSpan, cancel.Token).ContinueWith(static _ => 1, TaskScheduler.Default);

		Task<int> wait = task.WaitUnlessCanceledAsync(cancel.Token);
		await cancel.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(() => wait);
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task A_task_that_fails_after_the_wait_was_canceled_leaves_no_exception_unobserved()
	{
		List<string> unobserved = [];

		void Record(object? sender, UnobservedTaskExceptionEventArgs e)
		{
			lock (unobserved)
				unobserved.AddRange(e.Exception.InnerExceptions.Select(static inner => inner.Message));
		}

		TaskScheduler.UnobservedTaskException += Record;

		try
		{
			await CancelTheWaitAndFailTheTaskLaterAsync();

			for (int round = 0; round < 3; round++)
			{
				GC.Collect();
				GC.WaitForPendingFinalizers();
			}
		}
		finally
		{
			TaskScheduler.UnobservedTaskException -= Record;
		}

		lock (unobserved)
			Assert.DoesNotContain("the connection broke much later", unobserved);
	}

	// Its own method so that none of its tasks is still referenced when the collection runs.
	[MethodImpl(MethodImplOptions.NoInlining)]
	private static async Task CancelTheWaitAndFailTheTaskLaterAsync()
	{
		TaskCompletionSource<int> source = new(TaskCreationOptions.RunContinuationsAsynchronously);
		using CancellationTokenSource cancel = new();

		Task<int> wait = source.Task.WaitUnlessCanceledAsync(cancel.Token);
		await cancel.CancelAsync();
		await Assert.ThrowsAsync<OperationCanceledException>(() => wait);

		source.SetException(new IOException("the connection broke much later"));
		await Task.Yield();
	}

	[TestMethod]
	[Timeout(10_000)]
	public async Task Observing_a_task_that_fails_before_or_after_is_harmless()
	{
		TaskCompletionSource later = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskWaiting.Observe(later.Task);
		TaskWaiting.Observe(Task.FromException(new IOException("already failed")));
		TaskWaiting.Observe(Task.CompletedTask);
		TaskWaiting.Observe(Task.FromCanceled(new CancellationToken(canceled: true)));

		later.SetException(new IOException("failed afterwards"));
		await Task.Yield();

		Assert.IsTrue(later.Task.IsFaulted);
	}
}
