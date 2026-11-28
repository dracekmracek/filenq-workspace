// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Workspace.Controller;
using FilenQ.Workspace.Plans;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Files.App.Workspace.Tiles
{
	// What the workspace page tells the person: a file that cannot be used, a write that did not go through, a workspace that was not found, and what the last action did. Which bars the
	// controller's report calls for is worked out without a window (WorkspaceBanners); this part gives them their words and their buttons.
	public sealed partial class WorkspacePage
	{
		private const string MessageKey = "message";

		private static readonly TimeSpan MessageTime = TimeSpan.FromSeconds(15);

		/// <summary>The buttons of a bar, in the order that they are shown.</summary>
		private static readonly WorkspaceBannerActions[] ButtonOrder = [WorkspaceBannerActions.TryAgain, WorkspaceBannerActions.StartFresh, WorkspaceBannerActions.RestoreBackup];

		private sealed record Banner(string Key, InfoBarSeverity Severity, string Title, string Message, WorkspaceBannerActions Actions, bool Closable);

		/// <summary>Shows a word about what was just done, or refused, for a while.</summary>
		private void ShowMessage(string text)
		{
			_message = text;
			var serial = ++_messageSerial;

			QueueRender();

			_ = SafetyExtensions.IgnoreExceptions(() => ClearMessageLaterAsync(serial), App.Logger);
		}

		private async Task ClearMessageLaterAsync(int serial)
		{
			try
			{
				await Task.Delay(MessageTime, _lifetime.Token);
			}
			catch (OperationCanceledException)
			{
				return;
			}

			if (_disposed || serial != _messageSerial)
				return;

			_message = null;
			QueueRender();
		}

		private void RenderBanners(WorkspaceControllerSnapshot snapshot)
		{
			var banners = WorkspaceBanners.Of(snapshot, _dismissedNotices).Select(ToBanner).ToList();

			if (_message is not null)
				banners.Add(new(MessageKey, InfoBarSeverity.Informational, string.Empty, _message, WorkspaceBannerActions.None, Closable: true));

			// The bars are made again only when what they say changed: a bar that is rebuilt for every change of a tile would lose a click that is under way.
			var key = string.Join('\n', banners.Select(static banner => banner.Key + "|" + banner.Message));

			if (string.Equals(key, _bannerKey, StringComparison.Ordinal))
				return;

			_bannerKey = key;
			Banners.Children.Clear();

			foreach (var banner in banners)
				Banners.Children.Add(BuildBanner(banner));
		}

		/// <summary>The words of a bar.</summary>
		private static Banner ToBanner(WorkspaceBanner banner)
			=> banner.Kind switch
			{
				WorkspaceBannerKind.FileUnreadable => new(banner.Key, InfoBarSeverity.Warning, WorkspaceText.FileUnreadableTitle, WithProblem(WorkspaceText.FileUnreadableMessage, banner.Problem), banner.Actions, banner.Closable),
				WorkspaceBannerKind.FileNewer => new(banner.Key, InfoBarSeverity.Warning, WorkspaceText.FileNewerTitle, WorkspaceText.FileNewerMessage, banner.Actions, banner.Closable),
				WorkspaceBannerKind.FileNotRead => new(banner.Key, InfoBarSeverity.Warning, WorkspaceText.FileNotReadTitle, WorkspaceText.FileNotReadMessage, banner.Actions, banner.Closable),
				WorkspaceBannerKind.LimitReached => new(banner.Key, InfoBarSeverity.Warning, WorkspaceText.LimitTitle, WorkspaceText.LimitMessage, banner.Actions, banner.Closable),
				WorkspaceBannerKind.WorkspaceNotFound => new(banner.Key, InfoBarSeverity.Informational, string.Empty, WorkspaceText.WorkspaceNotFoundNotice, banner.Actions, banner.Closable),
				WorkspaceBannerKind.HostNotFound => new(banner.Key, InfoBarSeverity.Informational, string.Empty, WorkspaceText.HostNotFoundNotice, banner.Actions, banner.Closable),
				WorkspaceBannerKind.UnknownLayout => new(banner.Key, InfoBarSeverity.Informational, string.Empty, WorkspaceText.UnknownLayoutNotice, banner.Actions, banner.Closable),
				_ => new(banner.Key, InfoBarSeverity.Informational, string.Empty, string.Empty, banner.Actions, banner.Closable),
			};

		private static string WithProblem(string message, string? problem)
			=> string.IsNullOrWhiteSpace(problem) ? message : message + " " + problem;

		private InfoBar BuildBanner(Banner banner)
		{
			var bar = new InfoBar
			{
				Severity = banner.Severity,
				Title = banner.Title,
				Message = banner.Message,
				IsOpen = true,
				IsClosable = banner.Closable,
			};

			if (banner.Actions != WorkspaceBannerActions.None)
			{
				var buttons = new StackPanel
				{
					Orientation = Orientation.Horizontal,
					Spacing = 8,
					Margin = new Thickness(0, 0, 0, 8),
				};

				foreach (var action in ButtonOrder.Where(action => banner.Actions.HasFlag(action)))
				{
					var chosen = action;
					var button = new Button { Content = ActionText(chosen) };

					button.Click += async (_, _) => await SafetyExtensions.IgnoreExceptions(() => RunBannerActionAsync(chosen), App.Logger);
					buttons.Children.Add(button);
				}

				bar.Content = buttons;
			}

			if (banner.Closable)
				bar.Closed += (_, _) => OnBannerClosed(banner);

			return bar;
		}

		/// <summary>Remembers that a bar was closed: the transient message is dropped, a notice is not shown again for this workspace.</summary>
		private void OnBannerClosed(Banner banner)
		{
			if (banner.Key == MessageKey)
				_message = null;
			else
				_dismissedNotices.Add(banner.Key);
		}

		private static string ActionText(WorkspaceBannerActions action)
			=> action switch
			{
				WorkspaceBannerActions.TryAgain => WorkspaceText.TryAgain,
				WorkspaceBannerActions.StartFresh => WorkspaceText.StartFresh,
				WorkspaceBannerActions.RestoreBackup => WorkspaceText.RestoreBackup,
				_ => string.Empty,
			};

		private async Task RunBannerActionAsync(WorkspaceBannerActions action)
		{
			if (_controller is not { } controller)
				return;

			var token = _lifetime.Token;

			switch (action)
			{
				case WorkspaceBannerActions.TryAgain:
					_ = await controller.ReloadAsync(token);
					break;

				case WorkspaceBannerActions.StartFresh:
					if (await ConfirmAsync(WorkspaceText.StartFreshTitle, WorkspaceText.StartFreshMessage, WorkspaceText.StartFresh) && !await controller.StartFreshAsync(token))
						ShowMessage(WorkspaceText.StartFreshRefused);

					break;

				case WorkspaceBannerActions.RestoreBackup:
					if (await ConfirmAsync(WorkspaceText.RestoreTitle, WorkspaceText.RestoreMessage, WorkspaceText.RestoreBackup) && !await controller.RestoreBackupAsync(token))
						ShowMessage(WorkspaceText.RestoreRefused);

					break;
			}
		}
	}
}
