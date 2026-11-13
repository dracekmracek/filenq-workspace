// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Files.App.Workspace;
using Files.App.Workspace.Hosts;

// The namespace is the one the generated command manager looks in (see CommandManagerGenerator); the file lives with the Hosts tab.
namespace Files.App.Actions
{
	/// <summary>Opens the Hosts tab, or selects it when it is already open.</summary>
	[GeneratedRichCommand]
	internal sealed class OpenHostsAction : IAction
	{
		public string Label
			=> HostsText.TabHeader;

		public string Description
			=> HostsText.ActionDescription;

		public ActionCategory Category
			=> ActionCategory.Open;

		public RichGlyph Glyph
			=> new(baseGlyph: "\uE839");

		public Task ExecuteAsync(object? parameter = null)
		{
			if (NonShellTabKinds.TryFind(typeof(HostsPage), out var kind) && NonShellTabKinds.TrySelectExisting(kind))
				return Task.CompletedTask;

			return NavigationHelpers.AddNewTabByParamAsync(typeof(HostsPage), null);
		}
	}
}
