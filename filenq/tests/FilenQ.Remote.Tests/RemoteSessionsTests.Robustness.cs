// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.RemoteFiles;
using FilenQ.Sftp;
using FilenQ.TestSupport;

namespace FilenQ.Remote.Tests;

/// <summary>What the registry does when a connection misbehaves: it is given up on after a few tries, the failure reaches whoever waits, and a closed login is not opened again.</summary>
public sealed partial class RemoteSessionsTests
{
	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_drops_every_connection_it_accepts_is_not_tried_for_ever()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		await using LinkSimulator link = LinkSimulator.Start(sshd.Port);
		Harness harness = new();
		RemoteTarget target = await LinkedTargetAsync(sshd, link, harness);
		await using RemoteSessions sessions = new(harness.Connector, logger: harness.Logger);

		int connections = 0;
		sessions.AfterConnected = async session =>
		{
			Interlocked.Increment(ref connections);
			link.CutConnections();
			await WaitUntilAsync(() => session.State is not RemoteSessionState.Connected, "the cut connection was not noticed");
		};

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(async () => await sessions.LeaseBrowsingAsync(target, Token));

		Assert.AreEqual(RemoteConnectionFailure.ConnectionFailed, failure.Reason);
		Assert.AreEqual(RemoteSessions.MaxLostOnArrival, connections, "it tried a few times and then said so");
		Assert.IsEmpty(sessions.GetLogins());

		sessions.AfterConnected = null;
		await using RemoteSessionLease later = await sessions.LeaseBrowsingAsync(target, Token);

		Assert.AreEqual(RemoteSessionState.Connected, later.Session.State, "the next lease starts again");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_lease_that_is_waiting_when_the_login_is_closed_gets_no_new_connection()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		(RemoteTarget target, _) = await TargetAsync(sshd, harness);
		await using RemoteSessions sessions = new(harness.Connector);

		TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource proceed = new(TaskCreationOptions.RunContinuationsAsynchronously);
		sessions.AfterAttemptCompleted = async () =>
		{
			reached.TrySetResult();
			await proceed.Task;
		};

		Task<RemoteSessionLease> leasing = sessions.LeaseBrowsingAsync(target, Token).AsTask();
		await reached.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);

		Assert.IsTrue(await sessions.DisconnectAsync(target));
		proceed.SetResult();

		await Assert.ThrowsAsync<OperationCanceledException>(() => leasing);
		Assert.IsEmpty(sessions.GetLogins());
		await WaitForLoginsAsync(sshd, 1);

		await using RemoteSessionLease later = await sessions.LeaseBrowsingAsync(target, Token);

		Assert.AreEqual(RemoteSessionState.Connected, later.Session.State);
		await WaitForLoginsAsync(sshd, 2);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_lease_that_is_waiting_when_the_registry_ends_fails_as_disposed()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		(RemoteTarget target, _) = await TargetAsync(sshd, harness);
		RemoteSessions sessions = new(harness.Connector);

		TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource proceed = new(TaskCreationOptions.RunContinuationsAsynchronously);
		sessions.AfterAttemptCompleted = async () =>
		{
			reached.TrySetResult();
			await proceed.Task;
		};

		Task<RemoteSessionLease> leasing = sessions.LeaseBrowsingAsync(target, Token).AsTask();
		await reached.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);

		await sessions.DisposeAsync();
		proceed.SetResult();

		await Assert.ThrowsAsync<ObjectDisposedException>(() => leasing);
		await WaitForLoginsAsync(sshd, 1);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_failure_after_the_connection_was_made_reaches_the_caller_and_closes_the_connection()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		(RemoteTarget target, _) = await TargetAsync(sshd, harness);
		await using RemoteSessions sessions = new(harness.Connector);

		IRemoteFileSession? made = null;
		sessions.AfterConnected = session =>
		{
			made = session;

			return Task.FromException(new InvalidOperationException("the seam failed"));
		};

		await Assert.ThrowsAsync<InvalidOperationException>(async () => await sessions.LeaseBrowsingAsync(target, Token));

		Assert.IsNotNull(made);
		Assert.AreEqual(RemoteSessionState.Closed, made.State, "the connection that nobody got was closed");
		Assert.IsEmpty(sessions.GetLogins());

		sessions.AfterConnected = null;
		await using RemoteSessionLease later = await sessions.LeaseBrowsingAsync(target, Token);

		Assert.AreEqual(RemoteSessionState.Connected, later.Session.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_failure_after_a_transfer_connection_was_made_closes_it_and_gives_the_place_back()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		(RemoteTarget target, _) = await TargetAsync(sshd, harness);
		await using RemoteSessions sessions = new(harness.Connector, new RemoteSessionsOptions { MaxTransferSessions = 1 });
		await using RemoteSessionLease shared = await sessions.LeaseBrowsingAsync(target, Token);

		IRemoteFileSession? made = null;
		sessions.AfterConnected = session =>
		{
			made = session;

			return Task.FromException(new InvalidOperationException("the seam failed"));
		};

		await Assert.ThrowsAsync<InvalidOperationException>(async () => await sessions.LeaseTransferAsync(target, Token));

		Assert.IsNotNull(made);
		Assert.AreEqual(RemoteSessionState.Closed, made.State);
		Assert.AreEqual(0, Assert.ContainsSingle(sessions.GetLogins()).TransferSessions);

		sessions.AfterConnected = null;
		await using RemoteSessionLease again = await sessions.LeaseTransferAsync(target, Token);

		Assert.AreEqual(RemoteSessionState.Connected, again.Session.State, "the only place was given back");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_lease_that_comes_after_a_disconnect_that_stopped_a_connection_makes_a_connection_of_its_own()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		using ManualResetEventSlim entered = new(false);
		using ManualResetEventSlim release = new(false);
		int questions = 0;
		harness.Interaction.OnHostKey = _ =>
		{
			if (Interlocked.Increment(ref questions) == 1)
			{
				entered.Set();
				release.Wait(TimeSpan.FromSeconds(30));
			}

			return true;
		};
		(RemoteTarget target, _) = await TargetAsync(sshd, harness, trust: false);
		await using RemoteSessions sessions = new(harness.Connector);

		Task<RemoteSessionLease> first = Task.Run(() => sessions.LeaseBrowsingAsync(target, Token).AsTask(), Token);
		Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(30)));
		Assert.IsTrue(await sessions.DisconnectAsync(target));

		try
		{
			await using RemoteSessionLease second = await sessions.LeaseBrowsingAsync(target, Token).AsTask().WaitAsync(TimeSpan.FromSeconds(30), Token);

			Assert.AreEqual(RemoteSessionState.Connected, second.Session.State, "it did not wait for the connection that was stopped");
			Assert.AreEqual(2, Volatile.Read(ref questions), "and it asked what the login needs for itself");
		}
		finally
		{
			release.Set();
		}

		await Assert.ThrowsAsync<OperationCanceledException>(() => first);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Disposing_waits_for_a_connection_that_is_being_made_and_ends_when_it_has_ended()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		using ManualResetEventSlim entered = new(false);
		using ManualResetEventSlim release = new(false);
		harness.Interaction.OnHostKey = _ =>
		{
			entered.Set();
			release.Wait(TimeSpan.FromSeconds(30));

			return true;
		};
		(RemoteTarget target, _) = await TargetAsync(sshd, harness, trust: false);
		RemoteSessions sessions = new(harness.Connector);

		Task<RemoteSessionLease> leasing = Task.Run(() => sessions.LeaseBrowsingAsync(target, Token).AsTask(), Token);
		Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(30)));

		Task disposing = sessions.DisposeAsync().AsTask();
		await Task.Delay(700, Token);

		Assert.IsFalse(disposing.IsCompleted, "the registry is not over while a connection is still being made: it could be left open after the end");

		release.Set();
		await disposing.WaitAsync(TimeSpan.FromSeconds(30), Token);

		Exception error = await Assert.ThrowsAsync<Exception>(() => leasing);
		Assert.IsTrue(error is OperationCanceledException or ObjectDisposedException, error.GetType().Name);
		Assert.IsEmpty(sessions.GetLogins());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_log_tells_which_kind_of_session_was_opened()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		(RemoteTarget target, HostEndpoint endpoint) = await TargetAsync(sshd, harness);
		await using RemoteSessions sessions = new(harness.Connector, logger: harness.Logger);

		await using RemoteSessionLease shared = await sessions.LeaseBrowsingAsync(target, Token);
		await using RemoteSessionLease transfer = await sessions.LeaseTransferAsync(target, Token);

		Assert.Contains($"Opened a shared SFTP session to {endpoint}.", harness.Logger.All, StringComparison.Ordinal);
		Assert.Contains($"Opened a transfer SFTP session to {endpoint}.", harness.Logger.All, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Ending_the_registry_waits_for_a_session_that_is_still_being_closed_in_the_background()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		await using LinkSimulator link = LinkSimulator.Start(sshd.Port);
		Harness harness = new();
		RemoteTarget target = await LinkedTargetAsync(sshd, link, harness);
		RemoteSessions sessions = new(harness.Connector, logger: harness.Logger);

		TaskCompletionSource closing = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource proceed = new(TaskCreationOptions.RunContinuationsAsynchronously);
		sessions.BeforeClosedInBackground = async _ =>
		{
			closing.TrySetResult();
			await proceed.Task;
		};

		try
		{
			RemoteSessionLease lease = await sessions.LeaseBrowsingAsync(target, Token);
			IRemoteFileSession session = lease.Session;
			await lease.DisposeAsync();

			// Nobody holds the session, so the loss of its connection starts its closing at once, and the seam holds that closing.
			link.CutConnections();
			await closing.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);

			Task ending = sessions.DisposeAsync().AsTask();
			await Task.Delay(500, Token);

			Assert.IsFalse(ending.IsCompleted, "the registry waits for a closing that is still going on");

			proceed.SetResult();
			await ending.WaitAsync(TimeSpan.FromSeconds(30), Token);

			Assert.AreEqual(RemoteSessionState.Closed, session.State);
		}
		finally
		{
			proceed.TrySetResult();
			await sessions.DisposeAsync();
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_that_is_faulted_is_replaced_even_before_its_loss_was_reported()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		await using LinkSimulator link = LinkSimulator.Start(sshd.Port);
		Harness harness = new();
		RemoteTarget target = await LinkedTargetAsync(sshd, link, harness);
		RemoteSessions sessions = new(harness.Connector, logger: harness.Logger);

		// This test is the first one who hears of the loss, ahead of the registry: while it holds the event, the session is faulted
		// and the registry has not been told yet.
		using SemaphoreSlim reported = new(0);
		using ManualResetEventSlim release = new(false);
		int connections = 0;
		sessions.AfterConnected = session =>
		{
			if (Interlocked.Increment(ref connections) == 1)
			{
				session.Faulted += (_, _) =>
				{
					reported.Release();
					release.Wait(TimeSpan.FromSeconds(60));
				};
			}

			return Task.CompletedTask;
		};

		TaskCompletionSource lost = new(TaskCreationOptions.RunContinuationsAsynchronously);
		sessions.SessionLost += (_, _) => lost.TrySetResult();

		IRemoteFileSession faulted;
		int closings = 0;

		try
		{
			await using (RemoteSessionLease first = await sessions.LeaseBrowsingAsync(target, Token))
				faulted = first.Session;

			sessions.BeforeClosedInBackground = session =>
			{
				if (ReferenceEquals(session, faulted))
					Interlocked.Increment(ref closings);

				return Task.CompletedTask;
			};

			link.CutConnections();
			Assert.IsTrue(await reported.WaitAsync(TimeSpan.FromSeconds(30), Token), "the loss of the connection was not noticed");
			Assert.AreEqual(RemoteSessionState.Faulted, faulted.State);

			await using RemoteSessionLease second = await sessions.LeaseBrowsingAsync(target, Token);

			Assert.AreNotSame(faulted, second.Session, "a session that is known to be broken is not leased, reported or not");
			Assert.AreEqual(RemoteSessionState.Connected, second.Session.State);
			await WaitUntilAsync(() => faulted.State is RemoteSessionState.Closed, "the broken session was taken out of use and closed at once");

			release.Set();
			await lost.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);
		}
		finally
		{
			release.Set();
			await sessions.DisposeAsync();
		}

		Assert.AreEqual(1, closings, "the report that came late did not close the session a second time");
	}
}
