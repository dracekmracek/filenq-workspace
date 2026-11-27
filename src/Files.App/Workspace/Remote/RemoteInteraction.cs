// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Files.App.Workspace.Sql;
using Files.App.Workspace.Terminal;
using FilenQ.Connections.Certificates;
using FilenQ.Connections.HostKeys;
using FilenQ.Databases;
using FilenQ.Remote;
using FilenQ.RemoteFiles;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Globalization;

namespace Files.App.Workspace.Remote
{
	/// <summary>What the person decided about a file that was changed on the server while it was edited here.</summary>
	internal enum RemoteConflictChoice
	{
		/// <summary>Nothing was decided: the changes stay in the working copy and the question comes back when the file is opened again.</summary>
		DecideLater,

		/// <summary>The server's file stays as it is and the changes of the working copy are saved next to it as a new file.</summary>
		KeepServersAndSaveMine,

		/// <summary>The server's file is replaced by the working copy (or put back, when it was removed).</summary>
		ReplaceServers,
	}

	/// <summary>What the person decided about changes that an earlier run of the application could not send to the server.</summary>
	internal enum RemoteUnsentChoice
	{
		/// <summary>Nothing was decided: the changes stay where they are, and the question comes back the next time the application starts.</summary>
		DecideLater,

		/// <summary>The changes are sent to the server now (a file that somebody else changed meanwhile is a conflict, and is asked about as usual).</summary>
		SendNow,

		/// <summary>The changes are thrown away. Only after a second question has been answered.</summary>
		Discard,
	}

	/// <summary>
	/// What a connection needs from the person: the dialogs that ask whether to trust the key or the certificate of a server, which account to use, for a
	/// password or the passphrase of a key, and the questions that an SSH server asks while it logs a person in. Every dialog says which server it is about, because several
	/// connections can ask at the same time; they are shown one after the other.
	/// Declining a dialog answers "no" to the connection, which then stops without an error message.
	/// </summary>
	internal sealed class RemoteInteraction : IRemoteInteraction
	{
		/// <summary>How long to wait before looking again whether a dialog can be shown, when another one is open.</summary>
		private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(100);

		/// <summary>How long a question waits for the window to be free of other dialogs before it is given up as declined.</summary>
		private static readonly TimeSpan MaxWait = TimeSpan.FromMinutes(2);

		/// <summary>How long after a notice was closed the same notice is not shown again.</summary>
		private static readonly TimeSpan NoticeWindow = TimeSpan.FromSeconds(5);

		/// <summary>The most characters of a paste that its question shows; the whole text is sent when the person agrees, and the question says when it shows only the start.</summary>
		private const int MaxShownPasteChars = 100_000;

		/// <summary>The most names of a certificate that its dialog lists; a certificate may list many, and the first ones decide.</summary>
		private const int MaxShownNames = 8;

		private readonly SemaphoreSlim gate = new(1, 1);

		/// <summary>When each notice (by its title) was closed, as a <see cref="Stopwatch"/> timestamp; <see langword="null"/> while it is open.</summary>
		private readonly Dictionary<string, long?> notices = [];

		/// <summary>The accounts that were typed for a server that the address did not name one for, so that a further connection to it does not ask again.</summary>
		private readonly Dictionary<HostEndpoint, string> userNames = [];

		public static RemoteInteraction Instance { get; } = new();

		public async ValueTask<bool> ConfirmHostKeyAsync(HostKeyPrompt prompt, CancellationToken cancellationToken)
		{
			var (result, _) = await AskAsync(() => BuildHostKey(prompt), cancellationToken);

			return result == ContentDialogResult.Primary;
		}

		public async ValueTask<bool> ConfirmCertificateAsync(CertificatePrompt prompt, CancellationToken cancellationToken)
		{
			var (result, _) = await AskAsync(() => BuildCertificate(prompt), cancellationToken);

			return result == ContentDialogResult.Primary;
		}

		public async ValueTask<string?> RequestUserNameAsync(UserNamePrompt prompt, CancellationToken cancellationToken)
		{
			lock (userNames)
			{
				if (userNames.TryGetValue(prompt.Endpoint, out var known))
					return known;
			}

			var (result, answer) = await AskAsync(() => BuildUserName(prompt), cancellationToken);

			if (result != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(answer))
				return null;

			lock (userNames)
				userNames[prompt.Endpoint] = answer;

			return answer;
		}

		public async ValueTask<string?> RequestPasswordAsync(PasswordPrompt prompt, CancellationToken cancellationToken)
		{
			var (result, answer) = await AskAsync(() => BuildSecret(
				RemoteText.PasswordTitle,
				string.Format(CultureInfo.CurrentCulture, RemoteText.PasswordIntro, prompt.UserName, ServerName(prompt.Endpoint, prompt.ProfileName)),
				RemoteText.PasswordHeader,
				prompt.PreviousWasRefused ? RemoteText.PasswordRefused : null), cancellationToken);

			return result == ContentDialogResult.Primary ? answer : null;
		}

		public async ValueTask<string?> RequestKeyPassphraseAsync(PassphrasePrompt prompt, CancellationToken cancellationToken)
		{
			var (result, answer) = await AskAsync(() => BuildSecret(
				RemoteText.PassphraseTitle,
				string.Format(CultureInfo.CurrentCulture, RemoteText.PassphraseIntro, prompt.KeyFileName, ServerName(prompt.Endpoint, prompt.ProfileName)),
				RemoteText.PassphraseHeader,
				prompt.PreviousWasRefused ? RemoteText.PassphraseRefused : null), cancellationToken);

			return result == ContentDialogResult.Primary ? answer : null;
		}

		/// <summary>
		/// Puts the questions of an SSH server (keyboard-interactive) to the person, one round at a time. What the server wrote is shown as plain text under the name of the server and
		/// of the account; a question whose answer must not be seen has a box that hides it. Declining returns <see langword="null"/>, which ends the login with nothing sent. What was typed
		/// is returned and kept nowhere. The token ends with the login (timed out, given up), and closes the dialog.
		/// </summary>
		public async ValueTask<IReadOnlyList<string>?> AnswerQuestionsAsync(QuestionsPrompt prompt, CancellationToken cancellationToken)
		{
			IReadOnlyList<string>? answers = null;

			var (result, _) = await AskAsync(() => BuildQuestions(prompt, given => answers = given), cancellationToken);

			return result == ContentDialogResult.Primary ? answers : null;
		}

		/// <summary>
		/// Asks for the password of the account of a database. Declining returns <see langword="null"/>: the connection is then given up without an error message. What is typed
		/// here is not kept anywhere; a password that is kept is chosen in the form of the database. A saved password that the server refused says so, because it stays saved
		/// until it is replaced there.
		/// </summary>
		public async ValueTask<string?> RequestDatabasePasswordAsync(DatabasePasswordPrompt prompt, CancellationToken cancellationToken)
		{
			var database = string.Format(CultureInfo.CurrentCulture, RemoteText.DatabaseName, prompt.Database, prompt.ProfileName, prompt.Host, prompt.Port);
			var refused = prompt.PreviousWasSaved
				? RemoteText.DatabaseSavedPasswordRefused
				: prompt.PreviousWasRefused ? RemoteText.DatabasePasswordRefused : null;

			var (result, answer) = await AskAsync(() => BuildSecret(
				RemoteText.DatabasePasswordTitle,
				string.Format(CultureInfo.CurrentCulture, RemoteText.DatabasePasswordIntro, prompt.UserName, database),
				RemoteText.PasswordHeader,
				refused), cancellationToken);

			return result == ContentDialogResult.Primary ? answer : null;
		}

		/// <summary>
		/// Asks whether a connection to a database may change data. Only an explicit answer says yes: Enter and closing the dialog keep the connection read-only. Returns what was
		/// typed when the question asks for the name of a production host (it is for <see cref="SqlWritePolicy.TryConsent"/> to judge it), an empty text for a plain yes, and
		/// <see langword="null"/> when the person declined.
		/// </summary>
		public async Task<string?> RequestWriteConsentAsync(SqlWriteQuestion question, CancellationToken cancellationToken)
		{
			var (result, answer) = await AskAsync(() => BuildWriteConsent(question), cancellationToken);

			return result == ContentDialogResult.Primary ? answer ?? string.Empty : null;
		}

		/// <summary>Forgets the account that was typed for a server, because the server did not accept it: the next connection asks again.</summary>
		public void ForgetUserName(HostEndpoint endpoint)
		{
			lock (userNames)
				_ = userNames.Remove(endpoint);
		}

		/// <summary>
		/// Shows the failure of a server whose key has changed, with both fingerprints, and asks whether the saved key is to be forgotten. The default answer
		/// is to keep refusing: forgetting the key is only right after the administrator confirmed that the server was rebuilt.
		/// </summary>
		public async Task<bool> ConfirmForgettingHostKeyAsync(RemoteFailureDescription failure, CancellationToken cancellationToken)
		{
			var (result, _) = await AskAsync(() => BuildKeyChanged(failure), cancellationToken);

			return result == ContentDialogResult.Primary;
		}

		/// <summary>
		/// Shows the failure of an FTPS server whose certificate has changed, with both fingerprints, and asks whether the saved certificate is to be forgotten. The default answer
		/// is to keep refusing: forgetting the certificate is only right after the administrator confirmed that the server was given a new one.
		/// </summary>
		public async Task<bool> ConfirmForgettingCertificateAsync(RemoteFailureDescription failure, CancellationToken cancellationToken)
		{
			var (result, _) = await AskAsync(() => BuildCertificateChanged(failure), cancellationToken);

			return result == ContentDialogResult.Primary;
		}

		/// <summary>Tells the person something and waits until the dialog was closed.</summary>
		public async Task TellAsync(string title, string message, CancellationToken cancellationToken)
		{
			_ = await AskAsync(() => new Question(new ContentDialog
			{
				Title = title,
				Content = Text(message),
				CloseButtonText = RemoteText.Close,
				DefaultButton = ContentDialogButton.Close,
			}), cancellationToken);
		}

		/// <summary>
		/// Tells the person something unless the same thing was told a moment ago. A command on many selected items asks the same question for each of
		/// them; the person is told once, and again when asking later.
		/// </summary>
		public async Task TellOnceAsync(string title, string message, CancellationToken cancellationToken)
		{
			lock (notices)
			{
				// A notice that is open now (no closing time yet) is not queued a second time.
				if (notices.TryGetValue(title, out var closedAt) && (closedAt is null || Stopwatch.GetElapsedTime(closedAt.Value) < NoticeWindow))
					return;

				notices[title] = null;
			}

			try
			{
				await TellAsync(title, message, cancellationToken);
			}
			finally
			{
				// The window runs from the closing of the notice, because the next ask of a command on many items follows it at once.
				lock (notices)
					notices[title] = Stopwatch.GetTimestamp();
			}
		}

		/// <summary>
		/// Asks what to do with a file whose copy on this computer has changes and whose original on the server changed too. <paramref name="serverNow"/> is what the
		/// server has now, or <see langword="null"/> when the file was removed there. Closing the dialog decides nothing.
		/// </summary>
		public async Task<RemoteConflictChoice> AskConflictAsync(string fileName, RemoteEntry? serverNow, CancellationToken cancellationToken)
		{
			var (result, _) = await AskAsync(() => BuildConflict(fileName, serverNow), cancellationToken);

			return result switch
			{
				ContentDialogResult.Primary => serverNow is null ? RemoteConflictChoice.ReplaceServers : RemoteConflictChoice.KeepServersAndSaveMine,
				ContentDialogResult.Secondary => RemoteConflictChoice.ReplaceServers,
				_ => RemoteConflictChoice.DecideLater,
			};
		}

		/// <summary>
		/// Asks what to do with changes to a file of a server that an earlier run of the application did not send. <paramref name="serverName"/> is the login that the file
		/// belongs to. Closing the dialog decides nothing: the changes are asked about again at the next start.
		/// </summary>
		public async Task<RemoteUnsentChoice> AskUnsentAsync(RemoteEditLeftover leftover, string serverName, CancellationToken cancellationToken)
		{
			var (result, _) = await AskAsync(() => BuildUnsent(leftover, serverName), cancellationToken);

			return result switch
			{
				ContentDialogResult.Primary => RemoteUnsentChoice.SendNow,
				ContentDialogResult.Secondary => RemoteUnsentChoice.Discard,
				_ => RemoteUnsentChoice.DecideLater,
			};
		}

		/// <summary>
		/// Asks whether the changes to a file are to be written into the file on the server, because the server does not let the user create a file next to it (which is how a
		/// save replaces the file). <paramref name="serverName"/> is the login that the file belongs to. Only an explicit answer says yes; closing the dialog leaves the changes where
		/// they are, to be sent the usual way when that works again.
		/// </summary>
		public async Task<bool> AskWriteInPlaceAsync(string fileName, string serverName, CancellationToken cancellationToken)
		{
			var (result, _) = await AskAsync(() => BuildWriteInPlace(fileName, serverName), cancellationToken);

			return result == ContentDialogResult.Primary;
		}

		/// <summary>The second question before changes that exist nowhere else are thrown away. Only an explicit answer says yes.</summary>
		public async Task<bool> ConfirmDiscardAsync(string fileName, CancellationToken cancellationToken)
		{
			var (result, _) = await AskAsync(() => BuildDiscard(fileName), cancellationToken);

			return result == ContentDialogResult.Primary;
		}

		/// <summary>
		/// Asks a person to agree to something that cannot be taken back (a change of the permissions of a whole folder). Only an explicit answer says yes: Enter and closing the
		/// dialog keep things as they are.
		/// </summary>
		public async Task<bool> ConfirmAsync(string title, string message, string confirmText, CancellationToken cancellationToken)
		{
			var (result, _) = await AskAsync(() => new Question(new ContentDialog
			{
				Title = title,
				Content = Text(message),
				PrimaryButtonText = confirmText,
				CloseButtonText = RemoteText.Cancel,
				DefaultButton = ContentDialogButton.Close,
			}), cancellationToken);

			return result == ContentDialogResult.Primary;
		}

		/// <summary>
		/// Shows a paste that holds line breaks and asks whether to send it to the program of a terminal: a program that reads lines runs each of them as it arrives. Only an
		/// explicit answer says yes: Enter and closing the dialog drop the paste.
		/// </summary>
		public async Task<bool> ConfirmPasteAsync(string text, int lineBreaks, CancellationToken cancellationToken)
		{
			var (result, _) = await AskAsync(() => BuildPaste(text, lineBreaks), cancellationToken);

			return result == ContentDialogResult.Primary;
		}

		/// <summary>Shows the whole address of a link that was clicked in a terminal and asks whether to open it in the web browser. Only an explicit answer says yes.</summary>
		public async Task<bool> ConfirmOpenLinkAsync(string address, CancellationToken cancellationToken)
		{
			var (result, _) = await AskAsync(() => BuildLink(address), cancellationToken);

			return result == ContentDialogResult.Primary;
		}

		private async Task<(ContentDialogResult Result, string? Answer)> AskAsync(Func<Question> build, CancellationToken cancellationToken)
		{
			await gate.WaitAsync(cancellationToken);

			try
			{
				return await OnUiThreadAsync(() => ShowAsync(build, cancellationToken));
			}
			finally
			{
				_ = gate.Release();
			}
		}

		/// <summary>Runs on the UI thread. Shows the dialog as soon as no other one is open, and returns how it was closed and what was entered.</summary>
		private static async Task<(ContentDialogResult Result, string? Answer)> ShowAsync(Func<Question> build, CancellationToken cancellationToken)
		{
			var question = build();
			var dialog = question.Dialog;
			var opened = false;
			dialog.Opened += (_, _) => opened = true;

			var window = MainWindow.Instance.DispatcherQueue;
			using var registration = cancellationToken.Register(() => window.TryEnqueue(() => dialog.Hide()));
			var waited = Stopwatch.StartNew();

			while (true)
			{
				cancellationToken.ThrowIfCancellationRequested();

				if (UIHelpers.CanShowDialog)
				{
					var result = await dialog.TryShowAsync();

					if (opened)
					{
						// A dialog that was closed because the connection was given up has no answer.
						cancellationToken.ThrowIfCancellationRequested();

						return (result, result == ContentDialogResult.Primary ? question.ReadAnswer?.Invoke() : null);
					}
				}

				if (waited.Elapsed > MaxWait)
					return (ContentDialogResult.None, null);

				await Task.Delay(RetryDelay, cancellationToken);
			}
		}

		private static Task<T> OnUiThreadAsync<T>(Func<Task<T>> work)
		{
			var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

			var enqueued = MainWindow.Instance.DispatcherQueue.TryEnqueue(async () =>
			{
				try
				{
					completion.TrySetResult(await work());
				}
				catch (Exception ex)
				{
					completion.TrySetException(ex);
				}
			});

			if (!enqueued)
				completion.TrySetException(new InvalidOperationException("The window is closing, so the question cannot be asked."));

			return completion.Task;
		}

		private static string ServerName(HostEndpoint endpoint, string? profileName)
			=> string.IsNullOrWhiteSpace(profileName) ? endpoint.ToString() : $"{profileName} ({endpoint})";

		private static Question BuildHostKey(HostKeyPrompt prompt)
		{
			var panel = new StackPanel { Spacing = 12 };
			panel.Children.Add(Text(string.Format(CultureInfo.CurrentCulture, RemoteText.HostKeyIntro, ServerName(prompt.Endpoint, prompt.ProfileName))));
			panel.Children.Add(Field(RemoteText.HostKeyServerLabel, prompt.Endpoint.ToString()));
			panel.Children.Add(Field(RemoteText.HostKeyTypeLabel, prompt.Key.KeyType));
			panel.Children.Add(Field(RemoteText.HostKeyFingerprintLabel, prompt.Key.FingerprintSha256, monospace: true));

			return new Question(new ContentDialog
			{
				Title = RemoteText.HostKeyTitle,
				Content = panel,
				PrimaryButtonText = RemoteText.TrustAndConnect,
				CloseButtonText = RemoteText.Cancel,

				// Trusting a key is a decision, so Enter must not make it.
				DefaultButton = ContentDialogButton.Close,
			});
		}

		private static Question BuildKeyChanged(RemoteFailureDescription failure)
		{
			var panel = new StackPanel { Spacing = 12 };
			panel.Children.Add(Text(failure.Message));

			if (failure.KeyVerdict is { } verdict)
			{
				foreach (var trusted in verdict.Expected)
					panel.Children.Add(Field(RemoteText.TrustedKeyLabel, $"{trusted.KeyType} {trusted.FingerprintSha256}", monospace: true));

				panel.Children.Add(Field(RemoteText.PresentedKeyLabel, $"{verdict.Presented.KeyType} {verdict.Presented.FingerprintSha256}", monospace: true));
			}

			return new Question(new ContentDialog
			{
				Title = failure.Title,
				Content = panel,
				PrimaryButtonText = RemoteText.ForgetKey,
				CloseButtonText = RemoteText.KeepRefusing,
				DefaultButton = ContentDialogButton.Close,
			});
		}

		private static Question BuildCertificate(CertificatePrompt prompt)
		{
			var panel = new StackPanel { Spacing = 12 };
			panel.Children.Add(Text(string.Format(CultureInfo.CurrentCulture, RemoteText.CertificateIntro, ServerName(prompt.Endpoint, prompt.ProfileName))));

			foreach (var problem in DescribeProblems(prompt))
				panel.Children.Add(new InfoBar { Severity = InfoBarSeverity.Warning, IsOpen = true, IsClosable = false, Message = problem });

			panel.Children.Add(Field(RemoteText.HostKeyServerLabel, prompt.Endpoint.ToString()));
			AddCertificate(panel, prompt.Certificate);

			return new Question(new ContentDialog
			{
				Title = RemoteText.CertificateTitle,
				Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 520 },
				PrimaryButtonText = RemoteText.TrustAndConnect,
				CloseButtonText = RemoteText.Cancel,

				// Trusting a certificate is a decision, so Enter must not make it.
				DefaultButton = ContentDialogButton.Close,
			});
		}

		private static Question BuildCertificateChanged(RemoteFailureDescription failure)
		{
			var panel = new StackPanel { Spacing = 12 };
			panel.Children.Add(Text(failure.Message));

			if (failure.CertificateVerdict is { } verdict)
			{
				if (verdict.Trusted is { } trusted)
					panel.Children.Add(Field(RemoteText.TrustedCertificateLabel, $"{trusted.Subject}\n{trusted.FingerprintSha256}", monospace: true));

				if (verdict.Presented is { } presented)
					panel.Children.Add(Field(RemoteText.PresentedCertificateLabel, $"{presented.Subject}\n{presented.FingerprintSha256}", monospace: true));
			}

			return new Question(new ContentDialog
			{
				Title = failure.Title,
				Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 520 },
				PrimaryButtonText = RemoteText.ForgetCertificate,
				CloseButtonText = RemoteText.KeepRefusing,
				DefaultButton = ContentDialogButton.Close,
			});
		}

		/// <summary>What this computer finds wrong with the certificate, one sentence for each defect, in the words of a person and not of a certificate library.</summary>
		private static IEnumerable<string> DescribeProblems(CertificatePrompt prompt)
		{
			if (prompt.Problems.HasFlag(CertificateProblems.UnknownAuthority))
				yield return RemoteText.CertificateUnknownAuthority;

			if (prompt.Problems.HasFlag(CertificateProblems.NameMismatch))
				yield return string.Format(CultureInfo.CurrentCulture, RemoteText.CertificateNameMismatch, prompt.ServerName);

			if (prompt.Problems.HasFlag(CertificateProblems.OutsideValidity))
				yield return RemoteText.CertificateOutsideValidity;

			if (prompt.Problems.HasFlag(CertificateProblems.Untrustworthy))
				yield return RemoteText.CertificateUntrustworthy;
		}

		private static void AddCertificate(StackPanel panel, ServerCertificate certificate)
		{
			panel.Children.Add(Field(RemoteText.CertificateSubjectLabel, certificate.Subject));
			panel.Children.Add(Field(RemoteText.CertificateIssuerLabel, certificate.Issuer));
			panel.Children.Add(Field(
				RemoteText.CertificateValidityLabel,
				string.Format(
					CultureInfo.CurrentCulture,
					RemoteText.CertificateValidity,
					certificate.NotBefore.ToLocalTime().ToString("g", CultureInfo.CurrentCulture),
					certificate.NotAfter.ToLocalTime().ToString("g", CultureInfo.CurrentCulture))));

			if (certificate.Names.Count > 0)
			{
				var names = string.Join(", ", certificate.Names.Take(MaxShownNames));

				if (certificate.Names.Count > MaxShownNames)
					names += ", " + string.Format(CultureInfo.CurrentCulture, RemoteText.CertificateMoreNames, certificate.Names.Count - MaxShownNames);

				panel.Children.Add(Field(RemoteText.CertificateNamesLabel, names));
			}

			panel.Children.Add(Field(RemoteText.CertificateFingerprintLabel, certificate.FingerprintSha256, monospace: true));
		}

		private static Question BuildConflict(string fileName, RemoteEntry? serverNow)
		{
			var panel = new StackPanel { Spacing = 12 };
			panel.Children.Add(Text(string.Format(CultureInfo.CurrentCulture, RemoteText.ConflictIntro, fileName)));
			panel.Children.Add(Text(serverNow switch
			{
				null => RemoteText.ConflictServerGone,
				{ Size: { } size, Modified: { } changed } => string.Format(CultureInfo.CurrentCulture, RemoteText.ConflictServerNow, size, changed.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)),
				_ => RemoteText.ConflictServerNowUnknown,
			}));

			return new Question(new ContentDialog
			{
				Title = RemoteText.ConflictTitle,
				Content = panel,
				PrimaryButtonText = serverNow is null ? RemoteText.ConflictPutBack : RemoteText.ConflictKeepServersSaveMine,
				SecondaryButtonText = serverNow is null ? string.Empty : RemoteText.ConflictReplaceServers,
				CloseButtonText = RemoteText.ConflictDecideLater,

				// Every answer but one overwrites somebody's work, so Enter must not give one.
				DefaultButton = ContentDialogButton.Close,
			});
		}

		private static Question BuildUnsent(RemoteEditLeftover leftover, string serverName)
		{
			var remotePath = leftover.RemotePath ?? string.Empty;
			var panel = new StackPanel { Spacing = 12 };
			panel.Children.Add(Text(string.Format(CultureInfo.CurrentCulture, RemoteText.UnsentIntro, RemotePaths.GetName(remotePath), serverName)));
			panel.Children.Add(Field(RemoteText.UnsentServerLabel, serverName));
			panel.Children.Add(Field(RemoteText.UnsentFileLabel, remotePath));

			if (leftover.OpenedUtc is { } opened)
				panel.Children.Add(Field(RemoteText.UnsentOpenedLabel, opened.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)));

			if (leftover.Length is { } length && leftover.ModifiedUtc is { } modified)
				panel.Children.Add(Field(RemoteText.UnsentCopyLabel, string.Format(CultureInfo.CurrentCulture, RemoteText.UnsentCopyValue, length, modified.ToLocalTime().ToString("g", CultureInfo.CurrentCulture))));

			return new Question(new ContentDialog
			{
				Title = RemoteText.UnsentTitle,
				Content = panel,
				PrimaryButtonText = RemoteText.UnsentSendNow,
				SecondaryButtonText = RemoteText.UnsentDiscard,
				CloseButtonText = RemoteText.UnsentDecideLater,

				// Sending changes to a server and throwing them away are both decisions, so Enter must make neither.
				DefaultButton = ContentDialogButton.Close,
			});
		}

		private static Question BuildWriteInPlace(string fileName, string serverName)
		{
			var panel = new StackPanel { Spacing = 12 };
			panel.Children.Add(Text(string.Format(CultureInfo.CurrentCulture, RemoteText.WriteInPlaceIntro, fileName, serverName)));
			panel.Children.Add(Text(RemoteText.WriteInPlaceRisk));

			return new Question(new ContentDialog
			{
				Title = RemoteText.WriteInPlaceTitle,
				Content = panel,
				PrimaryButtonText = RemoteText.WriteInPlaceAllow,
				CloseButtonText = RemoteText.WriteInPlaceKeep,

				// A file that is written to can be left incomplete, so Enter must not agree to it.
				DefaultButton = ContentDialogButton.Close,
			});
		}

		private static Question BuildDiscard(string fileName)
			=> new(new ContentDialog
			{
				Title = RemoteText.UnsentDiscardTitle,
				Content = Text(string.Format(CultureInfo.CurrentCulture, RemoteText.UnsentDiscardMessage, fileName)),
				PrimaryButtonText = RemoteText.UnsentDiscardConfirm,
				CloseButtonText = RemoteText.UnsentDiscardKeep,

				// The changes exist nowhere else, so Enter keeps them.
				DefaultButton = ContentDialogButton.Close,
			});

		private static Question BuildUserName(UserNamePrompt prompt)
		{
			var box = new TextBox { Header = RemoteText.UserNameHeader };
			var panel = new StackPanel { Spacing = 12 };
			panel.Children.Add(Text(string.Format(CultureInfo.CurrentCulture, RemoteText.UserNameIntro, ServerName(prompt.Endpoint, prompt.ProfileName))));
			panel.Children.Add(box);

			var dialog = new ContentDialog
			{
				Title = RemoteText.UserNameTitle,
				Content = panel,
				PrimaryButtonText = RemoteText.Continue,
				CloseButtonText = RemoteText.Cancel,
				DefaultButton = ContentDialogButton.Primary,
				IsPrimaryButtonEnabled = false,
			};

			box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(box.Text);
			dialog.Opened += (_, _) => box.Focus(FocusState.Programmatic);

			return new Question(dialog, () => box.Text.Trim());
		}

		/// <summary>A dialog with one hidden entry: a password or the passphrase of a key. <paramref name="refused"/> is shown when the last one did not work.</summary>
		private static Question BuildSecret(string title, string intro, string header, string? refused)
		{
			var box = new PasswordBox { Header = header };
			var panel = new StackPanel { Spacing = 12 };

			if (refused is not null)
				panel.Children.Add(new InfoBar { Severity = InfoBarSeverity.Error, IsOpen = true, IsClosable = false, Message = refused });

			panel.Children.Add(Text(intro));
			panel.Children.Add(box);

			var dialog = new ContentDialog
			{
				Title = title,
				Content = panel,
				PrimaryButtonText = RemoteText.Connect,
				CloseButtonText = RemoteText.Cancel,
				DefaultButton = ContentDialogButton.Primary,
				IsPrimaryButtonEnabled = false,
			};

			box.PasswordChanged += (_, _) => dialog.IsPrimaryButtonEnabled = box.Password.Length > 0;
			dialog.Opened += (_, _) => box.Focus(FocusState.Programmatic);

			return new Question(dialog, () => box.Password);
		}

		/// <summary>
		/// The questions of one round of a server that asks while it logs a person in. The server's words (its instruction and its questions) are plain text: this dialog looks like the application's
		/// own, so it says whose questions these are and which account they are for, and the words of the server are set apart under a label. <paramref name="keep"/> receives the answers, in the order of
		/// the questions, when the person agrees; it runs on the thread of the window, where the boxes can be read.
		/// </summary>
		private static Question BuildQuestions(QuestionsPrompt prompt, Action<IReadOnlyList<string>> keep)
		{
			var panel = new StackPanel { Spacing = 12 };
			panel.Children.Add(Text(string.Format(CultureInfo.CurrentCulture, RemoteText.QuestionsIntro, prompt.UserName, ServerName(prompt.Endpoint, prompt.ProfileName))));

			if (prompt.Request.Round > 1)
				panel.Children.Add(new TextBlock { Text = string.Format(CultureInfo.CurrentCulture, RemoteText.QuestionsRound, prompt.Request.Round), FontSize = 12, Opacity = 0.7 });

			if (prompt.Request.Instruction.Length > 0)
				panel.Children.Add(Field(RemoteText.QuestionsServerSays, prompt.Request.Instruction));

			var entries = new List<Func<string>>();
			Control? first = null;

			foreach (var question in prompt.Request.Prompts)
			{
				var header = new TextBlock { Text = question.Text, TextWrapping = TextWrapping.Wrap };
				Control box;

				if (question.Echo)
				{
					var text = new TextBox { Header = header, IsSpellCheckEnabled = false, IsTextPredictionEnabled = false };
					entries.Add(() => text.Text);
					box = text;
				}
				else
				{
					var secret = new PasswordBox { Header = header };
					entries.Add(() => secret.Password);
					box = secret;
				}

				panel.Children.Add(box);
				first ??= box;
			}

			if (entries.Count == 0)
				panel.Children.Add(Text(RemoteText.QuestionsOnlyInforms));

			var dialog = new ContentDialog
			{
				Title = RemoteText.QuestionsTitle,
				Content = panel,
				PrimaryButtonText = RemoteText.Continue,
				CloseButtonText = RemoteText.Cancel,
				DefaultButton = ContentDialogButton.Primary,
			};

			if (first is not null)
				dialog.Opened += (_, _) => first.Focus(FocusState.Programmatic);

			return new Question(dialog, () =>
			{
				string[] given = [.. entries.Select(read => read())];
				keep(given);

				return null;
			});
		}

		/// <summary>The question before a connection to a database may change data: a click for most hosts, the name of the host for a production host.</summary>
		private static Question BuildWriteConsent(SqlWriteQuestion question)
		{
			var production = question.Kind == SqlWriteQuestionKind.TypeName;
			var box = new TextBox { Header = SqlTabText.ConsentNameHeader, IsSpellCheckEnabled = false };
			var panel = new StackPanel { Spacing = 12 };
			panel.Children.Add(Text(string.Format(CultureInfo.CurrentCulture, SqlTabText.ConsentMessage, question.ProfileName)));

			if (production)
			{
				panel.Children.Add(new InfoBar
				{
					Severity = InfoBarSeverity.Warning,
					IsOpen = true,
					IsClosable = false,
					Message = string.Format(CultureInfo.CurrentCulture, SqlTabText.ConsentTypeName, question.ProfileName),
				});
				panel.Children.Add(box);
			}

			var dialog = new ContentDialog
			{
				Title = production ? SqlTabText.ConsentTitleProduction : SqlTabText.ConsentTitle,
				Content = panel,
				PrimaryButtonText = SqlTabText.ConsentAllow,
				CloseButtonText = SqlTabText.ConsentKeep,

				// Changing data cannot be taken back, so Enter keeps the connection read-only.
				DefaultButton = ContentDialogButton.Close,
				IsPrimaryButtonEnabled = !production,
			};

			Func<string?>? readAnswer = null;

			if (production)
			{
				// The button follows what was typed; whether it is the right name is for SqlWritePolicy.TryConsent, which the caller asks.
				box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = string.Equals(box.Text.Trim(), question.ProfileName, StringComparison.Ordinal);
				dialog.Opened += (_, _) => box.Focus(FocusState.Programmatic);
				readAnswer = () => box.Text;
			}

			return new Question(dialog, readAnswer);
		}

		private static Question BuildPaste(string text, int lineBreaks)
		{
			var shownLength = text.Length;

			if (shownLength > MaxShownPasteChars)
			{
				shownLength = MaxShownPasteChars;

				// A cut must not split a pair of surrogates: half of one is not a character.
				if (char.IsHighSurrogate(text[shownLength - 1]))
					shownLength--;
			}

			var panel = new StackPanel { Spacing = 12 };
			panel.Children.Add(Text(string.Format(CultureInfo.CurrentCulture, TerminalTabText.PasteMessage, lineBreaks)));

			var shown = new TextBox
			{
				Text = text[..shownLength],
				IsReadOnly = true,
				AcceptsReturn = true,
				TextWrapping = TextWrapping.NoWrap,
				FontFamily = new FontFamily("Consolas"),
				MinWidth = 480,
				MaxHeight = 320,
				IsSpellCheckEnabled = false,
				IsTextPredictionEnabled = false,
			};
			ScrollViewer.SetHorizontalScrollBarVisibility(shown, ScrollBarVisibility.Auto);
			ScrollViewer.SetVerticalScrollBarVisibility(shown, ScrollBarVisibility.Auto);
			panel.Children.Add(shown);

			if (shownLength < text.Length)
				panel.Children.Add(Text(string.Format(CultureInfo.CurrentCulture, TerminalTabText.PasteShownPart, shownLength, text.Length)));

			return new Question(new ContentDialog
			{
				Title = TerminalTabText.PasteTitle,
				Content = panel,
				PrimaryButtonText = TerminalTabText.PasteSend,
				CloseButtonText = TerminalTabText.Cancel,
				DefaultButton = ContentDialogButton.Close,
			});
		}

		private static Question BuildLink(string address)
		{
			var panel = new StackPanel { Spacing = 12 };
			panel.Children.Add(Text(TerminalTabText.LinkMessage));
			panel.Children.Add(Field(TerminalTabText.LinkAddress, address, monospace: true));

			return new Question(new ContentDialog
			{
				Title = TerminalTabText.LinkTitle,
				Content = panel,
				PrimaryButtonText = TerminalTabText.LinkOpen,
				CloseButtonText = TerminalTabText.Cancel,
				DefaultButton = ContentDialogButton.Close,
			});
		}

		private static TextBlock Text(string text)
			=> new() { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };

		private static StackPanel Field(string label, string value, bool monospace = false)
		{
			var shown = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };

			if (monospace)
				shown.FontFamily = new FontFamily("Consolas");

			var panel = new StackPanel { Spacing = 2 };
			panel.Children.Add(new TextBlock { Text = label, FontSize = 12, Opacity = 0.7 });
			panel.Children.Add(shown);

			return panel;
		}

		/// <summary>A dialog and, for one with an entry, how to read what was entered once it was closed.</summary>
		private sealed class Question(ContentDialog dialog, Func<string?>? readAnswer = null)
		{
			public ContentDialog Dialog { get; } = dialog;

			public Func<string?>? ReadAnswer { get; } = readAnswer;
		}
	}
}
