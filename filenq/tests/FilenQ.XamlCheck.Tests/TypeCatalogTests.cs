// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using static FilenQ.XamlCheck.Tests.XamlTestSupport;

namespace FilenQ.XamlCheck.Tests;

/// <summary>The types that a name in XAML stands for: what the default namespace of WinUI holds, what a namespace of code holds, and what neither holds.</summary>
[TestClass]
public sealed class TypeCatalogTests
{
	private static readonly XamlNamespace _presentation = new(XamlNamespaceKind.Presentation, string.Empty);

	private static string? Named(XamlNamespace ns, string name)
		=> new TypeCatalog(CompilationOf()).Find(ns, name)?.ToDisplayString();

	private static string? InDefault(string name)
		=> Named(_presentation, name);

	[TestMethod]
	public void The_default_namespace_holds_the_types_of_every_namespace_below_the_one_of_WinUI()
	{
		Assert.AreEqual("Microsoft.UI.Xaml.Controls.Button", InDefault("Button"));
		Assert.AreEqual("Microsoft.UI.Xaml.Controls.Primitives.ToggleButton", InDefault("ToggleButton"));
		Assert.AreEqual("Microsoft.UI.Xaml.Media.SolidColorBrush", InDefault("SolidColorBrush"));
		Assert.AreEqual("Microsoft.UI.Xaml.Setter", InDefault("Setter"));
	}

	[TestMethod]
	public void The_default_namespace_holds_the_structures_of_Windows_that_XAML_names()
	{
		Assert.AreEqual("Windows.UI.Color", InDefault("Color"));
		Assert.AreEqual("Windows.Foundation.Point", InDefault("Point"));
		Assert.AreEqual("Windows.UI.Text.FontWeight", InDefault("FontWeight"));
	}

	[TestMethod]
	[DataRow("NotAStructure")]
	[DataRow("HiddenStructure")]
	[DataRow("Pair")]
	[DataRow("Generic")]
	[DataRow("HiddenControl")]
	public void The_default_namespace_holds_no_class_of_Windows_no_generic_type_and_no_type_that_is_not_public(string name)
		=> Assert.IsNull(InDefault(name));

	[TestMethod]
	[DataRow("Colors")]
	[DataRow("MyPage")]
	[DataRow("String")]
	public void A_type_outside_the_namespaces_of_WinUI_is_not_in_the_default_namespace(string name)
		=> Assert.IsNull(InDefault(name));

	[TestMethod]
	public void A_name_is_read_with_its_case()
	{
		Assert.IsNull(InDefault("button"));
		Assert.IsNull(InDefault("BUTTON"));
	}

	[TestMethod]
	public void When_two_namespaces_have_a_type_of_one_name_the_nearer_one_is_taken_and_among_equals_the_first_by_name()
	{
		// Shared is in Probe and in Probe.A: the one of Probe. Twin is in Probe.A and in Probe.B: the one of A.
		Assert.AreEqual("Microsoft.UI.Xaml.Probe.Shared", InDefault("Shared"));
		Assert.AreEqual("Microsoft.UI.Xaml.Probe.A.Twin", InDefault("Twin"));
	}

	[TestMethod]
	public void A_namespace_of_code_holds_the_types_of_that_namespace_only()
	{
		XamlNamespace app = new(XamlNamespaceKind.Code, "App");

		Assert.AreEqual("App.MyPage", Named(app, "MyPage"));
		Assert.IsNull(Named(app, "Button"));
		Assert.AreEqual("Microsoft.UI.Xaml.Controls.Button", Named(new XamlNamespace(XamlNamespaceKind.Code, "Microsoft.UI.Xaml.Controls"), "Button"));
	}

	[TestMethod]
	public void A_namespace_of_code_without_a_name_is_the_global_namespace()
	{
		Assert.AreEqual("GlobalThing", Named(new XamlNamespace(XamlNamespaceKind.Code, string.Empty), "GlobalThing"));
		Assert.IsNull(Named(new XamlNamespace(XamlNamespaceKind.Code, string.Empty), "MyPage"));
	}

	[TestMethod]
	[DataRow("Language")]
	[DataRow("Ignored")]
	[DataRow("Unknown")]
	public void The_other_kinds_of_namespace_hold_no_type(string kind)
		=> Assert.IsNull(Named(new XamlNamespace(Enum.Parse<XamlNamespaceKind>(kind), string.Empty), "Button"));

	[TestMethod]
	public void An_element_that_names_a_resource_is_read_by_the_parser_itself_in_the_default_namespace_only()
	{
		Assert.IsTrue(TypeCatalog.IsIntrinsic(_presentation, "StaticResource"));
		Assert.IsTrue(TypeCatalog.IsIntrinsic(_presentation, "ThemeResource"));
		Assert.IsFalse(TypeCatalog.IsIntrinsic(_presentation, "Button"));
		Assert.IsFalse(TypeCatalog.IsIntrinsic(new XamlNamespace(XamlNamespaceKind.Code, "App"), "StaticResource"));
	}

	[TestMethod]
	public void A_page_names_the_structures_of_Windows_as_elements_without_a_finding()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<Page.Resources><Color x:Key="C">#FF0000</Color><Point x:Key="P">1,2</Point><FontWeight x:Key="W">Bold</FontWeight></Page.Resources>"""));

	[TestMethod]
	public void An_element_that_names_a_resource_is_not_a_missing_type_but_the_same_name_of_code_is()
	{
		Assert.AreEqual(string.Empty, VerdictIn("""<Page.Resources><StaticResource x:Key="A" ResourceKey="B"/></Page.Resources>"""));
		Assert.AreEqual(XamlCodes.UnknownType, VerdictIn("""<Page.Resources><local:StaticResource x:Key="A"/></Page.Resources>"""));
	}

	[TestMethod]
	public void A_type_of_the_global_namespace_is_named_by_a_prefix_that_has_nothing_after_using()
		=> Assert.AreEqual(string.Empty, Verdict(Page("<g:GlobalThing/>", attributes: " xmlns:g=\"using:\"")));
}
