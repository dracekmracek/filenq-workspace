// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Connections.Agent;

/// <summary>
/// Finds the SSH agent of this session, the way OpenSSH does: the <c>SSH_AUTH_SOCK</c> variable names it. A name that starts with <c>\\.\pipe\</c> is a named pipe (Windows); any other
/// name is the path of a Unix socket. Where the variable is not set, Windows has the pipe of the OpenSSH agent service, and every other system has no agent.
/// </summary>
public static class SshAgentLocator
{
	/// <summary>The variable that names the agent of a session.</summary>
	public const string EnvironmentVariable = "SSH_AUTH_SOCK";

	private static readonly string[] PipePrefixes = [@"\\.\pipe\", "//./pipe/"];

	/// <summary>The transport to the agent of this session.</summary>
	/// <param name="getEnvironmentVariable">Reads an environment variable; the real one when null. For a test, and for a caller that keeps its own settings.</param>
	/// <exception cref="SshAgentException">No agent is named, and this system has no agent that it is always at (<see cref="SshAgentFailureReason.NotFound"/>); or what is named cannot be an address (<see cref="SshAgentFailureReason.Unreachable"/>).</exception>
	public static ISshAgentTransport Locate(Func<string, string?>? getEnvironmentVariable = null)
	{
		string? named = (getEnvironmentVariable ?? Environment.GetEnvironmentVariable).Invoke(EnvironmentVariable)?.Trim();

		if (string.IsNullOrEmpty(named))
		{
			return OperatingSystem.IsWindows()
				? new NamedPipeAgentTransport()
				: throw new SshAgentException(SshAgentFailureReason.NotFound, "No SSH agent is running for this session: the variable that names it (SSH_AUTH_SOCK) is not set.");
		}

		foreach (string prefix in PipePrefixes)
		{
			if (named.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
			{
				string pipeName = named[prefix.Length..];

				return pipeName.Length is 0
					? throw new SshAgentException(SshAgentFailureReason.Unreachable, "The address of the SSH agent that this session names is not valid.")
					: new NamedPipeAgentTransport(pipeName);
			}
		}

		try
		{
			return new UnixSocketAgentTransport(named);
		}
		catch (ArgumentException ex)
		{
			throw new SshAgentException(SshAgentFailureReason.Unreachable, "The address of the SSH agent that this session names is not valid.", ex);
		}
	}
}
