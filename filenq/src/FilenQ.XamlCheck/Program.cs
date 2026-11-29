// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;

namespace FilenQ.XamlCheck;

/// <summary>The command line of the checker. Exit code 0: nothing was found; 1: something was found; 2: the command line or an input was wrong.</summary>
internal static class Program
{
	private static int Main(string[] args)
		=> Run(args, Console.Out, Console.Error);

	/// <summary>Runs the checker as the command line would and returns the exit code.</summary>
	internal static int Run(IReadOnlyList<string> args, TextWriter output, TextWriter error)
	{
		CliArguments? arguments = CliArguments.Parse(args, out string? problem);

		if (arguments is null)
		{
			error.WriteLine(problem);
			error.WriteLine(CliArguments.Usage);
			return 2;
		}

		try
		{
			List<string> files = FindFiles(arguments.Inputs);
			XamlChecker checker = new(CompilationLoader.Load(CompilationLoader.ReadList(arguments.References), CompilationLoader.ReadList(arguments.Sources)));
			int findings = 0;

			foreach (string file in files)
			{
				string shown = arguments.Root is null ? file : Path.GetRelativePath(arguments.Root, file).Replace('\\', '/');

				foreach (XamlFinding finding in checker.Check(shown, File.ReadAllText(file)))
				{
					output.WriteLine(finding.ToString());
					findings++;
				}
			}

			output.WriteLine(string.Create(
				CultureInfo.InvariantCulture,
				$"FilenQ XAML symbol check: {files.Count} file(s), {findings} finding(s). It reads names and values against the types of WinUI and of the application; it is not the XAML compiler."));

			return findings == 0 ? 0 : 1;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
		{
			error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"The input could not be read: {exception.Message}"));
			return 2;
		}
	}

	private static List<string> FindFiles(IReadOnlyList<string> inputs)
	{
		SortedSet<string> files = new(StringComparer.Ordinal);

		foreach (string input in inputs)
		{
			if (Directory.Exists(input))
			{
				foreach (string file in Directory.EnumerateFiles(input, "*.xaml", SearchOption.AllDirectories))
					files.Add(file);
			}
			else if (File.Exists(input))
			{
				files.Add(input);
			}
			else
			{
				throw new FileNotFoundException($"'{input}' is neither a file nor a folder.");
			}
		}

		return [.. files];
	}
}
