// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Terminal;

/// <summary>
/// Lets one caller at a time run calls that wait for the network, on pool threads, and lets a caller go when it cancels while its call goes on.
/// The SSH library cannot interrupt a call that waits for the server (a send blocks without a timeout, see <c>docs/KNOWN_LIMITATIONS.md</c>, G2), so a
/// caller that stops waiting leaves its call running, and the next caller must not start before that call is over: the library's write buffer and its
/// lock are not made for two. The gate therefore stays closed until the call that was left behind has ended, however it ends.
/// </summary>
#pragma warning disable CA1001 // The semaphore is not disposed on purpose: it has no wait handle (nothing asks for one), and a call that was left behind releases it after the session is gone.
internal sealed class BlockingCallGate
#pragma warning restore CA1001
{
	private readonly SemaphoreSlim _gate = new(1, 1);

	/// <summary>Waits for the gate. A cancel while waiting leaves it as it was.</summary>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
	public async ValueTask<Turn> EnterAsync(CancellationToken cancellationToken)
	{
		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

		return new Turn(_gate);
	}

	/// <summary>The right to run calls, one after another. Disposing it gives the gate to the next caller, once no call of this turn is still running.</summary>
	internal sealed class Turn : IDisposable
	{
		private readonly SemaphoreSlim _gate;
		private Task? _leftBehind;
		private int _disposed;

		internal Turn(SemaphoreSlim gate)
			=> _gate = gate;

		/// <summary>
		/// Runs <paramref name="work"/> on a pool thread and returns when it ends. The work always starts, and so owns whatever it was given. A cancel
		/// returns the caller at once with the work still running (or still waiting for a thread): it must not touch anything that the caller may reuse, and
		/// it should look at the token before it begins, so that a cancel which comes while it waits for a thread stops it before anything is sent. After
		/// a cancel this turn runs nothing more.
		/// </summary>
		/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled before the work ended.</exception>
		public async Task RunAsync(Action work, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(work);

			if (_leftBehind is not null)
				throw new InvalidOperationException("A call of this turn was left behind.");

			Task running = Task.Run(work, CancellationToken.None);

			try
			{
				await running.WaitAsync(cancellationToken).ConfigureAwait(false);
			}
			catch (OperationCanceledException) when (!running.IsCompleted)
			{
				_leftBehind = running;

				throw;
			}
		}

		public void Dispose()
		{
			if (Interlocked.Exchange(ref _disposed, 1) is 1)
				return;

			Task? leftBehind = _leftBehind;

			if (leftBehind is null)
			{
				_ = _gate.Release();

				return;
			}

			// Whatever the call ends with, nobody awaits it any more: its failure is read here so that it does not surface as an unobserved task exception.
			_ = leftBehind.ContinueWith(
				static (task, gate) =>
				{
					_ = task.Exception;
					_ = ((SemaphoreSlim)gate!).Release();
				},
				_gate,
				CancellationToken.None,
				TaskContinuationOptions.ExecuteSynchronously,
				TaskScheduler.Default);
		}
	}
}
