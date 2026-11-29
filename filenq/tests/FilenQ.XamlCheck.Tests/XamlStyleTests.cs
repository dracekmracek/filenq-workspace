// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using static FilenQ.XamlCheck.Tests.XamlTestSupport;

namespace FilenQ.XamlCheck.Tests;

/// <summary>The setters of a style: the property has to be a dependency property of the type that the style targets, and the value has to fit it.</summary>
[TestClass]
public sealed class XamlStyleTests
{
	private static string Setter(string target, string setter)
		=> VerdictIn($"""<Page.Resources><Style TargetType="{target}">{setter}</Style></Page.Resources>""");

	[TestMethod]
	public void A_setter_of_a_dependency_property_of_the_target_is_found()
		=> Assert.AreEqual(string.Empty, Setter("Button", """<Setter Property="Margin" Value="4"/>"""));

	[TestMethod]
	public void A_setter_of_a_dependency_property_of_a_base_of_the_target_is_found()
		=> Assert.AreEqual(string.Empty, Setter("Button", """<Setter Property="Width" Value="40"/><Setter Property="Visibility" Value="Collapsed"/>"""));

	[TestMethod]
	public void A_setter_of_a_name_that_is_no_property_is_refused_with_the_name_and_the_target()
	{
		XamlFinding finding = Check(Page("""<Page.Resources><Style TargetType="Button"><Setter Property="Marginn" Value="4"/></Style></Page.Resources>""")).Single();

		Assert.AreEqual(XamlCodes.BadSetter, finding.Code);
		Assert.Contains("'Marginn'", finding.Message);
		Assert.Contains("Button", finding.Message);
	}

	[TestMethod]
	public void A_setter_of_a_property_that_has_no_dependency_property_is_refused()
	{
		// Opacity is a property of the stand-in for WinUI without the static field that a setter needs; Text is not a property of a button.
		Assert.AreEqual(XamlCodes.BadSetter, Setter("Button", """<Setter Property="Opacity" Value="0.5"/>"""));
		Assert.AreEqual(XamlCodes.BadSetter, Setter("Button", """<Setter Property="Text" Value="x"/>"""));
	}

	[TestMethod]
	public void A_setter_of_a_property_that_the_generator_of_the_toolkit_turns_into_a_dependency_property_is_found()
	{
		// The checker compiles without generators: the static SizeProperty does not exist, the attribute on the property says that it will.
		Assert.AreEqual(string.Empty, Setter("local:GeneratedControl", """<Setter Property="Size" Value="4"/>"""));
		Assert.AreEqual(XamlCodes.BadSetter, Setter("local:GeneratedControl", """<Setter Property="Plain" Value="4"/>"""));
		Assert.AreEqual(XamlCodes.BadValue, Setter("local:GeneratedControl", """<Setter Property="Size" Value="big"/>"""));
	}

	[TestMethod]
	public void A_setter_of_an_attached_property_is_found_by_the_type_that_owns_it()
	{
		Assert.AreEqual(string.Empty, Setter("Button", """<Setter Property="Grid.Row" Value="1"/>"""));
		Assert.AreEqual(XamlCodes.BadSetter, Setter("Button", """<Setter Property="Grid.Rowz" Value="1"/>"""));
		Assert.AreEqual(XamlCodes.UnknownType, Setter("Button", """<Setter Property="Gird.Row" Value="1"/>"""));
	}

	[TestMethod]
	public void A_setter_of_an_attached_property_checks_the_value_against_the_type_of_the_setter_method()
	{
		Assert.AreEqual(XamlCodes.BadValue, Setter("Button", """<Setter Property="Grid.Row" Value="first"/>"""));
		Assert.AreEqual(XamlCodes.BadValue, Setter("ScrollViewer", """<Setter Property="ScrollViewer.VerticalScrollBarVisibility" Value="Sometimes"/>"""));
		Assert.AreEqual(string.Empty, Setter("ScrollViewer", """<Setter Property="ScrollViewer.VerticalScrollBarVisibility" Value="Auto"/>"""));
	}

	[TestMethod]
	public void A_setter_of_a_property_of_a_type_of_the_code_is_found_by_the_prefix()
	{
		Assert.AreEqual(string.Empty, Setter("Button", """<Setter Property="local:MyControl.Accent" Value="True"/>"""));
		Assert.AreEqual(XamlCodes.UnknownType, Setter("Button", """<Setter Property="local:Nope.Accent" Value="True"/>"""));
	}

	[TestMethod]
	public void The_value_of_a_setter_is_checked_against_the_type_of_the_property()
	{
		Assert.AreEqual(string.Empty, Setter("Button", """<Setter Property="Visibility" Value="Collapsed"/>"""));
		Assert.AreEqual(XamlCodes.BadValue, Setter("Button", """<Setter Property="Visibility" Value="Hidden"/>"""));
		Assert.AreEqual(XamlCodes.BadValue, Setter("Button", """<Setter Property="Margin" Value="1,2,3"/>"""));
		Assert.AreEqual(string.Empty, Setter("Button", """<Setter Property="Margin" Value="{StaticResource M}"/>"""));
	}

	[TestMethod]
	public void A_setter_that_has_no_value_attribute_has_its_property_checked_only()
		=> Assert.AreEqual(string.Empty, Setter("Button", """<Setter Property="Margin"><Setter.Value><Thickness/></Setter.Value></Setter>"""));

	[TestMethod]
	public void A_setter_in_the_property_element_of_a_style_is_checked_as_well()
		=> Assert.AreEqual(XamlCodes.BadSetter, VerdictIn("""<Page.Resources><Style TargetType="Button"><Style.Setters><Setter Property="Marginn" Value="4"/></Style.Setters></Style></Page.Resources>"""));

	[TestMethod]
	public void A_style_whose_target_is_not_a_type_is_one_finding_and_its_setters_are_not_judged_against_nothing()
	{
		XamlFinding finding = Check(Page("""<Page.Resources><Style TargetType="Buton"><Setter Property="Anything" Value="4"/></Style></Page.Resources>""")).Single();

		Assert.AreEqual(XamlCodes.UnknownType, finding.Code);
		Assert.Contains("'Buton'", finding.Message);
	}

	[TestMethod]
	public void A_style_whose_target_is_a_type_of_the_code_is_read_with_that_type()
	{
		Assert.AreEqual(string.Empty, Setter("local:MyControl", """<Setter Property="Margin" Value="4"/>"""));
		Assert.AreEqual(XamlCodes.BadSetter, Setter("local:MyControl", """<Setter Property="Label" Value="4"/>"""));
	}

	[TestMethod]
	public void A_style_without_a_target_has_no_setter_judged()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<Page.Resources><Style><Setter Property="Anything" Value="x"/></Style></Page.Resources>"""));

	[TestMethod]
	public void A_style_whose_target_is_a_markup_extension_has_no_setter_judged()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<Page.Resources><Style TargetType="{x:Type Button}"><Setter Property="Anything" Value="x"/></Style></Page.Resources>"""));

	[TestMethod]
	public void A_setter_with_a_property_that_is_a_markup_extension_is_left_alone()
		=> Assert.AreEqual(string.Empty, Setter("Button", """<Setter Property="{x:Bind Foo}" Value="x"/>"""));

	[TestMethod]
	public void A_setter_of_a_visual_state_in_a_template_in_a_style_is_not_judged_against_the_style()
	{
		const string Body = """
			<Page.Resources>
			    <Style TargetType="Button">
			        <Setter Property="Template">
			            <Setter.Value>
			                <ControlTemplate TargetType="Button">
			                    <Grid x:Name="Root">
			                        <VisualStateManager.VisualStateGroups>
			                            <VisualState x:Name="Pressed">
			                                <VisualState.Setters>
			                                    <Setter Target="Root.Visibility" Value="Collapsed"/>
			                                    <Setter Property="Anything" Value="x"/>
			                                </VisualState.Setters>
			                            </VisualState>
			                        </VisualStateManager.VisualStateGroups>
			                    </Grid>
			                </ControlTemplate>
			            </Setter.Value>
			        </Setter>
			    </Style>
			</Page.Resources>
			""";

		Assert.AreEqual(string.Empty, VerdictIn(Body));
	}

	[TestMethod]
	public void A_style_in_a_template_in_a_style_is_read_with_its_own_target()
	{
		const string Body = """
			<Page.Resources>
			    <Style TargetType="Button">
			        <Setter Property="Template">
			            <Setter.Value>
			                <ControlTemplate TargetType="Button">
			                    <Grid>
			                        <Grid.Resources>
			                            <Style TargetType="TextBlock"><Setter Property="Margin" Value="1"/><Setter Property="Marginn" Value="1"/></Style>
			                        </Grid.Resources>
			                    </Grid>
			                </ControlTemplate>
			            </Setter.Value>
			        </Setter>
			    </Style>
			</Page.Resources>
			""";

		Assert.AreEqual(XamlCodes.BadSetter, VerdictIn(Body));
	}

	[TestMethod]
	public void A_style_inside_the_value_of_a_setter_has_its_own_target()
	{
		// Text is a property of a text block and not of a list view: it is the style of the text block that is read.
		const string Body = """
			<Page.Resources>
			    <Style TargetType="ListView">
			        <Setter Property="Template">
			            <Setter.Value>
			                <Style TargetType="TextBlock"><Setter Property="{0}" Value="x"/></Style>
			            </Setter.Value>
			        </Setter>
			    </Style>
			</Page.Resources>
			""";

		Assert.AreEqual(string.Empty, VerdictIn(Body.Replace("{0}", "Text", StringComparison.Ordinal)));
		Assert.AreEqual(XamlCodes.BadSetter, VerdictIn(Body.Replace("{0}", "Colour", StringComparison.Ordinal)));
	}

	[TestMethod]
	public void A_setter_that_is_reported_is_reported_where_its_property_attribute_is()
	{
		XamlFinding finding = Check(Page("""<Page.Resources><Style TargetType="Button"><Setter Property="Marginn" Value="4"/></Style></Page.Resources>""")).Single();

		Assert.AreEqual(8, finding.Line);
		Assert.AreEqual("""<Page.Resources><Style TargetType="Button"><Setter """.Length + 1, finding.Column);
	}

	[TestMethod]
	public void A_setter_needs_a_static_member_that_can_be_reached_and_that_holds_the_dependency_property()
	{
		Assert.AreEqual(XamlCodes.BadSetter, Setter("local:DpHolder", """<Setter Property="Instance" Value="1"/>"""), "an instance member");
		Assert.AreEqual(XamlCodes.BadSetter, Setter("local:DpHolder", """<Setter Property="Hidden" Value="1"/>"""), "a private member");
		Assert.AreEqual(XamlCodes.BadSetter, Setter("local:DpHolder", """<Setter Property="Odd" Value="1"/>"""), "a method");
		Assert.AreEqual(string.Empty, Setter("local:DpHolder", """<Setter Property="Field" Value="1"/>"""), "a static field");
	}

	[TestMethod]
	public void A_property_with_another_attribute_or_one_that_cannot_be_reached_is_no_generated_dependency_property()
	{
		Assert.AreEqual(XamlCodes.BadSetter, Setter("local:DpHolder", """<Setter Property="Old" Value="1"/>"""));
		Assert.AreEqual(XamlCodes.BadSetter, Setter("local:DpHolder", """<Setter Property="Secret" Value="1"/>"""));
		Assert.AreEqual(XamlCodes.BadSetter, Setter("local:DpHolder", """<Setter Property="StaticGenerated" Value="1"/>"""), "a static property is not made into a dependency property");
	}

	[TestMethod]
	public void The_name_of_the_property_of_a_setter_is_read_without_the_spaces_around_it()
		=> Assert.AreEqual(string.Empty, Setter("Button", """<Setter Property=" Margin " Value="4"/>"""));

	[TestMethod]
	public void A_setter_without_a_property_name_is_refused()
		=> Assert.AreEqual(XamlCodes.BadSetter, Setter("Button", """<Setter Property="" Value="4"/>"""));

	[TestMethod]
	public void The_owner_of_the_property_of_a_setter_is_what_stands_before_the_last_dot()
	{
		XamlFinding finding = OneIn("""<Page.Resources><Style TargetType="Button"><Setter Property="local:Nope.Deep.Accent" Value="1"/></Style></Page.Resources>""");

		Assert.AreEqual(XamlCodes.UnknownType, finding.Code);
		Assert.Contains("Nope.Deep", finding.Message);
	}

	[TestMethod]
	public void A_property_that_starts_with_a_dot_is_a_name_and_has_no_owner()
		=> Assert.AreEqual(XamlCodes.BadSetter, Setter("Button", """<Setter Property=".Margin" Value="4"/>"""));

	[TestMethod]
	public void A_setter_of_a_property_without_a_dependency_property_is_one_finding_even_when_its_value_is_wrong()
		=> Assert.AreEqual(XamlCodes.BadSetter, Setter("Button", """<Setter Property="Opacity" Value="abc"/>"""));

	[TestMethod]
	public void The_target_type_of_a_style_is_read_without_the_spaces_around_it()
		=> Assert.AreEqual(XamlCodes.BadSetter, Setter(" Button ", """<Setter Property="Bogus" Value="1"/>"""));

	[TestMethod]
	public void A_target_type_that_is_a_markup_extension_is_no_target_and_its_setters_are_not_judged()
		=> Assert.AreEqual(string.Empty, Setter("{x:Type Button}", """<Setter Property="Bogus" Value="1"/>"""));
}
