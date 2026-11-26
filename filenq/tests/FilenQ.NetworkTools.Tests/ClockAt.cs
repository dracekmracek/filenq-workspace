// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.NetworkTools.Tests;

/// <summary>A clock that stands at one moment: what the validity of a certificate is compared with in a test.</summary>
internal sealed class ClockAt(DateTimeOffset now) : TimeProvider
{
	public override DateTimeOffset GetUtcNow()
		=> now;
}
