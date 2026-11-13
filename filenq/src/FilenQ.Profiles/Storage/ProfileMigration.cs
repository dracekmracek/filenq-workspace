// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text.Json.Nodes;

namespace FilenQ.Profiles.Storage;

/// <summary>
/// Moves a profile file one schema version forward. It works on the JSON tree, before the typed model is read, so that it can
/// rename, split or drop what the current model no longer has. A migration runs in memory; the file on disk is replaced only by the
/// next successful write, and the version it replaces is kept (<see cref="ProfileStore"/>).
/// </summary>
internal interface IProfileMigration
{
	/// <summary>The version this migration reads. It produces <c>FromVersion + 1</c>.</summary>
	int FromVersion { get; }

	/// <summary>Changes <paramref name="document"/> in place. The caller sets <c>schemaVersion</c>. Throws when the document cannot be migrated.</summary>
	void Apply(JsonObject document);
}

/// <summary>The migrations of this build. There are none: version 1 is the first schema.</summary>
internal static class ProfileMigrations
{
	public static IReadOnlyList<IProfileMigration> Current { get; } = [];
}
