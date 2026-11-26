// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Sockets;

namespace FilenQ.NetworkTools.Http;

/// <summary>The stream of the connection that was made (or <see langword="null"/>), the address it goes to, and what became of every attempt.</summary>
internal readonly record struct DialResult(Stream? Stream, IPAddress? Address, IReadOnlyList<TcpAttempt> Attempts);

/// <summary>Tries the addresses of a name in order until one of them accepts a connection.</summary>
internal static class HttpDialer
{
	/// <param name="total">The token source that ends the whole probe: once it has been canceled the addresses that are left are not tried.</param>
	/// <param name="caller">The token of the caller, whose cancellation is thrown.</param>
	public static async Task<DialResult> DialAsync(ITcpConnector connector, TimeProvider time, IReadOnlyList<IPAddress> addresses, int port, int maxAddresses, TimeSpan connectTimeout, CancellationTokenSource total, CancellationToken caller)
	{
		List<TcpAttempt> attempts = [];

		foreach (IPAddress address in addresses.Take(maxAddresses))
		{
			caller.ThrowIfCancellationRequested();

			if (total.IsCancellationRequested)
			{
				attempts.Add(new TcpAttempt(address, TcpAttemptOutcome.NotTried, TimeSpan.Zero, "The time limit for the whole probe was reached."));

				continue;
			}

			using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(total.Token);
			limit.CancelAfter(connectTimeout);

			long started = time.GetTimestamp();

			try
			{
				Stream stream = await connector.ConnectAsync(new IPEndPoint(address, port), limit.Token).ConfigureAwait(false);

				attempts.Add(new TcpAttempt(address, TcpAttemptOutcome.Connected, time.GetElapsedTime(started), null));

				return new DialResult(stream, address, attempts);
			}
			catch (OperationCanceledException) when (caller.IsCancellationRequested)
			{
				throw;
			}
			catch (OperationCanceledException)
			{
				attempts.Add(new TcpAttempt(address, TcpAttemptOutcome.TimedOut, time.GetElapsedTime(started), null));
			}
			catch (SocketException ex)
			{
				attempts.Add(TcpOutcomes.Failure(address, ex, time.GetElapsedTime(started)));
			}
		}

		return new DialResult(null, null, attempts);
	}
}
