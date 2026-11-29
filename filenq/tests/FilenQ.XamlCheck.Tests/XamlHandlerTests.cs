// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using static FilenQ.XamlCheck.Tests.XamlTestSupport;

namespace FilenQ.XamlCheck.Tests;

/// <summary>The handlers that a page names for its events: the method has to be in the class of the page and has to be one that the event can call.</summary>
[TestClass]
public sealed class XamlHandlerTests
{
	[TestMethod]
	public void A_handler_that_is_a_method_of_the_class_of_the_page_is_found()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<Button Click="Go_Click"/>"""));

	[TestMethod]
	public void A_handler_with_spaces_around_its_name_is_the_handler_without_them()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<Button Click=" Go_Click "/>"""));

	[TestMethod]
	public void A_handler_that_is_not_a_method_of_the_class_is_refused_with_its_name_and_the_class()
	{
		XamlFinding finding = OneIn("""<Button Click="Nope"/>""");

		Assert.AreEqual(XamlCodes.BadHandler, finding.Code);
		Assert.Contains("'Nope'", finding.Message);
		Assert.Contains("MyPage", finding.Message);
	}

	[TestMethod]
	public void A_static_method_is_not_a_handler()
		=> Assert.AreEqual(XamlCodes.BadHandler, VerdictIn("""<Button Click="Static_Click"/>"""));

	[TestMethod]
	public void A_method_of_another_shape_is_refused_and_the_shape_of_the_event_is_told()
	{
		XamlFinding finding = OneIn("""<Button Click="Wrong"/>""");

		Assert.AreEqual(XamlCodes.BadHandler, finding.Code);
		Assert.Contains("RoutedEventArgs", finding.Message);
		Assert.Contains("Click", finding.Message);
	}

	[TestMethod]
	public void A_handler_that_takes_base_types_of_what_the_event_gives_is_found()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<Button Click="Anything"/>"""));

	[TestMethod]
	public void A_handler_of_an_event_with_a_more_specific_argument_can_take_the_base_of_the_argument()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<ComboBox SelectionChanged="Go_Click"/>"""));

	[TestMethod]
	public void A_handler_that_takes_a_more_specific_argument_than_the_event_gives_is_refused()
		=> Assert.AreEqual(XamlCodes.BadHandler, VerdictIn("""<Button Click="Chosen"/>"""));

	[TestMethod]
	public void A_handler_of_a_more_specific_event_is_found()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<ComboBox SelectionChanged="Chosen"/>"""));

	[TestMethod]
	public void A_handler_that_takes_a_narrower_sender_than_the_event_gives_is_refused()
		=> Assert.AreEqual(XamlCodes.BadHandler, VerdictIn("""<Button Click="Narrow"/>"""));

	[TestMethod]
	public void A_handler_that_returns_a_value_for_an_event_that_returns_nothing_is_refused()
		=> Assert.AreEqual(XamlCodes.BadHandler, VerdictIn("""<Button Click="Returns"/>"""));

	[TestMethod]
	public void A_handler_of_an_event_that_returns_a_value_has_to_return_that_value()
	{
		Assert.AreEqual(string.Empty, VerdictIn("""<Button Query="Answers"/>"""));
		Assert.AreEqual(XamlCodes.BadHandler, VerdictIn("""<Button Query="Returns"/>"""));
		Assert.AreEqual(XamlCodes.BadHandler, VerdictIn("""<Button Query="Go_Click"/>"""));
	}

	[TestMethod]
	public void One_overload_that_fits_is_enough()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<Button Click="Overloaded"/>"""));

	[TestMethod]
	public void A_handler_of_a_base_class_of_the_page_is_found()
		=> Assert.AreEqual(string.Empty, Verdict(Page("""<Button Click="Go_Click"/>""", className: "App.DerivedPage")));

	[TestMethod]
	public void A_handler_in_a_file_without_a_class_is_refused_and_the_class_is_told_to_be_missing()
	{
		const string Xaml = """
			<Page xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
			    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
			    <Button Click="Go_Click"/>
			</Page>
			""";

		XamlFinding finding = Check(Xaml).Single();

		Assert.AreEqual(XamlCodes.BadHandler, finding.Code);
		Assert.Contains("x:Class", finding.Message);
	}

	[TestMethod]
	public void A_class_that_does_not_exist_is_one_finding_and_the_handlers_are_not_judged_against_nothing()
	{
		XamlFinding finding = Check(Page("""<Button Click="Nope"/><Button Click="Go_Click"/>""", className: "App.Nope")).Single();

		Assert.AreEqual(XamlCodes.UnknownClass, finding.Code);
		Assert.Contains("'App.Nope'", finding.Message);
	}

	[TestMethod]
	public void A_page_without_the_code_of_its_class_has_the_missing_class_as_its_one_finding()
		=> Assert.AreEqual(XamlCodes.UnknownClass, Verdict(Page("""<Button Click="Go_Click"/>"""), code: null));

	[TestMethod]
	public void A_bound_handler_is_not_read()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<Button Click="{x:Bind Go}"/>"""));

	[TestMethod]
	public void An_event_of_a_type_of_the_code_is_read_against_its_own_delegate()
	{
		Assert.AreEqual(string.Empty, VerdictIn("""<local:MyControl Done="Anything" Changed="Go_Click"/>"""));
		Assert.AreEqual(XamlCodes.BadHandler, VerdictIn("""<local:MyControl Done="Go_Click"/>"""));
	}

	[TestMethod]
	public void A_handler_inside_a_template_is_read_against_the_class_of_the_page()
	{
		const string Template = """<Page.Resources><DataTemplate x:Key="T"><Button Click="{0}"/></DataTemplate></Page.Resources>""";

		Assert.AreEqual(string.Empty, VerdictIn(string.Format(System.Globalization.CultureInfo.InvariantCulture, Template, "Go_Click")));
		Assert.AreEqual(XamlCodes.BadHandler, VerdictIn(string.Format(System.Globalization.CultureInfo.InvariantCulture, Template, "Nope")));
	}

	[TestMethod]
	public void A_handler_with_more_parameters_than_the_event_gives_is_refused()
		=> Assert.AreEqual(XamlCodes.BadHandler, VerdictIn("""<Button Click="TooMany"/>"""));

	[TestMethod]
	public void A_handler_with_fewer_parameters_than_the_event_gives_is_refused()
		=> Assert.AreEqual(XamlCodes.BadHandler, VerdictIn("""<Button Click="TooFew"/>"""));

	[TestMethod]
	public void A_handler_of_an_event_that_returns_an_object_can_return_what_converts_to_an_object()
	{
		Assert.AreEqual(string.Empty, VerdictIn("""<local:MyControl Asked="Reply"/>"""));
		Assert.AreEqual(string.Empty, VerdictIn("""<local:MyControl Asked="Number"/>"""));
		Assert.AreEqual(XamlCodes.BadHandler, VerdictIn("""<local:MyControl Asked="Silent"/>"""));
	}
}
