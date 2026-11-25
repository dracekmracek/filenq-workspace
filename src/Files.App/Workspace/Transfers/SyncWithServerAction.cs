// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Files.App.Workspace.Transfers;

// The namespace is the one the generated command manager looks in (see CommandManagerGenerator); the file lives with the Transfers tab.
namespace Files.App.Actions
{
	/// <summary>
	/// Compares the folder of a server that is open with a folder of this computer that the person picks, shows what would be copied or deleted, and does it after the person confirmed, on a session of its own.
	/// </summary>
	[GeneratedRichCommand]
	internal sealed partial class SyncWithServerAction : BaseUIAction, IAction
	{
		private readonly IContentPageContext context;

		public string Label
			=> SyncText.Label;

		public string Description
			=> SyncText.Description;

		public ActionCategory Category
			=> ActionCategory.FileSystem;

		public RichGlyph Glyph
			=> new(baseGlyph: "\uE895");

		public override bool IsExecutable =>
			TransferStarter.IsInServerFolder(context) &&
			UIHelpers.CanShowDialog;

		public SyncWithServerAction()
		{
			context = Ioc.Default.GetRequiredService<IContentPageContext>();

			context.PropertyChanged += Context_PropertyChanged;
		}

		public Task ExecuteAsync(object? parameter = null)
			=> SyncStarter.SynchronizeAsync(context.ShellPage?.ShellViewModel?.WorkingDirectory);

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
