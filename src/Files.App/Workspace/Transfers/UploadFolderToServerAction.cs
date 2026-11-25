// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Files.App.Workspace.Transfers;

// The namespace is the one the generated command manager looks in (see CommandManagerGenerator); the file lives with the Transfers tab.
namespace Files.App.Actions
{
	/// <summary>Uploads a folder of this computer, which the person picks, with everything in it into the folder of a server that is open, on a session of its own and with the progress in the Transfers tab.</summary>
	[GeneratedRichCommand]
	internal sealed partial class UploadFolderToServerAction : BaseUIAction, IAction
	{
		private readonly IContentPageContext context;

		public string Label
			=> TransfersText.UploadFolderLabel;

		public string Description
			=> TransfersText.UploadFolderDescription;

		public ActionCategory Category
			=> ActionCategory.FileSystem;

		public RichGlyph Glyph
			=> new(baseGlyph: "\uE898");

		public override bool IsExecutable =>
			TransferStarter.IsInServerFolder(context) &&
			UIHelpers.CanShowDialog;

		public UploadFolderToServerAction()
		{
			context = Ioc.Default.GetRequiredService<IContentPageContext>();

			context.PropertyChanged += Context_PropertyChanged;
		}

		public Task ExecuteAsync(object? parameter = null)
			=> TransferStarter.UploadAsync(context.ShellPage?.ShellViewModel?.WorkingDirectory, folder: true);

		private void Context_PropertyChanged(object? sender, PropertyChangedEventArgs e)
		{
			switch (e.PropertyName)
			{
				case nameof(IContentPageContext.Folder):
				case nameof(IContentPageContext.ShellPage):
					OnPropertyChanged(nameof(IsExecutable));
					break;
			}
		}
	}
}
