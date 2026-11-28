// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text.Json.Serialization;

namespace FilenQ.Workspace.Tiles;

/// <summary>
/// What is written for a layout. It is a plain description of the tree, not the layout types themselves, so that the file does not change when the types do: the file carries a schema
/// version, a build that finds a newer one leaves it alone, and the names of tools and directions are spelled out here and not taken from the names of enumeration members.
/// </summary>
internal sealed record LayoutDocument
{
	/// <summary>The schema version this build writes and reads. Raising it requires a way to read the previous one.</summary>
	public const int CurrentSchemaVersion = 1;

	public required int SchemaVersion { get; init; }

	public int Focused { get; init; }

	public int? Zoomed { get; init; }

	public int NextId { get; init; }

	public LayoutNodeDocument? Root { get; init; }
}

/// <summary>A tile or a split. A tile has <c>kind</c>, and optionally <c>host</c> and <c>location</c>; a split has <c>direction</c>, <c>share</c>, <c>first</c> and <c>second</c>.</summary>
internal sealed record LayoutNodeDocument
{
	public const string TileType = "tile";
	public const string SplitType = "split";

	public string? Type { get; init; }

	public int Id { get; init; }

	public string? Kind { get; init; }

	public HostDocument? Host { get; init; }

	public string? Location { get; init; }

	public string? Direction { get; init; }

	public int? Share { get; init; }

	public LayoutNodeDocument? First { get; init; }

	public LayoutNodeDocument? Second { get; init; }
}

/// <summary>The host of a tile: <c>linked</c> with no profile, or <c>pinned</c> with the identity of one and, when the person chose it, of one endpoint of it. A tile without a host has no such property.</summary>
internal sealed record HostDocument
{
	public const string LinkedMode = "linked";
	public const string PinnedMode = "pinned";

	public string? Mode { get; init; }

	public Guid? Profile { get; init; }

	public Guid? Endpoint { get; init; }
}

[JsonSourceGenerationOptions(
	PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
	WriteIndented = true,
	DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
	UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(LayoutDocument))]
internal sealed partial class LayoutJsonContext : JsonSerializerContext;
