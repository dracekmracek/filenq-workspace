// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Profiles.Tests;

/// <summary>A clock that moves only when a test moves it, so that times written to a file can be asserted exactly.</summary>
internal sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
{
	private DateTimeOffset _now = start;

	public override DateTimeOffset GetUtcNow()
		=> _now;

	public void Advance(TimeSpan by)
		=> _now += by;
}
