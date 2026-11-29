// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace FilenQ.XamlCheck;

/// <summary>Builds the compilation whose symbols the checker reads: the assemblies that the application references, and its C# files. Nothing is emitted and no method body is bound.</summary>
internal static class CompilationLoader
{
	/// <summary>The paths in a list file: one on a line, blank lines and lines that start with '#' left out.</summary>
	public static IReadOnlyList<string> ReadList(string listFile)
		=> [.. File.ReadAllLines(listFile).Select(line => line.Trim()).Where(line => line.Length > 0 && !line.StartsWith('#'))];

	/// <summary>The compilation of these assemblies and files.</summary>
	/// <param name="references">Paths of assemblies.</param>
	/// <param name="sources">Paths of C# files.</param>
	public static CSharpCompilation Load(IReadOnlyList<string> references, IReadOnlyList<string> sources)
	{
		CSharpParseOptions parseOptions = new(LanguageVersion.Preview);
		SyntaxTree[] trees = new SyntaxTree[sources.Count];

		Parallel.For(0, sources.Count, index => trees[index] = CSharpSyntaxTree.ParseText(File.ReadAllText(sources[index]), parseOptions));

		CSharpCompilationOptions options = new(OutputKind.DynamicallyLinkedLibrary);

		return CSharpCompilation.Create("FilenQ.XamlCheck.Input", trees, references.Select(path => (MetadataReference)MetadataReference.CreateFromFile(path)), options);
	}
}
