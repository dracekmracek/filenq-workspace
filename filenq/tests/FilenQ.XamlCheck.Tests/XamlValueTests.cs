// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using static FilenQ.XamlCheck.Tests.XamlTestSupport;

namespace FilenQ.XamlCheck.Tests;

/// <summary>The text of an attribute against the type of its property: what XAML reads from a string is checked, what it cannot read from a string is refused, what is not known is accepted.</summary>
[TestClass]
public sealed class XamlValueTests
{
	private static string Of(string element, string attribute, string value)
		=> VerdictIn(string.Create(CultureInfo.InvariantCulture, $"<{element} {attribute}=\"{value}\"/>"));

	[TestMethod]
	[DataRow("ToggleSwitch", "IsOn", "True", "")]
	[DataRow("ToggleSwitch", "IsOn", "false", "")]
	[DataRow("ToggleSwitch", "IsOn", " True ", "")]
	[DataRow("ToggleSwitch", "IsOn", "Yes", "XS004")]
	[DataRow("ToggleSwitch", "IsOn", "1", "XS004")]
	[DataRow("ToggleSwitch", "IsOn", "", "XS004")]
	[DataRow("CheckBox", "IsChecked", "True", "")]
	[DataRow("CheckBox", "IsChecked", "{x:Null}", "")]
	[DataRow("CheckBox", "IsChecked", "Maybe", "XS004")]
	public void A_boolean_is_True_or_False_and_a_nullable_one_can_also_be_nothing(string element, string attribute, string value, string expected)
		=> Assert.AreEqual(expected, Of(element, attribute, value));

	[TestMethod]
	[DataRow("Button", "Width", "12.5", "")]
	[DataRow("Button", "Width", "Auto", "")]
	[DataRow("Button", "Width", "NaN", "")]
	[DataRow("Button", "Width", "-4", "")]
	[DataRow("Button", "Width", "1e3", "")]
	[DataRow("Button", "Width", "  7 ", "")]
	[DataRow("Button", "Width", ".5", "")]
	[DataRow("Button", "Width", "12px", "XS004")]
	[DataRow("Button", "Width", "1,5", "XS004")]
	[DataRow("Button", "Width", "", "XS004")]
	[DataRow("Button", "Width", "wide", "XS004")]
	[DataRow("Button", "Opacity", "0.5", "")]
	public void A_number_is_written_with_a_point_and_Auto_and_NaN_are_numbers(string element, string attribute, string value, string expected)
		=> Assert.AreEqual(expected, Of(element, attribute, value));

	[TestMethod]
	[DataRow("Button", "Grid.Row", "2", "")]
	[DataRow("Button", "Grid.Row", " 3 ", "")]
	[DataRow("Button", "Grid.Row", "-1", "")]
	[DataRow("Button", "Grid.Row", "two", "XS004")]
	[DataRow("Button", "Grid.Row", "1.5", "XS004")]
	[DataRow("Button", "Grid.Row", "", "XS004")]
	public void A_whole_number_has_no_point(string element, string attribute, string value, string expected)
		=> Assert.AreEqual(expected, Of(element, attribute, value));

	[TestMethod]
	public void A_number_is_read_with_the_point_whatever_the_culture_of_the_computer_writes()
	{
		CultureInfo before = CultureInfo.CurrentCulture;
		CultureInfo comma = (CultureInfo)CultureInfo.InvariantCulture.Clone();
		comma.NumberFormat.NumberDecimalSeparator = ",";
		comma.NumberFormat.NumberGroupSeparator = ".";

		try
		{
			CultureInfo.CurrentCulture = comma;

			Assert.AreEqual(string.Empty, Of("Button", "Width", "1.5"));
			Assert.AreEqual(XamlCodes.BadValue, Of("Button", "Width", "1,5"));
			Assert.AreEqual(string.Empty, Of("Button", "Margin", "1.5,2.5"));
		}
		finally
		{
			CultureInfo.CurrentCulture = before;
		}
	}

	[TestMethod]
	[DataRow("Button", "Visibility", "Collapsed", "")]
	[DataRow("Button", "Visibility", "collapsed", "")]
	[DataRow("Button", "Visibility", "1", "")]
	[DataRow("Button", "Visibility", "Hidden", "XS004")]
	[DataRow("Button", "Visibility", "", "XS004")]
	[DataRow("TextBlock", "TextWrapping", "Wrap", "")]
	[DataRow("StackPanel", "Orientation", "Horizontal", "")]
	[DataRow("StackPanel", "Orientation", "Diagonal", "XS004")]
	public void An_enumeration_is_written_as_the_name_of_a_value_in_any_case(string element, string attribute, string value, string expected)
		=> Assert.AreEqual(expected, Of(element, attribute, value));

	[TestMethod]
	[DataRow("Button", "Modifiers", "Control", "")]
	[DataRow("Button", "Modifiers", "Control, Shift", "")]
	[DataRow("Button", "Modifiers", "Control,Alt", "")]
	[DataRow("Button", "Modifiers", "Control,Bogus", "XS004")]
	[DataRow("Button", "HorizontalAlignment", "Left,Right", "XS004")]
	public void Only_an_enumeration_of_flags_can_be_written_as_several_values(string element, string attribute, string value, string expected)
		=> Assert.AreEqual(expected, Of(element, attribute, value));

	[TestMethod]
	public void A_value_that_is_not_one_of_an_enumeration_is_refused_with_the_property_the_text_and_the_names()
	{
		XamlFinding finding = OneIn("""<Button Visibility="Hidden"/>""");

		Assert.AreEqual(XamlCodes.BadValue, finding.Code);
		Assert.Contains("Visibility", finding.Message);
		Assert.Contains("'Hidden'", finding.Message);
		Assert.Contains("Visible, Collapsed", finding.Message);
	}

	[TestMethod]
	[DataRow("Button", "Margin", "4", "")]
	[DataRow("Button", "Margin", "4,8", "")]
	[DataRow("Button", "Margin", "4 8", "")]
	[DataRow("Button", "Margin", "1,2,3,4", "")]
	[DataRow("Button", "Margin", "1.5,2.5", "")]
	[DataRow("Button", "Padding", "4,8,4,8", "")]
	[DataRow("Button", "Margin", "1,2,3", "XS004")]
	[DataRow("Button", "Margin", "1,2,3,4,5", "XS004")]
	[DataRow("Button", "Margin", "a", "XS004")]
	[DataRow("Button", "Margin", "", "XS004")]
	public void A_thickness_is_one_two_or_four_numbers(string element, string attribute, string value, string expected)
		=> Assert.AreEqual(expected, Of(element, attribute, value));

	[TestMethod]
	[DataRow("Border", "CornerRadius", "4", "")]
	[DataRow("Border", "CornerRadius", "1,2,3,4", "")]
	[DataRow("Border", "CornerRadius", "1,2", "XS004")]
	[DataRow("Border", "CornerRadius", "round", "XS004")]
	public void A_corner_radius_is_one_or_four_numbers(string element, string attribute, string value, string expected)
		=> Assert.AreEqual(expected, Of(element, attribute, value));

	[TestMethod]
	[DataRow("RowDefinition", "Height", "Auto", "")]
	[DataRow("RowDefinition", "Height", "auto", "")]
	[DataRow("RowDefinition", "Height", "*", "")]
	[DataRow("RowDefinition", "Height", "2*", "")]
	[DataRow("RowDefinition", "Height", "100", "")]
	[DataRow("ColumnDefinition", "Width", "1.5*", "")]
	[DataRow("RowDefinition", "Height", "2**", "XS004")]
	[DataRow("RowDefinition", "Height", "wide", "XS004")]
	[DataRow("ColumnDefinition", "Width", "", "XS004")]
	public void The_length_of_a_row_or_a_column_is_Auto_a_star_or_a_number(string element, string attribute, string value, string expected)
		=> Assert.AreEqual(expected, Of(element, attribute, value));

	[TestMethod]
	[DataRow("SolidColorBrush", "Color", "#FFF", "")]
	[DataRow("SolidColorBrush", "Color", "#FFFF", "")]
	[DataRow("SolidColorBrush", "Color", "#FF00AA", "")]
	[DataRow("SolidColorBrush", "Color", "#80FF00AA", "")]
	[DataRow("SolidColorBrush", "Color", "#ff00aa", "")]
	[DataRow("SolidColorBrush", "Color", "Red", "")]
	[DataRow("SolidColorBrush", "Color", "red", "")]
	[DataRow("SolidColorBrush", "Color", "#12345", "XS004")]
	[DataRow("SolidColorBrush", "Color", "#GGGGGG", "XS004")]
	[DataRow("SolidColorBrush", "Color", "#", "XS004")]
	[DataRow("SolidColorBrush", "Color", "Reddish", "XS004")]
	[DataRow("SolidColorBrush", "Color", "", "XS004")]
	public void A_color_is_a_hexadecimal_form_of_three_four_six_or_eight_digits_or_the_name_of_a_color(string element, string attribute, string value, string expected)
		=> Assert.AreEqual(expected, Of(element, attribute, value));

	[TestMethod]
	[DataRow("Border", "Background", "#FFF", "")]
	[DataRow("Border", "Background", "Transparent", "")]
	[DataRow("Border", "Background", "{StaticResource B}", "")]
	[DataRow("TextBlock", "Foreground", "White", "")]
	[DataRow("Border", "Background", "Nope", "XS004")]
	[DataRow("Button", "Foreground", "#12", "XS004")]
	public void A_brush_is_written_as_a_color_or_as_a_markup_extension(string element, string attribute, string value, string expected)
		=> Assert.AreEqual(expected, Of(element, attribute, value));

	[TestMethod]
	[DataRow("TextBlock", "FontWeight", "Bold", "")]
	[DataRow("TextBlock", "FontWeight", "bold", "")]
	[DataRow("TextBlock", "FontWeight", "SemiBold", "")]
	[DataRow("TextBlock", "FontWeight", "Heavyish", "XS004")]
	public void A_font_weight_is_the_name_of_one(string element, string attribute, string value, string expected)
		=> Assert.AreEqual(expected, Of(element, attribute, value));

	[TestMethod]
	[DataRow("TextBlock", "Text", "anything at all", "")]
	[DataRow("TextBlock", "Text", "1,2,3", "")]
	[DataRow("Button", "Tag", "whatever", "")]
	[DataRow("Button", "Content", "{x:Null}", "")]
	[DataRow("Button", "Content", "", "")]
	[DataRow("Frame", "SourcePageType", "x:String", "")]
	public void A_string_and_an_object_take_any_text(string element, string attribute, string value, string expected)
		=> Assert.AreEqual(expected, Of(element, attribute, value));

	[TestMethod]
	[DataRow("Button", "Style", "Foo", "XS004")]
	[DataRow("Button", "Style", "{StaticResource Foo}", "")]
	[DataRow("Border", "Child", "x", "XS004")]
	[DataRow("ListView", "ItemTemplate", "x", "XS004")]
	[DataRow("ListView", "ItemTemplate", "{StaticResource T}", "")]
	[DataRow("Button", "Template", "x", "XS004")]
	public void A_style_a_template_and_an_element_cannot_be_written_as_text(string element, string attribute, string value, string expected)
		=> Assert.AreEqual(expected, Of(element, attribute, value));

	[TestMethod]
	public void An_icon_can_be_written_as_text_because_XAML_reads_the_name_of_a_symbol()
		=> Assert.AreEqual(string.Empty, Of("AppBarButton", "Icon", "Add"));

	[TestMethod]
	[DataRow("{StaticResource A}", "")]
	[DataRow("{ThemeResource A}", "")]
	[DataRow("{x:Bind Foo, Mode=OneWay}", "")]
	[DataRow("{Binding Foo}", "")]
	[DataRow("{Binding}", "")]
	[DataRow("{x:Null}", "")]
	[DataRow("{local:Ext A}", "")]
	[DataRow("{RelativeSource Self}", "")]
	[DataRow("{TemplateBinding Foo}", "")]
	[DataRow("{Frobnicate A}", "XS006")]
	[DataRow("{StaticResource A", "XS006")]
	[DataRow("{x:Frob}", "XS006")]
	[DataRow("{ }", "XS006")]
	[DataRow("{}{not markup}", "")]
	public void A_markup_extension_is_one_that_the_compiler_knows_and_is_closed(string value, string expected)
		=> Assert.AreEqual(expected, Of("TextBlock", "Text", value));

	[TestMethod]
	public void A_markup_extension_that_is_not_known_is_refused_with_its_name()
	{
		XamlFinding finding = OneIn("""<TextBlock Text="{Frobnicate A}"/>""");

		Assert.AreEqual(XamlCodes.BadMarkup, finding.Code);
		Assert.Contains("'Frobnicate'", finding.Message);
		Assert.Contains("StaticResource", finding.Message);
	}

	[TestMethod]
	public void A_markup_extension_that_is_not_closed_is_refused_with_its_text()
	{
		XamlFinding finding = OneIn("""<TextBlock Text="{StaticResource A"/>""");

		Assert.AreEqual(XamlCodes.BadMarkup, finding.Code);
		Assert.Contains("{StaticResource A", finding.Message);
	}

	[TestMethod]
	public void A_markup_extension_that_would_be_a_value_of_another_type_is_not_read_as_that_type()
		=> Assert.AreEqual(string.Empty, Of("Button", "Width", "{StaticResource W}"));

	[TestMethod]
	public void A_type_of_a_property_is_found_by_its_name_in_the_namespace_of_the_prefix()
	{
		Assert.AreEqual(string.Empty, Of("Frame", "SourcePageType", "local:MyPage"));
		Assert.AreEqual(string.Empty, Of("Frame", "SourcePageType", "Button"));
		Assert.AreEqual(string.Empty, Of("Frame", "SourcePageType", "{x:Type local:MyPage}"));
		Assert.AreEqual(XamlCodes.UnknownType, Of("Frame", "SourcePageType", "local:Nope"));
		Assert.AreEqual(XamlCodes.UnknownType, Of("Frame", "SourcePageType", "Buton"));
	}

	[TestMethod]
	public void A_markup_extension_in_the_place_of_a_type_is_read_like_one_in_the_place_of_any_other_value()
	{
		Assert.AreEqual(XamlCodes.BadMarkup, Of("Frame", "SourcePageType", "{Frobnicate A}"));
		Assert.AreEqual(XamlCodes.BadMarkup, Of("Frame", "SourcePageType", "{StaticResource A"));
		Assert.AreEqual(XamlCodes.BadMarkup, Of("Frame", "SourcePageType", "  {Frobnicate A}"));
		Assert.AreEqual(string.Empty, Of("Frame", "SourcePageType", "{StaticResource A}"));
		Assert.AreEqual(string.Empty, Of("Frame", "SourcePageType", "{Binding Page}"));
		Assert.AreEqual(string.Empty, Of("Frame", "SourcePageType", "{}{not markup}"));
	}

	[TestMethod]
	public void A_type_with_a_prefix_that_is_not_declared_is_left_alone()
		=> Assert.AreEqual(string.Empty, Of("Frame", "SourcePageType", "nowhere:Page"));

	[TestMethod]
	public void The_data_type_of_a_template_is_a_type()
	{
		Assert.AreEqual(string.Empty, VerdictIn("""<Page.Resources><DataTemplate x:Key="T" x:DataType="local:MyControl"/></Page.Resources>"""));
		Assert.AreEqual(XamlCodes.UnknownType, VerdictIn("""<Page.Resources><DataTemplate x:Key="T" x:DataType="local:Nope"/></Page.Resources>"""));
		Assert.AreEqual(string.Empty, VerdictIn("""<Page.Resources><DataTemplate x:Key="T" x:DataType="x:String"/></Page.Resources>"""));
	}

	[TestMethod]
	public void A_value_that_is_wrong_is_reported_where_the_attribute_is_and_names_the_property()
	{
		XamlFinding finding = Check(Page("""<Button Width="wide"/>""")).Single();

		Assert.AreEqual(8, finding.Line);
		Assert.AreEqual(XamlCodes.BadValue, finding.Code);
		Assert.StartsWith("Width:", finding.Message);
	}

	[TestMethod]
	[DataRow("Ratio", "1.5", "")]
	[DataRow("Ratio", "Auto", "")]
	[DataRow("Ratio", "x", "XS004")]
	[DataRow("Short", "7", "")]
	[DataRow("Short", "x", "XS004")]
	[DataRow("Short", "1.5", "XS004")]
	[DataRow("Short", "1.0", "XS004")]
	[DataRow("Long", "-7", "")]
	[DataRow("Long", "x", "XS004")]
	[DataRow("Long", "1e2", "XS004")]
	[DataRow("UShort", "7", "")]
	[DataRow("UShort", "x", "XS004")]
	[DataRow("UInt", "7", "")]
	[DataRow("UInt", "x", "XS004")]
	[DataRow("ULong", "7", "")]
	[DataRow("ULong", "x", "XS004")]
	[DataRow("Byte", "7", "")]
	[DataRow("Byte", "x", "XS004")]
	[DataRow("SByte", "-7", "")]
	[DataRow("SByte", "x", "XS004")]
	[DataRow("Letter", "a", "")]
	[DataRow("Letter", "ab", "XS004")]
	[DataRow("Letter", "", "XS004")]
	public void Every_kind_of_number_and_a_character_is_read_by_its_own_type(string property, string value, string expected)
		=> Assert.AreEqual(expected, Of("local:MyControl", property, value));

	[TestMethod]
	[DataRow("Button", "Width", "{}12", "")]
	[DataRow("Button", "Width", "{}x", "XS004")]
	[DataRow("Button", "Foreground", "{} Red", "")]
	[DataRow("Button", "FontWeight", "{} Bold", "")]
	public void The_escape_that_opens_with_braces_makes_the_rest_a_text_that_is_read_as_the_value(string element, string attribute, string value, string expected)
		=> Assert.AreEqual(expected, Of(element, attribute, value));

	[TestMethod]
	[DataRow("{x:Type local:MyControl}", "")]
	[DataRow("{CustomResource Key}", "")]
	[DataRow("{ StaticResource Key}", "")]
	[DataRow("{Frobnicate Key}", "XS006")]
	[DataRow("{x:Frobnicate}", "XS006")]
	[DataRow("{StaticResource Key", "XS006")]
	public void A_markup_extension_is_known_by_its_name(string value, string expected)
		=> Assert.AreEqual(expected, Of("local:MyControl", "Label", value));

	[TestMethod]
	[DataRow("Button", "HorizontalAlignment", "Left,Right", "XS004")]
	[DataRow("Button", "Modifiers", "Control,", "")]
	[DataRow("Button", "Modifiers", ",Shift", "")]
	[DataRow("Button", "Modifiers", "Control,Nope", "XS004")]
	[DataRow("local:MyControl", "Day", "Monday", "")]
	[DataRow("local:MyControl", "Day", "value__", "XS004")]
	[DataRow("local:MyControl", "Mark", "One", "")]
	[DataRow("local:MyControl", "Mark", "One,Two", "XS004")]
	public void The_names_of_an_enumeration_are_the_names_of_its_values_and_a_comma_is_for_flags_only(string element, string attribute, string value, string expected)
		=> Assert.AreEqual(expected, Of(element, attribute, value));

	[TestMethod]
	public void An_enumeration_of_twelve_names_lists_all_of_them()
	{
		XamlFinding finding = OneIn("""<local:MyControl Dozen="zz"/>""");

		Assert.Contains("A12", finding.Message);
		Assert.DoesNotContain("...", finding.Message);
	}

	[TestMethod]
	public void An_enumeration_of_more_names_lists_twelve_of_them_and_says_that_there_are_more()
	{
		XamlFinding finding = OneIn("""<local:MyControl Many="zz"/>""");

		Assert.Contains("B12", finding.Message);
		Assert.DoesNotContain("B13", finding.Message);
		Assert.Contains("...", finding.Message);
	}

	[TestMethod]
	[DataRow("Button", "Margin", "1,a", "XS004")]
	[DataRow("Button", "Margin", "a,b,c,d", "XS004")]
	[DataRow("Button", "Margin", "1, 2", "")]
	[DataRow("Border", "CornerRadius", "1,x,3,4", "XS004")]
	[DataRow("Border", "CornerRadius", "1, 2, 3, 4", "")]
	[DataRow("Border", "Background", "#12345G", "XS004")]
	[DataRow("Border", "Background", "#GGGGGG", "XS004")]
	[DataRow("Border", "Background", "Instance", "XS004")]
	[DataRow("Button", "FontWeight", "Instance", "XS004")]
	public void The_parts_of_a_thickness_a_radius_a_color_and_a_weight_are_each_read(string element, string attribute, string value, string expected)
		=> Assert.AreEqual(expected, Of(element, attribute, value));

	[TestMethod]
	public void A_grid_length_and_a_whole_number_are_read_with_the_point_and_the_signs_of_the_invariant_culture()
	{
		CultureInfo before = CultureInfo.CurrentCulture;
		CultureInfo other = (CultureInfo)CultureInfo.InvariantCulture.Clone();
		other.NumberFormat.NumberDecimalSeparator = ",";
		other.NumberFormat.NumberGroupSeparator = ".";
		other.NumberFormat.NegativeSign = "~";

		try
		{
			CultureInfo.CurrentCulture = other;

			Assert.AreEqual(string.Empty, Of("ColumnDefinition", "Width", "2.5"));
			Assert.AreEqual(string.Empty, Of("ColumnDefinition", "Width", "2.5*"));
			Assert.AreEqual(string.Empty, Of("local:MyControl", "Short", "-5"));
		}
		finally
		{
			CultureInfo.CurrentCulture = before;
		}
	}
}
