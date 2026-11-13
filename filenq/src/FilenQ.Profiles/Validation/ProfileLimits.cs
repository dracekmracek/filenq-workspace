// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Profiles;

/// <summary>
/// The bounds of everything a profile file can hold. A list that is shown in the user interface or read from a file has a limit,
/// so a damaged or hostile file cannot make the application allocate without bound.
/// </summary>
public static class ProfileLimits
{
	public const int MaxProfiles = 10_000;

	public const int MaxEndpointsPerProfile = 64;

	public const int MaxLabelsPerProfile = 32;

	public const int MaxLabelLength = 40;

	public const int MaxNameLength = 100;

	public const int MaxEndpointNameLength = 60;

	public const int MaxNotesLength = 8_000;

	public const int MaxPathLength = 1_024;

	public const int MaxUserNameLength = 256;

	public const int MaxDatabaseNameLength = 128;

	/// <summary>The longest chain of SSH jump hosts that is accepted.</summary>
	public const int MaxJumpHostDepth = 5;

	/// <summary>A profile file larger than this is refused unread; 10,000 profiles with sixty-four endpoints each stay far below it.</summary>
	public const long MaxFileBytes = 64L * 1024 * 1024;
}
