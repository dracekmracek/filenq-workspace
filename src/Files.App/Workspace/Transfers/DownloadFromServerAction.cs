// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Files.App.Workspace.Transfers;

// The namespace is the one the generated command manager looks in (see CommandManagerGenerator); the file lives with the Transfers tab.
namespace Files.App.Actions
{
	/// <summary>Downloads the selected items of a folder of a server into a folder of this computer, on a session of their own and with the progress in the Transfers tab.</summary>
	[GeneratedRichCommand]
	internal sealed partial class DownloadFromServerAction : BaseUIAction, IAction
	{
		private readonly IContentPageContext context;

		public string Label
			=> TransfersText.DownloadLabel;

		public string Description
			=> TransfersText.DownloadDescription;

		public ActionCategory Category
			=> ActionCategory.FileSystem;

		public RichGlyph Glyph
			=> new(baseGlyph: "\uE896");

		public override bool IsExecutable =>
			context.HasSelection &&
			TransferStarter.IsInServerFolder(context) &&
			UIHelpers.CanShowDialog;

		public DownloadFromServerAction()
		{
			context = Ioc.Default.GetRequiredService<IContentPageContext>();

			context.PropertyChanged += Context_PropertyChanged;
		}

		public Task ExecuteAsync(object? parameter = null)
			=> TransferStarter.DownloadAsync(context.SelectedItems.ToArray());

		private void Context_PropertyChanged(object? sender, PropertyChangedEventArgs e)
		{
			switch (e.PropertyName)
			{
				case nameof(IContentPageContext.Folder):
				case nameof(IContentPageContext.HasSelection):
				case nameof(IContentPageContext.ShellPage):
					OnPropertyChanged(nameof(IsExecutable));
					break;
			}
		}
	}
}
