// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles.Storage;
using Windows.Storage;

namespace Files.App.Workspace.Hosts
{
	/// <summary>
	/// The one <see cref="ProfileStore"/> of this process, created on first use. The file lives in the application's local data folder, so
	/// that a normal and an elevated instance, or two windows, are expected to share it (not tried); the store's own lock keeps their
	/// writes apart.
	/// </summary>
	internal static class HostProfileStore
	{
		private const string FolderName = "FilenQ";

		private static readonly Lazy<ProfileStore> Store = new(Create, LazyThreadSafetyMode.ExecutionAndPublication);

		public static ProfileStore Instance
			=> Store.Value;

		private static ProfileStore Create()
		{
			var filePath = SystemIO.Path.Combine(ApplicationData.Current.LocalFolder.Path, FolderName, ProfileStore.DefaultFileName);

			// No secret store is given yet: nothing in this application saves a secret.
			return new ProfileStore(filePath, secrets: null, logger: App.Logger);
		}
	}
}
