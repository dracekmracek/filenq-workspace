// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Text;
using FilenQ.Workspace.Storage;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

/// <summary>What the tests of the file of workspaces share: workspaces made of a number, a folder that is removed afterwards, a clock that stands still, and a way to write the text of a file by hand.</summary>
internal static class W
{
	public static WorkspaceDocument Doc(int number, string? name = null, TileLayout? layout = null, int host = 0)
		=> new(H.G(number), name ?? "Workspace " + number, layout ?? L.Squares(), host == 0 ? Guid.Empty : H.G(host));

	/// <summary>The text of a layout as the layout writes it, for a file that is written by hand.</summary>
	public static string LayoutText(TileLayout? layout = null)
		=> TileLayoutJson.Write(layout ?? L.Squares());

	/// <summary>The text of one workspace in a file; a member that is null is left out.</summary>
	public static string Entry(string? id = "\"11111111-1111-1111-1111-111111111111\"", string? name = "\"Main\"", string? layout = null, string? linkedHost = null, string? extra = null)
	{
		List<string> members = [];

		if (id is not null)
			members.Add("\"id\":" + id);

		if (name is not null)
			members.Add("\"name\":" + name);

		if (linkedHost is not null)
			members.Add("\"linkedHost\":" + linkedHost);

		members.Add("\"layout\":" + (layout ?? LayoutText()));

		if (extra is not null)
			members.Add(extra);

		return "{" + string.Join(",", members) + "}";
	}

	/// <summary>The text of a file; a member that is null is left out.</summary>
	public static string FileText(string? version = "1", string? revision = "1", string? workspaces = null, string? extra = null)
	{
		List<string> members = [];

		if (version is not null)
			members.Add("\"schemaVersion\":" + version);

		if (revision is not null)
			members.Add("\"revision\":" + revision);

		if (workspaces is not null)
			members.Add("\"workspaces\":" + workspaces);

		if (extra is not null)
			members.Add(extra);

		return "{" + string.Join(",", members) + "}";
	}

	public static WorkspaceFileContent Parse(string text)
		=> WorkspaceFile.Parse(Encoding.UTF8.GetBytes(text));

	/// <summary>Whether two workspaces are the same: the layout is compared by its text, because a layout is a tree of objects.</summary>
	public static bool Same(WorkspaceDocument a, WorkspaceDocument b)
		=> a.Id == b.Id && a.Name == b.Name && a.LinkedHost == b.LinkedHost && TileLayoutJson.Write(a.Layout) == TileLayoutJson.Write(b.Layout);

	public static void AssertSame(IReadOnlyList<WorkspaceDocument> expected, IReadOnlyList<WorkspaceDocument> actual, string context)
	{
		Assert.AreEqual(expected.Count, actual.Count, $"{context}: the number of workspaces.");

		for (int index = 0; index < expected.Count; index++)
			Assert.IsTrue(Same(expected[index], actual[index]), $"{context}: workspace {index + 1} ({expected[index].Name}) differs.");
	}

	public static ImmutableArray<WorkspaceDocument> Docs(params int[] numbers)
		=> [.. numbers.Select(n => Doc(n))];
}

/// <summary>A folder under the temporary folder of the system, removed when the test is done.</summary>
internal sealed class TempFolder : IDisposable
{
	public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "filenq-workspace-tests-" + Guid.NewGuid().ToString("N"));

	/// <summary>The full path of a file in the folder; the folder itself is made by whatever writes there.</summary>
	public string File(string name = WorkspaceStore.DefaultFileName)
		=> System.IO.Path.Combine(Path, name);

	public string[] Names()
		=> Directory.Exists(Path) ? [.. Directory.GetFiles(Path).Select(System.IO.Path.GetFileName).Select(n => n!).Order(StringComparer.Ordinal)] : [];

	public void Dispose()
	{
		try
		{
			if (Directory.Exists(Path))
				Directory.Delete(Path, recursive: true);
		}
		catch (IOException)
		{
			// A leftover in the temporary folder is no failure of a test.
		}
		catch (UnauthorizedAccessException)
		{
		}
	}
}

/// <summary>A clock that stands still, so that the name of a file that is moved aside is known.</summary>
internal sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
	public FixedTime()
		: this(new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero))
	{
	}

	public override DateTimeOffset GetUtcNow()
		=> now;
}
