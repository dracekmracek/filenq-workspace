// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.NetworkTools;

/// <summary>What the tools that connect to a target do before they connect: find the addresses.</summary>
internal static class Addressing
{
	/// <summary>
	/// The addresses of <paramref name="target"/>: the address itself when it is one, otherwise what the resolver says within <paramref name="resolveTimeout"/>. A resolver that does not answer in time is
	/// a result (<see cref="NameResolution.TimedOut"/>); only <paramref name="caller"/> being canceled throws.
	/// </summary>
	/// <param name="total">The token that ends the whole run; it is canceled when the caller cancels and when the time for the whole run is used up.</param>
	/// <param name="caller">The token of the caller.</param>
	public static async Task<(Resolution Resolution, TimeSpan Elapsed)> ResolveAsync(IHostResolver resolver, TimeProvider time, NetworkTarget target, TimeSpan resolveTimeout, CancellationToken total, CancellationToken caller)
	{
		if (target.Address is { } literal)
			return (new Resolution(NameResolution.NotNeeded, [literal], null), TimeSpan.Zero);

		long started = time.GetTimestamp();

		using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(total);
		limit.CancelAfter(resolveTimeout);

		Resolution resolution;

		try
		{
			resolution = await resolver.ResolveAsync(target.Host, limit.Token).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (!caller.IsCancellationRequested)
		{
			resolution = Resolution.Of(NameResolution.TimedOut);
		}

		return (resolution, time.GetElapsedTime(started));
	}
}
