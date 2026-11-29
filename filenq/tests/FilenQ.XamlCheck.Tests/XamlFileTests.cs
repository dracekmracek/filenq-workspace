// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using static FilenQ.XamlCheck.Tests.XamlTestSupport;

namespace FilenQ.XamlCheck.Tests;

/// <summary>The file as a whole: a file that is not XML, the class of the page, where a finding is reported and in which order, and how it is written.</summary>
[TestClass]
public sealed class XamlFileTests
{
	[TestMethod]
	public void A_page_that_is_only_its_root_has_no_finding()
		=> Assert.AreEqual(string.Empty, Verdict(Page(string.Empty)));

	[TestMethod]
	public void A_file_that_is_not_well_formed_is_one_finding_with_the_place_where_the_reader_stopped()
	{
		XamlFinding finding = Check("<Page>\n  <Grid>\n</Page>").Single();

		Assert.AreEqual(XamlCodes.NotXml, finding.Code);
		Assert.AreEqual(3, finding.Line);
		Assert.AreNotEqual(0, finding.Column);
	}

	[TestMethod]
	[DataRow("")]
	[DataRow("   ")]
	[DataRow("<Page")]
	[DataRow("<a:Page xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"/>")]
	[DataRow("<Page xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><Grid></Page>")]
	public void Text_that_is_not_one_document_of_XML_is_one_finding_of_the_code_for_it(string text)
		=> Assert.AreEqual(XamlCodes.NotXml, Verdict(text));

	[TestMethod]
	public void A_document_type_declaration_is_refused_and_its_entities_are_not_read()
	{
		const string Xaml = """
			<!DOCTYPE Page [<!ENTITY secret SYSTEM "file:///etc/passwd">]>
			<Page xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">&secret;</Page>
			""";

		XamlFinding finding = Check(Xaml).Single();

		Assert.AreEqual(XamlCodes.NotXml, finding.Code);
		Assert.DoesNotContain("root:", finding.Message);
	}

	[TestMethod]
	public void The_class_of_a_page_is_found_with_spaces_around_its_name()
		=> Assert.AreEqual(string.Empty, Verdict(Page("<Grid/>", className: " App.MyPage ")));

	[TestMethod]
	public void A_class_that_is_not_declared_is_reported_at_the_attribute_that_names_it()
	{
		XamlFinding finding = Check(Page("<Grid/>", className: "App.Nope")).Single();

		Assert.AreEqual(XamlCodes.UnknownClass, finding.Code);
		Assert.AreEqual(1, finding.Line);
		Assert.AreEqual("<Page ".Length + 1, finding.Column);
	}

	[TestMethod]
	public void A_default_namespace_that_WinUI_does_not_read_is_one_finding_and_the_root_is_not_judged_by_it()
	{
		const string Xaml = """<Page xmlns="http://example.com/other"><Grid/></Page>""";

		XamlFinding finding = Check(Xaml).Single();

		Assert.AreEqual(XamlCodes.BadNamespace, finding.Code);
		Assert.Contains("http://example.com/other", finding.Message);
	}

	[TestMethod]
	public void A_namespace_of_code_that_nothing_uses_is_not_a_finding()
	{
		const string Xaml = """
			<Page x:Class="App.MyPage"
			    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
			    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
			    xmlns:unused="using:Not.There"/>
			""";

		Assert.AreEqual(string.Empty, Verdict(Xaml));
	}

	[TestMethod]
	public void A_type_of_a_namespace_of_code_that_is_not_there_is_refused_with_the_namespace()
	{
		const string Xaml = """
			<Page x:Class="App.MyPage"
			    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
			    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
			    xmlns:unused="using:Not.There">
			    <unused:Thing/>
			</Page>
			""";

		XamlFinding finding = Check(Xaml).Single();

		Assert.AreEqual(XamlCodes.UnknownType, finding.Code);
		Assert.Contains("'Not.There'", finding.Message);
		Assert.AreEqual(5, finding.Line);
	}

	[TestMethod]
	public void A_finding_of_an_element_is_reported_at_the_name_of_the_element()
	{
		XamlFinding finding = OneIn("<Gird/>");

		Assert.AreEqual(8, finding.Line);
		Assert.AreEqual(2, finding.Column);
	}

	[TestMethod]
	public void A_finding_of_an_attribute_is_reported_at_the_name_of_the_attribute()
	{
		XamlFinding finding = OneIn("""<Button Colour="x"/>""");

		Assert.AreEqual(8, finding.Line);
		Assert.AreEqual("<Button ".Length + 1, finding.Column);
	}

	[TestMethod]
	public void A_finding_of_an_attribute_on_a_later_line_is_reported_on_that_line()
	{
		XamlFinding finding = OneIn("<Button\n    Content=\"fine\"\n    Colour=\"x\"/>");

		Assert.AreEqual(10, finding.Line);
		Assert.AreEqual(5, finding.Column);
	}

	[TestMethod]
	public void Findings_are_in_the_order_of_their_places_and_not_of_the_order_in_which_they_were_found()
	{
		// The duplicate key is found when the dictionary is entered, before the first brush is read, but it lies after the first brush.
		IReadOnlyList<XamlFinding> findings = Check(Page("""<Grid><Grid.Resources><SolidColorBrush x:Key="A" Colour="x"/><SolidColorBrush x:Key="A"/></Grid.Resources></Grid>"""));

		Assert.AreEqual("XS002,XS010", string.Join(",", findings.Select(finding => finding.Code)));
		Assert.IsTrue(findings[0].Column < findings[1].Column);
	}

	[TestMethod]
	public void Two_findings_of_one_element_are_in_the_order_of_its_attributes()
	{
		IReadOnlyList<XamlFinding> findings = Check(Page("""<Grid><Button x:Name="A"/><Button Colour="x" x:Name="A"/></Grid>"""));

		Assert.AreEqual("XS002,XS010", string.Join(",", findings.Select(finding => finding.Code)));
		Assert.IsTrue(findings[0].Column < findings[1].Column);
	}

	[TestMethod]
	public void The_path_is_the_one_that_the_caller_gave()
	{
		XamlFinding finding = new XamlChecker(CompilationOf()).Check("Views/Page one.xaml", Page("<Gird/>")).Single();

		Assert.AreEqual("Views/Page one.xaml", finding.Path);
		Assert.StartsWith("Views/Page one.xaml(8,2): error XS001: ", finding.ToString());
	}

	[TestMethod]
	public void A_finding_is_written_as_the_diagnostic_of_a_compiler_with_the_invariant_culture()
	{
		XamlFinding finding = new("a.xaml", 1234, 5, "XS001", "message");

		Assert.AreEqual("a.xaml(1234,5): error XS001: message", finding.ToString());
	}

	[TestMethod]
	public void The_codes_are_the_ones_that_are_published_and_each_is_different()
	{
		string[] codes =
		[
			XamlCodes.NotXml, XamlCodes.UnknownType, XamlCodes.UnknownMember, XamlCodes.UnknownAttached, XamlCodes.BadValue, XamlCodes.BadHandler,
			XamlCodes.BadMarkup, XamlCodes.BadSetter, XamlCodes.UnknownClass, XamlCodes.BadNamespace, XamlCodes.Duplicate, XamlCodes.ReadOnly,
		];

		CollectionAssert.AreEqual(Enumerable.Range(0, 12).Select(index => $"XS{index:D3}").ToArray(), codes);
	}

	[TestMethod]
	public void The_same_text_gives_the_same_findings_each_time()
	{
		string xaml = Page("""<Grid><Gird/><Button Colour="x" Width="wide" Click="Nope"/></Grid>""");

		CollectionAssert.AreEqual(Check(xaml).Select(finding => finding.ToString()).ToArray(), Check(xaml).Select(finding => finding.ToString()).ToArray());
	}

	[TestMethod]
	public void A_document_type_declaration_is_refused_even_when_it_is_empty()
	{
		XamlFinding finding = Check("""<!DOCTYPE Page []><Page xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"/>""").Single();

		Assert.AreEqual(XamlCodes.NotXml, finding.Code);
		Assert.Contains("DTD", finding.Message);
	}

	[TestMethod]
	public void The_place_of_an_error_in_the_XML_is_its_line_and_then_its_column()
	{
		XamlFinding finding = Check("<Page>\n<Grid>\n                </Page>").Single();

		Assert.AreEqual(3, finding.Line);
		Assert.IsGreaterThan(10, finding.Column);
	}

	[TestMethod]
	public void Findings_on_different_lines_are_in_the_order_of_the_lines()
	{
		// The duplicate key is found when the dictionary is entered, before the brush on the line above it is read.
		IReadOnlyList<XamlFinding> findings = Check(Page("<Grid><Grid.Resources>\n<SolidColorBrush x:Key=\"A\" Colour=\"x\"/>\n<SolidColorBrush x:Key=\"A\"/>\n</Grid.Resources></Grid>"));

		Assert.AreEqual("XS002,XS010", string.Join(",", findings.Select(finding => finding.Code)));
		Assert.IsLessThan(findings[1].Line, findings[0].Line);
	}

	[TestMethod]
	public void A_dotted_attribute_of_a_design_time_namespace_is_not_read()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<Button d:Grid.Row="1" d:Whatever="x"/>"""));

	[TestMethod]
	public void A_dotted_attribute_of_a_namespace_that_WinUI_does_not_read_is_not_read_either_and_only_the_namespace_is_refused()
		=> Assert.AreEqual(XamlCodes.BadNamespace, Verdict(Page("""<Button foo:Grid.Row="1"/>""", attributes: " xmlns:foo=\"http://example.com/foo\"")));

	[TestMethod]
	public void The_clr_namespace_form_is_refused_with_the_form_that_WinUI_reads()
	{
		XamlFinding finding = Check(Page("<Grid/>", attributes: " xmlns:foo=\"clr-namespace:Foo\"")).Single();

		Assert.AreEqual(XamlCodes.BadNamespace, finding.Code);
		Assert.Contains("WinUI does not read 'clr-namespace:Foo'", finding.Message);
		Assert.Contains("using:", finding.Message);
	}
}
