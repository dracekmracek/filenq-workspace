// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles.Secrets;

namespace FilenQ.Profiles.Endpoints;

/// <summary>
/// A Remote Desktop session. The account is its own: a Windows login is not assumed to equal the SSH login of the same host.
/// Whether FilenQ can embed the session in a tile is an open technical question (<c>docs/rdp-embedding-feasibility.md</c>); this
/// record only describes where to connect.
/// </summary>
public sealed record RdpEndpoint : ProfileEndpoint
{
	public RdpEndpoint()
	{
		Port = 3389;
	}

	private protected override string KindName
		=> "rdp";

	/// <summary>The domain of the account, when it is not a local account.</summary>
	public string? Domain { get; init; }

	/// <summary>The password of the account. Empty: ask at connection time.</summary>
	public SecretRef? Password { get; init; }

	public override IReadOnlyList<SecretRef> GetSecretReferences()
		=> Password is { } password ? [password] : [];
}
