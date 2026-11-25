// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles;

namespace FilenQ.Remote;

/// <summary>
/// The right to use one open session (SFTP or FTP) until the lease is disposed. The lease of the shared session (<see cref="RemoteSessions.LeaseBrowsingAsync"/>)
/// leaves the session open when it ends; the lease of a transfer session (<see cref="RemoteSessions.LeaseTransferAsync"/>) closes it. The session
/// must not be used after the lease was disposed, and it is not disposed by the holder: the lease does that where it has to.
/// </summary>
public sealed class RemoteSessionLease : IAsyncDisposable
{
	private readonly IRemoteFileSession _session;
	private readonly Func<ValueTask> _release;
	private int _released;

	internal RemoteSessionLease(RemoteTarget target, IRemoteFileSession session, bool isTransfer, Func<ValueTask> release)
	{
		Target = target;
		_session = session;
		IsTransfer = isTransfer;
		_release = release;
	}

	/// <summary>The login the session belongs to.</summary>
	public RemoteTarget Target { get; }

	/// <summary>True for a session of its own for a big transfer; false for the shared session that browsing and small operations use.</summary>
	public bool IsTransfer { get; }

	/// <summary>The session. A shared session can be lost while it is leased: its operations then fail with <see cref="RemoteFailureReason.ConnectionLost"/>, and the next lease connects again.</summary>
	/// <exception cref="ObjectDisposedException">The lease was disposed.</exception>
	public IRemoteFileSession Session
	{
		get
		{
			ObjectDisposedException.ThrowIf(Volatile.Read(ref _released) != 0, this);

			return _session;
		}
	}

	/// <summary>Ends the lease; calling it again does nothing.</summary>
	public async ValueTask DisposeAsync()
	{
		if (Interlocked.Exchange(ref _released, 1) != 0)
			return;

		await _release().ConfigureAwait(false);
	}
}
