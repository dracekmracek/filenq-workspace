// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote;
using FilenQ.RemoteFiles;

namespace Files.App.Workspace.Remote
{
	/// <summary>
	/// Where a remote file or folder is, as one unchangeable value: the address, the path in the form the file manager writes it, and what the listing
	/// that produced the item said about it. A storage item swaps its state when it is renamed, so a reader never sees half of a rename.
	/// </summary>
	internal sealed class RemoteItemState
	{
		private RemoteItemState(RemoteUrl location, RemoteEntry? entry)
		{
			Location = location;
			ExplorerPath = location.ToExplorerPath();
			RemotePath = location.Path ?? RemotePaths.Root;
			Name = NameOf(location);
			Entry = entry;
		}

		public RemoteUrl Location { get; }

		/// <summary>The path as the file manager writes and compares it: <c>sftp://user@host:port/path</c> (or another scheme of <see cref="RemoteUrl"/>), and without a path for the root.</summary>
		public string ExplorerPath { get; }

		/// <summary>The absolute path on the server.</summary>
		public string RemotePath { get; }

		/// <summary>The name within the folder; for the root the server, so that a tab or a title has something to show.</summary>
		public string Name { get; }

		/// <summary>What the listing said, or <see langword="null"/> for an item that was opened by its address.</summary>
		public RemoteEntry? Entry { get; }

		public bool IsRoot
			=> RemotePath == RemotePaths.Root;

		public static RemoteItemState Create(RemoteUrl location, RemoteEntry? entry = null)
		{
			ArgumentNullException.ThrowIfNull(location);

			return new RemoteItemState(location, entry);
		}

		/// <summary>The address of an item in this folder. The name must be a valid one (<see cref="RemotePaths.IsValidName"/>).</summary>
		public RemoteUrl ChildLocation(string name)
			=> Location.WithPath(RemotePaths.Combine(RemotePath, name));

		/// <summary>The folder above, or <see langword="null"/> for the root.</summary>
		public RemoteUrl? ParentLocation()
			=> RemotePaths.GetParent(RemotePath) is { } parent ? Location.WithPath(parent) : null;

		/// <summary>The same item at another place (after a rename or a move); what the listing said is kept, with the new name and path.</summary>
		public RemoteItemState MovedTo(RemoteUrl location)
		{
			var path = location.Path ?? RemotePaths.Root;

			return new RemoteItemState(location, Entry is null ? null : Entry with { Name = RemotePaths.GetName(path), FullPath = path });
		}

		private static string NameOf(RemoteUrl location)
		{
			if (location.Path is null or RemotePaths.Root)
				return location.Port == RemoteUrl.DefaultPortOf(location.Scheme) ? location.Host : $"{location.Host}:{location.Port}";

			return RemotePaths.GetName(location.Path);
		}
	}
}
