// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Databases;
using FilenQ.Sql.PostgreSql;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace Files.App.Workspace.Sql
{
	/// <summary>
	/// The schemas, tables, views and sequences of the database, as a list that opens and closes, with a filter. The pane draws one <see cref="ObjectExplorerSnapshot"/> after another
	/// and tells the explorer what the person did; what is listed, what is open and what is selected are decided by <see cref="ObjectExplorer"/>, which has tests.
	/// </summary>
	/// <remarks>
	/// The list is flat, with a depth for each line, and the control creates only the lines that can be seen. When the explorer's list changes, <see cref="ObjectListDiff"/> finds the
	/// lines that stay; they are updated in place, so that the keyboard focus and the place of the person in the list are not lost when a schema is opened or the selection moves.
	/// </remarks>
	public sealed partial class SqlObjectsPane : UserControl
	{
		/// <summary>The most lines that are put in or taken out one at a time. A bigger change (a schema with thousands of tables was opened) replaces the list at once, which the control does faster than it takes thousands of single changes.</summary>
		private const int SingleChangeLimit = 150;

		/// <summary>How long the filter waits after a key before it is applied: every filter is a question to the server.</summary>
		private static readonly TimeSpan FilterDelay = TimeSpan.FromMilliseconds(300);

		private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _filterTimer;

		private ObservableCollection<SqlObjectItem> _items = [];

		private ObjectExplorer? _explorer;
		private long _revision = -1;
		private bool _drawing;
		private bool _listHasFocus;

		public SqlObjectsPane()
		{
			InitializeComponent();

			ObjectList.ItemsSource = _items;

			_filterTimer = DispatcherQueue.CreateTimer();
			_filterTimer.Interval = FilterDelay;
			_filterTimer.IsRepeating = false;
			_filterTimer.Tick += FilterTimer_Tick;

			ShowStatus(SqlTabText.ObjectsNotConnected, string.Empty);
		}

		/// <summary>Raised when the person asks to see the rows of a table or a view.</summary>
		public event EventHandler<SqlOpenTableEventArgs>? OpenRequested;

		/// <summary>Raised when the person asks to export all rows of a table or a view to a file.</summary>
		public event EventHandler<SqlOpenTableEventArgs>? ExportRequested;

		/// <summary>
		/// Makes <paramref name="explorer"/> the one that the pane draws and tells what the person does, or none with <see langword="null"/>. What the pane showed of another explorer is
		/// forgotten, and so is what was typed into the filter: a new explorer has no filter.
		/// </summary>
		public void Use(ObjectExplorer? explorer)
		{
			_filterTimer.Stop();

			_explorer = explorer;
			_revision = -1;

			_drawing = true;

			try
			{
				_items.Clear();
				FilterBox.Text = string.Empty;
				SystemToggle.IsChecked = false;
			}
			finally
			{
				_drawing = false;
			}

			if (explorer is null)
			{
				ShowStatus(SqlTabText.ObjectsNotConnected, string.Empty);
				return;
			}

			Render(explorer.Snapshot);
		}

		/// <summary>Draws a snapshot. One that is not newer than the one that was drawn is dropped: changes are announced from several threads and can arrive out of order.</summary>
		public void Render(ObjectExplorerSnapshot snapshot)
		{
			if (_explorer is null || snapshot.Revision <= _revision)
				return;

			_revision = snapshot.Revision;

			_drawing = true;

			try
			{
				switch (snapshot.State)
				{
					case ObjectExplorerState.Loading:
						_items.Clear();
						ShowStatus(SqlTabText.ObjectsLoading, string.Empty, busy: true);
						break;

					case ObjectExplorerState.Failed:
						_items.Clear();
						ShowStatus(snapshot.Failure?.Title ?? SqlTabText.ObjectsFailedTitle, snapshot.Failure?.Message ?? string.Empty, tryAgain: true);
						break;

					case ObjectExplorerState.Ready:
						StatusPanel.Visibility = Visibility.Collapsed;
						BusyRing.IsActive = false;
						ShowRows(snapshot);
						break;

					default:
						_items.Clear();
						ShowStatus(SqlTabText.ObjectsNotConnected, string.Empty);
						break;
				}

				if (SystemToggle.IsChecked != snapshot.ShowSystemSchemas)
					SystemToggle.IsChecked = snapshot.ShowSystemSchemas;
			}
			finally
			{
				_drawing = false;
			}
		}

		private void ShowStatus(string title, string message, bool busy = false, bool tryAgain = false)
		{
			StatusTitle.Text = title;
			StatusMessage.Text = message;
			StatusMessage.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
			BusyRing.IsActive = busy;
			BusyRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
			TryAgainButton.Visibility = tryAgain ? Visibility.Visible : Visibility.Collapsed;
			StatusPanel.Visibility = Visibility.Visible;
		}

		/// <summary>Brings the lines to the rows of the snapshot, changing as little as possible, and selects the line of the selection.</summary>
		private void ShowRows(ObjectExplorerSnapshot snapshot)
		{
			var rows = snapshot.Rows;
			var edit = ObjectListDiff.Between(_items.Select(static item => item.Key).ToList(), rows);

			// The lines that stay take their new row: a schema that was opened turns its sign, a group has another count.
			for (var index = 0; index < edit.Prefix; index++)
				_items[index].Update(rows[index]);

			for (var offset = 1; offset <= edit.Suffix; offset++)
				_items[_items.Count - offset].Update(rows[rows.Count - offset]);

			if (!edit.IsEmpty)
			{
				if (edit.Removed + edit.Inserted <= SingleChangeLimit)
				{
					for (var removed = 0; removed < edit.Removed; removed++)
						_items.RemoveAt(edit.Prefix);

					for (var added = 0; added < edit.Inserted; added++)
						_items.Insert(edit.Prefix + added, new SqlObjectItem(rows[edit.Prefix + added]));
				}
				else
				{
					ReplaceAll(rows);
				}
			}

			SelectLine(snapshot.Selection);
		}

		/// <summary>Puts the lines of all the rows in a list of their own and gives it to the control at once, then finds the place again.</summary>
		private void ReplaceAll(IReadOnlyList<ObjectExplorerRow> rows)
		{
			var anchor = (ObjectList.SelectedItem as SqlObjectItem)?.Key;

			_items = new ObservableCollection<SqlObjectItem>(rows.Select(static row => new SqlObjectItem(row)));
			ObjectList.ItemsSource = _items;

			// The control forgets where it was when its list is replaced: the selected line is the place that matters, and the list is back on it.
			if (anchor is { } key && FindLine(key) is { } line)
				ObjectList.ScrollIntoView(line);

			if (_listHasFocus)
				_ = ObjectList.Focus(FocusState.Programmatic);
		}

		private SqlObjectItem? FindLine(ObjectNodeKey key)
		{
			foreach (var item in _items)
			{
				if (item.Key == key)
					return item;
			}

			return null;
		}

		/// <summary>Selects the line of a key in the control, or none when the line is not in the list (a filter hides it): the explorer keeps the selection and the details for it.</summary>
		private void SelectLine(ObjectNodeKey? key)
		{
			var line = key is { } selection ? FindLine(selection) : null;

			if (!ReferenceEquals(ObjectList.SelectedItem, line))
				ObjectList.SelectedItem = line;
		}

		// ---- What the person does ----

		private async void ObjectList_SelectionChanged(object sender, SelectionChangedEventArgs e)
		{
			// What the pane itself does to the list is not what the person did.
			if (_drawing || _explorer is not { } explorer)
				return;

			if (ObjectList.SelectedItem is not SqlObjectItem { Row.IsSelectable: true } line)
				return;

			await SafetyExtensions.IgnoreExceptions(() => explorer.SelectAsync(line.Key), App.Logger);
		}

		/// <summary>The line that an event came from: the element that was hit is a part of a line, and the data of the line is its data.</summary>
		[WinRT.DynamicWindowsRuntimeCast(typeof(FrameworkElement))]
		private static SqlObjectItem? LineOf(object? source)
			=> source is FrameworkElement { DataContext: SqlObjectItem line } ? line : null;

		private async void Chevron_Tapped(object sender, TappedRoutedEventArgs e)
		{
			e.Handled = true;

			if (LineOf(sender) is { } line)
				await ToggleAsync(line);
		}

		/// <summary>The two taps on a sign open and close what it belongs to once each: the pair is not a third, separate act.</summary>
		private void Chevron_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
			=> e.Handled = true;

		private async void ObjectList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
		{
			// Only a double tap on a line counts, not one on the empty part of the list.
			if (LineOf(e.OriginalSource) is not { } line)
				return;

			e.Handled = true;

			if (line.Row.IsExpandable)
				await ToggleAsync(line);
			else
				RequestRows(line);
		}

		private async void ObjectList_KeyDown(object sender, KeyRoutedEventArgs e)
		{
			if (ObjectList.SelectedItem is not SqlObjectItem line)
				return;

			switch (e.Key)
			{
				case VirtualKey.Enter:
					e.Handled = true;

					if (line.Row.IsExpandable)
						await ToggleAsync(line);
					else
						RequestRows(line);

					break;

				case VirtualKey.Right when line.Row is { IsExpandable: true, IsExpanded: false }:
					e.Handled = true;
					await ToggleAsync(line);
					break;

				case VirtualKey.Left when line.Row is { IsExpandable: true, IsExpanded: true }:
					e.Handled = true;
					await ToggleAsync(line);
					break;
			}
		}

		/// <summary>Opens a schema or a group that is closed, and closes one that is open.</summary>
		private async Task ToggleAsync(SqlObjectItem line)
		{
			if (_explorer is not { } explorer || !line.Row.IsExpandable)
				return;

			await SafetyExtensions.IgnoreExceptions(() => explorer.SetExpandedAsync(line.Key, !line.Row.IsExpanded), App.Logger);
		}

		/// <summary>Asks to see the rows of a table or a view; a sequence has none worth seeing, and a message is not an object.</summary>
		private void RequestRows(SqlObjectItem line)
		{
			if (line.Row.Relation is { CanBrowse: true } relation)
				OpenRequested?.Invoke(this, new SqlOpenTableEventArgs(relation.Schema, relation.Name));
		}

		/// <summary>A right click selects the line it is on, so that the menu is about it. Selecting is what tells the explorer.</summary>
		private void ObjectList_RightTapped(object sender, RightTappedRoutedEventArgs e)
		{
			if (LineOf(e.OriginalSource) is { Row.IsSelectable: true } line && !ReferenceEquals(ObjectList.SelectedItem, line))
				ObjectList.SelectedItem = line;
		}

		private void OpenRows_Click(object sender, RoutedEventArgs e)
		{
			if (ObjectList.SelectedItem is SqlObjectItem line)
				RequestRows(line);
		}

		/// <summary>Asks to export the rows of the selected table or view; like the rows themselves, a sequence has none worth exporting, and a schema or a message is not a table.</summary>
		private void ExportRows_Click(object sender, RoutedEventArgs e)
		{
			if (ObjectList.SelectedItem is SqlObjectItem line && line.Row.Relation is { CanBrowse: true } relation)
				ExportRequested?.Invoke(this, new SqlOpenTableEventArgs(relation.Schema, relation.Name));
		}

		/// <summary>
		/// Puts the name of the selected schema or relation on the clipboard, quoted so that a statement can use it. The name is kept out of the clipboard history and is not
		/// synchronized to the person's other devices, like everything else that this window copies.
		/// </summary>
		private void CopyName_Click(object sender, RoutedEventArgs e)
		{
			if (ObjectList.SelectedItem is not SqlObjectItem { Row: { } row })
				return;

			var text = row.Kind switch
			{
				ObjectNodeKind.Schema => SqlNames.ForStatement(row.Key.Schema),
				ObjectNodeKind.Relation => SqlNames.ForStatement(row.Key.Schema, row.Key.Name),
				_ => null,
			};

			if (text is null)
				return;

			try
			{
				var data = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
				data.SetText(text);
				Clipboard.SetContentWithOptions(data, new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false });
			}
			catch (Exception ex)
			{
				// The clipboard can be held by another program for a moment.
				App.Logger.LogWarning("A name of the list of objects could not be put on the clipboard: {Type}.", ex.GetType().Name);
			}
		}

		private void ObjectList_GotFocus(object sender, RoutedEventArgs e)
			=> _listHasFocus = true;

		private void ObjectList_LostFocus(object sender, RoutedEventArgs e)
			=> _listHasFocus = false;

		// ---- The filter, the schemas of the system, reading again ----

		private void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
		{
			if (_drawing || _explorer is null)
				return;

			// Every filter is a question to the server, so it waits for the person to stop typing.
			_filterTimer.Stop();
			_filterTimer.Start();
		}

		private async void FilterTimer_Tick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
		{
			sender.Stop();

			if (_explorer is not { } explorer)
				return;

			var text = FilterBox.Text;

			await SafetyExtensions.IgnoreExceptions(() => explorer.SetFilterAsync(text), App.Logger);
		}

		private async void SystemToggle_Click(object sender, RoutedEventArgs e)
		{
			if (_explorer is not { } explorer)
				return;

			// The click has already turned the button; what it asks for is what it shows now.
			var show = SystemToggle.IsChecked == true;

			await SafetyExtensions.IgnoreExceptions(() => explorer.SetShowSystemSchemasAsync(show), App.Logger);
		}

		private async void Refresh_Click(object sender, RoutedEventArgs e)
		{
			if (_explorer is not { } explorer)
				return;

			await SafetyExtensions.IgnoreExceptions(() => explorer.RefreshAsync(), App.Logger);
		}
	}

	/// <summary>Carries the table or the view whose rows the person asked to see.</summary>
	/// <param name="schema">The schema of the relation.</param>
	/// <param name="relation">The name of the relation.</param>
	public sealed class SqlOpenTableEventArgs(string schema, string relation) : EventArgs
	{
		public string Schema { get; } = schema;

		public string Relation { get; } = relation;
	}
}
