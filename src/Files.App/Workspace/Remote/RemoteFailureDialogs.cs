// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.Remote;
using FilenQ.RemoteFiles;
using FilenQ.Sftp;
using Microsoft.Extensions.Logging;
using System.Runtime.CompilerServices;

namespace Files.App.Workspace.Remote
{
	/// <summary>
	/// The one failure of a remote folder that the person decides about: a server whose key (SSH) or certificate (FTPS) has changed can have what was saved for it forgotten,
	/// so that the key or certificate it presents next is asked about. Every other failure is shown by the view of the folder itself.
	/// </summary>
	internal static class RemoteFailureDialogs
	{
		private static readonly ConditionalWeakTable<Exception, object> Offered = new();

		private static readonly object Marker = new();

		/// <summary>
		/// Offers to forget the saved key (or the saved certificate) when <paramref name="failure"/> says that the key (or the certificate) of the server has changed. Returns at
		/// once; the question is asked in the background, once for each failure (the same failure comes back for every read that one navigation makes), and nothing here throws.
		/// </summary>
		public static void OfferToForgetTrust(Exception failure)
		{
			try
			{
				// The remote layer's own failure describes itself; one that was said in the words of a local drive carries it as its inner failure.
				var original = RemoteAccess.Original(failure);

				if (original is not (RemoteConnectionException or RemoteFileException or SftpOperationException))
					return;

				var description = RemoteFailureDescription.Describe(original);

				if (description.Endpoint is null || !(description.CanForgetHostKey || description.CanForgetCertificate))
					return;

				if (!Offered.TryAdd(original, Marker))
					return;

				_ = OfferAsync(description, description.Endpoint);
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "A changed host key or certificate could not be offered for removal.");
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
				if (description.CanForgetCertificate)
					await OfferToForgetCertificateAsync(description, endpoint);
				else
					await OfferToForgetHostKeyAsync(description, endpoint);
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "The question about a changed host key or certificate failed.");
			}
		}

		private static async Task OfferToForgetHostKeyAsync(RemoteFailureDescription description, HostEndpoint endpoint)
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

		private static async Task OfferToForgetCertificateAsync(RemoteFailureDescription description, HostEndpoint endpoint)
		{
			if (!await RemoteInteraction.Instance.ConfirmForgettingCertificateAsync(description, CancellationToken.None))
				return;

			var forgotten = false;

			try
			{
				forgotten = await RemoteSessionService.ForgetCertificateAsync(endpoint);
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "The saved certificate could not be forgotten.");
			}

			await (forgotten
				? RemoteInteraction.Instance.TellAsync(RemoteText.CertificateForgottenTitle, RemoteText.CertificateForgottenMessage, CancellationToken.None)
				: RemoteInteraction.Instance.TellAsync(RemoteText.CertificateNotForgottenTitle, RemoteText.CertificateNotForgottenMessage, CancellationToken.None));
		}
	}
}
