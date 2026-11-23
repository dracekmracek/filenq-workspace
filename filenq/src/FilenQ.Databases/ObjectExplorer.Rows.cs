// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.ObjectModel;
using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases;

public sealed partial class ObjectExplorer
{
	/// <summary>The groups in the order in which they are listed.</summary>
	private static readonly ObjectGroup[] s_groups = Enum.GetValues<ObjectGroup>();

	/// <summary>The group in which a relation is listed.</summary>
	internal static ObjectGroup GroupOf(PostgreSqlRelationKind kind)
		=> kind switch
		{
			PostgreSqlRelationKind.Table or PostgreSqlRelationKind.PartitionedTable => ObjectGroup.Tables,
			PostgreSqlRelationKind.View => ObjectGroup.Views,
			PostgreSqlRelationKind.MaterializedView => ObjectGroup.MaterializedViews,
			PostgreSqlRelationKind.ForeignTable => ObjectGroup.ForeignTables,
			PostgreSqlRelationKind.Sequence => ObjectGroup.Sequences,
			_ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "The explorer does not know where to list this kind of relation."),
		};

	/// <summary>The snapshot of the state as it is now, a revision after the last. Called with the lock held.</summary>
	private ObjectExplorerSnapshot Build()
	{
		bool disposed = Volatile.Read(ref _disposed) is 1;

		ObjectExplorerState state = disposed
			? ObjectExplorerState.Disposed
			: _catalog is null
				? ObjectExplorerState.NotConnected
				: _schemas.HasData
					? ObjectExplorerState.Ready
					: _schemas.Failure is not null ? ObjectExplorerState.Failed : ObjectExplorerState.Loading;

		// Nothing is pending without a connection: detaching and disposing stop every request.
		bool busy = _schemas.Pending is not null || _details.Pending is not null || _relations.Values.Any(static slot => slot.Pending is not null);

		return new ObjectExplorerSnapshot(
			++_revision,
			state,
			_schemas.Failure,
			_filter,
			_showSystemSchemas,
			busy,
			state is ObjectExplorerState.Ready ? BuildRows() : [],
			_selection,
			BuildDetails());
	}

	private ObjectExplorerDetails BuildDetails()
	{
		if (_catalog is null || _selection is not { Kind: ObjectNodeKind.Relation })
			return ObjectExplorerDetails.None;

		if (_details.HasData)
			return _details.Data is { } relation ? new ObjectExplorerDetails(ObjectDetailsState.Loaded, relation) : new ObjectExplorerDetails(ObjectDetailsState.Missing);

		return _details.Failure is { } failure ? new ObjectExplorerDetails(ObjectDetailsState.Failed, Failure: failure) : new ObjectExplorerDetails(ObjectDetailsState.Loading);
	}

	/// <summary>The list: every schema that is shown, and under the ones that are open their groups and relations, or what is to be said instead. Called with the lock held.</summary>
	private ReadOnlyCollection<ObjectExplorerRow> BuildRows()
	{
		List<ObjectExplorerRow> rows = [];
		PostgreSqlCatalogPage<PostgreSqlSchemaInfo> schemas = _schemas.Data!;
		int shown = 0;

		foreach (PostgreSqlSchemaInfo schema in schemas.Items)
		{
			if (schema.IsSystem && !_showSystemSchemas)
				continue;

			shown++;

			bool expanded = _expanded.Contains(schema.Name);
			ObjectNodeKey key = ObjectNodeKey.ForSchema(schema.Name);

			rows.Add(new ObjectExplorerRow(key, 0, IsExpandable: true, expanded, IsSelected(key), Schema: schema));

			if (expanded)
				AddRelations(rows, schema.Name);
		}

		if (shown is 0)
			rows.Add(MessageRow(string.Empty, ObjectMessage.NoSchemas, 0));

		if (schemas.IsTruncated)
			rows.Add(MessageRow(string.Empty, ObjectMessage.SchemasCut, 0));

		return rows.AsReadOnly();
	}

	private void AddRelations(List<ObjectExplorerRow> rows, string schema)
	{
		if (!_relations.TryGetValue(schema, out Slot<PostgreSqlCatalogPage<PostgreSqlRelationInfo>>? slot) || (!slot.HasData && slot.Failure is null))
		{
			rows.Add(MessageRow(schema, ObjectMessage.Loading, 1));

			return;
		}

		if (slot.Failure is { } failure)
		{
			rows.Add(MessageRow(schema, ObjectMessage.Failed, 1, failure));

			return;
		}

		PostgreSqlCatalogPage<PostgreSqlRelationInfo> page = slot.Data!;

		if (page.Items.Count is 0)
			rows.Add(MessageRow(schema, _filter.Length is 0 ? ObjectMessage.NoRelations : ObjectMessage.NoMatch, 1));

		List<PostgreSqlRelationInfo>?[] groups = new List<PostgreSqlRelationInfo>?[s_groups.Length];

		foreach (PostgreSqlRelationInfo relation in page.Items)
			(groups[(int)GroupOf(relation.Kind)] ??= []).Add(relation);

		foreach (ObjectGroup group in s_groups)
		{
			if (groups[(int)group] is not { } members)
				continue;

			bool expanded = IsGroupExpanded(schema, group);
			ObjectNodeKey key = ObjectNodeKey.ForGroup(schema, group);

			rows.Add(new ObjectExplorerRow(key, 1, IsExpandable: true, expanded, IsSelected(key), Group: group, Count: members.Count));

			if (!expanded)
				continue;

			foreach (PostgreSqlRelationInfo relation in members)
			{
				ObjectNodeKey relationKey = ObjectNodeKey.ForRelation(schema, relation.Name);

				rows.Add(new ObjectExplorerRow(relationKey, 2, IsExpandable: false, IsExpanded: false, IsSelected(relationKey), Relation: relation));
			}
		}

		if (page.IsTruncated)
			rows.Add(MessageRow(schema, ObjectMessage.RelationsCut, 1));
	}

	private bool IsSelected(ObjectNodeKey key)
		=> _selection == key;

	private static ObjectExplorerRow MessageRow(string schema, ObjectMessage message, int depth, DatabaseFailureDescription? failure = null)
		=> new(ObjectNodeKey.ForMessage(schema, message), depth, IsExpandable: false, IsExpanded: false, IsSelected: false, Message: message, Failure: failure);
}
