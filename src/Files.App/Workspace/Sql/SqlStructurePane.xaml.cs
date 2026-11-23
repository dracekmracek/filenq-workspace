// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Databases;
using FilenQ.Sql.PostgreSql;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Globalization;

namespace Files.App.Workspace.Sql
{
	/// <summary>
	/// How the object that is selected in the list is made: its columns, indexes and constraints, the query of a view, and the facts the catalog gives (owner, size, the number of rows the
	/// server estimates). The pane draws what <see cref="ObjectExplorer"/> says about the selection; it reads nothing itself.
	/// </summary>
	public sealed partial class SqlStructurePane : UserControl
	{
		private long _revision = -1;
		private ObjectExplorerDetails? _details;
		private PostgreSqlSchemaInfo? _schema;

		public SqlStructurePane()
		{
			InitializeComponent();

			ShowStatus(SqlTabText.StructureHint, string.Empty);
		}

		/// <summary>Shows nothing, and forgets what was shown: the connection it belonged to is gone.</summary>
		public void Clear()
		{
			_revision = -1;
			_details = null;
			_schema = null;

			ShowStatus(SqlTabText.StructureHint, string.Empty);
		}

		/// <summary>Draws a snapshot. One that is not newer than the one that was drawn is dropped: changes are announced from several threads and can arrive out of order.</summary>
		public void Render(ObjectExplorerSnapshot snapshot)
		{
			if (snapshot.Revision <= _revision)
				return;

			_revision = snapshot.Revision;

			var details = snapshot.Details;
			var schema = snapshot.Selection is { Kind: ObjectNodeKind.Schema } ? snapshot.Rows.FirstOrDefault(static row => row.IsSelected)?.Schema : null;

			// A snapshot changes for many reasons that are not about the selection: a schema was opened, a filter was typed. The lists are drawn again only when the selection changed.
			if (details.Equals(_details) && Equals(schema, _schema))
				return;

			_details = details;
			_schema = schema;

			switch (details.State)
			{
				case ObjectDetailsState.Loading:
					ShowStatus(SqlTabText.StructureLoading, string.Empty, busy: true);
					break;

				case ObjectDetailsState.Loaded when details.Relation is { } loaded:
					ShowRelation(loaded);
					break;

				case ObjectDetailsState.Missing:
					ShowStatus(SqlTabText.StructureMissing, string.Empty);
					break;

				case ObjectDetailsState.Failed:
					ShowStatus(details.Failure?.Title ?? SqlTabText.StructureFailedTitle, details.Failure?.Message ?? string.Empty);
					break;

				default:
					if (schema is not null)
						ShowSchema(schema);
					else
						ShowStatus(snapshot.Selection is { Kind: ObjectNodeKind.Group } ? SqlTabText.StructureSchemaHint : SqlTabText.StructureHint, string.Empty);

					break;
			}
		}

		private void ShowStatus(string title, string message, bool busy = false)
		{
			StatusTitle.Text = title;
			StatusMessage.Text = message;
			StatusMessage.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
			BusyRing.IsActive = busy;
			BusyRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
			StatusPanel.Visibility = Visibility.Visible;
			ContentScroller.Visibility = Visibility.Collapsed;

			ColumnsList.ItemsSource = null;
			IndexesList.ItemsSource = null;
			ConstraintsList.ItemsSource = null;
		}

		/// <summary>Shows what the catalog says about a schema: that is all there is, the relations are in the list.</summary>
		private void ShowSchema(PostgreSqlSchemaInfo schema)
		{
			TitleText.Text = SqlNames.Visible(schema.Name);
			KindText.Text = schema.IsSystem ? SqlTabText.KindSystemSchema : SqlTabText.KindSchema;
			OwnerText.Text = string.Format(CultureInfo.CurrentCulture, SqlTabText.FactOwner, SqlNames.Visible(schema.Owner));
			SetText(RowsText, null);
			SetText(SizeText, null);
			SetText(CommentText, schema.Comment is { Length: > 0 } comment ? SqlNames.VisibleLines(comment, PostgreSqlCatalogLimits.MaxTextLength) : null);

			CutNote.IsOpen = false;
			ColumnsSection.Visibility = Visibility.Collapsed;
			IndexesSection.Visibility = Visibility.Collapsed;
			ConstraintsSection.Visibility = Visibility.Collapsed;
			DefinitionSection.Visibility = Visibility.Collapsed;

			ColumnsList.ItemsSource = null;
			IndexesList.ItemsSource = null;
			ConstraintsList.ItemsSource = null;

			StatusPanel.Visibility = Visibility.Collapsed;
			BusyRing.IsActive = false;
			ContentScroller.Visibility = Visibility.Visible;
		}

		/// <summary>Shows a table, a view or a sequence.</summary>
		private void ShowRelation(PostgreSqlRelationDetails details)
		{
			var relation = details.Relation;

			TitleText.Text = SqlNames.Qualified(relation.Schema, relation.Name);
			KindText.Text = SqlObjectKinds.Name(relation);
			OwnerText.Text = string.Format(CultureInfo.CurrentCulture, SqlTabText.FactOwner, SqlNames.Visible(relation.Owner));
			SetText(RowsText, relation.EstimatedRows is { } rows and >= 0 ? string.Format(CultureInfo.CurrentCulture, SqlTabText.FactRowsEstimated, rows) : null);
			SetText(SizeText, details.TotalSizeBytes is { } size ? string.Format(CultureInfo.CurrentCulture, SqlTabText.FactSize, size.ToSizeString()) : null);
			SetText(CommentText, relation.Comment is { Length: > 0 } comment ? SqlNames.VisibleLines(comment, PostgreSqlCatalogLimits.MaxTextLength) : null);

			CutNote.IsOpen = details.IsTruncated;

			var columns = details.Columns.Select(static column => ColumnLine(column)).ToList();
			var indexes = details.Indexes.Select(static index => IndexLine(index)).ToList();
			var constraints = details.Constraints.Select(static constraint => ConstraintLine(constraint)).ToList();

			// A sequence has no columns worth listing, and only a table has indexes and constraints; a section that has nothing to say about the object is left out.
			var hasColumns = relation.Kind is not PostgreSqlRelationKind.Sequence;
			var hasKeys = relation.Kind is PostgreSqlRelationKind.Table or PostgreSqlRelationKind.PartitionedTable or PostgreSqlRelationKind.ForeignTable or PostgreSqlRelationKind.MaterializedView;

			ColumnsSection.Visibility = hasColumns ? Visibility.Visible : Visibility.Collapsed;
			IndexesSection.Visibility = hasKeys ? Visibility.Visible : Visibility.Collapsed;
			ConstraintsSection.Visibility = hasKeys ? Visibility.Visible : Visibility.Collapsed;

			NoColumnsText.Visibility = columns.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
			NoIndexesText.Visibility = indexes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
			NoConstraintsText.Visibility = constraints.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

			ColumnsList.ItemsSource = columns;
			IndexesList.ItemsSource = indexes;
			ConstraintsList.ItemsSource = constraints;

			if (details.ViewDefinition is { Length: > 0 } definition)
			{
				DefinitionBox.Text = SqlNames.VisibleLines(definition, PostgreSqlCatalogLimits.MaxDefinitionLength);
				DefinitionSection.Visibility = Visibility.Visible;
			}
			else
			{
				DefinitionBox.Text = string.Empty;
				DefinitionSection.Visibility = Visibility.Collapsed;
			}

			StatusPanel.Visibility = Visibility.Collapsed;
			BusyRing.IsActive = false;
			ContentScroller.Visibility = Visibility.Visible;
			ContentScroller.ChangeView(null, 0, null, disableAnimation: true);
		}

		private static void SetText(TextBlock block, string? text)
		{
			block.Text = text ?? string.Empty;
			block.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
		}

		private static SqlDetailLine ColumnLine(PostgreSqlColumnInfo column)
		{
			var flags = new List<string>();

			if (column.IsPrimaryKey)
				flags.Add(SqlTabText.FlagPrimaryKey);

			if (column.IsNotNull)
				flags.Add(SqlTabText.FlagNotNull);

			switch (column.Identity)
			{
				case PostgreSqlIdentityKind.Always:
					flags.Add(SqlTabText.FlagIdentityAlways);
					break;

				case PostgreSqlIdentityKind.ByDefault:
					flags.Add(SqlTabText.FlagIdentityByDefault);
					break;
			}

			if (column.Default is { Length: > 0 } expression)
			{
				var text = SqlNames.Visible(expression, PostgreSqlCatalogLimits.MaxTextLength);
				flags.Add(string.Format(CultureInfo.CurrentCulture, column.IsGenerated ? SqlTabText.FlagGenerated : SqlTabText.FlagDefault, text));
			}

			var info = string.Join(", ", flags);
			var comment = column.Comment is { Length: > 0 } note ? SqlNames.VisibleLines(note, PostgreSqlCatalogLimits.MaxTextLength) : null;

			return new SqlDetailLine(
				SqlNames.Visible(column.Name),
				SqlNames.Visible(column.DataType),
				info,
				JoinLines(comment, info));
		}

		private static SqlDetailLine IndexLine(PostgreSqlIndexInfo index)
		{
			var flags = new List<string>();

			if (index.IsPrimary)
				flags.Add(SqlTabText.FlagPrimary);
			else if (index.IsUnique)
				flags.Add(SqlTabText.FlagUnique);

			if (!index.IsValid)
				flags.Add(SqlTabText.FlagInvalid);

			return new SqlDetailLine(
				SqlNames.Visible(index.Name),
				string.Join(", ", flags),
				SqlNames.Visible(index.Definition, PostgreSqlCatalogLimits.MaxTextLength),
				SqlNames.VisibleLines(index.Definition, PostgreSqlCatalogLimits.MaxTextLength));
		}

		private static SqlDetailLine ConstraintLine(PostgreSqlConstraintInfo constraint)
		{
			var kind = constraint.Kind switch
			{
				PostgreSqlConstraintKind.PrimaryKey => SqlTabText.ConstraintPrimaryKey,
				PostgreSqlConstraintKind.ForeignKey => SqlTabText.ConstraintForeignKey,
				PostgreSqlConstraintKind.Unique => SqlTabText.ConstraintUnique,
				PostgreSqlConstraintKind.Check => SqlTabText.ConstraintCheck,
				PostgreSqlConstraintKind.Exclusion => SqlTabText.ConstraintExclusion,
				PostgreSqlConstraintKind.NotNull => SqlTabText.ConstraintNotNull,
				_ => SqlTabText.ConstraintOther,
			};

			return new SqlDetailLine(
				SqlNames.Visible(constraint.Name),
				kind,
				SqlNames.Visible(constraint.Definition, PostgreSqlCatalogLimits.MaxTextLength),
				SqlNames.VisibleLines(constraint.Definition, PostgreSqlCatalogLimits.MaxTextLength));
		}

		/// <summary>The lines that are not empty, one under the other; <see langword="null"/> when none is, so that no empty tooltip is shown.</summary>
		private static string? JoinLines(params string?[] lines)
		{
			var text = string.Join(Environment.NewLine, lines.Where(static line => !string.IsNullOrEmpty(line)));

			return text.Length > 0 ? text : null;
		}
	}
}
