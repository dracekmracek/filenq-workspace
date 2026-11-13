// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace FilenQ.Profiles.Storage;

/// <summary>What is written to the profile file. The file carries a schema version so that an older program refuses a newer file instead of dropping what it does not know.</summary>
internal sealed record ProfileDocument
{
	/// <summary>The schema version this build writes. Raising it requires a migration from the previous version.</summary>
	public const int CurrentSchemaVersion = 1;

	public required int SchemaVersion { get; init; }

	/// <summary>Counts the writes of the file; another process or window can tell that it changed.</summary>
	public long Revision { get; init; }

	public DateTimeOffset SavedUtc { get; init; }

	public ImmutableArray<HostProfile> Profiles { get; init; } = [];
}

[JsonSourceGenerationOptions(
	PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
	WriteIndented = true,
	DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
	UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
	UseStringEnumConverter = true,
	AllowOutOfOrderMetadataProperties = true)]
[JsonSerializable(typeof(ProfileDocument))]
internal sealed partial class ProfileJson : JsonSerializerContext;
