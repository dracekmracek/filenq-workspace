// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases;

/// <summary>Where an object explorer stands.</summary>
public enum ObjectExplorerState
{
	/// <summary>No connection is attached: none was made yet, or it was lost or closed. There is nothing to show.</summary>
	NotConnected,

	/// <summary>The schemas are being read for the first time since a connection was attached.</summary>
	Loading,

	/// <summary>The schemas were read; <see cref="ObjectExplorerSnapshot.Rows"/> lists them, and whatever is open under them.</summary>
	Ready,

	/// <summary>The schemas could not be read; <see cref="ObjectExplorerSnapshot.Failure"/> says why. <see cref="ObjectExplorer.RefreshAsync"/> tries again.</summary>
	Failed,

	/// <summary>The explorer was disposed; nothing is raised any more.</summary>
	Disposed,
}

/// <summary>What a row of the object list is.</summary>
public enum ObjectNodeKind
{
	/// <summary>A schema. It can be expanded to show its relations.</summary>
	Schema,

	/// <summary>The relations of one schema that are of one <see cref="ObjectGroup"/>. It can be expanded to show them.</summary>
	Group,

	/// <summary>A table, a view, a sequence or another relation.</summary>
	Relation,

	/// <summary>Something to say in the list: that it is loading, that it failed, that it is empty or was cut. It cannot be selected or expanded.</summary>
	Message,
}

/// <summary>The kinds under which the relations of a schema are listed, in the order in which they are shown.</summary>
public enum ObjectGroup
{
	/// <summary>Tables and partitioned tables.</summary>
	Tables,

	/// <summary>Views.</summary>
	Views,

	/// <summary>Materialized views.</summary>
	MaterializedViews,

	/// <summary>Foreign tables.</summary>
	ForeignTables,

	/// <summary>Sequences. Collapsed until the person opens them: every serial column has one, and they would crowd the tables.</summary>
	Sequences,
}

/// <summary>What a row of kind <see cref="ObjectNodeKind.Message"/> says. The words belong to the window that shows them, so that they can be translated.</summary>
public enum ObjectMessage
{
	/// <summary>The relations of the schema are being read.</summary>
	Loading,

	/// <summary>They could not be read; <see cref="ObjectExplorerRow.Failure"/> says why.</summary>
	Failed,

	/// <summary>The schema has no relations.</summary>
	NoRelations,

	/// <summary>No relation of the schema has a name that contains the filter.</summary>
	NoMatch,

	/// <summary>The schema has more relations than are listed (<see cref="PostgreSqlCatalogLimits.MaxRelations"/>); a filter narrows them down.</summary>
	RelationsCut,

	/// <summary>The database has more schemas than are listed (<see cref="PostgreSqlCatalogLimits.MaxSchemas"/>).</summary>
	SchemasCut,

	/// <summary>No schema is to be shown: the database has none, or only system schemas and they are hidden.</summary>
	NoSchemas,
}

/// <summary>
/// What identifies a row of the object list over time, so that a window can keep its place when the list changes. Equal keys are the same row. Build one with <see cref="ForSchema"/>,
/// <see cref="ForGroup"/>, <see cref="ForRelation"/> or <see cref="ForMessage"/>, or take it from a row.
/// </summary>
/// <param name="Kind">What the row is.</param>
/// <param name="Schema">The schema the row belongs to; empty for a message that belongs to the list as a whole.</param>
/// <param name="Name">The name of the relation; empty for the other kinds.</param>
/// <param name="Detail">The <see cref="ObjectGroup"/> of a group or the <see cref="ObjectMessage"/> of a message, as a number; zero for the other kinds.</param>
public readonly record struct ObjectNodeKey(ObjectNodeKind Kind, string Schema, string Name, int Detail = 0)
{
	/// <summary>The key of a schema.</summary>
	public static ObjectNodeKey ForSchema(string schema)
		=> new(ObjectNodeKind.Schema, schema, string.Empty);

	/// <summary>The key of a group of the relations of a schema.</summary>
	public static ObjectNodeKey ForGroup(string schema, ObjectGroup group)
		=> new(ObjectNodeKind.Group, schema, string.Empty, (int)group);

	/// <summary>The key of a relation.</summary>
	public static ObjectNodeKey ForRelation(string schema, string name)
		=> new(ObjectNodeKind.Relation, schema, name);

	/// <summary>The key of a message; <paramref name="schema"/> is empty for one that belongs to the list as a whole.</summary>
	public static ObjectNodeKey ForMessage(string schema, ObjectMessage message)
		=> new(ObjectNodeKind.Message, schema, string.Empty, (int)message);
}

/// <summary>
/// A row of the object list. The list is flat, with a depth for each row, so that a window can show it in a list that creates only the rows that can be seen, however many relations
/// are open. Only the fields of the row's kind are set.
/// </summary>
/// <param name="Key">What the row is; stays the same as long as the thing it shows is in the list.</param>
/// <param name="Depth">0 for a schema, 1 for a group or a message of a schema, 2 for a relation.</param>
/// <param name="IsExpandable">Whether the row opens and closes (a schema or a group).</param>
/// <param name="IsExpanded">Whether it is open; always <see langword="false"/> when it is not expandable.</param>
/// <param name="IsSelected">Whether it is the selected row.</param>
/// <param name="Schema">For a schema row: what the catalog says about the schema.</param>
/// <param name="Group">For a group row: which group.</param>
/// <param name="Count">For a group row: how many relations of the group were listed; more when the list of the schema was cut.</param>
/// <param name="Relation">For a relation row: what the catalog lists about it.</param>
/// <param name="Message">For a message row: what it says.</param>
/// <param name="Failure">For a message row of <see cref="ObjectMessage.Failed"/>: what to tell the person.</param>
public sealed record ObjectExplorerRow(
	ObjectNodeKey Key,
	int Depth,
	bool IsExpandable,
	bool IsExpanded,
	bool IsSelected,
	PostgreSqlSchemaInfo? Schema = null,
	ObjectGroup? Group = null,
	int Count = 0,
	PostgreSqlRelationInfo? Relation = null,
	ObjectMessage? Message = null,
	DatabaseFailureDescription? Failure = null)
{
	/// <summary>What the row is.</summary>
	public ObjectNodeKind Kind => Key.Kind;

	/// <summary>Whether the row can be selected: every row but a message.</summary>
	public bool IsSelectable => Key.Kind is not ObjectNodeKind.Message;
}

/// <summary>How the details of the selected relation stand.</summary>
public enum ObjectDetailsState
{
	/// <summary>No relation is selected, or no connection is attached.</summary>
	None,

	/// <summary>They are being read.</summary>
	Loading,

	/// <summary>They were read; <see cref="ObjectExplorerDetails.Relation"/> holds them.</summary>
	Loaded,

	/// <summary>The relation is not there (any more): it was dropped or renamed since it was listed.</summary>
	Missing,

	/// <summary>They could not be read; <see cref="ObjectExplorerDetails.Failure"/> says why.</summary>
	Failed,
}

/// <summary>What is known about the selected relation, beyond what its row says.</summary>
/// <param name="State">How the details stand.</param>
/// <param name="Relation">The columns, indexes, constraints and size; only for <see cref="ObjectDetailsState.Loaded"/>. While they are read again, the old ones stay until the new ones arrive.</param>
/// <param name="Failure">What to tell the person; only for <see cref="ObjectDetailsState.Failed"/>.</param>
public sealed record ObjectExplorerDetails(ObjectDetailsState State, PostgreSqlRelationDetails? Relation = null, DatabaseFailureDescription? Failure = null)
{
	/// <summary>No relation is selected.</summary>
	public static ObjectExplorerDetails None { get; } = new(ObjectDetailsState.None);
}

/// <summary>Everything a window needs to draw the object list and the details pane, as one immutable value.</summary>
/// <param name="Revision">Grows with every change. Changes are announced from whichever thread made them, so two announcements can arrive in the wrong order; the one with the higher revision is the newer.</param>
/// <param name="State">Where the explorer stands.</param>
/// <param name="Failure">Why the schemas could not be read; only for <see cref="ObjectExplorerState.Failed"/>.</param>
/// <param name="Filter">The text that the names of the relations must contain, in any case; empty for no filter.</param>
/// <param name="ShowSystemSchemas">Whether the schemas of PostgreSQL itself are listed.</param>
/// <param name="IsBusy">Whether something is being read: a window shows that it works.</param>
/// <param name="Rows">The list; empty unless <see cref="State"/> is <see cref="ObjectExplorerState.Ready"/>.</param>
/// <param name="Selection">The selected row; it stays selected while the row is not in the list (a filter hides it), and the details are kept for it.</param>
/// <param name="Details">What is known about the selected relation.</param>
public sealed record ObjectExplorerSnapshot(
	long Revision,
	ObjectExplorerState State,
	DatabaseFailureDescription? Failure,
	string Filter,
	bool ShowSystemSchemas,
	bool IsBusy,
	IReadOnlyList<ObjectExplorerRow> Rows,
	ObjectNodeKey? Selection,
	ObjectExplorerDetails Details);

/// <summary>Carries the new state of an <see cref="ObjectExplorer"/>.</summary>
public sealed class ObjectExplorerChangedEventArgs(ObjectExplorerSnapshot snapshot) : EventArgs
{
	/// <summary>The state after the change.</summary>
	public ObjectExplorerSnapshot Snapshot { get; } = snapshot;
}
