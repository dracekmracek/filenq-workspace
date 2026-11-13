// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;

namespace FilenQ.Profiles.Storage;

/// <summary>What the store found in its file.</summary>
public enum ProfileStoreStatus
{
	/// <summary>The file was read and every profile passed validation.</summary>
	Ok = 0,

	/// <summary>There is no file yet. The store is empty and a write creates the file.</summary>
	Missing = 1,

	/// <summary>The file exists but cannot be used (not valid JSON, a rule is violated, a migration failed, it is too large). It is never overwritten.</summary>
	Unreadable = 2,

	/// <summary>The file was written by a newer version of FilenQ. This version does not read or change it, so that nothing it does not know is lost.</summary>
	NewerVersion = 3,
}

/// <summary>An immutable view of the store at one moment.</summary>
/// <param name="Profiles">The profiles, in the order of the file. Empty unless <see cref="Status"/> is <see cref="ProfileStoreStatus.Ok"/>.</param>
/// <param name="Revision">The write counter of the file; 0 when there is no file.</param>
/// <param name="Status">Whether the file could be used.</param>
/// <param name="Problem">When the status is <see cref="ProfileStoreStatus.Unreadable"/> or <see cref="ProfileStoreStatus.NewerVersion"/>: what is wrong, without any content of the file.</param>
/// <param name="BackupAvailable">Whether the previous version of the file exists and could be restored.</param>
public sealed record ProfileStoreSnapshot(ImmutableArray<HostProfile> Profiles, long Revision, ProfileStoreStatus Status, string? Problem, bool BackupAvailable)
{
	/// <summary>Whether a change would be accepted. A file that is unreadable or newer is protected until the user decides what to do with it.</summary>
	public bool CanWrite
		=> Status is ProfileStoreStatus.Ok or ProfileStoreStatus.Missing;

	public HostProfile? Find(Guid profileId)
	{
		foreach (HostProfile profile in Profiles)
		{
			if (profile.Id == profileId)
				return profile;
		}

		return null;
	}
}

/// <summary>Raised after the store wrote a change.</summary>
public sealed class ProfilesChangedEventArgs(ProfileStoreSnapshot snapshot) : EventArgs
{
	public ProfileStoreSnapshot Snapshot { get; } = snapshot;
}

/// <summary>The outcome of <see cref="ProfileStore.RemoveAsync"/>.</summary>
/// <param name="Removed">Whether a profile with that identity existed.</param>
/// <param name="SecretsDeleted">Secrets that were removed from the secret store with the profile.</param>
/// <param name="SecretsFailed">Secrets whose removal failed. The profile is gone anyway; these remain in the secret store.</param>
public sealed record ProfileRemoval(bool Removed, int SecretsDeleted, int SecretsFailed);
