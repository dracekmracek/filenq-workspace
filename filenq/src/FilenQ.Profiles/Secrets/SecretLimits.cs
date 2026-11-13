// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Profiles.Secrets;

/// <summary>Limits that hold for every <see cref="ISecretStore"/>, so that an input form can check a secret once, whichever store is behind it.</summary>
public static class SecretLimits
{
	/// <summary>
	/// Every store accepts a secret of at least one and at most this many UTF-16 code units. A store may accept more: the in-memory store
	/// has no limit and the Windows store accepts 1,280.
	/// </summary>
	public const int GuaranteedLength = 1024;
}
