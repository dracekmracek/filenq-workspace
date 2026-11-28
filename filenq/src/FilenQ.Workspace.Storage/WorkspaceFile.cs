// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers;
using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Unicode;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Storage;

/// <summary>What reading the bytes of the file gave.</summary>
/// <param name="Status">How the read ended.</param>
/// <param name="Revision">The write counter of the file, 0 unless the file was read.</param>
/// <param name="Workspaces">The workspaces, empty unless the file was read.</param>
/// <param name="Problem">A sentence about why the file is unusable; it never quotes the file. Null when it was read.</param>
internal sealed record WorkspaceFileContent(WorkspaceStoreStatus Status, long Revision, ImmutableArray<WorkspaceDocument> Workspaces, string? Problem);

/// <summary>
/// The form of the file: JSON with a schema version, a write counter and the workspaces, each with its layout in the form that <see cref="TileLayoutJson"/> defines. Reading is strict and bounded, and
/// never throws for bytes that are wrong, however wrong: it says so in the result. A member that this version does not know makes the file unreadable instead of being dropped, so that the next write
/// cannot lose it; a file of a newer schema version is left alone whole.
/// </summary>
internal static class WorkspaceFile
{
	public const int CurrentSchemaVersion = 1;

	// The layout of a workspace is nested up to the depth that TileLayoutJson allows (32); the file adds the object, the array and the entry.
	private static readonly JsonDocumentOptions ParseOptions = new() { MaxDepth = 40, AllowDuplicateProperties = false };

	public static byte[] Serialize(long revision, ImmutableArray<WorkspaceDocument> workspaces)
	{
		ArrayBufferWriter<byte> buffer = new();

		using (Utf8JsonWriter writer = new(buffer, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
		{
			writer.WriteStartObject();
			writer.WriteNumber("schemaVersion", CurrentSchemaVersion);
			writer.WriteNumber("revision", revision);
			writer.WriteStartArray("workspaces");

			foreach (WorkspaceDocument workspace in workspaces)
			{
				writer.WriteStartObject();
				writer.WriteString("id", workspace.Id);
				writer.WriteString("name", workspace.Name);

				if (workspace.LinkedHost != Guid.Empty)
					writer.WriteString("linkedHost", workspace.LinkedHost);

				// The layout is written by its own writer, which refuses an invalid one, and embedded as it is: this file knows nothing of its inside.
				using JsonDocument layout = JsonDocument.Parse(TileLayoutJson.Write(workspace.Layout));
				writer.WritePropertyName("layout");
				layout.RootElement.WriteTo(writer);

				writer.WriteEndObject();
			}

			writer.WriteEndArray();
			writer.WriteEndObject();
		}

		return buffer.WrittenSpan.ToArray();
	}

	public static WorkspaceFileContent Parse(byte[] bytes)
	{
		// A program that saves with a byte order mark (an editor that a person edited the file with) has not damaged the file.
		ReadOnlySpan<byte> mark = Encoding.UTF8.Preamble;
		ReadOnlyMemory<byte> text = bytes.AsSpan().StartsWith(mark) ? bytes.AsMemory(mark.Length) : bytes;

		// The reader of JSON checks the structure of the text and not the bytes inside a string; reading such a string later fails with an exception that is not a JSON one.
		if (!Utf8.IsValid(text.Span))
			return Unusable(WorkspaceStoreStatus.Unreadable, "The file is not valid UTF-8 text.");

		JsonDocument parsed;

		try
		{
			parsed = JsonDocument.Parse(text, ParseOptions);
		}
		catch (Exception ex) when (ex is JsonException or InvalidOperationException)
		{
			// The check for a property that is named twice reads every name, and a name that is written as half of a surrogate pair is no text: the reader reports that with an exception of its own.
			return Unusable(WorkspaceStoreStatus.Unreadable, "The file is not valid JSON, or is nested deeper than the file is, or names a property twice.");
		}

		using (parsed)
			return Read(parsed.RootElement);
	}

	private static WorkspaceFileContent Read(JsonElement root)
	{
		if (root.ValueKind != JsonValueKind.Object)
			return Unusable(WorkspaceStoreStatus.Unreadable, "The file does not contain a JSON object.");

		// The schema version is read first: a file of a newer version may have any other shape.
		if (!root.TryGetProperty("schemaVersion", out JsonElement versionElement) || versionElement.ValueKind != JsonValueKind.Number || !versionElement.TryGetInt32(out int version) || version < 1)
			return Unusable(WorkspaceStoreStatus.Unreadable, "The file has no valid schema version.");

		if (version > CurrentSchemaVersion)
			return Unusable(WorkspaceStoreStatus.NewerVersion, $"The file uses schema version {version}; this version of the application understands {CurrentSchemaVersion}.");

		long revision = 0;
		bool hasRevision = false;
		JsonElement list = default;
		bool hasList = false;

		foreach (JsonProperty property in root.EnumerateObject())
		{
			switch (property.Name)
			{
				case "schemaVersion":
					break;

				case "revision":
					if (property.Value.ValueKind != JsonValueKind.Number || !property.Value.TryGetInt64(out revision) || revision < 0)
						return Unusable(WorkspaceStoreStatus.Unreadable, "The revision is not valid.");

					hasRevision = true;
					break;

				case "workspaces":
					if (property.Value.ValueKind != JsonValueKind.Array)
						return Unusable(WorkspaceStoreStatus.Unreadable, "The workspaces are not a list.");

					list = property.Value;
					hasList = true;
					break;

				default:
					return Unusable(WorkspaceStoreStatus.Unreadable, "The file has a member that this version does not know.");
			}
		}

		if (!hasRevision || !hasList)
			return Unusable(WorkspaceStoreStatus.Unreadable, "The file lacks its revision or its workspaces.");

		if (list.GetArrayLength() > WorkspaceLimits.MaxWorkspaces)
			return Unusable(WorkspaceStoreStatus.Unreadable, "The file holds more workspaces than there can be.");

		ImmutableArray<WorkspaceDocument>.Builder workspaces = ImmutableArray.CreateBuilder<WorkspaceDocument>(list.GetArrayLength());
		HashSet<Guid> seen = [];
		int number = 0;

		foreach (JsonElement element in list.EnumerateArray())
		{
			number++;

			(WorkspaceDocument? workspace, WorkspaceFileContent? failure) = ReadWorkspace(element, number);
			if (failure is not null)
				return failure;

			if (!seen.Add(workspace!.Id))
				return Unusable(WorkspaceStoreStatus.Unreadable, $"Workspace {number} has the identity of an earlier one.");

			workspaces.Add(workspace);
		}

		return new WorkspaceFileContent(WorkspaceStoreStatus.Ok, revision, workspaces.MoveToImmutable(), null);
	}

	private static (WorkspaceDocument? Workspace, WorkspaceFileContent? Failure) ReadWorkspace(JsonElement element, int number)
	{
		if (element.ValueKind != JsonValueKind.Object)
			return (null, Unusable(WorkspaceStoreStatus.Unreadable, $"Workspace {number} is not an object."));

		Guid id = default;
		string? name = null;
		Guid linkedHost = default;
		TileLayout? layout = null;

		foreach (JsonProperty property in element.EnumerateObject())
		{
			switch (property.Name)
			{
				case "id":
					if (property.Value.ValueKind != JsonValueKind.String || !property.Value.TryGetGuid(out id))
						return (null, Unusable(WorkspaceStoreStatus.Unreadable, $"Workspace {number} has no valid identity."));

					break;

				case "name":
					name = property.Value.ValueKind == JsonValueKind.String ? TryGetString(property.Value) : null;

					if (name is null)
						return (null, Unusable(WorkspaceStoreStatus.Unreadable, $"Workspace {number} has no valid name."));

					break;

				case "linkedHost":
					if (property.Value.ValueKind != JsonValueKind.String || !property.Value.TryGetGuid(out linkedHost) || linkedHost == Guid.Empty)
						return (null, Unusable(WorkspaceStoreStatus.Unreadable, $"Workspace {number} has no valid host."));

					break;

				case "layout":
					LayoutReadResult read = TileLayoutJson.Read(property.Value.GetRawText());

					if (read.Status == LayoutReadStatus.Newer)
						return (null, Unusable(WorkspaceStoreStatus.NewerVersion, $"The layout of workspace {number} was written by a newer version of the application."));

					if (read.Status != LayoutReadStatus.Ok)
						return (null, Unusable(WorkspaceStoreStatus.Unreadable, $"The layout of workspace {number} is not usable: {read.Problem ?? "it is empty."}"));

					layout = read.Layout;
					break;

				default:
					return (null, Unusable(WorkspaceStoreStatus.Unreadable, $"Workspace {number} has a member that this version does not know."));
			}
		}

		if (id == Guid.Empty || name is null || layout is null)
			return (null, Unusable(WorkspaceStoreStatus.Unreadable, $"Workspace {number} lacks its identity, its name or its layout."));

		WorkspaceDocument workspace = new WorkspaceDocument(id, name, layout, linkedHost).Normalized();

		if (workspace.FindProblem() is { } problem)
			return (null, Unusable(WorkspaceStoreStatus.Unreadable, $"Workspace {number} breaks a rule: {problem}"));

		return (workspace, null);
	}

	/// <summary>The text of a string, or null when its escapes make a text that is not valid UTF-16 (half of a surrogate pair), which the reader reports with an exception that is not a JSON one.</summary>
	private static string? TryGetString(JsonElement element)
	{
		try
		{
			return element.GetString();
		}
		catch (InvalidOperationException)
		{
			return null;
		}
	}

	private static WorkspaceFileContent Unusable(WorkspaceStoreStatus status, string problem)
		=> new(status, 0, [], problem);
}
