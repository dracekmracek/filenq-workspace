// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Files.App.Workspace;
using Files.App.Workspace.Network;

// The namespace is the one the generated command manager looks in (see CommandManagerGenerator); the file lives with the Network tab.
namespace Files.App.Actions
{
	/// <summary>Opens the Network tab, or selects it when it is already open.</summary>
	[GeneratedRichCommand]
	internal sealed class OpenNetworkAction : IAction
	{
		public string Label
			=> NetworkText.TabHeader;

		public string Description
			=> NetworkText.ActionDescription;

		public ActionCategory Category
			=> ActionCategory.Open;

		public RichGlyph Glyph
			=> new(baseGlyph: "\uE774");

		public Task ExecuteAsync(object? parameter = null)
		{
			if (NonShellTabKinds.TryFind(typeof(NetworkPage), out var kind) && NonShellTabKinds.TrySelectExisting(kind))
				return Task.CompletedTask;

			return NavigationHelpers.AddNewTabByParamAsync(typeof(NetworkPage), null);
		}
	}
}
