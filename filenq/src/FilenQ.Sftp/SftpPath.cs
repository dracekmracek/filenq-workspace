// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;

namespace FilenQ.Sftp;

/// <summary>
/// Remote paths. An SFTP server addresses files with <c>/</c>, whatever the local system is, so these helpers never use
/// <see cref="System.IO.Path"/>. They are lexical: they do not know where a symbolic link points, which is why <c>..</c> segments are never
/// collapsed (<c>/a/link/../b</c> is not <c>/a/b</c> when <c>link</c> is a link).
/// </summary>
public static class SftpPath
{
	/// <summary>The longest path accepted by the library, in UTF-8 bytes (the usual <c>PATH_MAX</c> of the servers' operating systems).</summary>
	public const int MaxPathBytes = 4096;

	/// <summary>The longest single name accepted by the library, in UTF-8 bytes (the usual limit of the servers' file systems).</summary>
	public const int MaxNameBytes = 255;

	public const string Root = "/";

	public static bool IsAbsolute(string path)
	{
		ArgumentNullException.ThrowIfNull(path);

		return path.Length > 0 && path[0] == '/';
	}

	/// <summary>
	/// True for a name that can safely be one segment of a path: not empty, not <c>.</c> or <c>..</c>, without <c>/</c> or NUL, and not longer than
	/// <see cref="MaxNameBytes"/>. A server could return anything as a name; whatever is not valid here is never turned into a path, so a name can
	/// never lead out of the folder it was listed in.
	/// </summary>
	public static bool IsValidName(string? name)
		=> IsValidName(name, MaxNameBytes);

	internal static bool IsValidName(string? name, int maxBytes)
	{
		if (string.IsNullOrEmpty(name) || name is "." or "..")
			return false;

		if (name.AsSpan().IndexOfAny('/', '\0') >= 0)
			return false;

		return Utf8Length(name) <= maxBytes;
	}

	/// <summary>Appends <paramref name="name"/> to <paramref name="directory"/>. The name must be valid (<see cref="IsValidName"/>).</summary>
	public static string Combine(string directory, string name)
	{
		ArgumentNullException.ThrowIfNull(directory);

		if (!IsValidName(name))
			throw new ArgumentException("The name is not a valid file name on a server.", nameof(name));

		if (directory.Length is 0)
			return name;

		return directory[^1] == '/' ? directory + name : directory + '/' + name;
	}

	/// <summary>
	/// Collapses repeated separators and <c>.</c> segments and removes a trailing separator. Does not touch <c>..</c>. An empty path stays empty
	/// (the server's working directory), <c>/</c> stays <c>/</c>.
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

	/// <summary>Throws for a path that no server could use: empty, containing NUL, or longer than <see cref="MaxPathBytes"/>.</summary>
	internal static void ThrowIfInvalid(string path, string parameterName)
	{
		ArgumentException.ThrowIfNullOrEmpty(path, parameterName);

		if (path.Contains('\0', StringComparison.Ordinal))
			throw new ArgumentException("A path must not contain a NUL character.", parameterName);

		if (Utf8Length(path) > MaxPathBytes)
			throw new ArgumentException($"A path must not be longer than {MaxPathBytes} bytes.", parameterName);
	}

	/// <summary>
	/// Throws for a path that does not end in the name of something: the root, or a last segment of <c>.</c> or <c>..</c>. Such a path is no target for a
	/// delete or a rename, and reading <c>folder/.</c> as "the folder itself" is a classic way to remove more than was meant (<c>rm -r</c> refuses it as well).
	/// It looks at the path as the caller wrote it: <see cref="Normalize"/> would turn <c>folder/.</c> into <c>folder</c>.
	/// </summary>
	internal static void ThrowIfNamesNoEntry(string path, string parameterName)
	{
		ReadOnlySpan<char> trimmed = path.AsSpan().TrimEnd('/');
		ReadOnlySpan<char> last = trimmed[(trimmed.LastIndexOf('/') + 1)..];

		if (last.IsEmpty || last is "." or "..")
			throw new ArgumentException("The path must end in the name of a file or folder, not in the root, '.' or '..'.", parameterName);
	}

	private static int Utf8Length(string text)
		=> Encoding.UTF8.GetByteCount(text);
}
