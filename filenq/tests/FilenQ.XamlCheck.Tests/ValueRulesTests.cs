// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static FilenQ.XamlCheck.Tests.XamlTestSupport;

namespace FilenQ.XamlCheck.Tests;

/// <summary>The rules for text against types, asked directly: what the page-level tests cannot reach, such as a compilation that has no class of colors.</summary>
[TestClass]
public sealed class ValueRulesTests
{
	private static ITypeSymbol Type(Compilation compilation, string metadataName)
		=> compilation.GetTypeByMetadataName(metadataName) ?? throw new InvalidOperationException($"{metadataName} is not in the compilation.");

	private static CSharpCompilation Bare(string source)
		=> CSharpCompilation.Create("bare", [CSharpSyntaxTree.ParseText(source)], ReferencePaths.Select(path => (MetadataReference)MetadataReference.CreateFromFile(path)));

	[TestMethod]
	public void Without_the_class_of_colors_every_name_of_a_color_is_accepted_and_a_bad_form_is_not()
	{
		Compilation compilation = Bare("namespace Windows.UI { public struct Color { } }");
		ValueRules rules = new(compilation);
		ITypeSymbol color = Type(compilation, "Windows.UI.Color");

		Assert.IsNull(rules.Problem(color, "AnyName"));
		Assert.IsNull(rules.Problem(color, "#FF0000"));
		Assert.AreEqual(XamlCodes.BadValue, rules.Problem(color, "#GG0000")?.Code);
	}

	[TestMethod]
	public void Without_the_class_of_font_weights_every_name_of_a_weight_is_accepted()
	{
		Compilation compilation = Bare("namespace Windows.UI.Text { public struct FontWeight { } }");
		ValueRules rules = new(compilation);

		Assert.IsNull(rules.Problem(Type(compilation, "Windows.UI.Text.FontWeight"), "AnyName"));
	}

	[TestMethod]
	public void A_whole_number_is_read_with_the_signs_of_the_invariant_culture_whatever_the_culture_of_the_computer_writes()
	{
		Compilation compilation = CompilationOf();
		ValueRules rules = new(compilation);
		ITypeSymbol integer = compilation.GetSpecialType(SpecialType.System_Int32);
		CultureInfo before = CultureInfo.CurrentCulture;
		CultureInfo other = (CultureInfo)CultureInfo.InvariantCulture.Clone();
		other.NumberFormat.NegativeSign = "~";

		try
		{
			CultureInfo.CurrentCulture = other;

			Assert.IsNull(rules.Problem(integer, "-5"));
			Assert.IsNotNull(rules.Problem(integer, "~5"));
		}
		finally
		{
			CultureInfo.CurrentCulture = before;
		}
	}

	[TestMethod]
	public void A_nullable_type_takes_the_values_of_the_type_inside_it()
	{
		Compilation compilation = CompilationOf();
		ValueRules rules = new(compilation);
		ITypeSymbol nullableInt = ((INamedTypeSymbol)compilation.GetSpecialType(SpecialType.System_Nullable_T)).Construct(compilation.GetSpecialType(SpecialType.System_Int32));

		Assert.IsNull(rules.Problem(nullableInt, "7"));
		Assert.AreEqual(XamlCodes.BadValue, rules.Problem(nullableInt, "seven")?.Code);
	}

	[TestMethod]
	public void A_markup_extension_is_known_by_its_name_up_to_the_first_separator()
	{
		Compilation compilation = CompilationOf();
		ValueRules rules = new(compilation);
		ITypeSymbol text = compilation.GetSpecialType(SpecialType.System_String);

		foreach (string value in new[] { "{StaticResource\tKey}", "{StaticResource\nKey}", "{StaticResource\r\nKey}", "{StaticResource,Key}", "{ StaticResource Key}", "{Binding}" })
			Assert.IsNull(rules.Problem(text, value), value);
	}

	[TestMethod]
	public void A_markup_extension_that_is_unknown_is_refused_with_the_names_that_are_known_and_one_that_is_not_closed_with_that_said()
	{
		Compilation compilation = CompilationOf();
		ValueRules rules = new(compilation);
		ITypeSymbol text = compilation.GetSpecialType(SpecialType.System_String);

		ValueProblem? unknown = rules.Problem(text, "{Frobnicate Key}");
		ValueProblem? unclosed = rules.Problem(text, "{StaticResource Key");

		Assert.IsNotNull(unknown);
		Assert.IsNotNull(unclosed);
		Assert.AreEqual(XamlCodes.BadMarkup, unknown.Code);
		Assert.Contains("'Frobnicate'", unknown.Message);
		Assert.Contains("StaticResource", unknown.Message);
		Assert.AreEqual(XamlCodes.BadMarkup, unclosed.Code);
		Assert.Contains("not closed", unclosed.Message);
	}
}
