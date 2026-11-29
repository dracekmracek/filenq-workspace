// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace FilenQ.XamlCheck.Tests;

/// <summary>What the tests share: a compilation of the stand-in for WinUI with the code behind of the pages, and the way to wrap a piece of XAML in a page.</summary>
internal static class XamlTestSupport
{
	/// <summary>The code behind of the pages of the tests: the handlers that a page can name, a control of the application with a property, an event and an attached property.</summary>
	public const string CodeBehind = """
		using System;
		using Microsoft.UI.Xaml;
		using Microsoft.UI.Xaml.Controls;

		namespace App
		{
			public partial class MyPage : Page
			{
				private void Go_Click(object sender, RoutedEventArgs e) { }
				private void Chosen(object sender, SelectionChangedEventArgs e) { }
				private void Anything(object sender, object e) { }
				private void Narrow(Button sender, RoutedEventArgs e) { }
				private void Wrong(int a) { }
				private int Returns(object sender, RoutedEventArgs e) => 0;
				private bool Answers(object sender, RoutedEventArgs e) => true;
				private static void Static_Click(object sender, RoutedEventArgs e) { }
				private void Overloaded(int a) { }
				private void Overloaded(object sender, RoutedEventArgs e) { }
				private void TooMany(object sender, RoutedEventArgs e, int more) { }
				private void TooFew(object sender) { }
				private string Reply(object question) => string.Empty;
				private int Number(object question) => 0;
				private void Silent(object question) { }
			}

			public partial class DerivedPage : MyPage { }

			public interface IHost { }

			public static class HostOwner
			{
				public static void SetHosted(IHost element, int value) { }
			}

			public enum Twelve { A1, A2, A3, A4, A5, A6, A7, A8, A9, A10, A11, A12 }
			public enum Fourteen { B1, B2, B3, B4, B5, B6, B7, B8, B9, B10, B11, B12, B13, B14 }

			[System.ComponentModel.Description("An attribute that is not Flags: the names of this enumeration are not a set.")]
			public enum Marked { One, Two }

			public class MyControl : Control, IHost
			{
				public string Label { get; set; }
				public int Count { get; private set; }
				public event EventHandler Done;
				public event RoutedEventHandler Changed;
				public event Func<object, object> Asked;
				public static void SetAccent(DependencyObject element, bool value) { }
				public static DependencyProperty AccentProperty { get; }

				public static string Shared { get; set; }
				public string this[int index] => string.Empty;
				public static event EventHandler Broadcast;
				protected event EventHandler Quiet;
				protected internal string Both { get; set; }
				public void SetNotAttached(DependencyObject element, int value) { }
				public static void SetTriple(DependencyObject element, int first, int second) { }
				public static void SetSingle(DependencyObject element) { }
				private static void SetSecret(DependencyObject element, int value) { }
				public static void SetOnlySet(DependencyObject element, int value) { }

				public float Ratio { get; set; }
				public short Short { get; set; }
				public long Long { get; set; }
				public ushort UShort { get; set; }
				public uint UInt { get; set; }
				public ulong ULong { get; set; }
				public byte Byte { get; set; }
				public sbyte SByte { get; set; }
				public char Letter { get; set; }
				public Twelve Dozen { get; set; }
				public Fourteen Many { get; set; }
				public DayOfWeek Day { get; set; }
				public Marked Mark { get; set; }
			}

			public class DpHolder : Control
			{
				public int Instance { get; set; }
				public DependencyProperty InstanceProperty { get; }
				public int Hidden { get; set; }
				private static DependencyProperty HiddenProperty { get; }
				public int Field { get; set; }
				public static readonly DependencyProperty FieldProperty;
				public int Odd { get; set; }
				public static void OddProperty() { }
				[CommunityToolkit.WinUI.GeneratedDependencyProperty]
				private int Secret { get; set; }
				[Obsolete]
				public int Old { get; set; }
				[CommunityToolkit.WinUI.GeneratedDependencyProperty]
				public static int StaticGenerated { get; set; }
			}

			internal class InternalControl : Control
			{
				internal string Hidden { get; set; }
				protected string Guarded { get; set; }
			}

			public class GeneratedControl : Control
			{
				[CommunityToolkit.WinUI.GeneratedDependencyProperty]
				public int Size { get; set; }

				public int Plain { get; set; }
			}
		}

		namespace CommunityToolkit.WinUI
		{
			[AttributeUsage(AttributeTargets.Property)]
			public sealed class GeneratedDependencyPropertyAttribute : Attribute { }
		}

		public class GlobalThing : Microsoft.UI.Xaml.Controls.Control { }
		""";

	/// <summary>The assemblies of the runtime that runs the tests: what the C# of the stand-in for WinUI and of the code behind is compiled against.</summary>
	public static IReadOnlyList<string> ReferencePaths { get; } = [.. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)];

	private static readonly Lazy<IReadOnlyList<MetadataReference>> _references = new(() => [.. ReferencePaths.Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))]);

	private static readonly ConcurrentDictionary<string, CSharpCompilation> _compilations = new(StringComparer.Ordinal);

	/// <summary>The compilation of the stand-in for WinUI and of <paramref name="code"/>.</summary>
	public static CSharpCompilation CompilationOf(string? code = CodeBehind)
		=> _compilations.GetOrAdd(code ?? string.Empty, key => CSharpCompilation.Create(
			"XamlCheckTests",
			key.Length == 0 ? [CSharpSyntaxTree.ParseText(MiniWinUi.Source)] : [CSharpSyntaxTree.ParseText(MiniWinUi.Source), CSharpSyntaxTree.ParseText(key)],
			_references.Value,
			new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)));

	/// <summary>The findings in <paramref name="xaml"/>, as the checker reports them for the file <c>test.xaml</c>.</summary>
	public static IReadOnlyList<XamlFinding> Check(string xaml, string? code = CodeBehind)
		=> new XamlChecker(CompilationOf(code)).Check("test.xaml", xaml);

	/// <summary>The codes of the findings, in the order of their positions.</summary>
	public static string[] Codes(string xaml, string? code = CodeBehind)
		=> [.. Check(xaml, code).Select(finding => finding.Code)];

	/// <summary>The codes of the findings in a page that holds <paramref name="body"/> as its content.</summary>
	public static string[] CodesIn(string body, string? code = CodeBehind)
		=> Codes(Page(body), code);

	/// <summary>The codes of the findings in a page that holds <paramref name="body"/>, as one text: the codes joined by commas, empty when there is none.</summary>
	public static string VerdictIn(string body, string? code = CodeBehind)
		=> string.Join(",", CodesIn(body, code));

	/// <summary>The codes of the findings in <paramref name="xaml"/>, as one text.</summary>
	public static string Verdict(string xaml, string? code = CodeBehind)
		=> string.Join(",", Codes(xaml, code));

	/// <summary>A page of the class <c>App.MyPage</c> (or <paramref name="className"/>) with this content; it declares the namespaces that the tests use. Its first line of content is line 8.</summary>
	public static string Page(string body, string root = "Page", string attributes = "", string className = "App.MyPage")
		=> $"""
			<{root} x:Class="{className}"
			    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
			    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
			    xmlns:local="using:App"
			    xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
			    xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
			    mc:Ignorable="d"{attributes}>
			{body}
			</{root}>
			""";

	/// <summary>The message of the one finding in a page that holds <paramref name="body"/>.</summary>
	public static XamlFinding OneIn(string body, string? code = CodeBehind)
		=> Check(Page(body), code).Single();
}
