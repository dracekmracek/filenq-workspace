// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Files.App.Workspace;
using Files.App.Workspace.Transfers;

// The namespace is the one the generated command manager looks in (see CommandManagerGenerator); the file lives with the Transfers tab.
namespace Files.App.Actions
{
	/// <summary>Opens the Transfers tab, or selects it when it is already open.</summary>
	[GeneratedRichCommand]
	internal sealed class OpenTransfersAction : IAction
	{
		public string Label
			=> TransfersText.TabHeader;

		public string Description
			=> TransfersText.ActionDescription;

		public ActionCategory Category
			=> ActionCategory.Open;

		public RichGlyph Glyph
			=> new(baseGlyph: "\uE8AB");

		public Task ExecuteAsync(object? parameter = null)
		{
			if (NonShellTabKinds.TryFind(typeof(TransfersPage), out var kind) && NonShellTabKinds.TrySelectExisting(kind))
				return Task.CompletedTask;

			return NavigationHelpers.AddNewTabByParamAsync(typeof(TransfersPage), null);
		}
	}
}
