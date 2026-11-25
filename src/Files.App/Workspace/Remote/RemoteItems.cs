// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote;
using FilenQ.RemoteFiles;
using Windows.Storage;

namespace Files.App.Workspace.Remote
{
	/// <summary>What a listing of a remote folder turns into: which entries the file manager shows and which storage item stands for one.</summary>
	internal static class RemoteItems
	{
		/// <summary>
		/// Whether an entry is shown. A socket, a device or a pipe cannot be opened or transferred, so it is not listed. A name with a backslash is not listed
		/// either: the file manager writes and cuts paths at both kinds of slash, so it could not address such an item without addressing another one.
		/// </summary>
		public static bool IsListed(RemoteEntry entry)
			=> entry.Kind is not RemoteEntryKind.Other && !entry.Name.Contains('\\', StringComparison.Ordinal);

		/// <summary>
		/// True for a name that can be looked up or created in a folder of a server of <paramref name="protocol"/>: valid for that protocol (an FTP server takes fewer names than an
		/// SFTP one, see <see cref="RemoteNaming.IsValidName"/>), and without a backslash (see <see cref="IsListed"/>).
		/// </summary>
		public static bool IsUsableName(RemoteProtocol protocol, string? name)
			=> name is not null && RemoteNaming.IsValidName(protocol, name) && !name.Contains('\\', StringComparison.Ordinal);

		/// <summary>The storage item of a file or folder whose kind is known (a link is resolved to what it points to before).</summary>
		public static IStorageItem Create(RemoteUrl location, RemoteEntry entry)
			=> entry.IsDirectory ? new RemoteStorageFolder(location, entry) : new RemoteStorageFile(location, entry);

		/// <summary>
		/// The entry of a symbolic link as the file manager shows it: a folder when the link points to one and a file otherwise (also when it points nowhere,
		/// so that it can be seen and deleted). Name and path stay those of the link; size and time are the target's.
		/// </summary>
		public static RemoteEntry AsShown(RemoteEntry link, RemoteEntry? target)
			=> target is null
				? link with { Kind = RemoteEntryKind.File }
				: target with { Name = link.Name, FullPath = link.FullPath, Kind = target.IsDirectory ? RemoteEntryKind.Directory : RemoteEntryKind.File };
	}
}
