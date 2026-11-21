// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote;
using FilenQ.Sftp;

namespace Files.App.Workspace.Remote
{
	/// <summary>
	/// Where a remote file or folder is, as one unchangeable value: the address, the path in the form the file manager writes it, and what the listing
	/// that produced the item said about it. A storage item swaps its state when it is renamed, so a reader never sees half of a rename.
	/// </summary>
	internal sealed class SftpItemState
	{
		private SftpItemState(SftpUrl location, SftpEntry? entry)
		{
			Location = location;
			ExplorerPath = location.ToExplorerPath();
			RemotePath = location.Path ?? SftpPath.Root;
			Name = NameOf(location);
			Entry = entry;
		}

		public SftpUrl Location { get; }

		/// <summary>The path as the file manager writes and compares it: <c>sftp://user@host:port/path</c>, and without a path for the root.</summary>
		public string ExplorerPath { get; }

		/// <summary>The absolute path on the server.</summary>
		public string RemotePath { get; }

		/// <summary>The name within the folder; for the root the server, so that a tab or a title has something to show.</summary>
		public string Name { get; }

		/// <summary>What the listing said, or <see langword="null"/> for an item that was opened by its address.</summary>
		public SftpEntry? Entry { get; }

		public bool IsRoot
			=> RemotePath == SftpPath.Root;

		public static SftpItemState Create(SftpUrl location, SftpEntry? entry = null)
		{
			ArgumentNullException.ThrowIfNull(location);

			return new SftpItemState(location, entry);
		}

		/// <summary>The address of an item in this folder. The name must be a valid one (<see cref="SftpPath.IsValidName"/>).</summary>
		public SftpUrl ChildLocation(string name)
			=> Location.WithPath(SftpPath.Combine(RemotePath, name));

		/// <summary>The folder above, or <see langword="null"/> for the root.</summary>
		public SftpUrl? ParentLocation()
			=> SftpPath.GetParent(RemotePath) is { } parent ? Location.WithPath(parent) : null;

		/// <summary>The same item at another place (after a rename or a move); what the listing said is kept, with the new name and path.</summary>
		public SftpItemState MovedTo(SftpUrl location)
		{
			var path = location.Path ?? SftpPath.Root;

			return new SftpItemState(location, Entry is null ? null : Entry with { Name = SftpPath.GetName(path), FullPath = path });
		}

		private static string NameOf(SftpUrl location)
		{
			if (location.Path is null or SftpPath.Root)
				return location.Port == SftpUrl.DefaultPort ? location.Host : $"{location.Host}:{location.Port}";

			return SftpPath.GetName(location.Path);
		}
	}
}
