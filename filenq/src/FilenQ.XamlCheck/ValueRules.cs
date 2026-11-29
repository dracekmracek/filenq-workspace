// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers;
using System.Globalization;
using Microsoft.CodeAnalysis;

namespace FilenQ.XamlCheck;

/// <summary>A text that cannot be the value that was asked for, and the code and the sentence that say so.</summary>
internal sealed record ValueProblem(string Code, string Message);

/// <summary>
/// Says whether the text of an attribute can be the value of a property of a given type. What the XAML compiler does not read from a string (an element, a template, a style) is refused, the
/// forms that it reads (booleans, numbers, thicknesses, grid lengths, colors, the names of enumerations) are checked; a type that has a converter that is not known here is accepted, because a
/// finding that is not true costs more than a defect that is missed.
/// </summary>
internal sealed class ValueRules
{
	private const int MaxNamesShown = 12;

	private static readonly string[] _extensions =
		["StaticResource", "ThemeResource", "x:Bind", "Binding", "TemplateBinding", "x:Null", "x:Type", "RelativeSource", "CustomResource"];

	private static readonly char[] _separators = [',', ' ', '\t', '\r', '\n'];
	private static readonly SearchValues<char> _hexDigits = SearchValues.Create("0123456789abcdefABCDEF");

	private readonly Lazy<HashSet<string>?> _colorNames;
	private readonly Lazy<HashSet<string>?> _fontWeightNames;

	public ValueRules(Compilation compilation)
	{
		_colorNames = new Lazy<HashSet<string>?>(() => StaticPropertyNames(compilation, "Microsoft.UI.Colors"));
		_fontWeightNames = new Lazy<HashSet<string>?>(() => StaticPropertyNames(compilation, "Microsoft.UI.Text.FontWeights"));
	}

	/// <summary>Null when <paramref name="text"/> can be the value of a property of this type, otherwise what is wrong with it.</summary>
	public ValueProblem? Problem(ITypeSymbol type, string text)
	{
		string value = text.Trim();

		if (value.StartsWith('{'))
		{
			if (!value.StartsWith("{}", StringComparison.Ordinal))
				return MarkupProblem(value);

			value = value[2..];
		}

		ITypeSymbol target = Unwrap(type);
		string? message = target.SpecialType switch
		{
			SpecialType.System_Boolean => bool.TryParse(value, out _) ? null : $"'{value}' is not a boolean: write True or False.",
			SpecialType.System_Double or SpecialType.System_Single => IsFloat(value) ? null : $"'{value}' is not a number.",
			SpecialType.System_Int16 or SpecialType.System_Int32 or SpecialType.System_Int64 or SpecialType.System_UInt16 or SpecialType.System_UInt32 or SpecialType.System_UInt64
				or SpecialType.System_Byte or SpecialType.System_SByte => IsInteger(value) ? null : $"'{value}' is not a whole number.",
			SpecialType.System_Char => value.Length == 1 ? null : $"'{value}' is not one character.",
			_ => ByType(target, value),
		};

		return message is null ? null : new ValueProblem(XamlCodes.BadValue, message);
	}

	private string? ByType(ITypeSymbol target, string value)
	{
		if (target.TypeKind == TypeKind.Enum)
			return EnumProblem(target, value);

		if (target.IsValueType)
		{
			return target.Name switch
			{
				"Thickness" => HasNumbers(value, 1, 2, 4) ? null : $"'{value}' is not a thickness: write one, two or four numbers.",
				"CornerRadius" => HasNumbers(value, 1, 4) ? null : $"'{value}' is not a corner radius: write one or four numbers.",
				"GridLength" => IsGridLength(value) ? null : $"'{value}' is not a length of a row or a column: write Auto, *, a number or a number and *.",
				"Color" => IsColor(value) ? null : $"'{value}' is not a color: write #RGB, #ARGB, #RRGGBB, #AARRGGBB or the name of a color.",
				"FontWeight" => IsFontWeight(value) ? null : $"'{value}' is not the name of a font weight.",
				_ => null,
			};
		}

		if (Members.DerivesFrom(target, "Microsoft.UI.Xaml.Media.Brush"))
			return IsColor(value) ? null : $"'{value}' is not a color for a brush: write #RGB, #ARGB, #RRGGBB, #AARRGGBB, the name of a color or a markup extension.";

		// An icon is the one element that XAML reads from text (Icon="Add" is a SymbolIcon).
		if (Members.DerivesFrom(target, "Microsoft.UI.Xaml.Controls.IconElement"))
			return null;

		if (Members.DerivesFrom(target, "Microsoft.UI.Xaml.UIElement") || Members.DerivesFrom(target, "Microsoft.UI.Xaml.Style") || Members.DerivesFrom(target, "Microsoft.UI.Xaml.FrameworkTemplate"))
			return $"A {target.Name} cannot be written as text: use an element, or a markup extension such as {{StaticResource Name}}.";

		return null;
	}

	private static ITypeSymbol Unwrap(ITypeSymbol type)
		=> type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments: [var inner] } ? inner : type;

	private static ValueProblem? MarkupProblem(string value)
	{
		if (!value.EndsWith('}'))
			return new ValueProblem(XamlCodes.BadMarkup, $"The markup extension '{value}' is not closed with '}}'.");

		string inner = value[1..^1].TrimStart();
		int end = inner.IndexOfAny(_separators);
		string name = end < 0 ? inner : inner[..end];

		bool known = Array.IndexOf(_extensions, name) >= 0 || (name.Contains(':', StringComparison.Ordinal) && !name.StartsWith("x:", StringComparison.Ordinal));

		return known ? null : new ValueProblem(XamlCodes.BadMarkup, $"'{name}' is not a markup extension that the XAML compiler knows ({string.Join(", ", _extensions)}).");
	}

	private static string? EnumProblem(ITypeSymbol enumeration, string value)
	{
		string[] names = [.. Members.EnumNames(enumeration)];
		bool isFlags = enumeration.GetAttributes().Any(attribute => attribute.AttributeClass is { Name: "FlagsAttribute" });
		string[] parts = isFlags ? value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) : [value.Trim()];

		foreach (string part in parts)
		{
			if (Array.Exists(names, name => string.Equals(name, part, StringComparison.OrdinalIgnoreCase)) || IsInteger(part))
				continue;

			string shown = string.Join(", ", names.Take(MaxNamesShown)) + (names.Length > MaxNamesShown ? ", ..." : string.Empty);

			return $"'{part}' is not a value of {enumeration.Name}: {shown}.";
		}

		return null;
	}

	private static bool IsFloat(string value)
		=> value == "Auto" || double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _);

	private static bool IsInteger(string value)
		=> long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _);

	private static bool HasNumbers(string value, params int[] counts)
	{
		string[] parts = value.Split(_separators, StringSplitOptions.RemoveEmptyEntries);

		return Array.IndexOf(counts, parts.Length) >= 0 && parts.All(part => double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out _));
	}

	private static bool IsGridLength(string value)
	{
		string text = value.Trim();

		return text.Equals("Auto", StringComparison.OrdinalIgnoreCase)
			|| text == "*"
			|| (text.EndsWith('*') && double.TryParse(text[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out _))
			|| double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
	}

	private bool IsColor(string value)
	{
		string text = value.Trim();

		if (text.StartsWith('#'))
			return text.Length is 4 or 5 or 7 or 9 && text.AsSpan(1).IndexOfAnyExcept(_hexDigits) < 0;

		return _colorNames.Value is not { } names || names.Contains(text);
	}

	private bool IsFontWeight(string value)
		=> _fontWeightNames.Value is not { } names || names.Contains(value.Trim());

	private static HashSet<string>? StaticPropertyNames(Compilation compilation, string metadataName)
	{
		if (compilation.GetTypeByMetadataName(metadataName) is not { } type)
			return null;

		return new HashSet<string>(type.GetMembers().OfType<IPropertySymbol>().Where(property => property.IsStatic).Select(property => property.Name), StringComparer.OrdinalIgnoreCase);
	}
}
