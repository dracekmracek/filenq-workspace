// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Connections.Agent;

/// <summary>
/// How a message reaches an SSH agent and its answer comes back. The agent protocol is a request and an answer, each one message, so a transport is one operation. A socket
/// or a named pipe (<see cref="UnixSocketAgentTransport"/>, <see cref="NamedPipeAgentTransport"/>) frames the message with its length; a transport that is no stream (Pageant
/// hands a block of memory to a window) does it its own way, and the client above it does not care.
/// </summary>
public interface ISshAgentTransport
{
	/// <summary>Sends one request and waits for the answer.</summary>
	/// <param name="request">The request message: the message type and what belongs to it, without the length that a stream puts in front.</param>
	/// <param name="timeout">How long the whole exchange may take, from the start of the connection to the last byte of the answer.</param>
	/// <param name="cancellationToken">Cancels the exchange.</param>
	/// <returns>The answer message in the same form: the message type and what belongs to it.</returns>
	/// <exception cref="SshAgentException">The agent cannot be reached, did not answer in time, or answered with something that is no message.</exception>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
	Task<byte[]> ExchangeAsync(ReadOnlyMemory<byte> request, TimeSpan timeout, CancellationToken cancellationToken);
}
