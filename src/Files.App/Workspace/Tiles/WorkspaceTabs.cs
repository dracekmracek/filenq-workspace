// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Workspace.Controller;

namespace Files.App.Workspace.Tiles
{
	/// <summary>Opens workspace tabs, and says how a tab of this kind is named.</summary>
	internal static class WorkspaceTabs
	{
		/// <summary>
		/// Opens a tab for the workspace that <paramref name="target"/> names and selects it, or selects the tab that already shows it: two tabs on one workspace would each hold a copy of it,
		/// and the one written last would win. A tab never connects by itself, so there is nothing to ask before it is opened.
		/// </summary>
		public static void Open(WorkspaceTabTarget target)
		{
			ArgumentNullException.ThrowIfNull(target);

			if (!NonShellTabKinds.TryFind(typeof(WorkspacePage), out var kind))
				return;

			if (TrySelectShowing(target))
				return;

			NonShellTabKinds.AddTab(kind, target.Serialize(), -1, switchToNewTab: true);
		}

		/// <summary>The header of a workspace tab that is made from its saved parameter: the name that the workspace had when the tab was last saved. Null when it says none.</summary>
		public static string? HeaderOf(object? navigationParameter)
			=> navigationParameter is string text && WorkspaceTabTarget.TryParse(text, out var target) ? target.Title : null;

		/// <summary>Names the tab that holds <paramref name="content"/>: the header, the description and the tooltip of the tab item. Does nothing when no tab holds it.</summary>
		public static void Rename(ITabBarItemContent content, string title)
		{
			ArgumentNullException.ThrowIfNull(content);

			for (var index = 0; index < MainPageViewModel.AppInstances.Count; index++)
			{
				var tab = MainPageViewModel.AppInstances[index];

				if (!ReferenceEquals(tab.TabItemContent, content))
					continue;

				tab.Header = title;
				tab.Description = title;
				tab.ToolTipText = title;

				return;
			}
		}

		/// <summary>
		/// Selects the first workspace tab that shows what <paramref name="target"/> asks for: the workspace it names, or, when it names none, a workspace on the host it names. A tab keeps
		/// the workspace and the host that it showed last (see <see cref="WorkspacePage"/>), so a tab that was switched to another workspace is not mistaken for the first one.
		/// </summary>
		private static bool TrySelectShowing(WorkspaceTabTarget target)
		{
			if (target.Workspace == Guid.Empty && target.Host == Guid.Empty)
				return NonShellTabKinds.TryFind(typeof(WorkspacePage), out var any) && NonShellTabKinds.TrySelectExisting(any);

			for (var index = 0; index < MainPageViewModel.AppInstances.Count; index++)
			{
				var parameter = MainPageViewModel.AppInstances[index].NavigationParameter;

				if (parameter?.InitialPageType != typeof(WorkspacePage))
					continue;

				if (parameter.NavigationParameter is not string text || !WorkspaceTabTarget.TryParse(text, out var shown))
					continue;

				var same = target.Workspace != Guid.Empty
					? shown.Workspace == target.Workspace
					: shown.Host == target.Host;

				if (!same)
					continue;

				App.AppModel.TabStripSelectedIndex = index;

				return true;
			}

			return false;
		}
	}
}
