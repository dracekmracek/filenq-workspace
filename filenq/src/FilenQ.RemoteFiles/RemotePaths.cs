// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;

namespace FilenQ.RemoteFiles;

/// <summary>
/// Remote paths as every protocol takes them: <c>/</c> separators, no interpretation of <c>..</c> (a link may make it mean something else on the server). What a protocol adds to that (the FTP
/// client library changes a backslash and white space at the end, SFTP has limits of its own) is checked by its session, which refuses the path with an <see cref="ArgumentException"/>.
/// </summary>
public static class RemotePaths
{
	public const string Root = "/";

	/// <summary>The longest path that a helper of this layer makes or accepts, in UTF-8 bytes: what every server of the protocols takes, and what a session refuses beyond.</summary>
	public const int MaxPathBytes = 4096;

	/// <summary>The longest name that a helper of this layer makes or accepts, in UTF-8 bytes: the usual limit of the servers' file systems. A session refuses what its own server cannot take.</summary>
	public const int MaxNameBytes = 255;

	public static bool IsAbsolute(string path)
	{
		ArgumentNullException.ThrowIfNull(path);

		return path.Length > 0 && path[0] == '/';
	}

	/// <summary>
	/// Collapses repeated separators and <c>.</c> segments and removes a trailing separator. Does not touch <c>..</c>. An empty path stays empty, <c>/</c> stays <c>/</c>, and a relative path that
	/// is nothing but dots becomes <c>.</c>.
	/// </summary>
	public static string Normalize(string path)
	{
		ArgumentNullException.ThrowIfNull(path);

		if (path.Length is 0)
			return path;

		bool absolute = path[0] == '/';
		List<string> segments = [];

		foreach (string segment in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
		{
			if (segment is not ".")
				segments.Add(segment);
		}

		if (segments.Count is 0)
			return absolute ? Root : ".";

		string joined = string.Join('/', segments);

		return absolute ? "/" + joined : joined;
	}

	/// <summary>
	/// True for a name that can safely be one segment of a path: not empty, not <c>.</c> or <c>..</c>, without <c>/</c> or NUL, and not longer than <see cref="MaxNameBytes"/>. A server could return anything
	/// as a name; whatever is not valid here is never turned into a path, so a name can never lead out of the folder it was listed in.
	/// </summary>
	public static bool IsValidName(string? name)
		=> !string.IsNullOrEmpty(name) && name is not ("." or "..") && name.AsSpan().IndexOfAny('/', '\0') < 0 && Encoding.UTF8.GetByteCount(name) <= MaxNameBytes;

	/// <summary>Appends <paramref name="name"/> to <paramref name="directory"/> with one separator. The name must be one segment: not empty, not <c>.</c> or <c>..</c>, without <c>/</c> or NUL.</summary>
	/// <exception cref="ArgumentException">The name is none that a path can end in.</exception>
	public static string Combine(string directory, string name)
	{
		ArgumentNullException.ThrowIfNull(directory);

		if (string.IsNullOrEmpty(name) || name is "." or ".." || name.AsSpan().IndexOfAny('/', '\0') >= 0)
			throw new ArgumentException("The name must be one segment of a path.", nameof(name));

		if (directory.Length is 0)
			return name;

		return directory[^1] == '/' ? directory + name : directory + '/' + name;
	}

	/// <summary>The folder that contains <paramref name="path"/>, or <see langword="null"/> for the root and for a path without a separator.</summary>
	public static string? GetParent(string path)
	{
		string normalized = Normalize(path);

		if (normalized is Root or "." or "")
			return null;

		int slash = normalized.LastIndexOf('/');

		return slash switch
		{
			< 0 => null,
			0 => Root,
			_ => normalized[..slash],
		};
	}

	/// <summary>The last segment of <paramref name="path"/>. Empty for the root.</summary>
	public static string GetName(string path)
	{
		string normalized = Normalize(path);

		if (normalized is Root or "." or "")
			return string.Empty;

		int slash = normalized.LastIndexOf('/');

		return slash < 0 ? normalized : normalized[(slash + 1)..];
	}

	/// <summary>
	/// Throws for a path that no protocol could use: empty, relative (the working directory of a connection is not something to depend on), or holding a control character. The stricter rules of a
	/// protocol are its session's.
	/// </summary>
	internal static void ThrowIfInvalid(string path, string parameterName)
	{
		ArgumentException.ThrowIfNullOrEmpty(path, parameterName);

		if (!IsAbsolute(path))
			throw new ArgumentException("A path must be absolute (begin with '/').", parameterName);

		foreach (char c in path)
		{
			if (char.IsControl(c) || c is '\u2028' or '\u2029')
				throw new ArgumentException("A path must not contain a control character.", parameterName);
		}
	}

	/// <summary>
	/// Throws for a path that does not end in the name of something: the root, or a last segment of <c>.</c> or <c>..</c>. Such a path is no target for a save, a delete or a rename, and reading
	/// <c>folder/.</c> as "the folder itself" is a classic way to remove more than was meant. It looks at the path as the caller wrote it: <see cref="Normalize"/> would turn <c>folder/.</c> into <c>folder</c>.
	/// </summary>
	internal static void ThrowIfNamesNoEntry(string path, string parameterName)
	{
		ReadOnlySpan<char> trimmed = path.AsSpan().TrimEnd('/');
		ReadOnlySpan<char> last = trimmed[(trimmed.LastIndexOf('/') + 1)..];

		if (last.IsEmpty || last is "." or "..")
			throw new ArgumentException("The path must end in the name of a file or folder, not in the root, '.' or '..'.", parameterName);
	}
}
