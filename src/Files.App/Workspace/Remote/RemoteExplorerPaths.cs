// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote;
using System.Diagnostics.CodeAnalysis;

namespace Files.App.Workspace.Remote
{
	/// <summary>
	/// The paths of remote locations as the file manager handles them: <c>sftp://user@host:port/path</c>, <c>ftpes://user@host:port/path</c>, <c>ftps://…</c> and
	/// <c>ftp-insecure://…</c> (<see cref="RemoteUrl"/>; <c>ftp://</c> is read as <c>ftpes://</c>), with the path literally as the server has it
	/// (<see cref="RemoteUrl.ToExplorerPath"/>). The root of a server is the address without a path.
	/// </summary>
	/// <remarks>
	/// A path that starts with one of these schemes belongs to this layer whether or not it can be read as an address: it is never handed on to the FTP code of upstream
	/// (which accepts any certificate and sends in the clear), so a typing error cannot turn into an insecure connection.
	/// </remarks>
	internal static class RemoteExplorerPaths
	{
		/// <summary>The schemes that this layer answers for, as the address bar and the storage items write them. <c>ftp://</c> is the one of upstream's FTP, and answered for here.</summary>
		private static readonly string[] Schemes = ["sftp://", "ftpes://", "ftps://", "ftp://", "ftp-insecure://"];

		/// <summary>True for a path that starts with one of the schemes of this layer; the case of the scheme does not matter.</summary>
		public static bool IsRemotePath([NotNullWhen(true)] string? path)
		{
			if (string.IsNullOrEmpty(path))
				return false;

			foreach (var scheme in Schemes)
			{
				if (path.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
					return true;
			}

			return false;
		}

		/// <summary>
		/// The address that <paramref name="path"/> stands for. The file manager joins names with a backslash in some places, as it does for local paths; a name
		/// that holds a backslash is never listed (see <see cref="RemoteItems.IsListed"/>), so a backslash in a path is always a separator.
		/// </summary>
		public static bool TryParse([NotNullWhen(true)] string? path, [NotNullWhen(true)] out RemoteUrl? url)
		{
			// Every lookup of a storage item passes here, local paths included: they must cost a prefix check and nothing more.
			if (!IsRemotePath(path))
			{
				url = null;

				return false;
			}

			return RemoteUrl.TryParseExplorerPath(path.Replace('\\', '/'), out url, out _);
		}
	}
}
