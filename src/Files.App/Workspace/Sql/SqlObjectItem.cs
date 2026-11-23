// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Databases;
using FilenQ.Sql.PostgreSql;
using Microsoft.UI.Xaml;
using System.Globalization;

namespace Files.App.Workspace.Sql
{
	/// <summary>
	/// One line of the list of objects: the texts it shows, worked out from the row of the explorer. A line keeps its identity (<see cref="Key"/>) while the thing it shows is in the
	/// list, and takes the new row with <see cref="Update"/>, so that the list updates what changed in place and keeps the keyboard focus and the place of the person in it.
	/// </summary>
	internal sealed partial class SqlObjectItem : ObservableObject
	{
		/// <summary>How far a line is moved to the right for each level it is under.</summary>
		private const double IndentPerLevel = 16;

		/// <summary>How faint the text of a message is drawn, next to the names.</summary>
		private const double MessageOpacity = 0.7;

		private ObjectExplorerRow _row;
		private string _chevron = string.Empty;
		private string _text = string.Empty;
		private string _count = string.Empty;
		private string? _tooltip;
		private string _automationName = string.Empty;

		public SqlObjectItem(ObjectExplorerRow row)
		{
			_row = row;

			Indent = new Thickness(row.Depth * IndentPerLevel, 0, 0, 0);
			ChevronVisibility = row.IsExpandable ? Visibility.Visible : Visibility.Collapsed;
			TextOpacity = row.Kind is ObjectNodeKind.Message ? MessageOpacity : 1;

			Fill(row);
		}

		/// <summary>What the line is; stays the same for as long as the thing it shows is in the list.</summary>
		public ObjectNodeKey Key
			=> _row.Key;

		/// <summary>The row that the line shows now.</summary>
		public ObjectExplorerRow Row
			=> _row;

		public Thickness Indent { get; }

		public Visibility ChevronVisibility { get; }

		public double TextOpacity { get; }

		/// <summary>The sign that tells whether the line is open: pointing right when it is closed, down when it is open.</summary>
		public string Chevron
		{
			get => _chevron;
			private set => SetProperty(ref _chevron, value);
		}

		public string Text
		{
			get => _text;
			private set => SetProperty(ref _text, value);
		}

		/// <summary>How many relations a group holds; empty for the other lines.</summary>
		public string Count
		{
			get => _count;
			private set => SetProperty(ref _count, value);
		}

		/// <summary>What the line tells more when the pointer rests on it; <see langword="null"/> when there is nothing to add.</summary>
		public string? Tooltip
		{
			get => _tooltip;
			private set => SetProperty(ref _tooltip, value);
		}

		/// <summary>What a screen reader says for the line.</summary>
		public string AutomationName
		{
			get => _automationName;
			private set => SetProperty(ref _automationName, value);
		}

		/// <summary>Takes the row that now stands for the line. The row must have the key of the line.</summary>
		public void Update(ObjectExplorerRow row)
		{
			_row = row;
			Fill(row);
		}

		private void Fill(ObjectExplorerRow row)
		{
			// A chevron pointing right and one pointing down, from the symbol font of the system.
			Chevron = row.IsExpanded ? "\uE70D" : "\uE76C";

			var text = TextOf(row);

			Text = text;
			Count = row.Kind is ObjectNodeKind.Group ? row.Count.ToString("N0", CultureInfo.CurrentCulture) : string.Empty;
			Tooltip = TooltipOf(row);

			var name = row.Kind is ObjectNodeKind.Group ? $"{text}, {Count}" : text;

			AutomationName = row.IsExpandable
				? string.Format(CultureInfo.CurrentCulture, row.IsExpanded ? SqlTabText.ObjectsExpandedName : SqlTabText.ObjectsCollapsedName, name)
				: name;
		}

		private static string TextOf(ObjectExplorerRow row)
			=> row.Kind switch
			{
				ObjectNodeKind.Schema => SqlNames.Visible(row.Schema?.Name ?? row.Key.Schema),
				ObjectNodeKind.Group => GroupName(row.Group),
				ObjectNodeKind.Relation => SqlNames.Visible(row.Relation?.Name ?? row.Key.Name),
				_ => MessageText(row),
			};

		private static string GroupName(ObjectGroup? group)
			=> group switch
			{
				ObjectGroup.Tables => SqlTabText.GroupTables,
				ObjectGroup.Views => SqlTabText.GroupViews,
				ObjectGroup.MaterializedViews => SqlTabText.GroupMaterializedViews,
				ObjectGroup.ForeignTables => SqlTabText.GroupForeignTables,
				ObjectGroup.Sequences => SqlTabText.GroupSequences,
				_ => string.Empty,
			};

		private static string MessageText(ObjectExplorerRow row)
			=> row.Message switch
			{
				ObjectMessage.Loading => SqlTabText.ObjectsRowLoading,
				ObjectMessage.Failed => row.Failure?.Title ?? SqlTabText.ObjectsRowFailed,
				ObjectMessage.NoRelations => SqlTabText.ObjectsRowNoRelations,
				ObjectMessage.NoMatch => SqlTabText.ObjectsRowNoMatch,
				ObjectMessage.RelationsCut => string.Format(CultureInfo.CurrentCulture, SqlTabText.ObjectsRowRelationsCut, PostgreSqlCatalogLimits.MaxRelations),
				ObjectMessage.SchemasCut => string.Format(CultureInfo.CurrentCulture, SqlTabText.ObjectsRowSchemasCut, PostgreSqlCatalogLimits.MaxSchemas),
				ObjectMessage.NoSchemas => SqlTabText.ObjectsRowNoSchemas,
				_ => string.Empty,
			};

		/// <summary>The owner and the comment of a schema or a relation, and what a failure says in full.</summary>
		private static string? TooltipOf(ObjectExplorerRow row)
		{
			string?[] lines = row.Kind switch
			{
				ObjectNodeKind.Schema when row.Schema is { } schema =>
				[
					schema.IsSystem ? SqlTabText.KindSystemSchema : SqlTabText.KindSchema,
					string.Format(CultureInfo.CurrentCulture, SqlTabText.FactOwner, SqlNames.Visible(schema.Owner)),
					schema.Comment is { Length: > 0 } comment ? SqlNames.VisibleLines(comment, PostgreSqlCatalogLimits.MaxTextLength) : null,
				],
				ObjectNodeKind.Relation when row.Relation is { } relation =>
				[
					SqlObjectKinds.Name(relation),
					string.Format(CultureInfo.CurrentCulture, SqlTabText.FactOwner, SqlNames.Visible(relation.Owner)),
					relation.Comment is { Length: > 0 } comment ? SqlNames.VisibleLines(comment, PostgreSqlCatalogLimits.MaxTextLength) : null,
				],
				ObjectNodeKind.Message when row.Failure is { } failure => [failure.Message],
				_ => [],
			};

			var text = string.Join(Environment.NewLine, lines.Where(static line => !string.IsNullOrEmpty(line)));

			return text.Length > 0 ? text : null;
		}

		/// <summary>
		/// A line that is not a control is announced from its text; without this a screen reader would read the name of the type.
		/// </summary>
		public override string ToString()
			=> AutomationName;
	}

	/// <summary>The words for what a relation is.</summary>
	internal static class SqlObjectKinds
	{
		public static string Name(PostgreSqlRelationInfo relation)
			=> relation.IsPartition
				? SqlTabText.KindPartition
				: relation.Kind switch
				{
					PostgreSqlRelationKind.Table => SqlTabText.KindTable,
					PostgreSqlRelationKind.PartitionedTable => SqlTabText.KindPartitionedTable,
					PostgreSqlRelationKind.ForeignTable => SqlTabText.KindForeignTable,
					PostgreSqlRelationKind.View => SqlTabText.KindView,
					PostgreSqlRelationKind.MaterializedView => SqlTabText.KindMaterializedView,
					PostgreSqlRelationKind.Sequence => SqlTabText.KindSequence,
					_ => string.Empty,
				};
	}
}
