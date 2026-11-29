// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.XamlCheck;

/// <summary>What the command line asked for.</summary>
/// <param name="References">The file that lists the assemblies to read types from, one path on a line.</param>
/// <param name="Sources">The file that lists the C# files of the application, one path on a line.</param>
/// <param name="Root">The folder that the paths of findings are made relative to; null for the paths as they are given.</param>
/// <param name="Inputs">The XAML files, and the folders that are searched for <c>*.xaml</c>.</param>
internal sealed record CliArguments(string References, string Sources, string? Root, IReadOnlyList<string> Inputs)
{
	public const string Usage = "usage: FilenQ.XamlCheck --references <file> --sources <file> [--root <folder>] <xaml file or folder>...";

	/// <summary>Reads the command line; <paramref name="problem"/> says what is wrong when the result is null.</summary>
	public static CliArguments? Parse(IReadOnlyList<string> args, out string? problem)
	{
		string? references = null;
		string? sources = null;
		string? root = null;
		List<string> inputs = [];

		for (int index = 0; index < args.Count; index++)
		{
			string argument = args[index];

			if (argument is "--references" or "--sources" or "--root")
			{
				if (index + 1 >= args.Count)
				{
					problem = $"{argument} needs a value.";
					return null;
				}

				string value = args[++index];

				if (argument == "--references")
					references = value;
				else if (argument == "--sources")
					sources = value;
				else
					root = value;
			}
			else if (argument.StartsWith("--", StringComparison.Ordinal))
			{
				problem = $"'{argument}' is not an option.";
				return null;
			}
			else
			{
				inputs.Add(argument);
			}
		}

		if (references is null || sources is null)
		{
			problem = "--references and --sources are needed.";
			return null;
		}

		if (inputs.Count == 0)
		{
			problem = "Name at least one XAML file or folder.";
			return null;
		}

		problem = null;

		return new CliArguments(references, sources, root, inputs);
	}
}
