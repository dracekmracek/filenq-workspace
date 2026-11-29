// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Xml.Linq;

namespace FilenQ.XamlCheck;

/// <summary>What a XAML namespace means to the XAML compiler.</summary>
internal enum XamlNamespaceKind
{
	/// <summary>The default namespace of WinUI: the types of the Microsoft.UI.Xaml namespaces.</summary>
	Presentation,

	/// <summary>The language namespace (x:): the directives and the few types that the language itself has.</summary>
	Language,

	/// <summary>A namespace that the compiler does not read: design time (d:), markup compatibility (mc:), xml, the declarations of namespaces, and what mc:Ignorable names.</summary>
	Ignored,

	/// <summary>A namespace of code, written <c>using:Name.Space</c>.</summary>
	Code,

	/// <summary>Any other, among them the <c>clr-namespace:</c> form of UWP and WPF that WinUI does not read.</summary>
	Unknown,
}

/// <summary>A XAML namespace and, for a namespace of code, the namespace of the code.</summary>
internal readonly record struct XamlNamespace(XamlNamespaceKind Kind, string Code);

/// <summary>Tells the kind of the namespaces of one XAML file.</summary>
/// <param name="ignorable">The URIs that the file lists in <c>mc:Ignorable</c>.</param>
internal sealed class XamlNamespaces(IReadOnlySet<string> ignorable)
{
	public const string PresentationUri = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
	public const string LanguageUri = "http://schemas.microsoft.com/winfx/2006/xaml";
	public const string DesignUri = "http://schemas.microsoft.com/expression/blend/2008";
	public const string CompatibilityUri = "http://schemas.openxmlformats.org/markup-compatibility/2006";
	public const string CodePrefix = "using:";

	public static XNamespace Language { get; } = XNamespace.Get(LanguageUri);

	public static XNamespace Compatibility { get; } = XNamespace.Get(CompatibilityUri);

	/// <summary>The kind of the namespace with this URI.</summary>
	public XamlNamespace Classify(XNamespace ns)
	{
		string uri = ns.NamespaceName;

		// The conditional form (".../presentation?IsApiContractPresent(...)") names the same types, for the versions of Windows that have the contract.
		if (uri == PresentationUri || uri.StartsWith(PresentationUri + "?", StringComparison.Ordinal))
			return new XamlNamespace(XamlNamespaceKind.Presentation, string.Empty);

		if (uri == LanguageUri)
			return new XamlNamespace(XamlNamespaceKind.Language, string.Empty);

		if (uri == DesignUri || uri == CompatibilityUri || ns == XNamespace.Xml || ns == XNamespace.Xmlns || ignorable.Contains(uri))
			return new XamlNamespace(XamlNamespaceKind.Ignored, string.Empty);

		if (uri.StartsWith(CodePrefix, StringComparison.Ordinal))
			return new XamlNamespace(XamlNamespaceKind.Code, uri[CodePrefix.Length..].Trim());

		return new XamlNamespace(XamlNamespaceKind.Unknown, uri);
	}

	/// <summary>The URIs of the prefixes that the root of a file lists in <c>mc:Ignorable</c>.</summary>
	public static IReadOnlySet<string> IgnorableOf(XElement root)
	{
		HashSet<string> result = new(StringComparer.Ordinal);

		if (root.Attribute(Compatibility + "Ignorable")?.Value is not { } prefixes)
			return result;

		foreach (string prefix in prefixes.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
		{
			if (root.GetNamespaceOfPrefix(prefix) is { } ns)
				result.Add(ns.NamespaceName);
		}

		return result;
	}
}
