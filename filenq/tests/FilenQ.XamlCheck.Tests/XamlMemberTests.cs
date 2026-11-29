// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using static FilenQ.XamlCheck.Tests.XamlTestSupport;

namespace FilenQ.XamlCheck.Tests;

/// <summary>The properties, the events, the attached properties and the property elements of an element: found where XAML finds them, refused where it refuses.</summary>
[TestClass]
public sealed class XamlMemberTests
{
	[TestMethod]
	public void A_property_of_the_type_is_found()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<TextBlock Text="a" FontSize="12" TextWrapping="Wrap"/>"""));

	[TestMethod]
	public void A_property_of_a_type_that_the_type_derives_from_is_found()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<Button Margin="1" Width="3" Tag="x" IsEnabled="True" Content="c"/>"""));

	[TestMethod]
	public void A_name_that_is_no_property_and_no_event_is_refused_with_the_name_and_the_type()
	{
		XamlFinding finding = OneIn("""<Button Colour="x"/>""");

		Assert.AreEqual(XamlCodes.UnknownMember, finding.Code);
		Assert.Contains("'Colour'", finding.Message);
		Assert.Contains("Button", finding.Message);
	}

	[TestMethod]
	public void A_property_of_a_type_that_is_not_a_base_of_the_type_is_refused()
		=> Assert.AreEqual(XamlCodes.UnknownMember, VerdictIn("""<Border Text="x"/>"""));

	[TestMethod]
	public void The_name_of_a_property_is_read_with_its_case()
		=> Assert.AreEqual(XamlCodes.UnknownMember, VerdictIn("""<Button content="x"/>"""));

	[TestMethod]
	public void A_property_that_is_declared_in_the_code_of_the_application_is_found()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<local:MyControl Label="x" Margin="2"/>"""));

	[TestMethod]
	public void Every_wrong_attribute_of_an_element_is_a_finding_of_its_own()
		=> Assert.AreEqual("XS002,XS002", VerdictIn("""<Button Colour="x" Size="y" Content="fine"/>"""));

	[TestMethod]
	public void An_event_is_found_and_an_event_of_a_base_type_as_well()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<Button Click="Go_Click" Tapped="Go_Click" Loaded="Go_Click"/>"""));

	[TestMethod]
	public void A_property_without_a_setter_is_refused()
	{
		XamlFinding finding = OneIn("""<Button ActualWidth="3"/>""");

		Assert.AreEqual(XamlCodes.ReadOnly, finding.Code);
		Assert.Contains("'ActualWidth'", finding.Message);
	}

	[TestMethod]
	public void A_property_with_a_private_setter_is_refused_as_well()
		=> Assert.AreEqual(XamlCodes.ReadOnly, VerdictIn("""<local:MyControl Count="3"/>"""));

	[TestMethod]
	public void A_property_without_a_setter_is_left_to_a_markup_extension()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<Button ActualWidth="{x:Bind Width, Mode=OneWay}"/>"""));

	[TestMethod]
	public void An_internal_member_is_reachable_and_a_protected_one_is_not()
	{
		XamlFinding finding = Check(Page("""<local:InternalControl Hidden="x" Guarded="y"/>""")).Single();

		Assert.AreEqual(XamlCodes.UnknownMember, finding.Code);
		Assert.Contains("'Guarded'", finding.Message);
	}

	[TestMethod]
	public void An_attached_property_is_found_by_its_setter()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<Button Grid.Row="1" Grid.Column="2"/>"""));

	[TestMethod]
	public void An_attached_property_that_does_not_exist_is_refused_with_its_owner()
	{
		XamlFinding finding = OneIn("""<Button Grid.Rowz="1"/>""");

		Assert.AreEqual(XamlCodes.UnknownAttached, finding.Code);
		Assert.Contains("Grid", finding.Message);
		Assert.Contains("'Rowz'", finding.Message);
	}

	[TestMethod]
	public void The_owner_of_an_attached_property_has_to_be_a_type()
	{
		XamlFinding finding = OneIn("""<Button Gird.Row="1"/>""");

		Assert.AreEqual(XamlCodes.UnknownType, finding.Code);
		Assert.Contains("'Gird'", finding.Message);
	}

	[TestMethod]
	public void An_attached_property_cannot_be_set_on_an_element_that_its_setter_does_not_take()
	{
		XamlFinding finding = OneIn("""<Grid><Run Grid.Row="1"/></Grid>""");

		Assert.AreEqual(XamlCodes.UnknownAttached, finding.Code);
		Assert.Contains("FrameworkElement", finding.Message);
		Assert.Contains("Run", finding.Message);
	}

	[TestMethod]
	public void An_attached_property_of_a_type_of_the_code_is_found_by_the_prefix_of_the_type()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<Button local:MyControl.Accent="True"/>"""));

	[TestMethod]
	public void An_attached_property_that_only_has_a_getter_cannot_be_an_attribute()
		=> Assert.AreEqual(XamlCodes.UnknownAttached, VerdictIn("""<Grid VisualStateManager.VisualStateGroups="x"/>"""));

	[TestMethod]
	public void An_attached_property_has_the_value_of_the_type_of_its_setter()
	{
		Assert.AreEqual(string.Empty, VerdictIn("""<ScrollViewer ScrollViewer.VerticalScrollBarVisibility="Auto"/>"""));
		Assert.AreEqual(XamlCodes.BadValue, VerdictIn("""<ScrollViewer ScrollViewer.VerticalScrollBarVisibility="Sometimes"/>"""));
		Assert.AreEqual(string.Empty, VerdictIn("""<Button AutomationProperties.Name="Go"/>"""));
		Assert.AreEqual(XamlCodes.BadValue, VerdictIn("""<Button Grid.Row="first"/>"""));
	}

	[TestMethod]
	public void An_attribute_of_the_type_that_names_its_own_type_is_its_own_property()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<Button Button.Content="x"/>"""));

	[TestMethod]
	public void An_attribute_with_a_prefix_and_no_owner_is_not_read()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<Button local:Whatever="x"/>"""));

	[TestMethod]
	public void A_property_element_of_the_type_is_found()
		=> Assert.AreEqual(string.Empty, VerdictIn("<Button><Button.Content>x</Button.Content></Button>"));

	[TestMethod]
	public void A_property_element_that_the_type_does_not_have_is_refused()
	{
		XamlFinding finding = OneIn("<Button><Button.Contents>x</Button.Contents></Button>");

		Assert.AreEqual(XamlCodes.UnknownMember, finding.Code);
		Assert.Contains("'Contents'", finding.Message);
	}

	[TestMethod]
	public void A_property_element_of_a_base_type_of_the_element_is_found()
		=> Assert.AreEqual(string.Empty, VerdictIn("<Button><FrameworkElement.Tag>x</FrameworkElement.Tag></Button>"));

	[TestMethod]
	public void A_property_element_of_a_type_that_the_element_does_not_derive_from_is_refused_as_an_attached_property()
	{
		XamlFinding finding = OneIn("<Border><TextBlock.Text>x</TextBlock.Text></Border>");

		Assert.AreEqual(XamlCodes.UnknownAttached, finding.Code);
		Assert.Contains("Border is not a TextBlock", finding.Message);
	}

	[TestMethod]
	public void A_property_element_of_an_attached_property_is_found_by_its_getter()
		=> Assert.AreEqual(string.Empty, VerdictIn("<Grid><VisualStateManager.VisualStateGroups/></Grid>"));

	[TestMethod]
	public void A_property_element_of_a_collection_without_a_setter_is_found()
		=> Assert.AreEqual(string.Empty, VerdictIn("<Grid><Grid.RowDefinitions><RowDefinition/></Grid.RowDefinitions></Grid>"));

	[TestMethod]
	public void The_elements_in_a_property_element_are_read_too()
		=> Assert.AreEqual(XamlCodes.UnknownType, VerdictIn("<Grid><Grid.RowDefinitions><RowDefinitoin/></Grid.RowDefinitions></Grid>"));

	[TestMethod]
	public void The_attributes_of_the_elements_in_a_property_element_are_read_too()
		=> Assert.AreEqual(XamlCodes.UnknownMember, VerdictIn("""<Grid><Grid.RowDefinitions><RowDefinition Hight="2"/></Grid.RowDefinitions></Grid>"""));

	[TestMethod]
	public void A_property_element_of_the_root_is_found()
		=> Assert.AreEqual(string.Empty, Verdict(Page("<Page.Resources/>")));

	[TestMethod]
	public void A_static_property_is_not_a_property_of_an_element()
		=> Assert.AreEqual(XamlCodes.UnknownMember, VerdictIn("""<local:MyControl Shared="x"/>"""));

	[TestMethod]
	public void An_indexer_is_not_a_property_of_an_element()
	{
		// Roslyn names an indexer this[], which no attribute can say; its metadata name Item finds nothing.
		string page = Page("""<coll:ArrayList Item="x"/>""", attributes: " xmlns:coll=\"using:System.Collections\"");

		Assert.AreEqual(XamlCodes.UnknownMember, Verdict(page));
	}

	[TestMethod]
	public void A_static_event_and_an_event_that_cannot_be_reached_are_not_events_of_an_element()
	{
		// Neither is an event of the element, and neither is a property: the name is unknown, not a handler to be judged.
		Assert.AreEqual(XamlCodes.UnknownMember, VerdictIn("""<local:MyControl Broadcast="Anything"/>"""));
		Assert.AreEqual(XamlCodes.UnknownMember, VerdictIn("""<local:MyControl Quiet="Anything"/>"""));
	}

	[TestMethod]
	public void A_member_that_is_protected_internal_is_reachable()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<local:MyControl Both="x"/>"""));

	[TestMethod]
	public void An_attached_property_that_only_has_a_setter_is_a_property_element()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<Button><local:MyControl.OnlySet>1</local:MyControl.OnlySet></Button>"""));

	[TestMethod]
	public void An_attached_property_needs_a_static_setter_of_two_parameters_that_can_be_reached()
	{
		Assert.AreEqual(XamlCodes.UnknownAttached, VerdictIn("""<Button local:MyControl.NotAttached="1"/>"""));
		Assert.AreEqual(XamlCodes.UnknownAttached, VerdictIn("""<Button local:MyControl.Triple="1"/>"""));
		Assert.AreEqual(XamlCodes.UnknownAttached, VerdictIn("""<Button local:MyControl.Single="1"/>"""));
		Assert.AreEqual(XamlCodes.UnknownAttached, VerdictIn("""<Button local:MyControl.Secret="1"/>"""));
	}

	[TestMethod]
	public void An_attribute_that_names_a_type_that_the_element_does_not_derive_from_is_not_the_own_property_of_the_element()
		=> Assert.AreEqual(XamlCodes.UnknownAttached, VerdictIn("""<Button local:MyControl.Label="x"/>"""));

	[TestMethod]
	public void An_own_property_that_is_named_with_its_type_and_has_no_setter_is_a_property_without_a_setter()
		=> Assert.AreEqual(XamlCodes.ReadOnly, VerdictIn("""<local:MyControl local:MyControl.Count="1"/>"""));

	[TestMethod]
	public void A_property_without_a_setter_is_one_finding_even_when_its_value_is_wrong()
	{
		Assert.AreEqual(XamlCodes.ReadOnly, VerdictIn("""<Button ActualWidth="wide"/>"""));
		Assert.AreEqual(XamlCodes.ReadOnly, VerdictIn("""<local:MyControl local:MyControl.Count="wide"/>"""));
	}

	[TestMethod]
	public void An_attached_property_whose_setter_takes_an_interface_is_set_on_an_element_that_implements_it()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<local:MyControl local:HostOwner.Hosted="1"/>"""));

	[TestMethod]
	public void A_property_element_directly_inside_a_property_element_has_no_object_to_be_judged_against()
		=> Assert.AreEqual(string.Empty, VerdictIn("""<Button><Button.Content><Grid.Nope/></Button.Content></Button>"""));
}
