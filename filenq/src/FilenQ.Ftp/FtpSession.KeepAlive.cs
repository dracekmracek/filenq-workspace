// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FluentFTP;

namespace FilenQ.Ftp;

public sealed partial class FtpSession
{
	// When the control connection last carried a request, in the milliseconds of Environment.TickCount64.
	private long _lastActivity = Environment.TickCount64;

	/// <summary>The request that keeps an idle connection alive. Tests replace it to make the library fail in ways that no server can make it fail, and to keep the session quiet while the library goes on alone.</summary>
	internal Func<AsyncFtpClient, CancellationToken, Task> KeepAliveRequest { get; set; } = static (client, cancellationToken) => client.Execute("NOOP", cancellationToken);

	/// <summary>How long the connection has to be idle before a request is preceded by the question whether it still lives. Tests make it short.</summary>
	internal TimeSpan ConnectionCheckAfterIdle { get; set; } = TimeSpan.FromSeconds(10);

	private void TouchActivity()
		=> Volatile.Write(ref _lastActivity, Environment.TickCount64);

	/// <summary>How long a <c>NOOP</c> that asks whether the connection lives may stay unanswered: <see cref="FtpOptions.ConnectionCheckTimeout"/>, and never more than a request may take.</summary>
	private TimeSpan CheckTimeout
		=> _options.ConnectionCheckTimeout > TimeSpan.Zero && _options.ConnectionCheckTimeout < _options.OperationTimeout ? _options.ConnectionCheckTimeout : _options.OperationTimeout;

	/// <summary>
	/// Asks a connection that has been idle for a while whether it still lives before a request goes out on it, which is the one time that the library cannot tell: a server that closed the connection while
	/// nothing was sent is found out only when the reply to the request does not come, after the whole <see cref="FtpOptions.OperationTimeout"/>. Runs inside the turn of the request. A connection that does
	/// not answer ends the session, and the request gets the failure that says so at once.
	/// </summary>
	private async Task CheckIdleConnectionAsync()
	{
		if (_options.ConnectionCheckTimeout <= TimeSpan.Zero || Environment.TickCount64 - Volatile.Read(ref _lastActivity) < ConnectionCheckAfterIdle.TotalMilliseconds)
			return;

		if (await SendKeepAliveAsync().ConfigureAwait(false))
			return;

		// The session has ended, or has just been ended by the check: what the next request gets is the answer.
		BeginOperation(CancellationToken.None);
	}

	/// <summary>
	/// Keeps an idle control connection open: a server closes a connection that says nothing for some minutes, which for a file manager with a session in a tab is the usual way to lose the session. The
	/// loop ends when the session faults or closes. A connection that does not answer the <c>NOOP</c> in <see cref="FtpOptions.ConnectionCheckTimeout"/> is a lost one, and so is one whose <c>NOOP</c> fails
	/// in a way that nobody foresaw: the loop is the only watch over an idle connection, and a session that is not watched any more would stay "connected" while the server may be gone.
	/// </summary>
	private void StartKeepAlive()
	{
		if (_options.KeepAliveInterval > TimeSpan.Zero)
			_ = Task.Run(KeepAliveAsync, CancellationToken.None);
	}

	private async Task KeepAliveAsync()
	{
		double interval = _options.KeepAliveInterval.TotalMilliseconds;

		// Looks often enough that a connection never idles much longer than the interval, and not often enough to matter for the processor.
		using PeriodicTimer timer = new(TimeSpan.FromMilliseconds(Math.Clamp(interval / 4, 250, 15_000)));

		try
		{
			while (await timer.WaitForNextTickAsync(_lifetime.Token).ConfigureAwait(false))
			{
				if (Environment.TickCount64 - Volatile.Read(ref _lastActivity) < interval)
					continue;

				// A busy connection is not idle: whatever holds the gate is talking to the server.
				if (!await _gate.WaitAsync(0, _lifetime.Token).ConfigureAwait(false))
					continue;

				bool alive;

				try
				{
					alive = await SendKeepAliveAsync().ConfigureAwait(false);
				}
				finally
				{
					_gate.Release();
				}

				if (!alive)
					return;
			}
		}
		catch (OperationCanceledException)
		{
			// The session faulted or was closed: nothing to keep alive.
		}
#pragma warning disable CA1031 // A loop that nobody awaits must not end the process, whatever it meets.
		catch (Exception ex)
		{
			EndSessionOfFailedKeepAlive(ex);
		}
#pragma warning restore CA1031
	}

	/// <returns><see langword="false"/> when the session is not usable any more.</returns>
	private async Task<bool> SendKeepAliveAsync()
	{
		if (State is not FtpSessionState.Connected)
			return false;

		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
		timeout.CancelAfter(CheckTimeout);

		try
		{
			// Any reply shows the connection lives, so the reply code is not looked at.
			await KeepAliveRequest(_client, timeout.Token).ConfigureAwait(false);
			TouchActivity();

			return true;
		}
		catch (OperationCanceledException) when (!_lifetime.IsCancellationRequested)
		{
			LoseConnection(new TimeoutException("The server did not answer the keep-alive request."));

			return false;
		}
		catch (OperationCanceledException)
		{
			return false;
		}
		catch (Exception ex) when (IsFailureOfServerOrConnection(ex))
		{
			LoseConnection(ex);

			return false;
		}
	}

	/// <summary>
	/// Translating a failure faults the session when the connection is gone, which is what the caller of an operation would have learned at that moment. A failure that the translation does not take for
	/// a lost connection still ends the session: the keep-alive cannot go on, and an idle connection that nobody watches is not one to call connected.
	/// </summary>
	private void LoseConnection(Exception cause)
	{
		try
		{
			_ = Translate(cause, null);
			EndSessionOfFailedKeepAlive(cause);
		}
		catch (ObjectDisposedException)
		{
			// Closed by the caller while the request was in flight.
		}
	}

	/// <summary>Faults the session for a keep-alive that failed, unless it has ended already.</summary>
	private void EndSessionOfFailedKeepAlive(Exception cause)
	{
		FtpOperationException failure = new(FtpFailureReason.ConnectionLost, $"The connection to FTP server {_endpoint} could not be kept alive.", null, cause);

		if (Fault(failure))
			FtpLog.Faulted(_logger, _endpoint, cause.GetType());
	}
}
