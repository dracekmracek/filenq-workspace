// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using FilenQ.Sql.PostgreSql;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilenQ.Databases;

/// <summary>
/// The logic of an object explorer: the schemas of a database, the relations of the schemas that a person opened, and the details of the one that is selected, read from the catalog
/// when they are wanted and shown as one immutable <see cref="ObjectExplorerSnapshot"/> that a window draws. The window asks and listens; it never has to work out what to read or
/// whether an answer is still wanted, because the explorer does.
/// </summary>
/// <remarks>
/// <para>
/// What the person opened (the schemas and groups that are expanded, the selection, the filter, whether system schemas are shown) belongs to the explorer and outlives a connection:
/// when the connection is lost and made again, the tree opens as it was. What was read belongs to the connection that is attached and is forgotten with it.
/// </para>
/// <para>
/// Reading is lazy and bounded: the schemas when a connection is attached, the relations of a schema when it is expanded, the details of a relation when it is selected. An answer is
/// used only when it is the answer to what is wanted now: a filter that changed, a connection that was replaced or a selection that moved makes the answer to the old question
/// worthless, whenever it arrives, and the request is stopped. Every request is made on a connection of the pool (see <see cref="IDatabaseCatalog"/>), so the explorer runs beside a
/// person's transaction and shows only what is committed.
/// </para>
/// <para>
/// Every call is safe from any thread. Nothing here throws for what the server, the network or the person did: a failure is part of the snapshot, in words that are safe to show, and what
/// it was is logged by its type. The calls throw only for misuse of the API. A call returns a task that completes when what it set going has ended or was replaced; a window need not
/// await it. <see cref="Changed"/> is raised on the thread that made the change, outside the internal lock: a handler that touches a window moves to the window's thread first.
/// Nothing is raised after <see cref="Dispose"/>.
/// </para>
/// </remarks>
public sealed partial class ObjectExplorer : IDisposable
{
	private readonly ILogger _logger;
	private readonly object _gate = new();

	// What the person opened; kept across connections.
	private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);
	private readonly Dictionary<(string Schema, ObjectGroup Group), bool> _groups = [];
	private string _filter = string.Empty;
	private bool _showSystemSchemas;
	private ObjectNodeKey? _selection;

	// What was read for the connection that is attached; forgotten with it.
	private readonly Slot<PostgreSqlCatalogPage<PostgreSqlSchemaInfo>> _schemas = new();
	private readonly Dictionary<string, Slot<PostgreSqlCatalogPage<PostgreSqlRelationInfo>>> _relations = new(StringComparer.Ordinal);
	private readonly Slot<PostgreSqlRelationDetails?> _details = new();
	private IDatabaseCatalog? _catalog;

	/// <summary>The number of the last invalidation of a slot; no two have the same, so an answer can tell whether it is still the one that is wanted.</summary>
	private long _invalidations;

	private long _revision;
	private int _disposed;
	private ObjectExplorerSnapshot _snapshot;

	/// <param name="logger">Receives what was asked, how it ended, counts and durations; never a name, a filter or a definition.</param>
	public ObjectExplorer(ILogger? logger = null)
	{
		_logger = logger ?? NullLogger.Instance;
		_snapshot = Build();
	}

	/// <summary>The state now. Reading it is cheap and never blocks for long.</summary>
	public ObjectExplorerSnapshot Snapshot
	{
		get
		{
			lock (_gate)
				return _snapshot;
		}
	}

	/// <summary>Raised after every change of the snapshot, on the thread that made it, never while a lock is held, and never after the explorer was disposed.</summary>
	public event EventHandler<ObjectExplorerChangedEventArgs>? Changed;

	/// <summary>
	/// Makes <paramref name="catalog"/> the one that is read: what was read from another is forgotten, what it was asked is stopped, and the schemas are read, then what the person
	/// has open. Does nothing when the same catalog is attached already, or after disposal.
	/// </summary>
	/// <param name="catalog">The catalog of the connection; the explorer does not own it and never disposes it.</param>
	/// <returns>A task that completes when everything that this call set going has ended or was replaced; it does not fail.</returns>
	public Task AttachAsync(IDatabaseCatalog catalog)
	{
		ArgumentNullException.ThrowIfNull(catalog);

		Aftermath after = new();

		lock (_gate)
		{
			if (Volatile.Read(ref _disposed) is 1 || ReferenceEquals(_catalog, catalog))
				return Task.CompletedTask;

			_catalog = catalog;
			Forget(after);
			Settle(after);
		}

		return Finish(after);
	}

	/// <summary>Forgets what was read and stops what is being read: the connection is gone. What the person opened is kept for the next one. Does nothing when nothing is attached.</summary>
	public void Detach()
	{
		Aftermath after = new();

		lock (_gate)
		{
			if (_catalog is null)
				return;

			_catalog = null;
			Forget(after);
			after.Changed = Change();
		}

		_ = Finish(after);
	}

	/// <summary>
	/// Opens or closes a schema or a group. Opening a schema reads its relations unless they are read already. Closing keeps what was read, so that opening it again shows it at once; a failure
	/// is not kept, so a schema whose relations could not be read is read again when it is opened. Any other kind of key does nothing. The key may name a schema that is not listed (yet): it is remembered and opens when the
	/// schema is listed.
	/// </summary>
	/// <param name="key">The key of a row, <see cref="ObjectNodeKey.ForSchema"/> or <see cref="ObjectNodeKey.ForGroup"/>.</param>
	/// <param name="expanded">Whether it is to be open.</param>
	/// <returns>A task that completes when what this call set going has ended or was replaced; it does not fail.</returns>
	/// <exception cref="ArgumentException">The key has no schema.</exception>
	public Task SetExpandedAsync(ObjectNodeKey key, bool expanded)
	{
		if (key.Kind is not (ObjectNodeKind.Schema or ObjectNodeKind.Group))
			return Task.CompletedTask;

		ArgumentException.ThrowIfNullOrEmpty(key.Schema, nameof(key));

		Aftermath after = new();

		lock (_gate)
		{
			if (Volatile.Read(ref _disposed) is 1)
				return Task.CompletedTask;

			if (key.Kind is ObjectNodeKind.Schema)
			{
				if (expanded ? !_expanded.Add(key.Schema) : !_expanded.Remove(key.Schema))
					return Task.CompletedTask;

				if (_relations.TryGetValue(key.Schema, out Slot<PostgreSqlCatalogPage<PostgreSqlRelationInfo>>? slot) && slot.Failure is not null)
					Invalidate(slot, keepData: false, after);
			}
			else
			{
				if (!Enum.IsDefined((ObjectGroup)key.Detail))
					return Task.CompletedTask;

				ObjectGroup group = (ObjectGroup)key.Detail;

				if (IsGroupExpanded(key.Schema, group) == expanded)
					return Task.CompletedTask;

				_groups[(key.Schema, group)] = expanded;
			}

			Settle(after);
		}

		return Finish(after);
	}

	/// <summary>
	/// Selects a row, or none with <see langword="null"/>. Selecting a relation reads its details, and the details of the one that was selected before are dropped at once. Selecting
	/// the row that is selected does nothing, and a message row cannot be selected. The selection is kept while the row is out of the list.
	/// </summary>
	/// <param name="key">The key of a row.</param>
	/// <returns>A task that completes when what this call set going has ended or was replaced; it does not fail.</returns>
	/// <exception cref="ArgumentException">The key has no schema, or names a relation that PostgreSQL cannot have.</exception>
	public Task SelectAsync(ObjectNodeKey? key)
	{
		if (key is { Kind: ObjectNodeKind.Message })
			return Task.CompletedTask;

		if (key is { } named)
		{
			ArgumentException.ThrowIfNullOrEmpty(named.Schema, nameof(key));

			if (named.Kind is ObjectNodeKind.Relation && !PostgreSqlIdentifier.IsName(named.Name))
				throw new ArgumentException("The key of a relation must name a relation that PostgreSQL can have.", nameof(key));
		}

		Aftermath after = new();

		lock (_gate)
		{
			if (Volatile.Read(ref _disposed) is 1 || _selection == key)
				return Task.CompletedTask;

			_selection = key;
			Invalidate(_details, keepData: false, after);
			Settle(after);
		}

		return Finish(after);
	}

	/// <summary>
	/// Keeps the relations whose name contains <paramref name="text"/>, in any case, in the schemas that are open, and in every schema that is opened later. The relations that were read are
	/// dropped and read again with the filter, so that a list that was cut at its bound can still be searched. Leading and trailing white space is ignored. Text that no name can contain
	/// (a NUL character) matches nothing, and the server is not asked. Does nothing when the filter does not change.
	/// </summary>
	/// <param name="text">The text, or <see langword="null"/> or empty for no filter.</param>
	/// <returns>A task that completes when what this call set going has ended or was replaced; it does not fail.</returns>
	public Task SetFilterAsync(string? text)
	{
		string filter = text?.Trim() ?? string.Empty;

		Aftermath after = new();

		lock (_gate)
		{
			if (Volatile.Read(ref _disposed) is 1 || string.Equals(filter, _filter, StringComparison.Ordinal))
				return Task.CompletedTask;

			_filter = filter;
			ForgetRelations(keepData: false, after);
			Settle(after);
		}

		return Finish(after);
	}

	/// <summary>Shows or hides the schemas of PostgreSQL itself (<c>pg_catalog</c>, <c>information_schema</c>). They are hidden until the person asks.</summary>
	/// <returns>A task that completes when what this call set going has ended or was replaced; it does not fail.</returns>
	public Task SetShowSystemSchemasAsync(bool show)
	{
		Aftermath after = new();

		lock (_gate)
		{
			if (Volatile.Read(ref _disposed) is 1 || _showSystemSchemas == show)
				return Task.CompletedTask;

			_showSystemSchemas = show;
			Settle(after);
		}

		return Finish(after);
	}

	/// <summary>
	/// Reads again what is shown: the schemas, the relations of the schemas that are open and the details of the selected relation. What was shown stays until the new answer comes, and is
	/// replaced by the failure when it fails. What was read for a schema that is closed is dropped. Does nothing when no connection is attached.
	/// </summary>
	/// <returns>A task that completes when what this call set going has ended or was replaced; it does not fail.</returns>
	public Task RefreshAsync()
	{
		Aftermath after = new();

		lock (_gate)
		{
			if (_catalog is null)
				return Task.CompletedTask;

			Invalidate(_schemas, keepData: true, after);
			ForgetRelations(keepData: true, after);
			Invalidate(_details, keepData: true, after);
			Settle(after);
		}

		return Finish(after);
	}

	/// <summary>Stops what is being read and ends the explorer. Nothing is raised afterwards, and every call that is made afterwards does nothing. Calling it twice is fine.</summary>
	public void Dispose()
	{
		Aftermath after = new();

		lock (_gate)
		{
			if (Interlocked.Exchange(ref _disposed, 1) is 1)
				return;

			_catalog = null;
			Forget(after);
			_ = Change();
		}

		_ = Finish(after);
	}

	/// <summary>Whether the person has the group open; the sequences are closed until the person opens them.</summary>
	private bool IsGroupExpanded(string schema, ObjectGroup group)
		=> _groups.TryGetValue((schema, group), out bool expanded) ? expanded : group is not ObjectGroup.Sequences;

	/// <summary>Whether a filter can match a name at all: PostgreSQL cannot have a NUL in a name, or half of a surrogate pair.</summary>
	private static bool CanMatch(string filter)
		=> filter.Length is 0 || PostgreSqlIdentifier.IsName(filter);

	/// <summary>The relations of a schema, kept apart from those of every other. Called with the lock held.</summary>
	private Slot<PostgreSqlCatalogPage<PostgreSqlRelationInfo>> RelationsOf(string schema)
	{
		if (!_relations.TryGetValue(schema, out Slot<PostgreSqlCatalogPage<PostgreSqlRelationInfo>>? slot))
			_relations[schema] = slot = new Slot<PostgreSqlCatalogPage<PostgreSqlRelationInfo>>();

		return slot;
	}

	/// <summary>
	/// Makes the explorer ask what it needs and nothing else: the schemas, the relations of every schema that is open and listed, and the details of the selected relation, each when it
	/// is not read and not being read. Called with the lock held; the requests are started by <see cref="Finish"/> after the lock is let go.
	/// </summary>
	private void Reconcile(Aftermath after)
	{
		if (_catalog is not { } catalog)
			return;

		if (_schemas.Stale)
			after.Starts.Add(Begin("schemas", _schemas, catalog.ListSchemasAsync, static page => page.Items.Count, ForgetUnlisted));

		if (_schemas.HasData)
		{
			string filter = _filter;
			bool canMatch = CanMatch(filter);

			foreach (PostgreSqlSchemaInfo schema in _schemas.Data!.Items)
			{
				if (!_expanded.Contains(schema.Name) || (schema.IsSystem && !_showSystemSchemas))
					continue;

				Slot<PostgreSqlCatalogPage<PostgreSqlRelationInfo>> slot = RelationsOf(schema.Name);

				if (!slot.Stale)
					continue;

				string name = schema.Name;

				if (canMatch)
					after.Starts.Add(Begin("relations", slot, token => catalog.ListRelationsAsync(name, filter.Length is 0 ? null : filter, token), static page => page.Items.Count));
				else
					Settled(slot, new PostgreSqlCatalogPage<PostgreSqlRelationInfo>([], false));
			}
		}

		if (_selection is { Kind: ObjectNodeKind.Relation } selected && _details.Stale)
			after.Starts.Add(Begin("details", _details, token => catalog.DescribeRelationAsync(selected.Schema, selected.Name, token), static details => details is null ? 0 : details.Columns.Count));
	}

	/// <summary>Marks a slot that must be read as read, with <paramref name="data"/>, without a request; a slot that must be read has no failure to clear. Called with the lock held.</summary>
	private static void Settled<T>(Slot<T> slot, T data)
	{
		slot.Stale = false;
		slot.HasData = true;
		slot.Data = data;
	}

	/// <summary>Makes the slot say that a request is under way, and returns what starts it once the lock is let go. Called with the lock held.</summary>
	private Func<Task> Begin<T>(string what, Slot<T> slot, Func<CancellationToken, Task<T>> read, Func<T, int> count, Action<T, Aftermath>? applied = null)
	{
		CancellationTokenSource source = new();
		long id = slot.Id;

		slot.Stale = false;
		slot.Pending = source;

		return () => RunAsync(what, slot, id, source, read, count, applied);
	}

	/// <summary>
	/// Asks the catalog, and uses the answer if it is still the one that is wanted. Never throws: what went wrong is part of the snapshot, and logged by its type.
	/// </summary>
	private async Task RunAsync<T>(string what, Slot<T> slot, long id, CancellationTokenSource source, Func<CancellationToken, Task<T>> read, Func<T, int> count, Action<T, Aftermath>? applied)
	{
		long begin = Stopwatch.GetTimestamp();
		T? data = default;
		DatabaseFailureDescription? failure = null;
		ObjectRequestOutcome outcome;

		try
		{
			data = await read(source.Token).ConfigureAwait(false);
			outcome = ObjectRequestOutcome.Succeeded;
		}
		catch (Exception ex) when (source.IsCancellationRequested && ex is OperationCanceledException or ObjectDisposedException)
		{
			outcome = ObjectRequestOutcome.Canceled;
		}
#pragma warning disable CA1031 // Whatever failed is told to the person in the words of DescribeCatalog and logged by its type: the explorer must not crash for a request that failed.
		catch (Exception ex)
		{
			failure = DatabaseFailureDescription.DescribeCatalog(ex);
			outcome = ObjectRequestOutcome.Failed;

			if (ex is not PostgreSqlException)
				ObjectExplorerLog.Unexpected(_logger, "Reading " + what, ex.GetType());
		}
#pragma warning restore CA1031

		Aftermath after = new();
		bool used = false;

		lock (_gate)
		{
			if (slot.Id == id)
			{
				used = true;
				slot.Pending = null;
				slot.HasData = outcome is ObjectRequestOutcome.Succeeded;
				slot.Data = data;
				slot.Failure = failure;

				if (outcome is ObjectRequestOutcome.Succeeded && applied is not null)
					applied(data!, after);

				Reconcile(after);
				after.Changed = Change();
			}
		}

		// Nothing refers to the source any more: a request that was replaced is no longer the slot's pending one, and one that ended was cleared above.
		source.Dispose();

		int items = outcome is ObjectRequestOutcome.Succeeded ? count(data!) : 0;
		long elapsed = (long)Stopwatch.GetElapsedTime(begin).TotalMilliseconds;

		ObjectExplorerLog.RequestEnded(_logger, what, outcome, used, items, elapsed);

		await Finish(after).ConfigureAwait(false);
	}

	/// <summary>Drops the relations of schemas that the database no longer lists. Called with the lock held, when the schemas were read.</summary>
	private void ForgetUnlisted(PostgreSqlCatalogPage<PostgreSqlSchemaInfo> schemas, Aftermath after)
	{
		HashSet<string> listed = new(schemas.Items.Select(static schema => schema.Name), StringComparer.Ordinal);

		foreach ((string name, Slot<PostgreSqlCatalogPage<PostgreSqlRelationInfo>> slot) in _relations.ToArray())
		{
			if (listed.Contains(name))
				continue;

			Invalidate(slot, keepData: false, after);
			_ = _relations.Remove(name);
		}
	}

	/// <summary>Forgets everything that was read, and the answers that are on their way. Called with the lock held, when the connection changes.</summary>
	private void Forget(Aftermath after)
	{
		Invalidate(_schemas, keepData: false, after);

		foreach (Slot<PostgreSqlCatalogPage<PostgreSqlRelationInfo>> slot in _relations.Values)
			Invalidate(slot, keepData: false, after);

		_relations.Clear();
		Invalidate(_details, keepData: false, after);
	}

	/// <summary>
	/// Makes the relations that were read count for nothing: those of a schema that is open are read again, those of one that is closed are dropped. Called with the lock held.
	/// </summary>
	/// <param name="keepData">Keep showing what was read until the new answer comes.</param>
	private void ForgetRelations(bool keepData, Aftermath after)
	{
		foreach ((string name, Slot<PostgreSqlCatalogPage<PostgreSqlRelationInfo>> slot) in _relations.ToArray())
		{
			if (_expanded.Contains(name))
			{
				Invalidate(slot, keepData, after);
			}
			else
			{
				Invalidate(slot, keepData: false, after);
				_ = _relations.Remove(name);
			}
		}
	}

	/// <summary>Makes a slot say that it must be read, and stops the request that was reading it. Called with the lock held.</summary>
	private void Invalidate<T>(Slot<T> slot, bool keepData, Aftermath after)
	{
		if (slot.Pending is { } pending)
		{
			after.Canceled.Add(pending);
			slot.Pending = null;
		}

		// A new number: the answer of the request that was stopped may still arrive, and must be told from the answer to a request that is made next.
		slot.Id = ++_invalidations;
		slot.Stale = true;
		slot.Failure = null;

		if (!keepData)
		{
			slot.HasData = false;
			slot.Data = default;
		}
	}

	/// <summary>Asks for what is missing and takes the snapshot that says so. Called with the lock held.</summary>
	private void Settle(Aftermath after)
	{
		Reconcile(after);
		after.Changed = Change();
	}

	/// <summary>Replaces the snapshot with the current one, a revision later. Called with the lock held; the caller raises the event after it let go.</summary>
	private ObjectExplorerSnapshot Change()
	{
		_snapshot = Build();

		return _snapshot;
	}

	/// <summary>Does what the change left to do now that the lock is let go: stops the requests that are not wanted, announces the change, starts the requests that are.</summary>
	private Task Finish(Aftermath after)
	{
		foreach (CancellationTokenSource source in after.Canceled)
			TryCancel(source);

		Raise(after.Changed);

		return after.Starts.Count is 0 ? Task.CompletedTask : Task.WhenAll(after.Starts.Select(static start => start()));
	}

	private void Raise(ObjectExplorerSnapshot? snapshot)
	{
		EventHandler<ObjectExplorerChangedEventArgs>? handlers = Changed;

		if (snapshot is null || handlers is null || Volatile.Read(ref _disposed) is 1)
			return;

		ObjectExplorerChangedEventArgs args = new(snapshot);

		// Each handler on its own: one that throws (a window that is gone) does not keep the others from being told.
		foreach (EventHandler<ObjectExplorerChangedEventArgs> handler in handlers.GetInvocationList())
		{
			try
			{
				handler(this, args);
			}
#pragma warning disable CA1031 // A handler of the window that fails must not stop the logic: it is logged by its type.
			catch (Exception ex)
			{
				ObjectExplorerLog.Unexpected(_logger, "A handler of the changed event", ex.GetType());
			}
#pragma warning restore CA1031
		}
	}

	private void TryCancel(CancellationTokenSource source)
	{
		try
		{
			source.Cancel();
		}
		catch (ObjectDisposedException)
		{
			// The request ended and disposed its source between the moment it was taken and now.
		}
#pragma warning disable CA1031 // The registrations of the catalog run inside this call, and one that throws must not take down the call of the window that stopped the request: it is logged by its type.
		catch (Exception ex)
		{
			ObjectExplorerLog.Unexpected(_logger, "Stopping a request", ex.GetType());
		}
#pragma warning restore CA1031
	}

	/// <summary>One thing that is read: what the last read gave, whether it must be read (again), and the request that is reading it.</summary>
	private sealed class Slot<T>
	{
		/// <summary>The last read gave <see cref="Data"/>, which is <see langword="null"/> for a relation that is not there.</summary>
		public bool HasData { get; set; }

		public T? Data { get; set; }

		/// <summary>The last read failed; it never comes with data, and invalidating clears it.</summary>
		public DatabaseFailureDescription? Failure { get; set; }

		/// <summary>It has not been read since it was last invalidated, or never. No request is reading it then: invalidating stops the request, and a request that starts clears this.</summary>
		public bool Stale { get; set; } = true;

		/// <summary>The source of the request that reads it; <see langword="null"/> when none does.</summary>
		public CancellationTokenSource? Pending { get; set; }

		/// <summary>The number of the last invalidation: a request carries the number that the slot had when it began, so an answer that carries another is the answer to a question that is not asked any more.</summary>
		public long Id { get; set; }
	}

	/// <summary>What a change made with the lock held leaves to do after the lock is let go.</summary>
	private sealed class Aftermath
	{
		public List<CancellationTokenSource> Canceled { get; } = [];

		public List<Func<Task>> Starts { get; } = [];

		public ObjectExplorerSnapshot? Changed { get; set; }
	}
}
