// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Workspace.Storage;
using Windows.Storage;

namespace Files.App.Workspace.Tiles
{
	/// <summary>
	/// The one <see cref="WorkspaceStore"/> of this process, created on first use. The file lives next to the file of the hosts in the application's local data folder, so that two windows
	/// (and a normal and an elevated instance) are expected to share it; the store's own lock keeps their writes apart.
	/// </summary>
	internal static class WorkspaceStores
	{
		private const string FolderName = "FilenQ";

		private static readonly Lazy<WorkspaceStore> Store = new(Create, LazyThreadSafetyMode.ExecutionAndPublication);

		public static WorkspaceStore Instance
			=> Store.Value;

		private static WorkspaceStore Create()
		{
			var filePath = SystemIO.Path.Combine(ApplicationData.Current.LocalFolder.Path, FolderName, WorkspaceStore.DefaultFileName);

			return new WorkspaceStore(filePath, logger: App.Logger);
		}
	}
}
