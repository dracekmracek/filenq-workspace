// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Profiles.Import;

/// <summary>The paths of an OpenSSH client configuration: <c>~</c> for the home folder, and the file names of an <c>Include</c> with wildcards.</summary>
internal static class SshConfigPaths
{
	private static readonly char[] s_unixSeparators = ['/'];
	private static readonly char[] s_windowsSeparators = ['/', '\\'];

	/// <summary>Writes <c>~</c> and <c>~/…</c> as the home folder. <c>~name</c>, the home of another account, is left as it is: nothing here can look it up.</summary>
	public static string ExpandHome(string path, string home)
	{
		if (path == "~")
			return home;

		if (path.StartsWith("~/", StringComparison.Ordinal) || (Path.DirectorySeparatorChar == '\\' && path.StartsWith("~\\", StringComparison.Ordinal)))
			return ToPlatformSeparators(Path.Combine(home, path[2..]));

		return path;
	}

	/// <summary>
	/// Writes a path with the separator of the platform. OpenSSH takes <c>/</c> on Windows too, and a configuration written on another system is full of it; a path that has both
	/// kinds (<c>C:\Users\me\.ssh/key</c>) is an odd thing to show and to compare.
	/// </summary>
	public static string ToPlatformSeparators(string path)
		=> Path.DirectorySeparatorChar == '/' ? path : path.Replace('/', Path.DirectorySeparatorChar);

	/// <summary>
	/// The files that a pattern of an <c>Include</c> names, in the order of their paths: a pattern without wildcards names the file when it exists, a pattern with wildcards (<c>*</c>, <c>?</c>,
	/// <c>[a-z]</c>) names every file that matches, in any part of the path. As with the shell, a wildcard does not match a name that starts with a dot.
	/// </summary>
	public static IReadOnlyList<string> Expand(IImportFileSystem files, string pattern)
	{
		if (pattern.Length == 0)
			return [];

		string root = Path.GetPathRoot(pattern) ?? string.Empty;
		string[] parts = pattern[root.Length..].Split(Path.DirectorySeparatorChar == '\\' ? s_windowsSeparators : s_unixSeparators, StringSplitOptions.RemoveEmptyEntries);

		if (parts.Length == 0)
			return [];

		List<string> folders = [root];

		for (int index = 0; index < parts.Length; index++)
		{
			bool last = index == parts.Length - 1;
			string part = parts[index];
			List<string> next = [];

			foreach (string folder in folders)
			{
				if (!HasWildcard(part))
				{
					string candidate = Join(folder, part);

					if (last ? files.FileExists(candidate) : files.FolderExists(candidate))
						next.Add(candidate);

					continue;
				}

				foreach (string name in files.ListEntries(folder.Length == 0 ? "." : folder).Order(StringComparer.Ordinal))
				{
					if (!Matches(name, part))
						continue;

					string candidate = Join(folder, name);

					if (last ? files.FileExists(candidate) : files.FolderExists(candidate))
						next.Add(candidate);
				}
			}

			folders = next;

			if (folders.Count == 0)
				return [];
		}

		folders.Sort(StringComparer.Ordinal);

		return folders;
	}

	private static string Join(string folder, string name)
		=> folder.Length == 0 ? name : Path.Combine(folder, name);

	private static bool HasWildcard(string part)
		=> part.AsSpan().IndexOfAny('*', '?', '[') >= 0;

	/// <summary>Whether a name matches a part of a path with wildcards.</summary>
	internal static bool Matches(string name, string pattern)
	{
		// What starts with a dot is only matched by a pattern that starts with a dot.
		if (name.StartsWith('.') && !pattern.StartsWith('.'))
			return false;

		return MatchFrom(name, 0, pattern, 0);
	}

	private static bool MatchFrom(string name, int nameAt, string pattern, int patternAt)
	{
		while (patternAt < pattern.Length)
		{
			char c = pattern[patternAt];

			if (c == '*')
			{
				while (patternAt < pattern.Length && pattern[patternAt] == '*')
					patternAt++;

				if (patternAt == pattern.Length)
					return true;

				for (int skip = nameAt; skip <= name.Length; skip++)
				{
					if (MatchFrom(name, skip, pattern, patternAt))
						return true;
				}

				return false;
			}

			if (nameAt >= name.Length)
				return false;

			if (c == '?')
			{
				nameAt++;
				patternAt++;
			}
			else if (c == '[' && TryReadClass(pattern, patternAt, out int classEnd, out bool negated, out List<(char From, char To)>? ranges))
			{
				bool inside = ranges.Exists(range => name[nameAt] >= range.From && name[nameAt] <= range.To);

				if (inside == negated)
					return false;

				nameAt++;
				patternAt = classEnd;
			}
			else
			{
				if (name[nameAt] != c)
					return false;

				nameAt++;
				patternAt++;
			}
		}

		return nameAt == name.Length;
	}

	/// <summary>Reads <c>[abc]</c>, <c>[a-z]</c> and <c>[!abc]</c> (or <c>[^abc]</c>) at <paramref name="start"/>. <see langword="false"/> when the bracket is not closed: it is then a character like any other.</summary>
	private static bool TryReadClass(string pattern, int start, out int end, out bool negated, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out List<(char From, char To)>? ranges)
	{
		end = 0;
		negated = false;
		ranges = null;

		int position = start + 1;

		if (position < pattern.Length && pattern[position] is '!' or '^')
		{
			negated = true;
			position++;
		}

		List<(char From, char To)> found = [];
		bool first = true;

		while (position < pattern.Length)
		{
			char c = pattern[position];

			// A closing bracket right after the opening one (or after its negation) is a member of the class.
			if (c == ']' && !first)
			{
				end = position + 1;
				ranges = found;

				return true;
			}

			first = false;

			if (position + 2 < pattern.Length && pattern[position + 1] == '-' && pattern[position + 2] != ']')
			{
				found.Add((c, pattern[position + 2]));
				position += 3;
			}
			else
			{
				found.Add((c, c));
				position++;
			}
		}

		return false;
	}
}
