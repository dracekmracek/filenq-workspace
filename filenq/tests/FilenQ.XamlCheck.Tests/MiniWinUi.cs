// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.XamlCheck.Tests;

/// <summary>
/// A very small stand-in for the part of WinUI that the tests need, written as C# source so that the tests need no Windows assembly: the shape of the names, the namespaces and the kinds of member
/// (properties, events, attached properties with their Set and Get methods, dependency property fields, enumerations, structures) are those of the real projection.
/// </summary>
internal static class MiniWinUi
{
	public const string Source = """
		using System;
		using System.Collections.Generic;

		namespace Windows.UI
		{
			public struct Color { }

			// Not structures, or not public, or generic: the default namespace of WinUI does not hold them.
			public class NotAStructure { }
			internal struct HiddenStructure { }
		}

		namespace Windows.Foundation
		{
			public struct Point { }
			public struct Pair<T> { }
		}

		namespace Windows.UI.Text
		{
			public struct FontWeight { }
		}

		namespace Microsoft.UI
		{
			public sealed class Colors
			{
				public Windows.UI.Color Instance { get; }
				public static Windows.UI.Color Red { get; }
				public static Windows.UI.Color Transparent { get; }
				public static Windows.UI.Color White { get; }
			}
		}

		namespace Microsoft.UI.Text
		{
			public sealed class FontWeights
			{
				public Windows.UI.Text.FontWeight Instance { get; }
				public static Windows.UI.Text.FontWeight Bold { get; }
				public static Windows.UI.Text.FontWeight Normal { get; }
				public static Windows.UI.Text.FontWeight SemiBold { get; }
			}
		}

		namespace Microsoft.UI.Xaml
		{
			public class DependencyObject { }
			public sealed class DependencyProperty { }

			public enum Visibility { Visible, Collapsed }
			public enum HorizontalAlignment { Left, Center, Right, Stretch }
			public enum VerticalAlignment { Top, Center, Bottom, Stretch }
			public enum TextWrapping { NoWrap = 1, Wrap, WrapWholeWords }

			[Flags]
			public enum ModifierKeys { None = 0, Control = 1, Shift = 2, Alt = 4 }

			public struct Thickness { }
			public struct CornerRadius { }
			public struct GridLength { }

			public class RoutedEventArgs { }
			public delegate void RoutedEventHandler(object sender, RoutedEventArgs e);
			public delegate bool QueryHandler(object sender, RoutedEventArgs e);

			public class UIElement : DependencyObject
			{
				public Visibility Visibility { get; set; }
				public bool IsHitTestVisible { get; set; }
				public double Opacity { get; set; }
				public ModifierKeys Modifiers { get; set; }
				public event RoutedEventHandler Tapped;
				public event QueryHandler Query;
				public static DependencyProperty VisibilityProperty { get; }
			}

			public class FrameworkElement : UIElement
			{
				public double Width { get; set; }
				public double Height { get; set; }
				public double ActualWidth { get; }
				public Thickness Margin { get; set; }
				public HorizontalAlignment HorizontalAlignment { get; set; }
				public VerticalAlignment VerticalAlignment { get; set; }
				public string Name { get; set; }
				public object Tag { get; set; }
				public Style Style { get; set; }
				public ResourceDictionary Resources { get; set; }
				public event RoutedEventHandler Loaded;
				public static DependencyProperty MarginProperty { get; }
				public static DependencyProperty WidthProperty { get; }
			}

			public class Style : DependencyObject
			{
				public Type TargetType { get; set; }
				public Style BasedOn { get; set; }
				public SetterBaseCollection Setters { get; }
			}

			public class SetterBase : DependencyObject { }
			public class SetterBaseCollection : List<SetterBase> { }

			public sealed class Setter : SetterBase
			{
				public DependencyProperty Property { get; set; }
				public object Value { get; set; }
				public string Target { get; set; }
			}

			public class FrameworkTemplate : DependencyObject { }
			public class DataTemplate : FrameworkTemplate { }
			public class ControlTemplate : FrameworkTemplate { public Type TargetType { get; set; } }

			public class ResourceDictionary : DependencyObject
			{
				public Uri Source { get; set; }
				public IList<ResourceDictionary> MergedDictionaries { get; }
			}

			public class VisualState : DependencyObject
			{
				public string Name { get; set; }
				public SetterBaseCollection Setters { get; }
			}

			public static class VisualStateManager
			{
				public static IList<VisualState> GetVisualStateGroups(FrameworkElement element) => null;
			}
		}

		namespace Microsoft.UI.Xaml.Controls
		{
			public enum Orientation { Vertical, Horizontal }
			public enum ScrollBarVisibility { Disabled, Auto, Hidden, Visible }

			public class SelectionChangedEventArgs : RoutedEventArgs { }
			public delegate void SelectionChangedEventHandler(object sender, SelectionChangedEventArgs e);
			public class TextChangedEventArgs : RoutedEventArgs { }
			public delegate void TextChangedEventHandler(object sender, TextChangedEventArgs e);

			public class Control : FrameworkElement
			{
				public bool IsEnabled { get; set; }
				public bool IsTabStop { get; set; }
				public Thickness Padding { get; set; }
				public Media.Brush Foreground { get; set; }
				public Windows.UI.Text.FontWeight FontWeight { get; set; }
				public double FontSize { get; set; }
				public ControlTemplate Template { get; set; }
				public static DependencyProperty TemplateProperty { get; }
			}

			public class ContentControl : Control { public object Content { get; set; } }
			public class UserControl : Control { public UIElement Content { get; set; } }
			public class Page : UserControl { }

			public class Button : ContentControl { public event RoutedEventHandler Click; }
			public class CheckBox : ContentControl { public bool? IsChecked { get; set; } }
			public class AppBarButton : Button { public IconElement Icon { get; set; } }
			public class Frame : ContentControl { public Type SourcePageType { get; set; } }

			public class IconElement : FrameworkElement { }
			public class SymbolIcon : IconElement { }

			public class ItemsControl : Control
			{
				public object ItemsSource { get; set; }
				public DataTemplate ItemTemplate { get; set; }
			}

			public class ListView : ItemsControl { }
			public class ComboBox : ItemsControl { public event SelectionChangedEventHandler SelectionChanged; }

			public class ToggleSwitch : Control
			{
				public bool IsOn { get; set; }
				public event RoutedEventHandler Toggled;
			}

			public class TextBox : Control
			{
				public string Text { get; set; }
				public bool AcceptsReturn { get; set; }
				public event TextChangedEventHandler TextChanged;
			}

			public class ScrollViewer : ContentControl
			{
				public static void SetVerticalScrollBarVisibility(DependencyObject element, ScrollBarVisibility value) { }
				public static ScrollBarVisibility GetVerticalScrollBarVisibility(DependencyObject element) => default;
				public static DependencyProperty VerticalScrollBarVisibilityProperty { get; }
			}

			public class TextBlock : FrameworkElement
			{
				public string Text { get; set; }
				public TextWrapping TextWrapping { get; set; }
				public double FontSize { get; set; }
				public Windows.UI.Text.FontWeight FontWeight { get; set; }
				public Media.Brush Foreground { get; set; }
				public bool IsTextSelectionEnabled { get; set; }
				public static DependencyProperty TextProperty { get; }
			}

			public class UIElementCollection : List<UIElement> { }

			public class Panel : FrameworkElement
			{
				public Media.Brush Background { get; set; }
				public UIElementCollection Children { get; }
			}

			public class StackPanel : Panel
			{
				public Orientation Orientation { get; set; }
				public double Spacing { get; set; }
			}

			public class RowDefinition : DependencyObject { public GridLength Height { get; set; } }
			public class ColumnDefinition : DependencyObject { public GridLength Width { get; set; } }

			public class Grid : Panel
			{
				public IList<RowDefinition> RowDefinitions { get; }
				public IList<ColumnDefinition> ColumnDefinitions { get; }
				public double RowSpacing { get; set; }
				public static void SetRow(FrameworkElement element, int value) { }
				public static int GetRow(FrameworkElement element) => 0;
				public static void SetColumn(FrameworkElement element, int value) { }
				public static int GetColumn(FrameworkElement element) => 0;
				public static DependencyProperty RowProperty { get; }
				public static DependencyProperty ColumnProperty { get; }
			}

			public class Border : FrameworkElement
			{
				public UIElement Child { get; set; }
				public CornerRadius CornerRadius { get; set; }
				public Thickness BorderThickness { get; set; }
				public Media.Brush Background { get; set; }
			}
		}

		namespace Microsoft.UI.Xaml.Controls
		{
			public class Generic<T> : Control { }
			internal class HiddenControl : Control { }
		}

		namespace Microsoft.UI.Xaml.Probe
		{
			public class Shared { }
		}

		namespace Microsoft.UI.Xaml.Probe.A
		{
			public class Twin { }
			public class Shared { }
		}

		namespace Microsoft.UI.Xaml.Probe.B
		{
			public class Twin { }
		}

		namespace Microsoft.UI.Xaml.Controls.Primitives
		{
			public class ToggleButton : Microsoft.UI.Xaml.Controls.ContentControl { public bool? IsChecked { get; set; } }
		}

		namespace Microsoft.UI.Xaml.Media
		{
			public class Brush : DependencyObject { }

			public sealed class SolidColorBrush : Brush
			{
				public Windows.UI.Color Color { get; set; }
			}
		}

		namespace Microsoft.UI.Xaml.Documents
		{
			public class TextElement : DependencyObject
			{
				public Media.Brush Foreground { get; set; }
			}

			public class Inline : TextElement { }
			public sealed class Run : Inline { public string Text { get; set; } }
		}

		namespace Microsoft.UI.Xaml.Automation
		{
			public static class AutomationProperties
			{
				public static void SetName(DependencyObject element, string value) { }
				public static string GetName(DependencyObject element) => null;
				public static DependencyProperty NameProperty { get; }
			}
		}
		""";
}
