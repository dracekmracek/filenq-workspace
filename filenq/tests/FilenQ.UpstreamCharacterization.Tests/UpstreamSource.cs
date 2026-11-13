// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text.RegularExpressions;

namespace FilenQ.UpstreamCharacterization.Tests;

/// <summary>Read-only access to the adopted upstream sources, found relative to the test binaries.</summary>
internal static class UpstreamSource
{
	private static readonly Lazy<string?> RootDirectory = new(FindRoot);

	/// <summary>The repository root, or an inconclusive result when the tests run without the upstream tree next to them.</summary>
	public static string Root
	{
		get
		{
			if (RootDirectory.Value is { } root)
			{
				return root;
			}

			Assert.Inconclusive("The upstream source tree was not found above the test binaries (looked for Files.slnx next to src/Files.App), so this static check could not run.");
			return string.Empty;
		}
	}

	public static string ReadText(string relativePath)
		=> File.ReadAllText(Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar)));

	/// <summary>Every C# file below the directory, without build output.</summary>
	public static IEnumerable<string> CSharpFiles(string relativeDirectory)
	{
		string directory = Path.Combine(Root, relativeDirectory.Replace('/', Path.DirectorySeparatorChar));
		string separator = Path.DirectorySeparatorChar.ToString();
		return Directory
			.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
			.Where(path => !path.Contains($"{separator}obj{separator}", StringComparison.Ordinal) && !path.Contains($"{separator}bin{separator}", StringComparison.Ordinal));
	}

	public static string RelativeToRoot(string path) => Path.GetRelativePath(Root, path).Replace('\\', '/');

	/// <summary>The version a central package list pins for a package.</summary>
	public static string PinnedPackageVersion(string propsRelativePath, string packageId)
	{
		string text = ReadText(propsRelativePath);
		Match match = Regex.Match(text, $"""<PackageVersion\s+Include="{Regex.Escape(packageId)}"\s+Version="(?<version>[^"]+)"\s*/>""", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(5));
		Assert.IsTrue(match.Success, $"{propsRelativePath} does not pin {packageId} in the expected form.");
		return match.Groups["version"].Value;
	}

	private static string? FindRoot()
	{
		for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
		{
			if (File.Exists(Path.Combine(directory.FullName, "Files.slnx")) && Directory.Exists(Path.Combine(directory.FullName, "src", "Files.App")))
			{
				return directory.FullName;
			}
		}

		return null;
	}
}
