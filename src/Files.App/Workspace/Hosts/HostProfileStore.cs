// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles.Secrets;
using FilenQ.Profiles.Storage;
using FilenQ.Secrets.Windows;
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

		private static readonly Lazy<ISecretStore> SecretStore = new(() => new WindowsSecretStore(App.Logger), LazyThreadSafetyMode.ExecutionAndPublication);

		private static readonly Lazy<ProfileStore> Store = new(Create, LazyThreadSafetyMode.ExecutionAndPublication);

		public static ProfileStore Instance
			=> Store.Value;

		/// <summary>
		/// The one secret store of this process: the Windows Credential Manager of the user. The profile store deletes the secrets of what is removed
		/// from it, so it is given this store, and connections and the login editor use the same one.
		/// </summary>
		public static ISecretStore Secrets
			=> SecretStore.Value;

		private static ProfileStore Create()
		{
			var filePath = SystemIO.Path.Combine(ApplicationData.Current.LocalFolder.Path, FolderName, ProfileStore.DefaultFileName);

			return new ProfileStore(filePath, Secrets, logger: App.Logger);
		}
	}
}
