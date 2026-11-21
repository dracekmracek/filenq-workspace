// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Sftp;

/// <summary>Why <see cref="TransferGuard"/> gave up a transfer that SSH.NET was still inside.</summary>
internal enum TransferAbandonReason
{
	/// <summary>Nothing moved for longer than the stall limit.</summary>
	Stalled,

	/// <summary>The caller canceled, and the transfer did not stop within the grace period.</summary>
	CancelIgnored,
}

/// <summary>A transfer was given up because nothing moved for too long.</summary>
internal sealed class TransferStalledException() : Exception("The transfer made no progress.");

/// <summary>
/// Makes a bulk transfer end in bounded time whatever the server does. SSH.NET sends the data of an upload with a blocking socket call that has no
/// timeout, under locks that closing the connection needs as well, and a cancellation does not reach it while it blocks. A server that stops reading in
/// the middle of an upload (a network that drops packets, a machine that went to sleep) would hold the call, a cancel and the closing of the session
/// until the operating system gives up on the connection, which takes many minutes. So the transfer runs beside this watch:
/// <list type="bullet">
/// <item>nothing moved for the stall limit: the transfer is given up (<see cref="TransferStalledException"/>);</item>
/// <item>the caller canceled and the transfer, which is told as well, is still running after the grace period: it is given up
/// (<see cref="OperationCanceledException"/>).</item>
/// </list>
/// A transfer that is given up is still inside SSH.NET, so the connection cannot be shut down in order: the caller's <c>abandon</c> callback has to
/// treat it as lost. The transfer is told to stop, and whatever it throws later is observed and dropped. A transfer that ends by itself, however it
/// ends, is never touched.
/// <para>
/// The transfer gets two tokens. The first fires on a cancellation and when it is given up: a transfer that can stop in order does so at once. The
/// second fires only when it is given up: it is for the library's own calls, because a library call that is made to throw may leave its remote file open
/// (an upload does), whereas one that is let alone finishes and closes it. After a cancellation the grace period counts from the last sign of life, so
/// a transfer that is finishing in order (the answers to what it already sent keep arriving) is never cut short; it is only given up when it falls silent.
/// </para>
/// </summary>
internal static class TransferGuard
{
	/// <param name="work">Starts the transfer with the token that tells it to stop (cancellation or giving up) and the token that is canceled only when
	/// it is given up. It runs on a pool thread, so what it does before its first <c>await</c> cannot hold the caller either.</param>
	/// <param name="lastActivity">When data last moved, as a <see cref="TimeProvider.GetTimestamp"/> value of <paramref name="time"/>.</param>
	/// <param name="stallLimit">How long nothing may move.</param>
	/// <param name="cancelGracePeriod">How long a transfer that was told to stop may stay silent (no sign of life from <paramref name="lastActivity"/>, counting from the cancellation at the earliest).</param>
	/// <param name="abandon">Called once, before this method throws, when the transfer is given up.</param>
	/// <exception cref="TransferStalledException">Nothing moved for <paramref name="stallLimit"/>.</exception>
	/// <exception cref="OperationCanceledException">The caller canceled and the transfer did not stop in time, or the transfer itself reported the cancellation.</exception>
	public static async Task RunAsync(
		Func<CancellationToken, CancellationToken, Task> work,
		Func<long> lastActivity,
		TimeSpan stallLimit,
		TimeSpan cancelGracePeriod,
		Action<TransferAbandonReason> abandon,
		TimeProvider time,
		CancellationToken cancellationToken)
	{
		using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		using CancellationTokenSource forced = new();
		using CancellationTokenSource watching = new();
		TaskCompletionSource canceled = new(TaskCreationOptions.RunContinuationsAsynchronously);
		using CancellationTokenRegistration registration = cancellationToken.Register(static state => ((TaskCompletionSource)state!).TrySetResult(), canceled);

		Task transfer = Task.Run(() => work(linked.Token, forced.Token), CancellationToken.None);

		try
		{
			while (true)
			{
				TimeSpan remaining = stallLimit - time.GetElapsedTime(lastActivity());

				if (remaining <= TimeSpan.Zero)
				{
					// A transfer that has just ended is not stalled, whatever the clock says. Asked here, after the clock was read, because it can end in between.
					if (transfer.IsCompleted)
					{
						await transfer.ConfigureAwait(false);
						return;
					}

					GiveUp(TransferAbandonReason.Stalled);
					throw new TransferStalledException();
				}

				Task first = await Task.WhenAny(transfer, canceled.Task, Task.Delay(remaining, time, watching.Token)).ConfigureAwait(false);

				if (first == transfer)
				{
					await transfer.ConfigureAwait(false);
					return;
				}

				if (first == canceled.Task)
				{
					// The transfer was told to stop at the same moment (its first token is linked to the caller's). It normally does within one block of
					// data, and then waits for the answers to what it has sent: they are signs of life.
					long canceledAt = time.GetTimestamp();

					while (true)
					{
						long lastSign = lastActivity();
						TimeSpan left = cancelGracePeriod - time.GetElapsedTime(lastSign > canceledAt ? lastSign : canceledAt);

						if (left <= TimeSpan.Zero)
						{
							// As above: the transfer may have ended while the clock was read.
							if (transfer.IsCompleted)
							{
								await transfer.ConfigureAwait(false);
								return;
							}

							GiveUp(TransferAbandonReason.CancelIgnored);
							throw new OperationCanceledException(cancellationToken);
						}

						if (await Task.WhenAny(transfer, Task.Delay(left, time, watching.Token)).ConfigureAwait(false) == transfer)
						{
							await transfer.ConfigureAwait(false);
							return;
						}
					}
				}

				// The delay is over without the transfer having ended: look at the last sign of life again.
			}
		}
		finally
		{
			await watching.CancelAsync().ConfigureAwait(false);
		}

		void GiveUp(TransferAbandonReason reason)
		{
			Cancel(forced);
			Cancel(linked);

			TaskWaiting.Observe(transfer);
			abandon(reason);
		}

		static void Cancel(CancellationTokenSource source)
		{
			try
			{
				source.Cancel();
			}
			catch (AggregateException)
			{
				// A cancellation callback of the library threw. The transfer is given up all the same.
			}
		}
	}
}
