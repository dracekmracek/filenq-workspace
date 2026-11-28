// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FilenQ.Workspace.Controller;

/// <summary>
/// Which workspace a tab shows, in the form that the tab keeps as its navigation parameter: a short JSON text that the application saves with its tabs and reads back at the next start, or when
/// the tab is duplicated or moved to another window. It names a workspace and a host by identity and holds no address, no login and no secret. What is read back is not trusted (the file of saved
/// tabs can be edited and can be damaged): a text that is not exactly this is refused, and the tab then opens the workspace that it would open without a parameter.
/// </summary>
/// <remarks>
/// A tab asks for one of three things. A workspace that it names, when the file has it. Else the workspace of a host that it names (the first one that is on that host, or a new one made from the layout that the
/// host's profile prefers). Else the first workspace in the file, or a new one if the file has none. Nothing in the text is a connection: a restored tab never starts a session.
/// </remarks>
public sealed record WorkspaceTabTarget
{
	/// <summary>The longest text that is read back as a target. The longest that this build writes is 499 characters: both identities and a title of the longest length of which every character is written as an escape.</summary>
	public const int MaxTextChars = 512;

	internal const int Version = 1;

	/// <summary>How a text that a person could have edited is read: a member that is given twice makes it unreadable, where the default would fail on the first member that is looked up.</summary>
	internal static readonly JsonDocumentOptions ParseOptions = new() { AllowDuplicateProperties = false };

	/// <summary>The workspace that the tab shows, or <see cref="Guid.Empty"/> when it names none.</summary>
	public Guid Workspace { get; }

	/// <summary>The host whose workspace the tab shows when it names none, or <see cref="Guid.Empty"/> when it names no host.</summary>
	public Guid Host { get; }

	/// <summary>What the tab is called until the workspace is read: the name that the workspace had when the tab was made. Null for none.</summary>
	public string? Title { get; }

	/// <param name="workspace">The workspace, or <see cref="Guid.Empty"/>.</param>
	/// <param name="host">The host, or <see cref="Guid.Empty"/>.</param>
	/// <param name="title">The name for the tab; it is cleaned like a name of a workspace and left out when nothing is left.</param>
	public WorkspaceTabTarget(Guid workspace = default, Guid host = default, string? title = null)
	{
		Workspace = workspace;
		Host = host;
		Title = string.IsNullOrWhiteSpace(title) ? null : WorkspaceNames.Clean(title, null);
	}

	/// <summary>The target of a tab that names nothing: the first workspace in the file.</summary>
	public static WorkspaceTabTarget Default { get; } = new();

	/// <summary>The text of the target, to be kept as the navigation parameter of a tab.</summary>
	public string Serialize()
	{
		JsonObject text = new() { ["v"] = Version };

		if (Workspace != Guid.Empty)
			text["workspace"] = Workspace.ToString("D", CultureInfo.InvariantCulture);

		if (Host != Guid.Empty)
			text["host"] = Host.ToString("D", CultureInfo.InvariantCulture);

		if (Title is not null)
			text["title"] = Title;

		return text.ToJsonString();
	}

	/// <summary>
	/// Reads what <see cref="Serialize"/> wrote. False for anything else: no text, a text of more than <see cref="MaxTextChars"/> characters, text that is not a JSON object of this version,
	/// an identity that is empty or not a GUID, a title that is not text. A member that is not known is left out and does not make the text invalid, so that a newer build may add one.
	/// </summary>
	public static bool TryParse(string? text, [NotNullWhen(true)] out WorkspaceTabTarget? target)
	{
		target = null;

		if (string.IsNullOrWhiteSpace(text) || text.Length > MaxTextChars)
			return false;

		try
		{
			if (JsonNode.Parse(text, documentOptions: ParseOptions) is not JsonObject root
				|| !TryReadInt(root["v"], out int version) || version != Version
				|| !TryReadGuid(root["workspace"], out Guid workspace)
				|| !TryReadGuid(root["host"], out Guid host)
				|| !TryReadText(root["title"], out string? title))
			{
				return false;
			}

			target = new WorkspaceTabTarget(workspace, host, title);

			return true;
		}
		catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or ArgumentException)
		{
			// ArgumentException: the text names a member twice, which JsonNode reports on the first lookup.
			return false;
		}
	}

	private static bool TryReadInt(JsonNode? node, out int value)
	{
		value = 0;

		return node is JsonValue json && json.TryGetValue(out value);
	}

	/// <summary>A member that may be missing, and is a text of the form of a GUID, never the empty one, when it is there. A missing member is <see cref="Guid.Empty"/>.</summary>
	private static bool TryReadGuid(JsonNode? node, out Guid value)
	{
		value = Guid.Empty;

		if (node is null)
			return true;

		return node is JsonValue json
			&& json.TryGetValue(out string? text)
			&& Guid.TryParseExact(text, "D", out value)
			&& value != Guid.Empty;
	}

	/// <summary>A member that may be missing, and is text when it is there.</summary>
	private static bool TryReadText(JsonNode? node, out string? value)
	{
		value = null;

		if (node is null)
			return true;

		return node is JsonValue json && json.TryGetValue(out value);
	}
}
