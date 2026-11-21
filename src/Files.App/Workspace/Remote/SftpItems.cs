// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote;
using FilenQ.Sftp;
using Windows.Storage;

namespace Files.App.Workspace.Remote
{
	/// <summary>What a listing of a remote folder turns into: which entries the file manager shows and which storage item stands for one.</summary>
	internal static class SftpItems
	{
		/// <summary>
		/// Whether an entry is shown. A socket, a device or a pipe cannot be opened or transferred, so it is not listed. A name with a backslash is not listed
		/// either: the file manager writes and cuts paths at both kinds of slash, so it could not address such an item without addressing another one.
		/// </summary>
		public static bool IsListed(SftpEntry entry)
			=> entry.Kind is not SftpEntryKind.Other && !entry.Name.Contains('\\', StringComparison.Ordinal);

		/// <summary>True for a name that can be looked up or created in a folder: valid for the server, and without a backslash (see <see cref="IsListed"/>).</summary>
		public static bool IsUsableName(string? name)
			=> name is not null && SftpPath.IsValidName(name) && !name.Contains('\\', StringComparison.Ordinal);

		/// <summary>The storage item of a file or folder whose kind is known (a link is resolved to what it points to before).</summary>
		public static IStorageItem Create(SftpUrl location, SftpEntry entry)
			=> entry.IsDirectory ? new SftpStorageFolder(location, entry) : new SftpStorageFile(location, entry);

		/// <summary>
		/// The entry of a symbolic link as the file manager shows it: a folder when the link points to one and a file otherwise (also when it points nowhere,
		/// so that it can be seen and deleted). Name and path stay those of the link; size and time are the target's.
		/// </summary>
		public static SftpEntry AsShown(SftpEntry link, SftpEntry? target)
			=> target is null
				? link with { Kind = SftpEntryKind.File }
				: target with { Name = link.Name, FullPath = link.FullPath, Kind = target.IsDirectory ? SftpEntryKind.Directory : SftpEntryKind.File };
	}
}
