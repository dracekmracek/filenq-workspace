// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Sftp;

internal static class TaskWaiting
{
	/// <summary>
	/// Waits for <paramref name="task"/> and returns its result, but ends with <see cref="OperationCanceledException"/> as soon as
	/// <paramref name="cancellationToken"/> is canceled, whether or not the task has noticed. The task is left to finish on its own; a failure of it
	/// after the wait was given up is observed, so that it does not turn up later as an unobserved task exception.
	/// </summary>
	public static async Task<T> WaitUnlessCanceledAsync<T>(this Task<T> task, CancellationToken cancellationToken)
	{
		try
		{
			return await task.WaitAsync(cancellationToken).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			Observe(task);
			throw;
		}
	}

	/// <inheritdoc cref="WaitUnlessCanceledAsync{T}(Task{T}, CancellationToken)"/>
	public static async Task WaitUnlessCanceledAsync(this Task task, CancellationToken cancellationToken)
	{
		try
		{
			await task.WaitAsync(cancellationToken).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			Observe(task);
			throw;
		}
	}

	/// <summary>Marks a failure of <paramref name="task"/>, whenever it happens, as seen, for a task that nobody awaits any more.</summary>
	public static void Observe(Task task)
	{
		_ = task.ContinueWith(
			static finished => _ = finished.Exception,
			CancellationToken.None,
			TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
			TaskScheduler.Default);
	}
}
