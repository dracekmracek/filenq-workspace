// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Files.App.Workspace.Tiles;
using FilenQ.Workspace.Controller;

// The namespace is the one the generated command manager looks in (see CommandManagerGenerator); the file lives with the workspace tab.
namespace Files.App.Actions
{
	/// <summary>Opens the workspace tab, or selects it when it is already open.</summary>
	[GeneratedRichCommand]
	internal sealed class OpenWorkspaceAction : IAction
	{
		public string Label
			=> WorkspaceText.TabHeader;

		public string Description
			=> WorkspaceText.ActionDescription;

		public ActionCategory Category
			=> ActionCategory.Open;

		public RichGlyph Glyph
			=> new(baseGlyph: "\uE80A");

		public Task ExecuteAsync(object? parameter = null)
		{
			WorkspaceTabs.Open(WorkspaceTabTarget.Default);

			return Task.CompletedTask;
		}
	}
}
