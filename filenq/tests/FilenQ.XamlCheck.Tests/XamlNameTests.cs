// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using static FilenQ.XamlCheck.Tests.XamlTestSupport;

namespace FilenQ.XamlCheck.Tests;

/// <summary>The names (x:Name) of a page or a template and the keys (x:Key) of a dictionary: each has to be used once where it is looked up.</summary>
[TestClass]
public sealed class XamlNameTests
{
	[TestMethod]
	public void Names_that_are_different_have_no_finding()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<Grid><Button x:Name="A"/><Button x:Name="B"/></Grid>"""));

	[TestMethod]
	public void A_name_that_is_used_twice_in_a_page_is_refused_with_the_line_of_the_first_use()
	{
		XamlFinding finding = Check(Page("<Grid>\n<Button x:Name=\"A\"/>\n<Button x:Name=\"A\"/>\n</Grid>")).Single();

		Assert.AreEqual(XamlCodes.Duplicate, finding.Code);
		Assert.AreEqual(10, finding.Line);
		Assert.Contains("'A'", finding.Message);
		Assert.Contains("line 9", finding.Message);
	}

	[TestMethod]
	public void The_Name_property_and_x_Name_are_the_same_name()
		=> Assert.AreEqual(XamlCodes.Duplicate, VerdictIn("""<Grid><Button x:Name="A"/><Button Name="A"/></Grid>"""));

	[TestMethod]
	public void A_name_is_case_sensitive()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<Grid><Button x:Name="A"/><Button x:Name="a"/></Grid>"""));

	[TestMethod]
	public void The_names_of_a_template_are_a_scope_of_their_own()
	{
		const string Body = """
			<Grid>
			    <Button x:Name="A"/>
			    <Grid.Resources>
			        <DataTemplate x:Key="One"><Button x:Name="A"/></DataTemplate>
			        <DataTemplate x:Key="Two"><Button x:Name="A"/></DataTemplate>
			    </Grid.Resources>
			</Grid>
			""";

		Assert.AreEqual(string.Empty, VerdictIn(Body));
	}

	[TestMethod]
	public void A_name_that_is_used_twice_in_a_template_is_refused()
		=> Assert.AreEqual(XamlCodes.Duplicate, VerdictIn("""<Grid><Grid.Resources><DataTemplate x:Key="One"><Grid><Button x:Name="A"/><Button x:Name="A"/></Grid></DataTemplate></Grid.Resources></Grid>"""));

	[TestMethod]
	public void A_name_that_is_a_markup_extension_or_empty_is_not_a_name()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<Grid><Button x:Name="{x:Bind Foo}"/><Button x:Name="{x:Bind Foo}"/><Button x:Name=""/><Button x:Name=""/></Grid>"""));

	[TestMethod]
	public void A_key_that_is_used_twice_in_the_resources_of_an_element_is_refused()
	{
		XamlFinding finding = OneIn("""<Grid><Grid.Resources><SolidColorBrush x:Key="A"/><SolidColorBrush x:Key="A"/></Grid.Resources></Grid>""");

		Assert.AreEqual(XamlCodes.Duplicate, finding.Code);
		Assert.Contains("key 'A'", finding.Message);
	}

	[TestMethod]
	public void A_key_that_is_used_twice_in_a_dictionary_is_refused()
		=> Assert.AreEqual(XamlCodes.Duplicate, VerdictIn("""<Page.Resources><ResourceDictionary><SolidColorBrush x:Key="A"/><SolidColorBrush x:Key="A"/></ResourceDictionary></Page.Resources>"""));

	[TestMethod]
	public void The_same_key_in_two_dictionaries_is_not_a_duplicate()
	{
		const string Body = """
			<Page.Resources>
			    <ResourceDictionary>
			        <ResourceDictionary.MergedDictionaries>
			            <ResourceDictionary><SolidColorBrush x:Key="A"/></ResourceDictionary>
			            <ResourceDictionary><SolidColorBrush x:Key="A"/></ResourceDictionary>
			        </ResourceDictionary.MergedDictionaries>
			        <SolidColorBrush x:Key="A"/>
			    </ResourceDictionary>
			</Page.Resources>
			""";

		Assert.AreEqual(string.Empty, VerdictIn(Body));
	}

	[TestMethod]
	public void The_name_of_a_resource_that_has_no_key_is_its_key()
	{
		Assert.AreEqual(XamlCodes.Duplicate, VerdictIn("""<Grid><Grid.Resources><SolidColorBrush x:Key="A"/><SolidColorBrush x:Name="A"/></Grid.Resources></Grid>"""));
		Assert.AreEqual(string.Empty, VerdictIn("""<Grid><Grid.Resources><SolidColorBrush x:Key="A" x:Name="B"/><SolidColorBrush x:Key="B"/></Grid.Resources></Grid>"""));
	}

	[TestMethod]
	public void Resources_without_a_key_or_with_a_key_that_is_a_markup_extension_are_not_duplicates()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<Grid><Grid.Resources><Style TargetType="Button"/><Style TargetType="Border"/><SolidColorBrush x:Key="{x:Null}"/><SolidColorBrush x:Key="{x:Null}"/></Grid.Resources></Grid>"""));

	[TestMethod]
	public void A_resource_that_is_a_duplicate_is_reported_where_its_element_is()
	{
		XamlFinding finding = Check(Page("<Page.Resources>\n<SolidColorBrush x:Key=\"A\"/>\n<SolidColorBrush x:Key=\"A\"/>\n</Page.Resources>")).Single();

		Assert.AreEqual(10, finding.Line);
		Assert.Contains("line 9", finding.Message);
	}

	[TestMethod]
	public void The_same_key_in_the_resources_of_two_elements_is_not_a_duplicate()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<Grid><Grid.Resources><SolidColorBrush x:Key="A"/></Grid.Resources><StackPanel><StackPanel.Resources><SolidColorBrush x:Key="A"/></StackPanel.Resources></StackPanel></Grid>"""));

	[TestMethod]
	public void A_name_is_read_without_the_spaces_around_it()
		=> Assert.AreEqual(XamlCodes.Duplicate, VerdictIn("""<Grid><Button x:Name="A"/><Button x:Name=" A "/></Grid>"""));

	[TestMethod]
	public void A_key_is_read_without_the_spaces_around_it_and_with_its_case()
	{
		Assert.AreEqual(XamlCodes.Duplicate, VerdictIn("""<Page.Resources><SolidColorBrush x:Key="A"/><SolidColorBrush x:Key=" A "/></Page.Resources>"""));
		Assert.AreEqual(string.Empty, VerdictIn("""<Page.Resources><SolidColorBrush x:Key="a"/><SolidColorBrush x:Key="A"/></Page.Resources>"""));
	}

	[TestMethod]
	public void The_name_of_a_template_belongs_to_the_scope_that_holds_the_template()
		=> Assert.AreEqual(XamlCodes.Duplicate, VerdictIn("""<Grid><Button x:Name="A"/><Grid.Resources><DataTemplate x:Name="A"/></Grid.Resources></Grid>"""));
}
