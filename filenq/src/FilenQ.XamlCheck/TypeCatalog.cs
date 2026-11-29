// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Microsoft.CodeAnalysis;

namespace FilenQ.XamlCheck;

/// <summary>Finds the type that a name in XAML stands for, in the namespace that the name is written in.</summary>
internal sealed class TypeCatalog
{
	private static readonly string[] _presentationRoot = ["Microsoft", "UI", "Xaml"];

	/// <summary>The namespaces of Windows whose structures (Color, Point, Size, Rect, FontWeight) the default namespace of WinUI holds besides the ones of WinUI.</summary>
	private static readonly string[][] _foundationNamespaces = [["Windows", "UI"], ["Windows", "Foundation"], ["Windows", "UI", "Text"]];

	private readonly Compilation _compilation;
	private readonly Lazy<Dictionary<string, INamedTypeSymbol>> _presentation;

	public TypeCatalog(Compilation compilation)
	{
		_compilation = compilation;
		_presentation = new Lazy<Dictionary<string, INamedTypeSymbol>>(() => CollectPresentation(compilation));
	}

	/// <summary>Whether this element of the default namespace is one that the XAML parser reads itself, without a type: a resource that names another resource (<c>&lt;StaticResource x:Key="A" ResourceKey="B"/&gt;</c>).</summary>
	public static bool IsIntrinsic(XamlNamespace ns, string name)
		=> ns.Kind == XamlNamespaceKind.Presentation && name is "StaticResource" or "ThemeResource";

	/// <summary>
	/// The type, or null. The default namespace of WinUI holds the public types without type parameters of every namespace below <c>Microsoft.UI.Xaml</c> (the XAML compiler reads them the same
	/// way) and the structures of a few namespaces of Windows; a namespace of code holds the types of that one namespace.
	/// </summary>
	public INamedTypeSymbol? Find(XamlNamespace ns, string name)
		=> ns.Kind switch
		{
			XamlNamespaceKind.Presentation => _presentation.Value.GetValueOrDefault(name),
			XamlNamespaceKind.Code => _compilation.GetTypeByMetadataName(ns.Code.Length == 0 ? name : string.Concat(ns.Code, ".", name)),
			_ => null,
		};

	private static Dictionary<string, INamedTypeSymbol> CollectPresentation(Compilation compilation)
	{
		Dictionary<string, INamedTypeSymbol> result = new(StringComparer.Ordinal);

		if (FindNamespace(compilation, _presentationRoot) is { } root)
			Collect(root, result);

		foreach (string[] path in _foundationNamespaces)
		{
			if (FindNamespace(compilation, path) is not { } foundation)
				continue;

			foreach (INamedTypeSymbol type in foundation.GetTypeMembers().Where(type => type.IsValueType && type.Arity == 0 && type.DeclaredAccessibility == Accessibility.Public))
				result.TryAdd(type.Name, type);
		}

		return result;
	}

	private static INamespaceSymbol? FindNamespace(Compilation compilation, string[] path)
	{
		INamespaceSymbol? current = compilation.GlobalNamespace;

		foreach (string part in path)
			current = current?.GetNamespaceMembers().FirstOrDefault(member => member.Name == part);

		return current;
	}

	private static void Collect(INamespaceSymbol ns, Dictionary<string, INamedTypeSymbol> result)
	{
		foreach (INamedTypeSymbol type in ns.GetTypeMembers())
		{
			if (type.Arity == 0 && type.DeclaredAccessibility == Accessibility.Public)
				result.TryAdd(type.Name, type);
		}

		foreach (INamespaceSymbol child in ns.GetNamespaceMembers().OrderBy(member => member.Name, StringComparer.Ordinal))
			Collect(child, result);
	}
}
