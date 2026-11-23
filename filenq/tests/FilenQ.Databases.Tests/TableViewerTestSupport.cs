// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Sql.PostgreSql;

namespace FilenQ.Databases.Tests;

/// <summary>A table of a <see cref="FakeTableReader"/>: columns, and rows of text; the first column is the number of the row, counted from 1.</summary>
internal sealed class FakeTable
{
	public FakeTable(int rows, params string[] columns)
	{
		Columns = columns.Length is 0 ? ["id", "name"] : columns;

		for (int index = 1; index <= rows; index++)
			Rows.Add([index.ToString(System.Globalization.CultureInfo.InvariantCulture), "row " + index, .. Columns.Skip(2).Select(static _ => (string?)null)]);
	}

	public string[] Columns { get; }

	public List<string?[]> Rows { get; } = [];

	/// <summary>The page holds at most this many rows even when more are asked for, as a page that the budget of characters cut short does.</summary>
	public int? MaxRowsPerPage { get; set; }

	public PostgreSqlPageOrder Order { get; set; } = PostgreSqlPageOrder.PrimaryKey;
}

/// <summary>A request that reached a <see cref="FakeTableReader"/>: what was asked, the token it carries, and, if the test holds it, the means to answer it.</summary>
internal sealed class PageCall
{
	private readonly Action? _release;
	private readonly Action<Exception>? _fail;
	private int _ended;

	public PageCall(string schema, string relation, long offset, int pageSize, Action? release, Action<Exception>? fail, CancellationToken token)
	{
		Schema = schema;
		Relation = relation;
		Offset = offset;
		PageSize = pageSize;
		Token = token;
		_release = release;
		_fail = fail;
	}

	public string Schema { get; }

	public string Relation { get; }

	public long Offset { get; }

	public int PageSize { get; }

	public CancellationToken Token { get; }

	/// <summary>The test answers this request; it did not answer at once.</summary>
	public bool IsHeld => _release is not null;

	/// <summary>The viewer asked the request to stop.</summary>
	public bool IsCanceled => Token.IsCancellationRequested;

	/// <summary>The request has been answered, failed or canceled.</summary>
	public bool IsEnded => Volatile.Read(ref _ended) is not 0;

	internal void MarkEnded()
		=> Volatile.Write(ref _ended, 1);

	/// <summary>Answers a held request with what the table holds now, as the arguments of the request select it.</summary>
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
		=> $"{Schema}.{Relation} from {Offset} by {PageSize}";
}

/// <summary>
/// A reader that answers from tables that a test sets, or waits for the test to answer, and fails when the test says so. Continuations run on the thread that answers, so that what a viewer
/// does with an answer has been done when <see cref="PageCall.Release"/> returns.
/// </summary>
internal sealed class FakeTableReader : IDatabaseTableReader
{
	private readonly object _gate = new();
	private readonly List<PageCall> _calls = [];

	public Dictionary<(string Schema, string Relation), FakeTable> Tables { get; } = [];

	/// <summary>The reader goes on and answers a request that was asked to stop, as one that is nearly done when the cancellation reaches it does.</summary>
	public bool IgnoresCancellation { get; set; }

	/// <summary>Which requests wait for the test instead of answering at once.</summary>
	public Func<PageCall, bool> Holds { get; set; } = static _ => false;

	/// <summary>How long a request that is not held takes to answer, on another thread; <see langword="null"/> to answer at once, on the thread that asks.</summary>
	public Func<PageCall, TimeSpan?> Latency { get; set; } = static _ => null;

	/// <summary>The failure that a request ends with when it is answered, or <see langword="null"/> to answer with data.</summary>
	public Func<PageCall, Exception?> FailWith { get; set; } = static _ => null;

	public IReadOnlyList<PageCall> Calls
	{
		get
		{
			lock (_gate)
				return _calls.ToArray();
		}
	}

	public PageCall Last
		=> Calls[^1];

	/// <summary>Requests that were held and are not ended.</summary>
	public IReadOnlyList<PageCall> Waiting
		=> [.. Calls.Where(static call => call.IsHeld && !call.IsEnded)];

	public FakeTable Put(string schema, string relation, int rows, params string[] columns)
	{
		FakeTable table = new(rows, columns);

		Tables[(schema, relation)] = table;

		return table;
	}

	public Task<PostgreSqlTablePage?> ReadTablePageAsync(string schema, string relation, long offset, int pageSize, CancellationToken cancellationToken = default)
	{
		if (!IgnoresCancellation && cancellationToken.IsCancellationRequested)
			return Task.FromCanceled<PostgreSqlTablePage?>(cancellationToken);

		TaskCompletionSource<PostgreSqlTablePage?> source = new();
		PageCall? call = null;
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
				_ = source.TrySetResult(Page(call));
		}

		void Fail(Exception exception)
		{
			call!.MarkEnded();
			registration.Dispose();
			_ = source.TrySetException(exception);
		}

		bool held = Holds(new PageCall(schema, relation, offset, pageSize, null, null, cancellationToken));

		call = new PageCall(schema, relation, offset, pageSize, held ? Answer : null, held ? Fail : null, cancellationToken);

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
			registration = cancellationToken.Register(() =>
			{
				call!.MarkEnded();
				_ = source.TrySetCanceled(cancellationToken);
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

	/// <summary>The page of the table that the call asks for, or <see langword="null"/> when there is no such table.</summary>
	public PostgreSqlTablePage? Page(PageCall call)
	{
		if (!Tables.TryGetValue((call.Schema, call.Relation), out FakeTable? table))
			return null;

		int take = Math.Min(call.PageSize, table.MaxRowsPerPage ?? int.MaxValue);
		int skip = (int)Math.Min(call.Offset, table.Rows.Count);
		List<string?[]> slice = [.. table.Rows.Skip(skip).Take(take)];

		return Pages.Make(call.Offset, call.PageSize, slice, skip + slice.Count < table.Rows.Count, table.Columns, table.Order);
	}
}

/// <summary>Pages as the PostgreSQL library returns them, made by hand.</summary>
internal static class Pages
{
	public static PostgreSqlTablePage Make(long offset, int pageSize, IReadOnlyList<string?[]> rows, bool hasMore, IReadOnlyList<string>? columns = null, PostgreSqlPageOrder order = PostgreSqlPageOrder.PrimaryKey)
		=> new(
			new QueryResultSet
			{
				Columns = [.. (columns ?? ["id", "name"]).Select(static name => new QueryColumn(name, "text"))],
				Rows = [.. rows.Select(static row => (IReadOnlyList<QueryCell>)[.. row.Select(static text => new QueryCell(text, false))])],
				RowsTruncated = hasMore,
			},
			offset,
			pageSize,
			order,
			order is PostgreSqlPageOrder.PrimaryKey ? ["id"] : [],
			TimeSpan.FromMilliseconds(3));

	/// <summary>The numbers of the rows of a page, as the text of their first cell: <c>"1,2,3"</c>.</summary>
	public static string Ids(PostgreSqlTablePage? page)
		=> page is null ? "(none)" : string.Join(',', page.Result.Rows.Select(static row => row[0].Text));
}

/// <summary>A table viewer with a fake reader, and everything it announced.</summary>
internal sealed class ViewerHarness : IDisposable
{
	private readonly object _gate = new();
	private readonly List<TableViewerSnapshot> _events = [];

	public ViewerHarness()
	{
		Viewer = new TableViewer(Logger);
		Viewer.Changed += (_, e) =>
		{
			lock (_gate)
				_events.Add(e.Snapshot);
		};
	}

	public FakeTableReader Reader { get; } = new();

	public CapturingLogger Logger { get; } = new();

	public TableViewer Viewer { get; }

	public TableViewerSnapshot Snapshot
		=> Viewer.Snapshot;

	public IReadOnlyList<TableViewerSnapshot> Events
	{
		get
		{
			lock (_gate)
				return _events.ToArray();
		}
	}

	/// <summary>The rows of the page that is shown, as <see cref="Pages.Ids"/> says.</summary>
	public string Shown
		=> Pages.Ids(Snapshot.Page);

	public void Dispose()
		=> Viewer.Dispose();
}
