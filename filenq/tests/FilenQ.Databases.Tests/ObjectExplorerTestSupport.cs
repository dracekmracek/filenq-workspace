// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases.Tests;

/// <summary>Catalog entries as the PostgreSQL library returns them, made by hand.</summary>
internal static class Cat
{
	public static PostgreSqlSchemaInfo Schema(string name, bool system = false, string owner = "app", string? comment = null)
		=> new(name, owner, system, comment);

	public static PostgreSqlRelationInfo Rel(string schema, string name, PostgreSqlRelationKind kind = PostgreSqlRelationKind.Table, long? rows = null, bool partition = false, string? comment = null)
		=> new(schema, name, kind, "app", rows, partition, comment);

	public static PostgreSqlRelationDetails Detail(PostgreSqlRelationInfo relation, params string[] columns)
		=> new(
			relation,
			[.. columns.Select(static (name, index) => new PostgreSqlColumnInfo(index + 1, name, "integer", false, null, false, PostgreSqlIdentityKind.None, false, null))],
			[],
			[],
			null,
			1234,
			false);
}

/// <summary>The kinds of request that an object explorer makes.</summary>
internal enum CatalogCallKind
{
	Schemas,
	Relations,
	Describe,
}

/// <summary>A request that reached a <see cref="FakeCatalog"/>: what was asked, the token it carries, and, if the test holds it, the means to answer it.</summary>
internal sealed class CatalogCall
{
	private readonly Action? _release;
	private readonly Action<Exception>? _fail;
	private int _ended;

	public CatalogCall(CatalogCallKind kind, string? schema, string? argument, Action? release, Action<Exception>? fail, CancellationToken token)
	{
		Kind = kind;
		Schema = schema;
		Argument = argument;
		Token = token;
		_release = release;
		_fail = fail;
	}

	public CatalogCallKind Kind { get; }

	public string? Schema { get; }

	/// <summary>The filter of a request for relations, <see langword="null"/> for none; the relation of a request for details.</summary>
	public string? Argument { get; }

	public CancellationToken Token { get; }

	/// <summary>The test answers this request; it did not answer at once.</summary>
	public bool IsHeld => _release is not null;

	/// <summary>The explorer asked the request to stop.</summary>
	public bool IsCanceled => Token.IsCancellationRequested;

	/// <summary>The request has been answered, failed or canceled.</summary>
	public bool IsEnded => Volatile.Read(ref _ended) is not 0;

	internal void MarkEnded()
		=> Volatile.Write(ref _ended, 1);

	/// <summary>Answers a held request with what the catalog holds now, as the arguments of the request select it.</summary>
	public void Release()
	{
		Assert.IsNotNull(_release, "only a held request is released");
		_release();
	}

	/// <summary>Fails a held request.</summary>
	public void Fail(Exception exception)
	{
		Assert.IsNotNull(_fail, "only a held request is failed");
		_fail(exception);
	}

	public override string ToString()
		=> $"{Kind}({Schema}, {Argument})";
}

/// <summary>
/// A catalog that answers from data that a test sets, or waits for the test to answer, and fails when the test says so. Continuations run on the thread that answers, so that what an
/// explorer does with an answer has been done when <see cref="CatalogCall.Release"/> returns.
/// </summary>
internal sealed class FakeCatalog : IDatabaseCatalog
{
	private readonly object _gate = new();
	private readonly List<CatalogCall> _calls = [];

	public List<PostgreSqlSchemaInfo> Schemas { get; } = [];

	public bool SchemasAreCut { get; set; }

	public Dictionary<string, List<PostgreSqlRelationInfo>> Relations { get; } = new(StringComparer.Ordinal);

	/// <summary>The schemas whose lists of relations are cut at the bound.</summary>
	public HashSet<string> CutLists { get; } = new(StringComparer.Ordinal);

	/// <summary>The catalog goes on and answers a request that was asked to stop, as one that is nearly done when the cancellation reaches it does.</summary>
	public bool IgnoresCancellation { get; set; }

	public Dictionary<(string Schema, string Relation), PostgreSqlRelationDetails> Details { get; } = [];

	/// <summary>Which requests wait for the test instead of answering at once.</summary>
	public Func<CatalogCall, bool> Holds { get; set; } = static _ => false;

	/// <summary>How long a request that is not held takes to answer, on another thread; <see langword="null"/> to answer at once, on the thread that asks.</summary>
	public Func<CatalogCall, TimeSpan?> Latency { get; set; } = static _ => null;

	/// <summary>The failure that a request ends with when it is answered, or <see langword="null"/> to answer with data.</summary>
	public Func<CatalogCall, Exception?> FailWith { get; set; } = static _ => null;

	public IReadOnlyList<CatalogCall> Calls
	{
		get
		{
			lock (_gate)
				return _calls.ToArray();
		}
	}

	public IReadOnlyList<CatalogCall> CallsOf(CatalogCallKind kind)
		=> [.. Calls.Where(call => call.Kind == kind)];

	public IReadOnlyList<CatalogCall> CallsFor(string schema)
		=> [.. Calls.Where(call => call.Kind is CatalogCallKind.Relations && call.Schema == schema)];

	public CatalogCall Last(CatalogCallKind kind)
		=> CallsOf(kind)[^1];

	/// <summary>Requests that were held and are not ended.</summary>
	public IReadOnlyList<CatalogCall> Waiting
		=> [.. Calls.Where(static call => call.IsHeld && !call.IsEnded)];

	public Task<PostgreSqlCatalogPage<PostgreSqlSchemaInfo>> ListSchemasAsync(CancellationToken cancellationToken = default)
		=> Serve(CatalogCallKind.Schemas, null, null, () => new PostgreSqlCatalogPage<PostgreSqlSchemaInfo>([.. Schemas], SchemasAreCut), cancellationToken);

	public Task<PostgreSqlCatalogPage<PostgreSqlRelationInfo>> ListRelationsAsync(string schema, string? nameContains = null, CancellationToken cancellationToken = default)
		=> Serve(
			CatalogCallKind.Relations,
			schema,
			nameContains,
			() => new PostgreSqlCatalogPage<PostgreSqlRelationInfo>(
				[.. (Relations.TryGetValue(schema, out List<PostgreSqlRelationInfo>? all) ? all : []).Where(relation => nameContains is null || relation.Name.Contains(nameContains, StringComparison.OrdinalIgnoreCase))],
				CutLists.Contains(schema)),
			cancellationToken);

	public Task<PostgreSqlRelationDetails?> DescribeRelationAsync(string schema, string relation, CancellationToken cancellationToken = default)
		=> Serve<PostgreSqlRelationDetails?>(CatalogCallKind.Describe, schema, relation, () => Details.TryGetValue((schema, relation), out PostgreSqlRelationDetails? details) ? details : null, cancellationToken);

	private Task<T> Serve<T>(CatalogCallKind kind, string? schema, string? argument, Func<T> answer, CancellationToken token)
	{
		if (!IgnoresCancellation && token.IsCancellationRequested)
			return Task.FromCanceled<T>(token);

		TaskCompletionSource<T> source = new();
		CatalogCall? call = null;
		CancellationTokenRegistration registration = default;

		void Answer()
		{
			// The call is known by the time anything runs this: it is assigned before the call is announced.
			Exception? failure = FailWith(call!);

			call!.MarkEnded();
			registration.Dispose();

			if (failure is not null)
				_ = source.TrySetException(failure);
			else
				_ = source.TrySetResult(answer());
		}

		void Fail(Exception exception)
		{
			call!.MarkEnded();
			registration.Dispose();
			_ = source.TrySetException(exception);
		}

		bool held = Holds(new CatalogCall(kind, schema, argument, null, null, token));

		call = new CatalogCall(kind, schema, argument, held ? Answer : null, held ? Fail : null, token);

		lock (_gate)
			_calls.Add(call);

		TimeSpan? latency = held ? null : Latency(call);

		if (!held && latency is null)
		{
			Answer();

			return source.Task;
		}

		if (!IgnoresCancellation)
		{
			registration = token.Register(() =>
			{
				call!.MarkEnded();
				_ = source.TrySetCanceled(token);
			});
		}

		if (latency is { } delay)
		{
			_ = Task.Run(
				async () =>
				{
					await Task.Delay(delay).ConfigureAwait(false);
					Answer();
				},
				CancellationToken.None);
		}

		return source.Task;
	}
}

/// <summary>An object explorer with a fake catalog, and everything it announced.</summary>
internal sealed class ExplorerHarness : IDisposable
{
	private readonly object _gate = new();
	private readonly List<ObjectExplorerSnapshot> _events = [];

	public ExplorerHarness()
	{
		Explorer = new ObjectExplorer(Logger);
		Explorer.Changed += (_, e) =>
		{
			lock (_gate)
				_events.Add(e.Snapshot);
		};
	}

	public FakeCatalog Catalog { get; } = new();

	public CapturingLogger Logger { get; } = new();

	public ObjectExplorer Explorer { get; }

	public ObjectExplorerSnapshot Snapshot
		=> Explorer.Snapshot;

	public IReadOnlyList<ObjectExplorerSnapshot> Events
	{
		get
		{
			lock (_gate)
				return _events.ToArray();
		}
	}

	/// <summary>The list as lines of text; see <see cref="ExplorerText.Render"/>.</summary>
	public IReadOnlyList<string> Rows
		=> ExplorerText.Render(Snapshot);

	/// <summary>A schema with some relations, in the catalog.</summary>
	public void Put(string schema, params PostgreSqlRelationInfo[] relations)
	{
		if (Catalog.Schemas.All(existing => existing.Name != schema))
			Catalog.Schemas.Add(Cat.Schema(schema));

		Catalog.Relations[schema] = [.. relations];
	}

	public static ObjectNodeKey Schema(string name)
		=> ObjectNodeKey.ForSchema(name);

	public static ObjectNodeKey Group(string schema, ObjectGroup group)
		=> ObjectNodeKey.ForGroup(schema, group);

	public static ObjectNodeKey Relation(string schema, string name)
		=> ObjectNodeKey.ForRelation(schema, name);

	public void Dispose()
		=> Explorer.Dispose();
}

/// <summary>The rows of an object explorer as text, so that a test can say what the list is in one assertion.</summary>
internal static class ExplorerText
{
	/// <summary>
	/// One line for each row, indented two spaces for each level of depth. A schema or a group shows <c>[+]</c> when it is closed and <c>[-]</c> when it is open; a group says how many
	/// relations it holds; a relation that is not a plain table says what it is; a message says <c>…</c> and its name; a selected row ends in <c> *</c>.
	/// </summary>
	public static IReadOnlyList<string> Render(ObjectExplorerSnapshot snapshot)
		=> [.. snapshot.Rows.Select(Line)];

	public static string Line(ObjectExplorerRow row)
	{
		string indent = new(' ', row.Depth * 2);
		string selected = row.IsSelected ? " *" : string.Empty;

		return row.Kind switch
		{
			ObjectNodeKind.Schema => $"{indent}{(row.IsExpanded ? "[-]" : "[+]")} {row.Schema!.Name}{(row.Schema.IsSystem ? " (system)" : string.Empty)}{selected}",
			ObjectNodeKind.Group => $"{indent}{(row.IsExpanded ? "[-]" : "[+]")} {row.Group} ({row.Count}){selected}",
			ObjectNodeKind.Relation => $"{indent}{row.Relation!.Name}{Describe(row.Relation)}{selected}",
			_ => $"{indent}… {row.Message}{(row.Failure is null ? string.Empty : ": " + row.Failure.Title)}",
		};
	}

	private static string Describe(PostgreSqlRelationInfo relation)
		=> (relation.Kind, relation.IsPartition) switch
		{
			(PostgreSqlRelationKind.Table, false) => string.Empty,
			(PostgreSqlRelationKind.Table, true) => " (partition)",
			(PostgreSqlRelationKind.PartitionedTable, _) => " (partitioned)",
			(var kind, _) => $" ({kind})",
		};
}
