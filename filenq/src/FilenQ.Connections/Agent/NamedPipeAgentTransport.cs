// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.IO.Pipes;
using System.Security.Principal;

namespace FilenQ.Connections.Agent;

/// <summary>
/// Reaches an SSH agent through a named pipe, the way the OpenSSH Authentication Agent service of Windows is reached (<c>\\.\pipe\openssh-ssh-agent</c>). The agents of password
/// managers that stand in for it (1Password, KeePassXC, and others) listen on the same pipe, so one transport serves them all.
/// </summary>
/// <remarks>
/// <para>
/// The pipe is opened for identification only (<see cref="TokenImpersonationLevel.Identification"/>), so that the agent can see who is asking and cannot act as the person in other places.
/// </para>
/// <para>
/// What this class cannot know is who made the pipe: a process that creates the pipe before the agent has started is the one that is asked. It learns the keys that
/// are offered and the data of a login to sign (the session identifier and the user name), and it can sign nothing that a server accepts, because it does not hold the keys. That
/// is the same weakness as with any local agent and is not something that .NET lets a client check.
/// </para>
/// </remarks>
public sealed class NamedPipeAgentTransport : ISshAgentTransport
{
	/// <summary>The name of the pipe that the OpenSSH agent of Windows listens on (<c>\\.\pipe\openssh-ssh-agent</c>), without <c>\\.\pipe\</c>.</summary>
	public const string DefaultPipeName = "openssh-ssh-agent";

	/// <summary>
	/// How long a pipe that is not there is waited for. A pipe that exists is opened at once; one that does not is retried until this time is over, and then it is
	/// reported as no agent. It is short, because a person who has no agent running waits for it.
	/// </summary>
	private const int PipeConnectTimeoutMilliseconds = 2000;

	/// <summary>
	/// What a person is told when the pipe of the OpenSSH agent of Windows is not there. That agent is a service which is switched off until somebody starts it, so saying "no agent was found
	/// where this session says it is" would leave the person with nothing to do.
	/// </summary>
	internal const string DefaultPipeNotFoundMessage = "The OpenSSH agent of Windows is not running. Its service, \"OpenSSH Authentication Agent\", is switched off until somebody starts it. Start it, or name another agent in the variable SSH_AUTH_SOCK.";

	private readonly string _pipeName;

	/// <param name="pipeName">The name of the pipe without <c>\\.\pipe\</c>; the pipe of the OpenSSH agent when none is given.</param>
	public NamedPipeAgentTransport(string pipeName = DefaultPipeName)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);

		_pipeName = pipeName;
	}

	public Task<byte[]> ExchangeAsync(ReadOnlyMemory<byte> request, TimeSpan timeout, CancellationToken cancellationToken)
		=> SshAgentStreamExchange.ExchangeAsync(ConnectAsync, request, timeout, cancellationToken);

	private async Task<Stream> ConnectAsync(CancellationToken cancellationToken)
	{
		NamedPipeClientStream pipe = new(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);

		try
		{
			await pipe.ConnectAsync(PipeConnectTimeoutMilliseconds, cancellationToken).ConfigureAwait(false);

			return pipe;
		}
		catch (TimeoutException ex)
		{
			await pipe.DisposeAsync().ConfigureAwait(false);

			throw new SshAgentException(
				SshAgentFailureReason.NotFound,
				_pipeName == DefaultPipeName ? DefaultPipeNotFoundMessage : "No SSH agent was found where this session says it is.",
				ex);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
		{
			// An argument that the system does not take: the name is too long for it (Unix keeps a pipe in a file whose path is limited), or not a name at all.
			await pipe.DisposeAsync().ConfigureAwait(false);

			throw new SshAgentException(SshAgentFailureReason.Unreachable, "The SSH agent could not be reached.", ex);
		}
		catch
		{
			await pipe.DisposeAsync().ConfigureAwait(false);
			throw;
		}
	}
}
