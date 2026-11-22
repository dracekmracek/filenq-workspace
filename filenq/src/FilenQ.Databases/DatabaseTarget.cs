// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;

namespace FilenQ.Databases;

/// <summary>What a connection is to, for a window to show: names and addresses, never a secret.</summary>
/// <param name="ProfileName">The name of the host profile.</param>
/// <param name="EndpointName">The name of the endpoint, when the profile has several databases and the endpoint has a name.</param>
/// <param name="Environment">How careful the window must be: a production host is visibly distinguished.</param>
/// <param name="Host">The address of the server, as the profile names it.</param>
/// <param name="Port">The port of the server.</param>
/// <param name="Database">The database that is open.</param>
/// <param name="UserName">The user that is logged in.</param>
/// <param name="SshHost">The SSH server that the connection runs through, or <see langword="null"/> for a direct connection.</param>
public sealed record DatabaseTarget(
	string ProfileName,
	string? EndpointName,
	HostEnvironment Environment,
	string Host,
	int Port,
	string Database,
	string UserName,
	string? SshHost);
