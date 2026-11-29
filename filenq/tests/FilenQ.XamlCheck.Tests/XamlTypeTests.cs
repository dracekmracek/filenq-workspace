// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using static FilenQ.XamlCheck.Tests.XamlTestSupport;

namespace FilenQ.XamlCheck.Tests;

/// <summary>The names of elements: the namespace that each is read in, and what is refused.</summary>
[TestClass]
public sealed class XamlTypeTests
{
	[TestMethod]
	public void Elements_of_types_that_exist_have_no_finding()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<Grid><TextBlock Text="a"/><Button Content="b"/></Grid>"""));

	[TestMethod]
	public void An_element_of_a_type_that_does_not_exist_is_refused_with_its_name()
	{
		XamlFinding finding = OneIn("<Gird/>");

		Assert.AreEqual(XamlCodes.UnknownType, finding.Code);
		Assert.Contains("'Gird'", finding.Message);
		Assert.Contains("default XAML namespace", finding.Message);
	}

	[TestMethod]
	public void The_default_namespace_holds_the_types_of_the_namespaces_below_the_one_of_WinUI()
		=> Assert.AreEqual(string.Empty, VerdictIn("<Grid><ToggleButton/><SolidColorBrush/><Run/><ScrollViewer/></Grid>"));

	[TestMethod]
	public void A_type_that_is_not_public_is_not_a_type_of_the_default_namespace()
		=> Assert.AreEqual(XamlCodes.UnknownType, VerdictIn("<InternalControl/>"));

	[TestMethod]
	public void A_type_of_the_code_is_found_by_its_prefix()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<local:MyControl Label="x"/>"""));

	[TestMethod]
	public void A_type_that_the_namespace_of_the_prefix_does_not_hold_is_refused_with_the_namespace()
	{
		XamlFinding finding = OneIn("<local:Missing/>");

		Assert.AreEqual(XamlCodes.UnknownType, finding.Code);
		Assert.Contains("'Missing'", finding.Message);
		Assert.Contains("'App'", finding.Message);
	}

	[TestMethod]
	public void The_default_namespace_does_not_hold_the_types_of_the_code()
		=> Assert.AreEqual(XamlCodes.UnknownType, VerdictIn("<MyControl/>"));

	[TestMethod]
	public void A_type_of_the_code_is_not_found_by_the_name_of_the_default_namespace()
		=> Assert.AreEqual(XamlCodes.UnknownType, VerdictIn("<local:Button/>"));

	[TestMethod]
	public void The_elements_of_the_language_namespace_are_not_read()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<Grid><Grid.Resources><x:Double x:Key="A">1</x:Double><x:Whatever x:Key="B"><Gird/></x:Whatever></Grid.Resources></Grid>"""));

	[TestMethod]
	public void A_resource_that_names_another_resource_is_read_by_the_parser_and_needs_no_type()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<Grid><Grid.Resources><StaticResource x:Key="A" ResourceKey="B"/><ThemeResource x:Key="C" ResourceKey="D"/></Grid.Resources></Grid>"""));

	[TestMethod]
	public void The_key_of_a_resource_that_names_another_resource_is_a_key_like_any_other()
		=> Assert.AreEqual(XamlCodes.Duplicate, VerdictIn("""<Grid><Grid.Resources><StaticResource x:Key="A" ResourceKey="B"/><SolidColorBrush x:Key="A"/></Grid.Resources></Grid>"""));

	[TestMethod]
	public void A_structure_of_Windows_is_an_element_of_the_default_namespace()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<Grid><Grid.Resources><Color x:Key="A">#FFF</Color></Grid.Resources></Grid>"""));

	[TestMethod]
	public void A_class_of_Windows_is_not_an_element_of_the_default_namespace()
		=> Assert.AreEqual(XamlCodes.UnknownType, VerdictIn("""<Grid><Colors/></Grid>"""));

	[TestMethod]
	public void The_elements_and_attributes_of_the_design_time_namespaces_are_left_alone()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<Grid d:DataContext="{d:DesignInstance}" d:Foo="x" d:Width="2"><d:Whatever><Gird/></d:Whatever></Grid>"""));

	[TestMethod]
	public void A_namespace_that_mc_Ignorable_names_is_left_alone()
	{
		const string Xaml = """
			<Page x:Class="App.MyPage"
			    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
			    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
			    xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
			    xmlns:z="http://example.com/z"
			    mc:Ignorable="z">
			    <Grid z:Anything="x"><z:Thing/></Grid>
			</Page>
			""";

		Assert.AreEqual(string.Empty, Verdict(Xaml));
	}

	[TestMethod]
	public void The_children_of_an_element_of_an_unknown_type_are_still_read()
		=> Assert.AreEqual("XS001,XS001", VerdictIn("<Gird><Buton/></Gird>"));

	[TestMethod]
	public void The_attributes_of_an_element_of_an_unknown_type_are_not_read()
		=> Assert.AreEqual(XamlCodes.UnknownType, VerdictIn("""<Gird Whatever="x" Click="Nope"/>"""));

	[TestMethod]
	public void A_property_element_of_an_owner_that_does_not_exist_is_refused()
	{
		XamlFinding finding = OneIn("<Grid><Gird.RowDefinitions/></Grid>");

		Assert.AreEqual(XamlCodes.UnknownType, finding.Code);
		Assert.Contains("'Gird'", finding.Message);
	}

	[TestMethod]
	public void A_clr_namespace_declaration_is_refused_where_it_is_declared_and_not_again_at_each_use()
	{
		const string Xaml = """
			<Page x:Class="App.MyPage"
			    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
			    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
			    xmlns:foo="clr-namespace:App">
			    <Grid><foo:MyControl/><foo:MyControl/></Grid>
			</Page>
			""";

		XamlFinding finding = Check(Xaml).Single();

		Assert.AreEqual(XamlCodes.BadNamespace, finding.Code);
		Assert.Contains("using:Name.Space", finding.Message);
	}

	[TestMethod]
	public void A_namespace_that_is_a_web_address_and_not_one_of_WinUI_is_refused()
	{
		const string Xaml = """
			<Page x:Class="App.MyPage"
			    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
			    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
			    xmlns:foo="http://example.com/foo">
			    <Grid/>
			</Page>
			""";

		Assert.AreEqual(XamlCodes.BadNamespace, Verdict(Xaml));
	}

	[TestMethod]
	public void The_conditional_form_of_the_default_namespace_is_the_default_namespace()
	{
		const string Xaml = """
			<Page x:Class="App.MyPage"
			    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
			    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
			    xmlns:contract7Present="http://schemas.microsoft.com/winfx/2006/xaml/presentation?IsApiContractPresent(Windows.Foundation.UniversalApiContract,7)">
			    <Grid><contract7Present:Button/><contract7Present:Buton/></Grid>
			</Page>
			""";

		Assert.AreEqual(XamlCodes.UnknownType, Verdict(Xaml));
	}

	[TestMethod]
	public void The_children_of_an_element_that_is_not_a_type_are_not_judged_against_its_parent()
		=> Assert.AreEqual(XamlCodes.UnknownType, VerdictIn("""<Grid><local:Nope><Button.Content>x</Button.Content></local:Nope></Grid>"""));

	[TestMethod]
	public void The_setters_inside_an_element_that_is_not_a_type_are_not_judged_against_the_style()
		=> Assert.AreEqual(XamlCodes.UnknownType, VerdictIn("""<Page.Resources><Style TargetType="Button"><local:Nope><Setter Property="Bogus" Value="1"/></local:Nope></Style></Page.Resources>"""));

	[TestMethod]
	public void The_name_of_a_type_is_read_with_its_case()
		=> Assert.AreEqual(XamlCodes.UnknownType, VerdictIn("<button/>"));

	[TestMethod]
	public void A_data_type_is_read_without_the_spaces_around_it()
		=> Assert.AreEqual(XamlCodes.UnknownType, VerdictIn("""<Page.Resources><DataTemplate x:Key="T" x:DataType=" local:Nope "/></Page.Resources>"""));

	[TestMethod]
	public void A_data_type_that_is_a_markup_extension_is_not_a_type_name()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<Page.Resources><DataTemplate x:Key="T" x:DataType="{StaticResource Other}"/></Page.Resources>"""));

	[TestMethod]
	public void A_property_of_the_type_Type_with_a_markup_extension_is_not_read_as_a_type_name()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<Frame SourcePageType="{StaticResource T}"/>"""));
}
