// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Microsoft.CodeAnalysis;

namespace FilenQ.XamlCheck;

/// <summary>Looks up what XAML can reach on a type: properties, events and attached properties, in the type and in the types that it derives from.</summary>
internal static class Members
{
	/// <summary>The type and every type that it derives from, nearest first.</summary>
	public static IEnumerable<ITypeSymbol> Chain(ITypeSymbol type)
	{
		for (ITypeSymbol? current = type; current is not null; current = current.BaseType)
			yield return current;
	}

	/// <summary>The name of a type with its namespace; the type parameters and the types that contain it are not part of it.</summary>
	public static string FullName(ITypeSymbol type)
		=> type.ContainingNamespace is { IsGlobalNamespace: false } ns ? string.Concat(ns.ToDisplayString(), ".", type.Name) : type.Name;

	/// <summary>Whether <paramref name="type"/> is, or derives from, the type with this full name.</summary>
	public static bool DerivesFrom(ITypeSymbol type, string fullName)
		=> Chain(type).Any(current => FullName(current) == fullName);

	/// <summary>Whether <paramref name="type"/> is, or derives from, <paramref name="baseType"/>.</summary>
	public static bool DerivesFrom(ITypeSymbol type, ITypeSymbol baseType)
		=> Chain(type).Any(current => SymbolEqualityComparer.Default.Equals(current, baseType));

	/// <summary>A member that XAML can reach: public, or internal to the assembly that the page is compiled into.</summary>
	public static bool IsReachable(ISymbol symbol)
		=> symbol.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal;

	/// <summary>The instance property with this name, or null.</summary>
	public static IPropertySymbol? FindProperty(ITypeSymbol type, string name)
	{
		foreach (ITypeSymbol current in Chain(type))
		{
			foreach (ISymbol member in current.GetMembers(name))
			{
				if (member is IPropertySymbol { IsStatic: false } property && IsReachable(property))
					return property;
			}
		}

		return null;
	}

	/// <summary>The instance event with this name, or null.</summary>
	public static IEventSymbol? FindEvent(ITypeSymbol type, string name)
	{
		foreach (ITypeSymbol current in Chain(type))
		{
			foreach (ISymbol member in current.GetMembers(name))
			{
				if (member is IEventSymbol { IsStatic: false } evt && IsReachable(evt))
					return evt;
			}
		}

		return null;
	}

	/// <summary>Whether a person can set the property: it has a setter that is reachable.</summary>
	public static bool IsSettable(IPropertySymbol property)
		=> property.SetMethod is { } setter && IsReachable(setter);

	/// <summary>The method that sets the attached property <paramref name="name"/> of <paramref name="owner"/>: static <c>Set&lt;name&gt;(element, value)</c>.</summary>
	public static IMethodSymbol? FindAttachedSetter(ITypeSymbol owner, string name)
		=> FindStaticMethod(owner, "Set" + name, 2);

	/// <summary>The method that reads the attached property <paramref name="name"/> of <paramref name="owner"/>: static <c>Get&lt;name&gt;(element)</c>.</summary>
	public static IMethodSymbol? FindAttachedGetter(ITypeSymbol owner, string name)
		=> FindStaticMethod(owner, "Get" + name, 1);

	/// <summary>Whether the type has an attached property of this name: the XAML compiler needs a static Set or a static Get method for it.</summary>
	public static bool HasAttached(ITypeSymbol owner, string name)
		=> FindAttachedSetter(owner, name) is not null || FindAttachedGetter(owner, name) is not null;

	/// <summary>The attribute that makes the CommunityToolkit generator write the dependency property of a partial property; the checker compiles without generators, so the static member does not exist for it.</summary>
	private const string GeneratedDependencyPropertyAttribute = "CommunityToolkit.WinUI.GeneratedDependencyPropertyAttribute";

	/// <summary>Whether the type, or a type that it derives from, has a dependency property of this name: the static member <c>&lt;name&gt;Property</c>, or a property that the generator of the toolkit turns into one.</summary>
	public static bool HasDependencyProperty(ITypeSymbol type, string name)
		=> Chain(type).Any(current => current.GetMembers(name + "Property").Any(member => member.IsStatic && IsReachable(member) && member is IPropertySymbol or IFieldSymbol)
			|| current.GetMembers(name).Any(member => member is IPropertySymbol { IsStatic: false } property && IsReachable(property) && HasAttribute(property, GeneratedDependencyPropertyAttribute)));

	/// <summary>The names of the values of an enumeration.</summary>
	public static IEnumerable<string> EnumNames(ITypeSymbol enumeration)
		=> enumeration.GetMembers().OfType<IFieldSymbol>().Select(field => field.Name);

	private static bool HasAttribute(ISymbol symbol, string fullName)
		=> symbol.GetAttributes().Any(attribute => attribute.AttributeClass is { } type && FullName(type) == fullName);

	private static IMethodSymbol? FindStaticMethod(ITypeSymbol owner, string name, int parameters)
	{
		foreach (ITypeSymbol current in Chain(owner))
		{
			foreach (ISymbol member in current.GetMembers(name))
			{
				if (member is IMethodSymbol { IsStatic: true } method && method.Parameters.Length == parameters && IsReachable(method))
					return method;
			}
		}

		return null;
	}
}
