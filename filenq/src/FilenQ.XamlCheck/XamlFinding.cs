// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;

namespace FilenQ.XamlCheck;

/// <summary>The codes of the findings. A code never changes its meaning, so that a person who searched for it once finds the same thing again.</summary>
internal static class XamlCodes
{
	/// <summary>The file is not well-formed XML.</summary>
	public const string NotXml = "XS000";

	/// <summary>An element, or a type that an attribute names, is not a type of the namespace that it is written in.</summary>
	public const string UnknownType = "XS001";

	/// <summary>The type has no such property or event.</summary>
	public const string UnknownMember = "XS002";

	/// <summary>The owner of an attached property has no such property.</summary>
	public const string UnknownAttached = "XS003";

	/// <summary>The text does not fit the type of the property.</summary>
	public const string BadValue = "XS004";

	/// <summary>The handler of an event is missing in the class of the page or does not fit the event.</summary>
	public const string BadHandler = "XS005";

	/// <summary>A markup extension that the XAML compiler does not know, or one that is not closed.</summary>
	public const string BadMarkup = "XS006";

	/// <summary>A setter of a property that the style does not target.</summary>
	public const string BadSetter = "XS007";

	/// <summary>The class that the page says it is (x:Class) is not declared.</summary>
	public const string UnknownClass = "XS008";

	/// <summary>A namespace that WinUI does not read, such as the clr-namespace form.</summary>
	public const string BadNamespace = "XS009";

	/// <summary>A name (x:Name) or a key (x:Key) is used twice where it has to be unique.</summary>
	public const string Duplicate = "XS010";

	/// <summary>A property that has no setter is set.</summary>
	public const string ReadOnly = "XS011";
}

/// <summary>One thing in a XAML file that the XAML compiler refuses or that fails when the page loads, and where it is.</summary>
/// <param name="Path">The file, as the caller named it.</param>
/// <param name="Line">The line, counted from 1; 0 when the position is not known.</param>
/// <param name="Column">The column, counted from 1; 0 when the position is not known.</param>
/// <param name="Code">One of <see cref="XamlCodes"/>.</param>
/// <param name="Message">What is wrong and what is expected, in a sentence.</param>
internal sealed record XamlFinding(string Path, int Line, int Column, string Code, string Message)
{
	/// <summary>The finding in the form of a compiler diagnostic, so that whatever reads build output reads it as well.</summary>
	public override string ToString()
		=> string.Create(CultureInfo.InvariantCulture, $"{Path}({Line},{Column}): error {Code}: {Message}");
}
