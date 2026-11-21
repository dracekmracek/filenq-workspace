// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote;
using System.Diagnostics.CodeAnalysis;

namespace Files.App.Workspace.Remote
{
	/// <summary>
	/// The paths of SFTP locations as the file manager handles them: <c>sftp://user@host:port/path</c>, with the path literally as the server has it
	/// (<see cref="SftpUrl.ToExplorerPath"/>). The root of a server is the address without a path.
	/// </summary>
	internal static class SftpPaths
	{
		private const string Scheme = "sftp://";

		public static bool IsSftpPath([NotNullWhen(true)] string? path)
			=> !string.IsNullOrEmpty(path) && path.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase);

		/// <summary>
		/// The address that <paramref name="path"/> stands for. The file manager joins names with a backslash in some places, as it does for local paths; a name
		/// that holds a backslash is never listed (see <see cref="SftpItems.IsListed"/>), so a backslash in a path is always a separator.
		/// </summary>
		public static bool TryParse([NotNullWhen(true)] string? path, [NotNullWhen(true)] out SftpUrl? url)
		{
			// Every lookup of a storage item passes here, local paths included: they must cost a prefix check and nothing more.
			if (!IsSftpPath(path))
			{
				url = null;

				return false;
			}

			return SftpUrl.TryParseExplorerPath(path.Replace('\\', '/'), out url, out _);
		}
	}
}
