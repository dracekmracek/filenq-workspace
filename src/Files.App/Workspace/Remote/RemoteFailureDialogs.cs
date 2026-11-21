// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.Remote;
using FilenQ.Sftp;
using Microsoft.Extensions.Logging;
using System.Runtime.CompilerServices;

namespace Files.App.Workspace.Remote
{
	/// <summary>
	/// The one failure of a remote folder that the person decides about: a server whose key has changed can have its saved key forgotten, so that the key it
	/// presents next is asked about. Every other failure is shown by the view of the folder itself.
	/// </summary>
	internal static class RemoteFailureDialogs
	{
		private static readonly ConditionalWeakTable<Exception, object> Offered = new();

		private static readonly object Marker = new();

		/// <summary>
		/// Offers to forget the saved key when <paramref name="failure"/> says that the key of the server has changed. Returns at once; the question is
		/// asked in the background, once for each failure (the same failure comes back for every read that one navigation makes), and nothing here throws.
		/// </summary>
		public static void OfferToForgetHostKey(Exception failure)
		{
			try
			{
				// The remote layer's own failure describes itself; one that was said in the words of a local drive carries it as its inner failure.
				var original = SftpAccess.Original(failure);

				if (original is not (RemoteConnectionException or SftpOperationException))
					return;

				var description = RemoteFailureDescription.Describe(original);

				if (!description.CanForgetHostKey || description.Endpoint is null)
					return;

				if (!Offered.TryAdd(original, Marker))
					return;

				_ = OfferAsync(description, description.Endpoint);
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "A changed host key could not be offered for removal.");
			}
		}

		/// <summary>
		/// Tells the person that a command that needs the file itself (running it, printing it) is not available for a file on a server, and says what to do
		/// instead. A command on many selected files asks for it once for each; the person is told once. Nothing here throws.
		/// </summary>
		public static async Task TellOpeningNotAvailableAsync()
		{
			try
			{
				await RemoteInteraction.Instance.TellOnceAsync(RemoteText.OpeningNotAvailableTitle, RemoteText.OpeningNotAvailableMessage, CancellationToken.None);
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "The notice that this command is not available for a file on a server could not be shown.");
			}
		}

		private static async Task OfferAsync(RemoteFailureDescription description, HostEndpoint endpoint)
		{
			try
			{
				if (!await RemoteInteraction.Instance.ConfirmForgettingHostKeyAsync(description, CancellationToken.None))
					return;

				var forgotten = 0;

				try
				{
					forgotten = await RemoteSessionService.ForgetHostKeyAsync(endpoint);
				}
				catch (Exception ex)
				{
					App.Logger.LogWarning(ex, "The saved host key could not be forgotten.");
				}

				await (forgotten > 0
					? RemoteInteraction.Instance.TellAsync(RemoteText.KeyForgottenTitle, RemoteText.KeyForgottenMessage, CancellationToken.None)
					: RemoteInteraction.Instance.TellAsync(RemoteText.KeyNotForgottenTitle, RemoteText.KeyNotForgottenMessage, CancellationToken.None));
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "The question about a changed host key failed.");
			}
		}
	}
}
