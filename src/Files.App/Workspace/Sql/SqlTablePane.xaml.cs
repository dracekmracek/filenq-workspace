// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Databases;
using FilenQ.Sql.PostgreSql;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Globalization;

namespace Files.App.Workspace.Sql
{
	/// <summary>
	/// The rows of one table or view, a page at a time, with the controls to move from page to page. The pane draws one <see cref="TableViewerSnapshot"/> after another and tells
	/// the viewer what the person did; which page is read, and what happens when it cannot be, is decided by <see cref="TableViewer"/>, which has tests. The rows are drawn by the
	/// same <see cref="SqlResultGrid"/> that draws the result of a statement.
	/// </summary>
	public sealed partial class SqlTablePane : UserControl
	{
		/// <summary>How faint the rows are drawn while the next page is read, so that it is clear that they are about to change.</summary>
		private const double BusyOpacity = 0.55;

		/// <summary>The numbers of rows that a page can have; every one is within <see cref="PostgreSqlTablePageLimits.MaxPageSize"/>.</summary>
		private static readonly int[] PageSizes = [50, 100, PostgreSqlTablePageLimits.DefaultPageSize, 500, PostgreSqlTablePageLimits.MaxPageSize];

		private TableViewer? _viewer;
		private long _revision = -1;
		private bool _drawing;
		private bool _transactionOpen;
		private int _maxCellLength;
		private PostgreSqlTablePage? _shownPage;
		private TableViewerSnapshot? _snapshot;

		public SqlTablePane()
		{
			InitializeComponent();

			PageSizeBox.ItemsSource = PageSizes;
			TableGrid.NoticeRaised += (_, e) => NoticeRaised?.Invoke(this, e);
		}

		/// <summary>Raised when there is something to tell the person about what they did in the grid, such as that rows were copied.</summary>
		public event EventHandler<SqlGridNoticeEventArgs>? NoticeRaised;

		/// <summary>Raised when the person closes the table.</summary>
		public event EventHandler? CloseRequested;

		/// <summary>Raised when the person asks to export all rows of the table that is open to a file.</summary>
		public event EventHandler<SqlOpenTableEventArgs>? ExportRequested;

		/// <summary>
		/// Whether a transaction is open in the window. The rows of a table are read on a connection of their own, so they do not show what the transaction changed; the pane says so
		/// for as long as a table is open.
		/// </summary>
		public bool TransactionOpen
		{
			set
			{
				if (_transactionOpen == value)
					return;

				_transactionOpen = value;

				if (_snapshot is { } snapshot)
					ShowNotes(snapshot);
			}
		}

		/// <summary>
		/// Makes <paramref name="viewer"/> the one that the pane draws and tells what the person does, or none with <see langword="null"/>. What the pane showed of another viewer is
		/// forgotten.
		/// </summary>
		/// <param name="viewer">The viewer of the connection, or <see langword="null"/> when there is none.</param>
		/// <param name="maxCellLength">How many characters of a value the library keeps, for the note that says values were cut.</param>
		public void Use(TableViewer? viewer, int maxCellLength = 0)
		{
			_viewer = viewer;
			_maxCellLength = maxCellLength;
			_revision = -1;
			_snapshot = null;
			_shownPage = null;

			TableGrid.Clear();
			TableGrid.Opacity = 1;
			TitleText.Text = string.Empty;
			PositionText.Text = string.Empty;
			Notes.IsOpen = false;
			StatusPanel.Visibility = Visibility.Collapsed;
			SetEnabled(canGoBack: false, canGoForward: false, canRefresh: false);
			ShowBusy(false);
		}

		/// <summary>Draws a snapshot. One that is not newer than the one that was drawn is dropped: changes are announced from several threads and can arrive out of order.</summary>
		public void Render(TableViewerSnapshot snapshot)
		{
			if (_viewer is null || snapshot.Revision <= _revision)
				return;

			_revision = snapshot.Revision;
			_snapshot = snapshot;
			_drawing = true;

			try
			{
				var open = snapshot.State is not (TableViewerState.Closed or TableViewerState.Disposed);

				TitleText.Text = open ? SqlNames.Qualified(snapshot.Schema, snapshot.Relation) : string.Empty;

				ShowBusy(snapshot.IsBusy);
				SetEnabled(snapshot.CanGoBack, snapshot.CanGoForward, canRefresh: snapshot.State is not (TableViewerState.Closed or TableViewerState.NotConnected or TableViewerState.Disposed));

				var index = Array.IndexOf(PageSizes, snapshot.PageSize);

				if (PageSizeBox.SelectedIndex != index)
					PageSizeBox.SelectedIndex = index;

				switch (snapshot.State)
				{
					case TableViewerState.Ready when snapshot.Page is { } page:
						ShowPage(page);
						break;

					case TableViewerState.Loading:
						ShowNoRows(SqlTabText.TableLoading, string.Empty, busy: true);
						break;

					case TableViewerState.NotConnected:
						ShowNoRows(SqlTabText.TableNotConnected, string.Empty);
						break;

					case TableViewerState.Missing:
						ShowNoRows(SqlTabText.TableMissingTitle, SqlTabText.TableMissingMessage);
						break;

					case TableViewerState.Failed:
						ShowNoRows(snapshot.Failure?.Title ?? SqlTabText.ObjectsFailedTitle, snapshot.Failure?.Message ?? string.Empty, retry: true);
						break;

					default:
						ShowNoRows(string.Empty, string.Empty);
						break;
				}

				ShowNotes(snapshot);
			}
			finally
			{
				_drawing = false;
			}
		}

		private void ShowPage(PostgreSqlTablePage page)
		{
			// The page stays the same object while the next one is read; it is drawn again only when it is another.
			if (!ReferenceEquals(page, _shownPage))
			{
				_shownPage = page;
				TableGrid.Show(page.Result);
			}

			StatusPanel.Visibility = Visibility.Collapsed;
			StatusRing.IsActive = false;

			PositionText.Text = TablePageNotes.RowsOf(page) is { } range
				? string.Format(CultureInfo.CurrentCulture, page.HasMore ? SqlTabText.TablePositionMore : SqlTabText.TablePosition, range.First, range.Last) + " " + SqlElapsed.Format(page.Elapsed)
				: string.Empty;
		}

		/// <summary>Shows a message where the rows are, because there are none to show.</summary>
		private void ShowNoRows(string title, string message, bool busy = false, bool retry = false)
		{
			_shownPage = null;
			TableGrid.Clear();

			StatusTitle.Text = title;
			StatusTitle.Visibility = string.IsNullOrEmpty(title) ? Visibility.Collapsed : Visibility.Visible;
			StatusMessage.Text = message;
			StatusMessage.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
			StatusRing.IsActive = busy;
			StatusRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
			TryAgainButton.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
			StatusPanel.Visibility = string.IsNullOrEmpty(title) && string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;

			PositionText.Text = string.Empty;
		}

		/// <summary>Says what the person should know about the rows that are shown: that they are not all there, that they have no order, that a transaction is open.</summary>
		private void ShowNotes(TableViewerSnapshot snapshot)
		{
			List<string> lines = [];
			var severity = InfoBarSeverity.Informational;

			if (snapshot.State is TableViewerState.Ready && snapshot.Page is { } page)
			{
				var notes = TablePageNotes.For(page);

				if (notes.HasFlag(TablePageNote.ValuesCut))
				{
					lines.Add(string.Format(CultureInfo.CurrentCulture, SqlTabText.NoteValuesCut, _maxCellLength));
					severity = InfoBarSeverity.Warning;
				}

				if (notes.HasFlag(TablePageNote.CutShortByWidth))
				{
					lines.Add(string.Format(CultureInfo.CurrentCulture, SqlTabText.TableNoteShortened, page.Result.Rows.Count));
					severity = InfoBarSeverity.Warning;
				}

				if (notes.HasFlag(TablePageNote.NoOrder))
				{
					lines.Add(SqlTabText.TableNoteNoOrder);
					severity = InfoBarSeverity.Warning;
				}

				if (notes.HasFlag(TablePageNote.PastTheEnd))
				{
					lines.Add(SqlTabText.TableNotePastTheEnd);
					severity = InfoBarSeverity.Warning;
				}

				if (notes.HasFlag(TablePageNote.TableEmpty))
					lines.Add(SqlTabText.TableNoteEmpty);
			}

			if (_transactionOpen && snapshot.State is not (TableViewerState.Closed or TableViewerState.Disposed or TableViewerState.NotConnected))
				lines.Add(SqlTabText.TableNoteTransaction);

			Notes.Severity = severity;
			Notes.Message = string.Join(Environment.NewLine, lines);
			Notes.IsOpen = lines.Count > 0;
		}

		private void ShowBusy(bool busy)
		{
			BusyRing.IsActive = busy;
			BusyRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
			TableGrid.Opacity = busy ? BusyOpacity : 1;
		}

		private void SetEnabled(bool canGoBack, bool canGoForward, bool canRefresh)
		{
			FirstButton.IsEnabled = canGoBack;
			PreviousButton.IsEnabled = canGoBack;
			NextButton.IsEnabled = canGoForward;
			RefreshButton.IsEnabled = canRefresh;
			ExportButton.IsEnabled = canRefresh;
			PageSizeBox.IsEnabled = canRefresh;
		}

		private async Task RunAsync(Func<TableViewer, Task> command)
		{
			if (_viewer is not { } viewer)
				return;

			await SafetyExtensions.IgnoreExceptions(() => command(viewer), App.Logger);
		}

		private async void First_Click(object sender, RoutedEventArgs e)
			=> await RunAsync(static viewer => viewer.FirstAsync());

		private async void Previous_Click(object sender, RoutedEventArgs e)
			=> await RunAsync(static viewer => viewer.PreviousAsync());

		private async void Next_Click(object sender, RoutedEventArgs e)
			=> await RunAsync(static viewer => viewer.NextAsync());

		private async void Refresh_Click(object sender, RoutedEventArgs e)
			=> await RunAsync(static viewer => viewer.RefreshAsync());

		private async void TryAgain_Click(object sender, RoutedEventArgs e)
			=> await RunAsync(static viewer => viewer.RefreshAsync());

		private void Export_Click(object sender, RoutedEventArgs e)
		{
			if (_snapshot is { } snapshot && snapshot.State is not (TableViewerState.Closed or TableViewerState.NotConnected or TableViewerState.Disposed))
				ExportRequested?.Invoke(this, new SqlOpenTableEventArgs(snapshot.Schema, snapshot.Relation));
		}

		private async void PageSize_SelectionChanged(object sender, SelectionChangedEventArgs e)
		{
			var index = PageSizeBox.SelectedIndex;

			// A change made while a snapshot is drawn is the box following the viewer, not the person choosing.
			if (_drawing || index < 0 || index >= PageSizes.Length)
				return;

			var size = PageSizes[index];

			await RunAsync(viewer => viewer.SetPageSizeAsync(size));
		}

		private void Close_Click(object sender, RoutedEventArgs e)
			=> CloseRequested?.Invoke(this, EventArgs.Empty);
	}
}
