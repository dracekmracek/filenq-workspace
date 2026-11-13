// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Profiles.Endpoints;

/// <summary>
/// A reference to an endpoint of some profile: the SSH endpoint that a database connection is forwarded through, or the jump host of
/// an SSH endpoint. It may point into the same profile or into another one. The store checks that the target exists, that it is an
/// SSH endpoint, and that the chain of jump hosts has no cycle.
/// </summary>
public readonly record struct EndpointRef(Guid ProfileId, Guid EndpointId)
{
	public bool IsEmpty
		=> ProfileId == Guid.Empty || EndpointId == Guid.Empty;
}
