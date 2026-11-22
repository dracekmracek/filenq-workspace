// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.Agent;
using FilenQ.TestSupport;

namespace FilenQ.Connections.Tests.Agent;

internal static class SshAgentFixtureExtensions
{
	/// <summary>How the library reaches the agent of the fixture: by its socket, never by the environment of the person who runs the tests.</summary>
	public static ISshAgentTransport Transport(this SshAgentFixture agent)
		=> new UnixSocketAgentTransport(agent.SocketPath);
}
