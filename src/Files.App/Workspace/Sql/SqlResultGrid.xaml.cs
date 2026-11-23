// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Databases;
using FilenQ.Sql.PostgreSql;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using System.Globalization;
using Windows.ApplicationModel.DataTransfer;

namespace Files.App.Workspace.Sql
{
	/// <summary>
	/// The rows of one result set in a grid, for the result of a statement and for a page of a table: the header, the rows, the value of a cell in full, and copying rows. The
	/// widths, the previews of the values and the text that is copied are worked out by <see cref="SqlColumnWidths"/>, <see cref="SqlCellText"/> and <see cref="SqlResultExport"/>,
	/// which have tests; this control only draws them.
	/// </summary>
	/// <remarks>
	/// The grid shows what it is given and holds no state of a connection. What it has to tell the person (rows were copied, the clipboard was busy) it raises as
	/// <see cref="NoticeRaised"/>, so that the window that holds it shows the notice where it shows the others.
	/// </remarks>
	public sealed partial class SqlResultGrid : UserControl
	{
		/// <summary>How many characters of a value a cell of the grid previews; the cell shows what fits of it, and the details show the value.</summary>
		private const int PreviewChars = SqlCellText.DefaultMaxChars;

		/// <summary>The width of one character in the grid, in pixels: columns are laid out from their estimated width in characters, without measuring cells.</summary>
		private const double CharacterWidth = 8;

		/// <summary>The room around the text of a cell, in pixels.</summary>
		private const double CellPadding = 24;

		/// <summary>How faint a NULL is drawn, so that it cannot be taken for the text "NULL".</summary>
		private const double NullOpacity = 0.55;

		private QueryResultSet? _shownSet;
		private double[] _columnWidths = [];
		private int _gridGeneration;

		public SqlResultGrid()
		{
			InitializeComponent();
		}

		/// <summary>The result set that the grid shows; <see langword="null"/> when it shows none.</summary>
		public QueryResultSet? ShownSet
			=> _shownSet;

		/// <summary>Raised when there is something to tell the person about what they did in the grid.</summary>
		public event EventHandler<SqlGridNoticeEventArgs>? NoticeRaised;

		/// <summary>Shows the rows of a result set, from the first. What was shown before, and the value that was opened, are gone.</summary>
		public void Show(QueryResultSet set)
		{
			CloseDetails();

			_shownSet = set;
			_gridGeneration++;
			_columnWidths = [.. SqlColumnWidths.Estimate(set).Select(chars => (chars * CharacterWidth) + CellPadding)];

			BuildHeader(set);

			var total = _columnWidths.Sum();
			ResultList.Width = total;
			HeaderRow.Width = total;

			// The rows are at most the limit of the library, so the copy is small; a list is what the control virtualizes best.
			ResultList.ItemsSource = null;
			ResultList.ItemsSource = new List<IReadOnlyList<QueryCell>>(set.Rows);
		}

		/// <summary>Shows nothing.</summary>
		public void Clear()
		{
			CloseDetails();

			_shownSet = null;
			_columnWidths = [];
			_gridGeneration++;

			ResultList.ItemsSource = null;
			HeaderRow.Children.Clear();
			HeaderRow.ColumnDefinitions.Clear();
			HeaderRow.Width = 0;
			ResultList.Width = 0;
		}

		/// <summary>Closes the area that shows one value in full.</summary>
		public void CloseDetails()
		{
			DetailsArea.Visibility = Visibility.Collapsed;
			DetailsBox.Text = string.Empty;
		}

		private void BuildHeader(QueryResultSet set)
		{
			HeaderRow.Children.Clear();
			HeaderRow.ColumnDefinitions.Clear();

			for (var column = 0; column < set.Columns.Count; column++)
			{
				HeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(_columnWidths[column]) });

				// The name comes from the server, so it is shown the way a value is: what cannot be seen is written out.
				var name = SqlCellText.Preview(new QueryCell(set.Columns[column].Name, IsTruncated: false)).Text;
				var header = new TextBlock
				{
					Text = name,
					FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
					Margin = new Thickness(8, 0, 8, 0),
					VerticalAlignment = VerticalAlignment.Center,
					MaxLines = 1,
					TextTrimming = TextTrimming.CharacterEllipsis,
				};
				ToolTipService.SetToolTip(header, string.Format(CultureInfo.CurrentCulture, SqlTabText.ValueOf, name, set.Columns[column].DataTypeName));
				Grid.SetColumn(header, column);
				HeaderRow.Children.Add(header);
			}
		}

		/// <summary>Fills the row of the grid for an item: the cells are made once for a result and set again for each row that the list shows, because the list recycles its rows.</summary>
		[WinRT.DynamicWindowsRuntimeCast(typeof(Grid))]
		[WinRT.DynamicWindowsRuntimeCast(typeof(TextBlock))]
		private void ResultList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
		{
			if (args.InRecycleQueue || args.ItemContainer.ContentTemplateRoot is not Grid row || args.Item is not IReadOnlyList<QueryCell> cells)
				return;

			var widths = _columnWidths;

			if (row.Tag is not int generation || generation != _gridGeneration)
			{
				row.Children.Clear();
				row.ColumnDefinitions.Clear();

				for (var column = 0; column < widths.Length; column++)
				{
					row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(widths[column]) });

					var cell = new TextBlock
					{
						Margin = new Thickness(8, 0, 8, 0),
						VerticalAlignment = VerticalAlignment.Center,
						MaxLines = 1,
						TextTrimming = TextTrimming.CharacterEllipsis,
						Tag = column,
					};
					cell.Tapped += Cell_Tapped;
					Grid.SetColumn(cell, column);
					row.Children.Add(cell);
				}

				row.Tag = _gridGeneration;
			}

			row.DataContext = cells;

			for (var column = 0; column < widths.Length && column < row.Children.Count; column++)
			{
				var cell = (TextBlock)row.Children[column];

				if (column < cells.Count)
				{
					var view = SqlCellText.Preview(cells[column], PreviewChars);
					cell.Text = view.Text;
					cell.Opacity = view.Kind == SqlCellKind.Null ? NullOpacity : 1;
				}
				else
				{
					cell.Text = string.Empty;
				}
			}
		}

		// ---- The value of a cell ----

		[WinRT.DynamicWindowsRuntimeCast(typeof(Grid))]
		[WinRT.DynamicWindowsRuntimeCast(typeof(TextBlock))]
		private void Cell_Tapped(object sender, TappedRoutedEventArgs e)
		{
			if (sender is not TextBlock { Tag: int column, Parent: Grid { DataContext: IReadOnlyList<QueryCell> cells } } || _shownSet is not { } set)
				return;

			if (column >= cells.Count || column >= set.Columns.Count)
				return;

			var name = SqlCellText.Preview(new QueryCell(set.Columns[column].Name, IsTruncated: false)).Text;
			var header = string.Format(CultureInfo.CurrentCulture, SqlTabText.ValueOf, name, set.Columns[column].DataTypeName);

			DetailsHeader.Text = cells[column].IsTruncated ? $"{header} - {SqlTabText.ValueCut}" : header;
			DetailsBox.Text = cells[column].Text ?? SqlCellText.NullText;
			DetailsArea.Visibility = Visibility.Visible;
		}

		private void CloseDetails_Click(object sender, RoutedEventArgs e)
			=> CloseDetails();

		// ---- Copying rows ----

		private void CopyRows_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
		{
			args.Handled = true;
			CopyRows(includeHeader: false);
		}

		private void CopyRows_Click(object sender, RoutedEventArgs e)
			=> CopyRows(includeHeader: false);

		private void CopyRowsWithHeader_Click(object sender, RoutedEventArgs e)
			=> CopyRows(includeHeader: true);

		/// <summary>
		/// Puts the selected rows on the clipboard as tab-separated text: the values themselves, not what the grid shows of them. What a database returned can be sensitive, so the
		/// text is kept out of the clipboard history and is not synchronized to the person's other devices.
		/// </summary>
		private void CopyRows(bool includeHeader)
		{
			if (_shownSet is not { } set)
				return;

			var indexes = new List<int>();

			foreach (var range in ResultList.SelectedRanges)
			{
				for (var index = range.FirstIndex; index <= range.LastIndex && index < set.Rows.Count; index++)
					indexes.Add(index);
			}

			if (indexes.Count == 0)
			{
				Notify(SqlTabText.NothingSelected, InfoBarSeverity.Informational);
				return;
			}

			try
			{
				var data = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
				data.SetText(SqlResultExport.ToTabSeparated(set, indexes, includeHeader));
				Clipboard.SetContentWithOptions(data, new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false });

				Notify(string.Format(CultureInfo.CurrentCulture, SqlTabText.Copied, indexes.Count), InfoBarSeverity.Success);
			}
			catch (Exception ex)
			{
				// The clipboard can be held by another program for a moment.
				App.Logger.LogWarning("Rows of a result could not be put on the clipboard: {Type}.", ex.GetType().Name);
				Notify(SqlTabText.CopyFailed, InfoBarSeverity.Warning);
			}
		}

		private void Notify(string message, InfoBarSeverity severity)
			=> NoticeRaised?.Invoke(this, new SqlGridNoticeEventArgs(message, severity));
	}

	/// <summary>Something to tell the person about what they did in a <see cref="SqlResultGrid"/>.</summary>
	/// <param name="message">What to say.</param>
	/// <param name="severity">How serious it is.</param>
	public sealed class SqlGridNoticeEventArgs(string message, InfoBarSeverity severity) : EventArgs
	{
		public string Message { get; } = message;

		public InfoBarSeverity Severity { get; } = severity;
	}
}
