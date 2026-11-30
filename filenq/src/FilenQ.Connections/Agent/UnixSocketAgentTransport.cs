// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net.Sockets;

namespace FilenQ.Connections.Agent;

/// <summary>
/// Reaches an SSH agent through a Unix domain socket, the way OpenSSH's <c>ssh-agent</c> is reached on macOS and Linux (the socket is named by the <c>SSH_AUTH_SOCK</c> variable),
/// and the way the agents of password managers and of the Windows Subsystem for Linux are reached where they offer a socket. Windows has Unix sockets too.
/// </summary>
/// <remarks>
/// Whoever can write to the socket can ask the agent to sign, so the agent protects it with the permissions of the file; this class does not look at them. It connects to
/// what the path names and trusts that it is the agent that the person started.
/// </remarks>
public sealed class UnixSocketAgentTransport : ISshAgentTransport
{
	private readonly UnixDomainSocketEndPoint _endPoint;
	private readonly string _path;

	/// <param name="path">The path of the socket. The operating system limits its length to about a hundred characters.</param>
	/// <exception cref="ArgumentException">The path is empty, or longer than the operating system allows.</exception>
	public UnixSocketAgentTransport(string path)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(path);

		try
		{
			_endPoint = new UnixDomainSocketEndPoint(path);
		}
		catch (ArgumentOutOfRangeException ex)
		{
			throw new ArgumentException("The path of the socket is longer than the operating system allows.", nameof(path), ex);
		}

		_path = path;
	}

	public Task<byte[]> ExchangeAsync(ReadOnlyMemory<byte> request, TimeSpan timeout, CancellationToken cancellationToken)
		=> SshAgentStreamExchange.ExchangeAsync(ConnectAsync, request, timeout, cancellationToken);

	private async Task<Stream> ConnectAsync(CancellationToken cancellationToken)
	{
		Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);

		try
		{
			await socket.ConnectAsync(_endPoint, cancellationToken).ConfigureAwait(false);

			return new NetworkStream(socket, ownsSocket: true);
		}
		catch (SocketException ex)
		{
			socket.Dispose();

			throw IsMissing(ex.SocketErrorCode)
				? new SshAgentException(SshAgentFailureReason.NotFound, "No SSH agent was found where this session says it is.", ex)
				: new SshAgentException(SshAgentFailureReason.Unreachable, "The SSH agent could not be reached.", ex);
		}
		catch
		{
			socket.Dispose();
			throw;
		}
	}

	/// <summary>
	/// Whether a failed connect means that there is no socket at the path. Unix names that "address not available"; Windows says "connection refused" for a file that is not there
	/// (and "network down" when the folder is not there either), which on Unix is what a stale socket file says, so the file decides (seen on a Windows runner, 2026-11-30).
	/// </summary>
	private bool IsMissing(SocketError error)
		=> error switch
		{
			SocketError.AddressNotAvailable or SocketError.AddressFamilyNotSupported => true,
			SocketError.ConnectionRefused or SocketError.NetworkDown => !Path.Exists(_path),
			_ => false,
		};
}
