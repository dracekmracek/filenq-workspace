// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace FilenQ.XamlCheck;

/// <summary>
/// Reads XAML against the types that a <see cref="CSharpCompilation"/> knows (WinUI and the code of the application) and reports what the XAML compiler would refuse or what would fail when the page is
/// loaded. It is a reader of names and values: it does not build a page, resolve a resource, follow a binding or lay anything out, so a file without findings is not a file that compiles.
/// </summary>
internal sealed class XamlChecker
{
	private const string StyleType = "Microsoft.UI.Xaml.Style";
	private const string SetterType = "Microsoft.UI.Xaml.Setter";
	private const string TemplateType = "Microsoft.UI.Xaml.FrameworkTemplate";
	private const string DictionaryType = "Microsoft.UI.Xaml.ResourceDictionary";

	private readonly CSharpCompilation _compilation;
	private readonly TypeCatalog _types;
	private readonly ValueRules _values;

	public XamlChecker(CSharpCompilation compilation)
	{
		_compilation = compilation;
		_types = new TypeCatalog(compilation);
		_values = new ValueRules(compilation);
	}

	/// <summary>The findings in one file, ordered by position.</summary>
	/// <param name="path">The name of the file, as it is to be shown.</param>
	/// <param name="text">The content of the file.</param>
	public IReadOnlyList<XamlFinding> Check(string path, string text)
		=> new FileCheck(this, path).Run(text);

	/// <summary>Where the walk is: the type of the element that holds what is read, the type that a style in force is for, and the names that are used so far in the page or the template.</summary>
	private sealed record Context(INamedTypeSymbol? Parent, INamedTypeSymbol? StyleTarget, NameScope Names);

	private sealed class NameScope
	{
		public Dictionary<string, int> Names { get; } = new(StringComparer.Ordinal);
	}

	private sealed class FileCheck(XamlChecker owner, string path)
	{
		private readonly List<XamlFinding> _findings = [];
		private XamlNamespaces _namespaces = new(new HashSet<string>(StringComparer.Ordinal));
		private INamedTypeSymbol? _codeBehind;
		private bool _hasClass;

		public IReadOnlyList<XamlFinding> Run(string text)
		{
			XDocument document;

			try
			{
				using XmlReader reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
				document = XDocument.Load(reader, LoadOptions.SetLineInfo);
			}
			catch (XmlException exception)
			{
				return [new XamlFinding(path, exception.LineNumber, exception.LinePosition, XamlCodes.NotXml, exception.Message)];
			}

			if (document.Root is not { } root)
				return [];

			_namespaces = new XamlNamespaces(XamlNamespaces.IgnorableOf(root));
			ReadClass(root);
			Visit(root, new Context(null, null, new NameScope()));

			return [.. _findings.OrderBy(finding => finding.Line).ThenBy(finding => finding.Column)];
		}

		private void ReadClass(XElement root)
		{
			if (root.Attribute(XamlNamespaces.Language + "Class") is not { } attribute)
				return;

			_hasClass = true;
			string name = attribute.Value.Trim();
			_codeBehind = owner._compilation.GetTypeByMetadataName(name);

			if (_codeBehind is null)
				Report(attribute, XamlCodes.UnknownClass, $"The class '{name}' that the file says it is (x:Class) is not declared in the code.");
		}

		private void Visit(XElement element, Context context)
		{
			XamlNamespace kind = _namespaces.Classify(element.Name.Namespace);

			if (kind.Kind is XamlNamespaceKind.Ignored or XamlNamespaceKind.Language)
				return;

			CheckNamespaceDeclarations(element);

			string local = element.Name.LocalName;

			if (TypeCatalog.IsIntrinsic(kind, local))
				return;

			int dot = local.IndexOf('.', StringComparison.Ordinal);

			if (dot >= 0)
			{
				VisitPropertyElement(element, kind, local[..dot], local[(dot + 1)..], context);
				return;
			}

			INamedTypeSymbol? type = owner._types.Find(kind, local);

			if (type is null)
			{
				if (kind.Kind is XamlNamespaceKind.Presentation or XamlNamespaceKind.Code)
					Report(element, XamlCodes.UnknownType, $"'{local}' is not a type of {Describe(kind)}.");

				VisitChildren(element, context with { Parent = null, StyleTarget = null });
				return;
			}

			NameScope names = context.Names;
			INamedTypeSymbol? styleTarget = context.StyleTarget;

			if (Members.DerivesFrom(type, TemplateType))
			{
				names = new NameScope();
				styleTarget = null;
			}
			else if (Members.FullName(type) == StyleType)
			{
				styleTarget = ReadTargetType(element);
			}

			Context inside = context with { Names = names, StyleTarget = styleTarget };
			CheckAttributes(element, type, context);

			if (Members.FullName(type) == DictionaryType)
				CheckKeys(element.Elements());

			VisitChildren(element, inside with { Parent = type });
		}

		private void VisitChildren(XElement element, Context context)
		{
			foreach (XElement child in element.Elements())
				Visit(child, context);
		}

		private void VisitPropertyElement(XElement element, XamlNamespace kind, string ownerName, string propertyName, Context context)
		{
			INamedTypeSymbol? ownerType = owner._types.Find(kind, ownerName);

			if (ownerType is null)
			{
				if (kind.Kind is XamlNamespaceKind.Presentation or XamlNamespaceKind.Code)
					Report(element, XamlCodes.UnknownType, $"'{ownerName}' (in '{ownerName}.{propertyName}') is not a type of {Describe(kind)}.");
			}
			else if (context.Parent is { } parent)
			{
				bool isOwn = Members.DerivesFrom(parent, ownerType);

				if (isOwn ? Members.FindProperty(ownerType, propertyName) is null : !Members.HasAttached(ownerType, propertyName))
				{
					Report(
						element,
						isOwn ? XamlCodes.UnknownMember : XamlCodes.UnknownAttached,
						isOwn ? $"'{propertyName}' is not a property of {ownerType.Name}." : $"{parent.Name} is not a {ownerType.Name}, and {ownerType.Name} has no attached property '{propertyName}'.");
				}
			}

			List<XElement> items = [.. element.Elements()];

			if (propertyName == "Resources")
				CheckKeys(items);

			VisitChildren(element, context with { Parent = null });
		}

		private void CheckAttributes(XElement element, INamedTypeSymbol type, Context context)
		{
			foreach (XAttribute attribute in element.Attributes())
			{
				if (attribute.IsNamespaceDeclaration)
					continue;

				XamlNamespace kind = attribute.Name.Namespace == XNamespace.None ? new XamlNamespace(XamlNamespaceKind.Presentation, string.Empty) : _namespaces.Classify(attribute.Name.Namespace);

				switch (kind.Kind)
				{
					case XamlNamespaceKind.Ignored:
					case XamlNamespaceKind.Unknown:
						break;
					case XamlNamespaceKind.Language:
						CheckDirective(element, attribute, context);
						break;
					default:
						CheckAttribute(element, type, attribute, kind, context);
						break;
				}
			}

			CheckSetter(element, type, context);
		}

		private void CheckNamespaceDeclarations(XElement element)
		{
			foreach (XAttribute attribute in element.Attributes().Where(attribute => attribute.IsNamespaceDeclaration))
			{
				if (_namespaces.Classify(XNamespace.Get(attribute.Value)).Kind != XamlNamespaceKind.Unknown)
					continue;

				Report(
					attribute,
					XamlCodes.BadNamespace,
					attribute.Value.StartsWith("clr-namespace:", StringComparison.Ordinal)
						? $"WinUI does not read '{attribute.Value}': write using:Name.Space."
						: $"'{attribute.Value}' is not a namespace that WinUI reads: write using:Name.Space, or the namespace of WinUI.");
			}
		}

		private void CheckDirective(XElement element, XAttribute attribute, Context context)
		{
			switch (attribute.Name.LocalName)
			{
				case "Name":
					RegisterName(attribute, context.Names);
					break;
				case "DataType" when !attribute.Value.TrimStart().StartsWith('{'):
					ResolveTypeName(element, attribute.Value, attribute, report: true);
					break;
			}
		}

		private void RegisterName(XAttribute attribute, NameScope scope)
		{
			string name = attribute.Value.Trim();

			if (name.Length == 0 || name.StartsWith('{'))
				return;

			int line = ((IXmlLineInfo)attribute).LineNumber;

			if (!scope.Names.TryAdd(name, line))
				Report(attribute, XamlCodes.Duplicate, $"The name '{name}' is already used at line {scope.Names[name]} of the same page or template.");
		}

		private void CheckAttribute(XElement element, INamedTypeSymbol type, XAttribute attribute, XamlNamespace kind, Context context)
		{
			string name = attribute.Name.LocalName;
			int dot = name.IndexOf('.', StringComparison.Ordinal);

			if (dot >= 0)
			{
				CheckAttached(element, type, attribute, kind, name[..dot], name[(dot + 1)..]);
				return;
			}

			if (kind.Kind != XamlNamespaceKind.Presentation)
				return;

			if (Members.FindEvent(type, name) is { } evt)
			{
				CheckHandler(attribute, evt);
				return;
			}

			if (Members.FindProperty(type, name) is not { } property)
			{
				Report(attribute, XamlCodes.UnknownMember, $"'{name}' is not a property or an event of {type.Name}.");
				return;
			}

			if (!Members.IsSettable(property))
			{
				if (!attribute.Value.TrimStart().StartsWith('{'))
					Report(attribute, XamlCodes.ReadOnly, $"The property '{name}' of {type.Name} has no setter, so XAML cannot set it.");

				return;
			}

			if (name == "Name")
				RegisterName(attribute, context.Names);

			CheckValue(element, attribute, property.Type);
		}

		private void CheckAttached(XElement element, INamedTypeSymbol type, XAttribute attribute, XamlNamespace kind, string ownerName, string propertyName)
		{
			INamedTypeSymbol? ownerType = owner._types.Find(kind, ownerName);

			if (ownerType is null)
			{
				Report(attribute, XamlCodes.UnknownType, $"'{ownerName}' (in '{attribute.Name.LocalName}') is not a type of {Describe(kind)}.");
				return;
			}

			if (Members.DerivesFrom(type, ownerType) && Members.FindProperty(ownerType, propertyName) is { } own)
			{
				if (Members.IsSettable(own))
					CheckValue(element, attribute, own.Type);
				else
					Report(attribute, XamlCodes.ReadOnly, $"The property '{propertyName}' of {ownerType.Name} has no setter, so XAML cannot set it.");

				return;
			}

			if (Members.FindAttachedSetter(ownerType, propertyName) is not { } setter)
			{
				Report(attribute, XamlCodes.UnknownAttached, $"{ownerType.Name} has no attached property '{propertyName}' that can be set (there is no static Set{propertyName}).");
				return;
			}

			if (setter.Parameters[0].Type is { TypeKind: TypeKind.Class } target && !Members.DerivesFrom(type, target))
			{
				Report(attribute, XamlCodes.UnknownAttached, $"{ownerType.Name}.{propertyName} can be set on a {target.Name}, and {type.Name} is not one.");
				return;
			}

			CheckValue(element, attribute, setter.Parameters[1].Type);
		}

		private void CheckValue(XElement element, XAttribute attribute, ITypeSymbol type)
		{
			// A type is written as a name; a markup extension in its place is read like any other (it must be one that the XAML compiler knows, and it must be closed).
			if (Members.FullName(type) == "System.Type" && !attribute.Value.TrimStart().StartsWith('{'))
				ResolveTypeName(element, attribute.Value, attribute, report: true);
			else if (owner._values.Problem(type, attribute.Value) is { } problem)
				Report(attribute, problem.Code, $"{attribute.Name.LocalName}: {problem.Message}");
		}

		private void CheckHandler(XAttribute attribute, IEventSymbol evt)
		{
			string name = attribute.Value.Trim();

			if (name.StartsWith('{'))
				return;

			if (_codeBehind is null)
			{
				// With an x:Class that is not declared, the finding for the class has been made already.
				if (!_hasClass)
					Report(attribute, XamlCodes.BadHandler, $"The handler '{name}' of {evt.Name} needs a class: the root of the file has no x:Class.");

				return;
			}

			List<IMethodSymbol> methods = [.. Members.Chain(_codeBehind).SelectMany(current => current.GetMembers(name)).OfType<IMethodSymbol>().Where(method => !method.IsStatic)];

			if (methods.Count == 0)
			{
				Report(attribute, XamlCodes.BadHandler, $"'{name}' is not a method of {_codeBehind.Name}, which handles {evt.Name}.");
				return;
			}

			if ((evt.Type as INamedTypeSymbol)?.DelegateInvokeMethod is { } invoke && !methods.Exists(method => Fits(method, invoke)))
			{
				string parameters = string.Join(", ", invoke.Parameters.Select(parameter => $"{parameter.Type.Name} {parameter.Name}"));
				Report(attribute, XamlCodes.BadHandler, $"No method '{name}' of {_codeBehind.Name} fits the event {evt.Name}: it is called with ({parameters}) and returns {invoke.ReturnType.Name}.");
			}
		}

		private bool Fits(IMethodSymbol method, IMethodSymbol invoke)
		{
			if (method.Parameters.Length != invoke.Parameters.Length)
				return false;

			for (int index = 0; index < invoke.Parameters.Length; index++)
			{
				if (!owner._compilation.ClassifyConversion(invoke.Parameters[index].Type, method.Parameters[index].Type).IsImplicit)
					return false;
			}

			return invoke.ReturnsVoid ? method.ReturnsVoid : owner._compilation.ClassifyConversion(method.ReturnType, invoke.ReturnType).IsImplicit;
		}

		private INamedTypeSymbol? ReadTargetType(XElement style)
			=> style.Attribute("TargetType") is { } attribute ? ResolveTypeName(style, attribute.Value, attribute, report: false) : null;

		private void CheckSetter(XElement element, INamedTypeSymbol type, Context context)
		{
			if (context.StyleTarget is not { } target || Members.FullName(type) != SetterType || element.Attribute("Property") is not { } propertyAttribute)
				return;

			string text = propertyAttribute.Value.Trim();

			if (text.StartsWith('{'))
				return;

			INamedTypeSymbol? propertyOwner = target;
			string propertyName = text;
			int dot = text.LastIndexOf('.');

			if (dot > 0)
			{
				propertyName = text[(dot + 1)..];
				propertyOwner = ResolveTypeName(element, text[..dot], propertyAttribute, report: true);

				if (propertyOwner is null)
					return;
			}

			if (!Members.HasDependencyProperty(propertyOwner, propertyName))
			{
				Report(propertyAttribute, XamlCodes.BadSetter, $"{propertyOwner.Name} has no dependency property '{propertyName}' for this setter (the style targets {target.Name}).");
				return;
			}

			if (element.Attribute("Value") is not { } valueAttribute)
				return;

			ITypeSymbol? valueType = dot > 0
				? Members.FindAttachedSetter(propertyOwner, propertyName)?.Parameters[1].Type ?? Members.FindProperty(propertyOwner, propertyName)?.Type
				: Members.FindProperty(propertyOwner, propertyName)?.Type;

			if (valueType is not null)
				CheckValue(element, valueAttribute, valueType);
		}

		private void CheckKeys(IEnumerable<XElement> items)
		{
			Dictionary<string, int> seen = new(StringComparer.Ordinal);

			foreach (XElement item in items)
			{
				string? key = (item.Attribute(XamlNamespaces.Language + "Key") ?? item.Attribute(XamlNamespaces.Language + "Name"))?.Value.Trim();

				if (string.IsNullOrEmpty(key) || key.StartsWith('{'))
					continue;

				if (!seen.TryAdd(key, ((IXmlLineInfo)item).LineNumber))
					Report(item, XamlCodes.Duplicate, $"The key '{key}' is already used at line {seen[key]} of the same dictionary.");
			}
		}

		/// <summary>The type that a name such as <c>local:Thing</c> or <c>Button</c> stands for, from the namespaces that are declared at <paramref name="scope"/>.</summary>
		private INamedTypeSymbol? ResolveTypeName(XElement scope, string text, XObject at, bool report)
		{
			string name = text.Trim();
			int colon = name.IndexOf(':', StringComparison.Ordinal);
			string prefix = colon < 0 ? string.Empty : name[..colon];
			string local = colon < 0 ? name : name[(colon + 1)..];
			XNamespace? ns = colon < 0 ? scope.GetDefaultNamespace() : scope.GetNamespaceOfPrefix(prefix);

			if (ns is null)
				return null;

			XamlNamespace kind = _namespaces.Classify(ns);

			if (kind.Kind is not (XamlNamespaceKind.Presentation or XamlNamespaceKind.Code))
				return null;

			INamedTypeSymbol? type = owner._types.Find(kind, local);

			if (type is null && report)
				Report(at, XamlCodes.UnknownType, $"'{local}' is not a type of {Describe(kind)}.");

			return type;
		}

		private static string Describe(XamlNamespace kind)
			=> kind.Kind == XamlNamespaceKind.Presentation ? "the default XAML namespace of WinUI" : $"the namespace '{kind.Code}'";

		private void Report(XObject node, string code, string message)
		{
			IXmlLineInfo info = (IXmlLineInfo)node;
			bool known = info.HasLineInfo();

			_findings.Add(new XamlFinding(path, known ? info.LineNumber : 0, known ? info.LinePosition : 0, code, message));
		}
	}
}
