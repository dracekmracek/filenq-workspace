// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Xml.Linq;

namespace FilenQ.XamlCheck.Tests;

/// <summary>What the namespaces of a XAML file mean to the checker: the one of WinUI, the language, code, what is ignored and what WinUI does not read.</summary>
[TestClass]
public sealed class XamlNamespaceTests
{
	private const string DefaultOfTests = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

	private static XamlNamespace Classify(string uri, params string[] ignorable)
		=> new XamlNamespaces(new HashSet<string>(ignorable, StringComparer.Ordinal)).Classify(XNamespace.Get(uri));

	[TestMethod]
	public void The_namespace_of_WinUI_is_the_default_namespace_and_so_is_its_conditional_form()
	{
		Assert.AreEqual(XamlNamespaceKind.Presentation, Classify(DefaultOfTests).Kind);
		Assert.AreEqual(XamlNamespaceKind.Presentation, Classify(DefaultOfTests + "?IsApiContractPresent(Windows.Foundation.UniversalApiContract, 8)").Kind);
	}

	[TestMethod]
	public void A_namespace_that_only_starts_like_the_one_of_WinUI_is_another_namespace()
		=> Assert.AreEqual(XamlNamespaceKind.Unknown, Classify(DefaultOfTests + "x").Kind);

	[TestMethod]
	public void The_language_namespace_is_the_language_namespace()
		=> Assert.AreEqual(XamlNamespaceKind.Language, Classify("http://schemas.microsoft.com/winfx/2006/xaml").Kind);

	[TestMethod]
	public void Design_time_markup_compatibility_xml_and_xmlns_are_ignored_without_being_listed()
	{
		XamlNamespaces namespaces = new(new HashSet<string>(StringComparer.Ordinal));

		Assert.AreEqual(XamlNamespaceKind.Ignored, namespaces.Classify(XNamespace.Get("http://schemas.microsoft.com/expression/blend/2008")).Kind);
		Assert.AreEqual(XamlNamespaceKind.Ignored, namespaces.Classify(XNamespace.Get("http://schemas.openxmlformats.org/markup-compatibility/2006")).Kind);
		Assert.AreEqual(XamlNamespaceKind.Ignored, namespaces.Classify(XNamespace.Xml).Kind);
		Assert.AreEqual(XamlNamespaceKind.Ignored, namespaces.Classify(XNamespace.Xmlns).Kind);
	}

	[TestMethod]
	public void A_namespace_that_the_file_lists_as_ignorable_is_ignored_and_the_same_namespace_in_another_file_is_not()
	{
		Assert.AreEqual(XamlNamespaceKind.Ignored, Classify("http://example.com/design", "http://example.com/design").Kind);
		Assert.AreEqual(XamlNamespaceKind.Unknown, Classify("http://example.com/design").Kind);
	}

	[TestMethod]
	public void A_namespace_of_code_is_the_text_after_the_prefix_without_the_spaces_around_it()
	{
		XamlNamespace plain = Classify("using:App.Controls");
		XamlNamespace spaced = Classify("using: App.Controls ");

		Assert.AreEqual(XamlNamespaceKind.Code, plain.Kind);
		Assert.AreEqual("App.Controls", plain.Code);
		Assert.AreEqual(XamlNamespaceKind.Code, spaced.Kind);
		Assert.AreEqual("App.Controls", spaced.Code);
	}

	[TestMethod]
	public void A_namespace_of_code_without_a_name_is_the_global_namespace()
	{
		XamlNamespace global = Classify("using:");

		Assert.AreEqual(XamlNamespaceKind.Code, global.Kind);
		Assert.AreEqual(string.Empty, global.Code);
	}

	[TestMethod]
	[DataRow("using;App")]
	[DataRow("Using:App")]
	[DataRow("clr-namespace:App")]
	[DataRow("http://example.com/other")]
	public void Every_other_namespace_is_unknown_and_keeps_its_text(string uri)
	{
		XamlNamespace ns = Classify(uri);

		Assert.AreEqual(XamlNamespaceKind.Unknown, ns.Kind);
		Assert.AreEqual(uri, ns.Code);
	}

	[TestMethod]
	public void The_prefixes_that_mc_Ignorable_lists_are_read_as_the_namespaces_that_they_stand_for()
	{
		XElement root = XElement.Parse("""<Page xmlns="http://a" xmlns:d="http://d" xmlns:q="http://q" xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" mc:Ignorable="d q"/>""");

		CollectionAssert.AreEquivalent(new[] { "http://d", "http://q" }, XamlNamespaces.IgnorableOf(root).ToArray());
	}

	[TestMethod]
	public void Extra_spaces_in_mc_Ignorable_do_not_name_the_default_namespace()
	{
		XElement root = XElement.Parse("""<Page xmlns="using:App" xmlns:d="http://d" xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" mc:Ignorable="  d   d "/>""");

		CollectionAssert.AreEquivalent(new[] { "http://d" }, XamlNamespaces.IgnorableOf(root).ToArray());
	}

	[TestMethod]
	public void A_prefix_that_is_listed_and_not_declared_is_left_out_and_a_file_without_the_list_ignores_nothing()
	{
		XElement listed = XElement.Parse("""<Page xmlns:d="http://d" xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" mc:Ignorable="d zz"/>""");
		XElement none = XElement.Parse("""<Page xmlns:d="http://d"/>""");

		CollectionAssert.AreEquivalent(new[] { "http://d" }, XamlNamespaces.IgnorableOf(listed).ToArray());
		Assert.AreEqual(0, XamlNamespaces.IgnorableOf(none).Count);
	}
}
