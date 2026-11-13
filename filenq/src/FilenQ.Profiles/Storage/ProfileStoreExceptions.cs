// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;

namespace FilenQ.Profiles.Storage;

/// <summary>The profile that an update names does not exist.</summary>
public sealed class ProfileNotFoundException(Guid profileId)
	: InvalidOperationException("The profile does not exist (it may have been deleted elsewhere).")
{
	public Guid ProfileId { get; } = profileId;
}

/// <summary>
/// The change cannot be applied to the current state: an add reuses an existing identity, or an update was made from an older version of
/// the profile (somebody else changed it). Nothing was written.
/// </summary>
public sealed class ProfileConflictException(Guid profileId, int storedVersion, int attemptedVersion)
	: InvalidOperationException("The profile was changed after it was loaded. Reload it and apply the change again.")
{
	public Guid ProfileId { get; } = profileId;

	/// <summary>The version in the store now.</summary>
	public int StoredVersion { get; } = storedVersion;

	/// <summary>The version the caller's copy was based on.</summary>
	public int AttemptedVersion { get; } = attemptedVersion;
}

/// <summary>A profile cannot be removed because other profiles use one of its SSH endpoints as a jump host or as a tunnel.</summary>
public sealed class ProfileInUseException(Guid profileId, ImmutableArray<string> dependentProfileNames)
	: InvalidOperationException("The profile is used by other profiles. Change those first.")
{
	public Guid ProfileId { get; } = profileId;

	/// <summary>Names of the profiles that refer to this one.</summary>
	public ImmutableArray<string> DependentProfileNames { get; } = dependentProfileNames;
}

/// <summary>The file is unreadable or newer than this version, so a change would risk the user's data. See <see cref="ProfileStore.StartFreshAsync"/>.</summary>
public sealed class ProfileStoreUnavailableException(ProfileStoreStatus status, string? problem)
	: InvalidOperationException($"The profile file cannot be changed: {Describe(status, problem)}")
{
	public ProfileStoreStatus Status { get; } = status;

	public string? Problem { get; } = problem;

	private static string Describe(ProfileStoreStatus status, string? problem)
		=> status switch
		{
			ProfileStoreStatus.Unreadable => "it is unreadable" + (problem is null ? "." : ": " + problem),
			ProfileStoreStatus.NewerVersion => "it was written by a newer version of the application.",
			_ => "the store is not writable.",
		};
}

/// <summary>Another process (or window) held the file lock for longer than the store waits. Nothing was written; try again.</summary>
public sealed class ProfileStoreBusyException()
	: IOException("The profile file is in use by another process.");
