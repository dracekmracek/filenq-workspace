// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Files.App.Workspace.Hosts;
using Microsoft.UI.Xaml.Controls;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;

namespace Files.App.Workspace
{
	/// <summary>
	/// A kind of tab whose content is not an explorer shell (<see cref="ShellPanesPage"/>): it has a fixed header and icon and no path
	/// that could be looked up for them.
	/// </summary>
	/// <param name="PageType">The page that is the tab's content. It must implement <see cref="ITabBarItemContent"/>.</param>
	/// <param name="Header">The title of the tab and of the window while the tab is selected.</param>
	/// <param name="Glyph">A glyph of the symbol font for the tab icon.</param>
	internal sealed record NonShellTabKind(Type PageType, string Header, string Glyph);

	/// <summary>
	/// The tab kinds besides the explorer. Upstream code that creates, restores, duplicates or moves tabs asks this class before it
	/// treats a tab's navigation parameter as a path (see "Changes to upstream-owned files" in UPSTREAM.md). A new kind is one entry in
	/// <see cref="Kinds"/>.
	/// </summary>
	internal static class NonShellTabKinds
	{
		private static readonly NonShellTabKind[] Kinds =
		[
			new(typeof(HostsPage), HostsText.TabHeader, "\uE839"),
		];

		/// <summary>Finds the kind whose content page is <paramref name="pageType"/>.</summary>
		public static bool TryFind(Type? pageType, [NotNullWhen(true)] out NonShellTabKind? kind)
		{
			foreach (var candidate in Kinds)
			{
				if (candidate.PageType == pageType)
				{
					kind = candidate;
					return true;
				}
			}

			kind = null;
			return false;
		}

		/// <summary>Finds a kind by the full name of its page type, which is how a saved tab names its content.</summary>
		public static bool TryFindByTypeName(string? typeName, [NotNullWhen(true)] out NonShellTabKind? kind)
		{
			foreach (var candidate in Kinds)
			{
				if (!string.IsNullOrEmpty(typeName) && string.Equals(candidate.PageType.FullName, typeName, StringComparison.Ordinal))
				{
					kind = candidate;
					return true;
				}
			}

			kind = null;
			return false;
		}

		/// <summary>
		/// Whether text produced by <see cref="TabBarItemParameter.Serialize"/> describes a tab of one of these kinds. False for anything
		/// that cannot be read.
		/// </summary>
		public static bool IsNonShellPayload(string? serializedTab)
		{
			if (string.IsNullOrEmpty(serializedTab))
				return false;

			try
			{
				var typeName = JsonNode.Parse(serializedTab)?[nameof(TabBarItemParameter.InitialPageType)]?.GetValue<string>();
				return TryFindByTypeName(typeName, out _);
			}
			catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
			{
				return false;
			}
		}

		/// <summary>
		/// Adds a tab of <paramref name="kind"/>, as <c>NavigationHelpers.AddNewTabByParamAsync</c> does for an explorer tab, and selects it
		/// when <paramref name="switchToNewTab"/> is set.
		/// </summary>
		public static void AddTab(NonShellTabKind kind, object? navigationParameter, int atIndex, bool switchToNewTab)
		{
			var tabItem = new TabBarItem()
			{
				Header = kind.Header,
				IconSource = new FontIconSource { Glyph = kind.Glyph },
				Description = kind.Header,
				ToolTipText = kind.Header,
				AllowStorageItemDrop = false,
			};

			tabItem.NavigationParameter = new TabBarItemParameter()
			{
				InitialPageType = kind.PageType,
				NavigationParameter = navigationParameter,
			};

			var index = atIndex == -1 ? MainPageViewModel.AppInstances.Count : atIndex;
			MainPageViewModel.AppInstances.Insert(index, tabItem);

			if (switchToNewTab)
				App.AppModel.TabStripSelectedIndex = index;
		}

		/// <summary>
		/// Selects the first open tab of <paramref name="kind"/> and returns true, or returns false when there is none.
		/// </summary>
		public static bool TrySelectExisting(NonShellTabKind kind)
		{
			for (var index = 0; index < MainPageViewModel.AppInstances.Count; index++)
			{
				if (MainPageViewModel.AppInstances[index].NavigationParameter?.InitialPageType == kind.PageType)
				{
					App.AppModel.TabStripSelectedIndex = index;
					return true;
				}
			}

			return false;
		}
	}
}
