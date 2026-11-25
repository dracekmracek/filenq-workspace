// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote.Transfers;
using Files.App.Workspace.Remote;
using Microsoft.Extensions.Logging;

namespace Files.App.Workspace.Transfers
{
	/// <summary>
	/// The one list of transfers between this computer and servers, created when the first transfer is asked for or the Transfers tab is opened. Its transfers run on sessions of their own, taken from
	/// <see cref="RemoteSessionService"/>, so that a transfer that takes minutes does not hold up the browsing of the same server, and a server is asked about its key and its password once.
	/// </summary>
	internal static class TransferService
	{
		private static readonly Lazy<TransferManager> Shared = new(
			static () => new TransferManager(RemoteSessionService.LeaseTransferAsync, logger: App.Logger),
			LazyThreadSafetyMode.ExecutionAndPublication);

		/// <summary>The list. It is created on the first use.</summary>
		public static TransferManager Manager
			=> Shared.Value;

		/// <summary>
		/// Stops what is under way and waits until the transfers have ended (for as long as the list takes, at most a quarter of a minute). Called when the window is gone. What was moved stays, and
		/// a download leaves its part file, which a new download of the same item continues.
		/// </summary>
		public static async Task ShutdownAsync()
		{
			if (!Shared.IsValueCreated)
				return;

			try
			{
				await Shared.Value.DisposeAsync();
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "The list of transfers could not be closed cleanly.");
			}
		}
	}
}
