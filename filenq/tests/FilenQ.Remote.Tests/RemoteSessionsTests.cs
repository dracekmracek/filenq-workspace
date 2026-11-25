// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.RemoteFiles;
using FilenQ.Sftp;
using FilenQ.TestSupport;

namespace FilenQ.Remote.Tests;

/// <summary>
/// The registry of open sessions against a real OpenSSH server with the SFTP subsystem: one connection and one question for concurrent first leases, a
/// shared session that is replaced after it was lost, sessions of their own for transfers (bounded, closed at the end), what is remembered of a login and
/// what a disconnect forgets, and that nothing is left open when it ends.
/// </summary>
[TestClass]
public sealed partial class RemoteSessionsTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	private static int Accepted(SshdFixture sshd)
		=> sshd.Log.Split("Accepted publickey", StringSplitOptions.None).Length - 1;

	/// <summary>Waits until the server has logged the given number of logins (it logs a moment after the client sees the login succeed), then a moment more for one that should not come.</summary>
	private static async Task WaitForLoginsAsync(SshdFixture sshd, int expected)
	{
		for (int attempt = 0; attempt < 100 && Accepted(sshd) < expected; attempt++)
			await Task.Delay(100);

		await Task.Delay(300);

		Assert.AreEqual(expected, Accepted(sshd), "logins the server logged. Log:" + Environment.NewLine + sshd.Log);
	}

	private static async Task WaitUntilAsync(Func<bool> condition, string what)
	{
		for (int attempt = 0; attempt < 300 && !condition(); attempt++)
			await Task.Delay(100);

		Assert.IsTrue(condition(), what);
	}

	private async Task<(RemoteTarget Target, HostEndpoint Endpoint)> TargetAsync(SshdFixture sshd, Harness harness, Func<ProfileContext, SshEndpoint>? customize = null, bool trust = true)
	{
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, customize);

		if (trust)
			await harness.TrustAsync(sshd, Token);

		return (RemoteTarget.ForProfile(profile, endpoint), TestProfiles.EndpointOf(sshd));
	}

	/// <summary>A login that goes through <paramref name="link"/> (so that the connection can be cut), with the key of the server already trusted.</summary>
	private async Task<RemoteTarget> LinkedTargetAsync(SshdFixture sshd, LinkSimulator link, Harness harness)
	{
		await harness.HostKeys.AddAsync(new TrustedHostKey(new HostEndpoint("127.0.0.1", link.Port), sshd.HostKey, Harness.Now), Token);
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, context => context.Base with { Port = link.Port });

		return RemoteTarget.ForProfile(profile, endpoint);
	}

	// ---- The shared session ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Concurrent_first_leases_share_one_connection_and_one_question()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		harness.Interaction.OnHostKey = _ =>
		{
			Thread.Sleep(300);

			return true;
		};
		(RemoteTarget target, _) = await TargetAsync(sshd, harness, trust: false);
		await using RemoteSessions sessions = new(harness.Connector, logger: harness.Logger);

		RemoteSessionLease[] leases = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => sessions.LeaseBrowsingAsync(target, Token).AsTask()));

		try
		{
			Assert.AreEqual(1, leases.Select(lease => lease.Session).Distinct().Count(), "one session for all of them");
			Assert.IsFalse(leases.Any(lease => lease.IsTransfer));
			Assert.IsTrue(leases.All(lease => lease.Target.Equals(target)));
			Assert.HasCount(1, harness.Interaction.HostKeyPrompts, "the person was asked once");
			await WaitForLoginsAsync(sshd, 1);
		}
		finally
		{
			foreach (RemoteSessionLease lease in leases)
				await lease.DisposeAsync();
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_lease_that_ends_leaves_the_session_open_for_the_next_one()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		(RemoteTarget target, _) = await TargetAsync(sshd, harness);
		await using RemoteSessions sessions = new(harness.Connector);

		RemoteSessionLease first = await sessions.LeaseBrowsingAsync(target, Token);
		IRemoteFileSession session = first.Session;
		await first.DisposeAsync();

		Assert.AreEqual(RemoteSessionState.Connected, session.State);

		await using RemoteSessionLease second = await sessions.LeaseBrowsingAsync(target, Token);

		Assert.AreSame(session, second.Session);
		Assert.AreEqual(RemoteEntryKind.Directory, (await second.Session.StatAsync(second.Session.InitialDirectory, Token)).Kind);
		await WaitForLoginsAsync(sshd, 1);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_lease_cannot_be_used_after_it_ended_and_ending_it_twice_is_harmless()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		(RemoteTarget target, _) = await TargetAsync(sshd, harness);
		await using RemoteSessions sessions = new(harness.Connector);

		RemoteSessionLease lease = await sessions.LeaseBrowsingAsync(target, Token);
		IRemoteFileSession session = lease.Session;
		await lease.DisposeAsync();
		await lease.DisposeAsync();

		Assert.Throws<ObjectDisposedException>(() => lease.Session);
		Assert.AreEqual(target, lease.Target);
		Assert.IsFalse(lease.IsTransfer);

		await using RemoteSessionLease next = await sessions.LeaseBrowsingAsync(target, Token);
		Assert.AreSame(session, next.Session, "ending a lease twice did not take another lease's session away");
		Assert.AreEqual(RemoteSessionState.Connected, next.Session.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_that_its_holder_closed_is_replaced_by_the_next_lease()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		(RemoteTarget target, _) = await TargetAsync(sshd, harness);
		await using RemoteSessions sessions = new(harness.Connector);

		RemoteSessionLease first = await sessions.LeaseBrowsingAsync(target, Token);
		IRemoteFileSession closedByHolder = first.Session;
		await closedByHolder.DisposeAsync();

		await using RemoteSessionLease second = await sessions.LeaseBrowsingAsync(target, Token);

		Assert.AreNotSame(closedByHolder, second.Session);
		Assert.AreEqual(RemoteSessionState.Connected, second.Session.State);
		await first.DisposeAsync();
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_that_was_lost_is_replaced_by_the_next_lease_and_the_holder_sees_what_happened()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		await using LinkSimulator link = LinkSimulator.Start(sshd.Port);
		Harness harness = new();
		RemoteTarget target = await LinkedTargetAsync(sshd, link, harness);
		await using RemoteSessions sessions = new(harness.Connector, logger: harness.Logger);

		TaskCompletionSource<RemoteSessionLostEventArgs> lost = new(TaskCreationOptions.RunContinuationsAsynchronously);
		sessions.SessionLost += (_, e) => lost.TrySetResult(e);

		RemoteSessionLease first = await sessions.LeaseBrowsingAsync(target, Token);
		IRemoteFileSession firstSession = first.Session;
		Assert.AreEqual(RemoteEntryKind.Directory, (await firstSession.StatAsync(firstSession.InitialDirectory, Token)).Kind);

		link.CutConnections();

		RemoteSessionLostEventArgs args = await lost.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);
		Assert.AreEqual(target, args.Target);
		Assert.IsFalse(args.IsTransfer);
		Assert.AreEqual(RemoteFailureReason.ConnectionLost, args.Exception.Reason);
		Assert.AreEqual(RemoteSessionState.Faulted, firstSession.State, "the holder still has the session that was lost, not a closed one");
		RemoteFileException afterwards = await Assert.ThrowsAsync<RemoteFileException>(() => firstSession.StatAsync("/", Token));
		Assert.AreEqual(RemoteFailureReason.ConnectionLost, afterwards.Reason);

		await using RemoteSessionLease second = await sessions.LeaseBrowsingAsync(target, Token);

		Assert.AreNotSame(firstSession, second.Session);
		Assert.AreEqual(RemoteSessionState.Connected, second.Session.State);
		Assert.AreEqual(RemoteEntryKind.Directory, (await second.Session.StatAsync(second.Session.InitialDirectory, Token)).Kind);
		Assert.AreEqual(0, harness.Interaction.Questions, "the new connection asked nobody");

		await first.DisposeAsync();
		Assert.AreEqual(RemoteSessionState.Closed, firstSession.State, "closed when the last lease on it ended");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_lost_session_stays_open_for_its_holders_until_the_last_lease_ends()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		await using LinkSimulator link = LinkSimulator.Start(sshd.Port);
		Harness harness = new();
		RemoteTarget target = await LinkedTargetAsync(sshd, link, harness);
		await using RemoteSessions sessions = new(harness.Connector);

		TaskCompletionSource<RemoteSessionLostEventArgs> lost = new(TaskCreationOptions.RunContinuationsAsynchronously);
		sessions.SessionLost += (_, e) => lost.TrySetResult(e);

		RemoteSessionLease first = await sessions.LeaseBrowsingAsync(target, Token);
		RemoteSessionLease second = await sessions.LeaseBrowsingAsync(target, Token);
		IRemoteFileSession session = first.Session;
		Assert.AreSame(session, second.Session);

		await first.DisposeAsync();
		await first.DisposeAsync();
		link.CutConnections();
		await lost.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);

		Assert.AreEqual(RemoteSessionState.Faulted, session.State, "the second lease still holds it; ending the first one twice did not end the second");

		await second.DisposeAsync();

		Assert.AreEqual(RemoteSessionState.Closed, session.State, "closed with the last lease");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_that_was_lost_before_anybody_watched_it_is_replaced()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		await using LinkSimulator link = LinkSimulator.Start(sshd.Port);
		Harness harness = new();
		RemoteTarget target = await LinkedTargetAsync(sshd, link, harness);
		await using RemoteSessions sessions = new(harness.Connector);

		TaskCompletionSource<RemoteSessionLostEventArgs> lost = new(TaskCreationOptions.RunContinuationsAsynchronously);
		sessions.SessionLost += (_, e) => lost.TrySetResult(e);
		int connections = 0;
		sessions.AfterConnected = async session =>
		{
			if (Interlocked.Increment(ref connections) > 1)
				return;

			link.CutConnections();
			await WaitUntilAsync(() => session.State is not RemoteSessionState.Connected, "the cut connection was not noticed");
		};

		await using RemoteSessionLease lease = await sessions.LeaseBrowsingAsync(target, Token);

		Assert.AreEqual(RemoteSessionState.Connected, lease.Session.State, "what the caller gets works");
		Assert.AreEqual(2, connections, "the session that was lost on arrival was replaced by a second connection");
		await lost.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);
		await WaitForLoginsAsync(sshd, 2);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_that_is_lost_while_nobody_holds_it_is_closed_at_once()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		await using LinkSimulator link = LinkSimulator.Start(sshd.Port);
		Harness harness = new();
		RemoteTarget target = await LinkedTargetAsync(sshd, link, harness);
		await using RemoteSessions sessions = new(harness.Connector);

		TaskCompletionSource<RemoteSessionLostEventArgs> lost = new(TaskCreationOptions.RunContinuationsAsynchronously);
		sessions.SessionLost += (_, e) => lost.TrySetResult(e);

		RemoteSessionLease lease = await sessions.LeaseBrowsingAsync(target, Token);
		IRemoteFileSession session = lease.Session;
		await lease.DisposeAsync();

		link.CutConnections();

		await lost.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);
		await WaitUntilAsync(() => session.State is RemoteSessionState.Closed, "the lost session was never closed");
		Assert.IsEmpty(sessions.GetLogins());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_handler_of_the_lost_event_that_throws_is_logged_and_the_others_still_run()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		await using LinkSimulator link = LinkSimulator.Start(sshd.Port);
		Harness harness = new();
		RemoteTarget target = await LinkedTargetAsync(sshd, link, harness);
		await using RemoteSessions sessions = new(harness.Connector, logger: harness.Logger);

		TaskCompletionSource second = new(TaskCreationOptions.RunContinuationsAsynchronously);
		sessions.SessionLost += (_, _) => throw new InvalidOperationException("a handler with a bug");
		sessions.SessionLost += (_, _) => second.TrySetResult();

		await using RemoteSessionLease lease = await sessions.LeaseBrowsingAsync(target, Token);
		link.CutConnections();

		await second.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);
		Assert.Contains("InvalidOperationException", harness.Logger.All, StringComparison.Ordinal);
		Assert.DoesNotContain("a handler with a bug", harness.Logger.All, StringComparison.Ordinal, "the text of the exception is not logged");
	}

	// ---- Failing and canceled connections ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_connection_that_fails_fails_for_everybody_who_waited_for_it_and_is_not_remembered()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		int answers = 0;
		harness.Interaction.OnHostKey = _ =>
		{
			Thread.Sleep(300);

			return Interlocked.Increment(ref answers) > 1;
		};
		(RemoteTarget target, _) = await TargetAsync(sshd, harness, trust: false);
		await using RemoteSessions sessions = new(harness.Connector);

		Task<RemoteSessionLease>[] waiting = [.. Enumerable.Range(0, 3).Select(_ => sessions.LeaseBrowsingAsync(target, Token).AsTask())];

		foreach (Task<RemoteSessionLease> lease in waiting)
		{
			RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(() => lease);

			Assert.AreEqual(RemoteConnectionFailure.HostKeyDeclined, failure.Reason);
		}

		Assert.HasCount(1, harness.Interaction.HostKeyPrompts, "one question for all three");
		Assert.IsEmpty(sessions.GetLogins(), "a failed connection is not kept");

		await using RemoteSessionLease later = await sessions.LeaseBrowsingAsync(target, Token);

		Assert.AreEqual(RemoteSessionState.Connected, later.Session.State);
		Assert.HasCount(2, harness.Interaction.HostKeyPrompts, "the next lease started again and asked again");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_caller_that_started_a_connection_can_cancel_without_taking_the_others_connection_with_it()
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
		await using RemoteSessions sessions = new(harness.Connector);
		using CancellationTokenSource ownerCancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);

		Task<RemoteSessionLease> owner = sessions.LeaseBrowsingAsync(target, ownerCancellation.Token).AsTask();
		Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(30)), "the connection never got as far as the question");
		Task<RemoteSessionLease> waiter = sessions.LeaseBrowsingAsync(target, Token).AsTask();
		await Task.Delay(200);

		await ownerCancellation.CancelAsync();
		await Assert.ThrowsAsync<OperationCanceledException>(() => owner);
		Assert.IsFalse(waiter.IsCompleted, "the other caller keeps waiting");

		release.Set();
		await using RemoteSessionLease lease = await waiter.WaitAsync(TimeSpan.FromSeconds(30), Token);

		Assert.AreEqual(RemoteSessionState.Connected, lease.Session.State);
		Assert.IsLessThanOrEqualTo(2, harness.Interaction.HostKeyPrompts.Count, "at most the one extra question that the canceled attempt may have cost");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_lease_that_is_canceled_before_it_starts_does_nothing()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		(RemoteTarget target, _) = await TargetAsync(sshd, harness);
		await using RemoteSessions sessions = new(harness.Connector);
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(async () => await sessions.LeaseBrowsingAsync(target, canceled.Token));
		await Assert.ThrowsAsync<OperationCanceledException>(async () => await sessions.LeaseTransferAsync(target, canceled.Token));

		Assert.IsEmpty(sessions.GetLogins());
		Assert.AreEqual(0, Accepted(sshd));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_caller_that_was_canceled_before_it_asked_gets_no_lease_even_when_the_login_is_open()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		(RemoteTarget target, _) = await TargetAsync(sshd, harness);
		await using RemoteSessions sessions = new(harness.Connector);

		await using (await sessions.LeaseBrowsingAsync(target, Token))
		{
		}

		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(async () => await sessions.LeaseBrowsingAsync(target, canceled.Token));

		IReadOnlyList<RemoteLoginInfo> logins = sessions.GetLogins();
		Assert.HasCount(1, logins);
		Assert.IsTrue(logins[0].SharedSessionOpen, "the open login was left as it was");
		Assert.AreEqual(1, Accepted(sshd));
	}

	// ---- Sessions for transfers ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_transfer_gets_a_session_of_its_own_that_is_closed_when_the_lease_ends()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		(RemoteTarget target, _) = await TargetAsync(sshd, harness);
		await using RemoteSessions sessions = new(harness.Connector);
		await using RemoteSessionLease shared = await sessions.LeaseBrowsingAsync(target, Token);

		RemoteSessionLease transfer = await sessions.LeaseTransferAsync(target, Token);
		IRemoteFileSession transferSession = transfer.Session;

		Assert.IsTrue(transfer.IsTransfer);
		Assert.AreNotSame(shared.Session, transferSession);
		Assert.AreEqual(RemoteSessionState.Connected, transferSession.State);
		Assert.AreEqual(RemoteEntryKind.Directory, (await transferSession.StatAsync(transferSession.InitialDirectory, Token)).Kind);
		Assert.AreEqual(RemoteEntryKind.Directory, (await shared.Session.StatAsync(shared.Session.InitialDirectory, Token)).Kind, "both work at the same time");
		await WaitForLoginsAsync(sshd, 2);

		RemoteLoginInfo info = Assert.ContainsSingle(sessions.GetLogins());
		Assert.AreEqual(target, info.Target);
		Assert.IsTrue(info.SharedSessionOpen);
		Assert.IsFalse(info.Connecting);
		Assert.AreEqual(1, info.TransferSessions);

		await transfer.DisposeAsync();
		await transfer.DisposeAsync();

		Assert.AreEqual(RemoteSessionState.Closed, transferSession.State);
		Assert.AreEqual(RemoteSessionState.Connected, shared.Session.State, "the shared session is not touched");
		Assert.AreEqual(0, Assert.ContainsSingle(sessions.GetLogins()).TransferSessions);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_transfer_for_a_login_that_is_not_open_opens_it_first()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		(RemoteTarget target, _) = await TargetAsync(sshd, harness);
		await using RemoteSessions sessions = new(harness.Connector);

		await using RemoteSessionLease transfer = await sessions.LeaseTransferAsync(target, Token);

		RemoteLoginInfo info = Assert.ContainsSingle(sessions.GetLogins());
		Assert.IsTrue(info.SharedSessionOpen, "the login is open for browsing as well");
		Assert.AreEqual(1, info.TransferSessions);
		await WaitForLoginsAsync(sshd, 2);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Sessions_of_transfers_are_bounded_and_the_next_one_waits_for_a_session_to_end()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		(RemoteTarget target, _) = await TargetAsync(sshd, harness);
		await using RemoteSessions sessions = new(harness.Connector, new RemoteSessionsOptions { MaxTransferSessions = 2 });

		RemoteSessionLease first = await sessions.LeaseTransferAsync(target, Token);
		IRemoteFileSession firstSession = first.Session;
		await using RemoteSessionLease second = await sessions.LeaseTransferAsync(target, Token);

		Task<RemoteSessionLease> third = sessions.LeaseTransferAsync(target, Token).AsTask();
		await Task.Delay(700);

		Assert.IsFalse(third.IsCompleted, "both sessions are in use");
		await WaitForLoginsAsync(sshd, 3);

		await first.DisposeAsync();

		await using RemoteSessionLease thirdLease = await third.WaitAsync(TimeSpan.FromSeconds(30), Token);

		Assert.AreEqual(RemoteSessionState.Closed, firstSession.State);
		Assert.AreNotSame(firstSession, thirdLease.Session);
		Assert.AreEqual(RemoteSessionState.Connected, thirdLease.Session.State);
		await WaitForLoginsAsync(sshd, 4);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_transfer_that_is_canceled_while_it_waits_does_not_take_a_place_away()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		(RemoteTarget target, _) = await TargetAsync(sshd, harness);
		await using RemoteSessions sessions = new(harness.Connector, new RemoteSessionsOptions { MaxTransferSessions = 1 });

		RemoteSessionLease first = await sessions.LeaseTransferAsync(target, Token);
		using CancellationTokenSource shortWait = CancellationTokenSource.CreateLinkedTokenSource(Token);
		shortWait.CancelAfter(TimeSpan.FromMilliseconds(300));

		await Assert.ThrowsAsync<OperationCanceledException>(async () => await sessions.LeaseTransferAsync(target, shortWait.Token));
		await first.DisposeAsync();

		await using RemoteSessionLease again = await sessions.LeaseTransferAsync(target, Token);

		Assert.AreEqual(RemoteSessionState.Connected, again.Session.State, "the place that the canceled call waited for is still there");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_transfer_that_waited_while_the_login_was_closed_opens_no_connection_and_asks_nobody()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		harness.Interaction.OnPassphrase = _ => sshd.Passphrase;
		(RemoteTarget target, _) = await TargetAsync(sshd, harness, context => context.Base with { PrivateKeyPath = sshd.PassphraseProtectedClientKeyPath });
		await using RemoteSessions sessions = new(harness.Connector, new RemoteSessionsOptions { MaxTransferSessions = 1 });

		RemoteSessionLease holder = await sessions.LeaseTransferAsync(target, Token);
		Task<RemoteSessionLease> waiting = sessions.LeaseTransferAsync(target, Token).AsTask();
		await Task.Delay(500);
		Assert.IsFalse(waiting.IsCompleted, "the only place is taken");

		Assert.IsTrue(await sessions.DisconnectAsync(target));
		await holder.DisposeAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(() => waiting);
		await WaitForLoginsAsync(sshd, 2);
		Assert.HasCount(1, harness.Interaction.PassphrasePrompts, "nobody was asked for what the disconnect had forgotten");

		await using RemoteSessionLease later = await sessions.LeaseTransferAsync(target, Token);

		Assert.AreEqual(RemoteSessionState.Connected, later.Session.State, "the place was given back, and the login starts again");
		Assert.HasCount(2, harness.Interaction.PassphrasePrompts, "the new login asks for the passphrase again");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_transfer_connection_that_is_made_while_the_login_is_closed_is_closed_again_and_gives_its_place_back()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		(RemoteTarget target, _) = await TargetAsync(sshd, harness);
		await using RemoteSessions sessions = new(harness.Connector, new RemoteSessionsOptions { MaxTransferSessions = 1 });
		await using RemoteSessionLease shared = await sessions.LeaseBrowsingAsync(target, Token);

		TaskCompletionSource<IRemoteFileSession> connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource proceed = new(TaskCreationOptions.RunContinuationsAsynchronously);
		sessions.AfterConnected = async session =>
		{
			connected.TrySetResult(session);
			await proceed.Task;
		};

		Task<RemoteSessionLease> leasing = sessions.LeaseTransferAsync(target, Token).AsTask();
		IRemoteFileSession opened = await connected.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);

		Assert.IsTrue(await sessions.DisconnectAsync(target));
		proceed.SetResult();

		await Assert.ThrowsAsync<OperationCanceledException>(() => leasing);
		Assert.AreEqual(RemoteSessionState.Closed, opened.State, "the connection that nobody wants was closed");
		Assert.IsEmpty(sessions.GetLogins());

		sessions.AfterConnected = null;
		await using RemoteSessionLease again = await sessions.LeaseTransferAsync(target, Token);

		Assert.AreEqual(RemoteSessionState.Connected, again.Session.State, "the only place was given back");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_transfer_session_that_was_lost_before_anybody_watched_it_is_reported()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		await using LinkSimulator link = LinkSimulator.Start(sshd.Port);
		Harness harness = new();
		RemoteTarget target = await LinkedTargetAsync(sshd, link, harness);
		await using RemoteSessions sessions = new(harness.Connector);
		await using RemoteSessionLease shared = await sessions.LeaseBrowsingAsync(target, Token);

		List<RemoteSessionLostEventArgs> events = [];
		sessions.SessionLost += (_, e) =>
		{
			lock (events)
				events.Add(e);
		};
		sessions.AfterConnected = async session =>
		{
			link.CutConnections();
			await WaitUntilAsync(() => session.State is not RemoteSessionState.Connected, "the cut connection was not noticed");
		};

		await using RemoteSessionLease transfer = await sessions.LeaseTransferAsync(target, Token);

		Assert.AreNotEqual(RemoteSessionState.Connected, transfer.Session.State, "the lease is given out, and its operations fail");
		await WaitUntilAsync(() =>
		{
			lock (events)
				return events.Any(e => e.IsTransfer);
		}, "a transfer session that was lost on arrival was not reported");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Logins_that_differ_only_in_the_case_of_the_user_name_are_different_logins()
	{
		int closedPort = TestPorts.GetFreeTcpPort();
		Harness harness = new();
		await harness.HostKeys.AddAsync(new TrustedHostKey(new HostEndpoint("127.0.0.1", closedPort), TestKeys.Key(), Harness.Now), Token);
		using CountdownEvent asked = new(2);
		using ManualResetEventSlim release = new(false);
		harness.Interaction.OnPassword = _ =>
		{
			asked.Signal();
			release.Wait(TimeSpan.FromSeconds(30));

			return null;
		};
		await using RemoteSessions sessions = new(harness.Connector);
		RemoteTarget alice = RemoteTarget.ForUrl(RemoteUrl.CreateSftp("127.0.0.1", closedPort, "Alice"));
		RemoteTarget lowerAlice = RemoteTarget.ForUrl(RemoteUrl.CreateSftp("127.0.0.1", closedPort, "alice"));

		// The scripted question blocks the thread that asks it, and nothing before it is asynchronous: start each lease on a thread of its own.
		Task<RemoteSessionLease> first = Task.Run(() => sessions.LeaseBrowsingAsync(alice, Token).AsTask(), Token);
		Task<RemoteSessionLease> second = Task.Run(() => sessions.LeaseBrowsingAsync(lowerAlice, Token).AsTask(), Token);

		Assert.IsTrue(asked.Wait(TimeSpan.FromSeconds(30), Token), "each login asks for its own password");
		Assert.HasCount(2, sessions.GetLogins());

		release.Set();
		await Assert.ThrowsAsync<Exception>(() => first);
		await Assert.ThrowsAsync<Exception>(() => second);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_lost_connection_is_reported_apart_for_the_shared_session_and_for_the_session_of_a_transfer()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		await using LinkSimulator link = LinkSimulator.Start(sshd.Port);
		Harness harness = new();
		RemoteTarget target = await LinkedTargetAsync(sshd, link, harness);
		await using RemoteSessions sessions = new(harness.Connector);

		List<RemoteSessionLostEventArgs> events = [];
		sessions.SessionLost += (_, e) =>
		{
			lock (events)
				events.Add(e);
		};

		RemoteSessionLease browsing = await sessions.LeaseBrowsingAsync(target, Token);
		IRemoteFileSession sharedSession = browsing.Session;
		await browsing.DisposeAsync();

		RemoteSessionLease transfer = await sessions.LeaseTransferAsync(target, Token);
		IRemoteFileSession transferSession = transfer.Session;

		link.CutConnections();

		await WaitUntilAsync(() => transferSession.State is RemoteSessionState.Faulted, "the transfer session never noticed the loss");
		await WaitUntilAsync(() => sharedSession.State is RemoteSessionState.Closed, "the shared session that nobody holds was not closed after it was lost");
		await WaitUntilAsync(() =>
		{
			lock (events)
				return events.Count >= 2;
		}, "the shared session and the transfer session should both have been reported");

		lock (events)
		{
			Assert.AreEqual(1, events.Count(e => e.IsTransfer), "one transfer session was lost");
			Assert.AreEqual(1, events.Count(e => !e.IsTransfer), "and the shared one");
		}

		await transfer.DisposeAsync();
		Assert.AreEqual(RemoteSessionState.Closed, transferSession.State);

		await using RemoteSessionLease shared = await sessions.LeaseBrowsingAsync(target, Token);
		Assert.AreEqual(RemoteSessionState.Connected, shared.Session.State, "the next lease of the login connects again");
	}

	// ---- What is remembered, and what a disconnect forgets ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_passphrase_that_was_typed_is_asked_for_once_for_all_the_sessions_of_the_login()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		harness.Interaction.OnPassphrase = _ => sshd.Passphrase;
		(RemoteTarget target, _) = await TargetAsync(sshd, harness, context => context.Base with { PrivateKeyPath = sshd.PassphraseProtectedClientKeyPath });
		await using RemoteSessions sessions = new(harness.Connector);

		await using RemoteSessionLease shared = await sessions.LeaseBrowsingAsync(target, Token);
		Assert.HasCount(1, harness.Interaction.PassphrasePrompts);

		await using RemoteSessionLease firstTransfer = await sessions.LeaseTransferAsync(target, Token);
		await using RemoteSessionLease secondTransfer = await sessions.LeaseTransferAsync(target, Token);

		Assert.HasCount(1, harness.Interaction.PassphrasePrompts, "the sessions for the transfers asked nobody");
		Assert.AreEqual(RemoteSessionState.Connected, firstTransfer.Session.State);
		Assert.AreEqual(RemoteSessionState.Connected, secondTransfer.Session.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Disconnecting_closes_every_session_forgets_the_secrets_and_the_next_lease_asks_again()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		harness.Interaction.OnPassphrase = _ => sshd.Passphrase;
		(RemoteTarget target, _) = await TargetAsync(sshd, harness, context => context.Base with { PrivateKeyPath = sshd.PassphraseProtectedClientKeyPath });
		await using RemoteSessions sessions = new(harness.Connector);

		RemoteSessionLease shared = await sessions.LeaseBrowsingAsync(target, Token);
		RemoteSessionLease transfer = await sessions.LeaseTransferAsync(target, Token);
		IRemoteFileSession sharedSession = shared.Session;
		IRemoteFileSession transferSession = transfer.Session;

		Assert.IsTrue(await sessions.DisconnectAsync(target));

		Assert.AreEqual(RemoteSessionState.Closed, sharedSession.State);
		Assert.AreEqual(RemoteSessionState.Closed, transferSession.State);
		Assert.IsEmpty(sessions.GetLogins());
		Assert.IsFalse(await sessions.DisconnectAsync(target), "nothing was left to close");

		await transfer.DisposeAsync();
		await shared.DisposeAsync();

		await using RemoteSessionLease again = await sessions.LeaseBrowsingAsync(target, Token);

		Assert.HasCount(2, harness.Interaction.PassphrasePrompts, "what was typed was forgotten with the login");
		Assert.AreEqual(RemoteSessionState.Connected, again.Session.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Disconnecting_and_disposing_empty_the_cache_that_held_what_was_typed_and_not_only_replace_it()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		harness.Interaction.OnPassphrase = _ => sshd.Passphrase;
		(RemoteTarget target, _) = await TargetAsync(sshd, harness, context => context.Base with { PrivateKeyPath = sshd.PassphraseProtectedClientKeyPath });
		RemoteSessions sessions = new(harness.Connector);

		RemoteSessionLease first = await sessions.LeaseBrowsingAsync(target, Token);
		await first.DisposeAsync();

		RemoteCredentialCache afterFirstLogin = sessions.CredentialsOf(target) ?? throw new AssertFailedException("The login is not known.");
		Assert.IsFalse(afterFirstLogin.IsEmpty, "the passphrase that was typed is remembered for the next connection of the login");

		Assert.IsTrue(await sessions.DisconnectAsync(target));

		Assert.IsTrue(afterFirstLogin.IsEmpty, "what the closed login held is emptied, so that nothing that still holds the cache keeps it");
		RemoteCredentialCache afterDisconnect = sessions.CredentialsOf(target) ?? throw new AssertFailedException("The login is not known.");
		Assert.AreNotSame(afterFirstLogin, afterDisconnect);
		Assert.IsTrue(afterDisconnect.IsEmpty);

		RemoteSessionLease second = await sessions.LeaseBrowsingAsync(target, Token);
		await second.DisposeAsync();

		RemoteCredentialCache afterSecondLogin = sessions.CredentialsOf(target) ?? throw new AssertFailedException("The login is not known.");
		Assert.IsFalse(afterSecondLogin.IsEmpty, "typed again, because the first was forgotten");

		await sessions.DisposeAsync();

		Assert.IsTrue(afterSecondLogin.IsEmpty, "ending the registry empties what every login held");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task What_a_connection_remembers_after_its_login_was_closed_is_not_kept_for_the_next_one()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		harness.Interaction.OnPassphrase = _ => sshd.Passphrase;
		(RemoteTarget target, _) = await TargetAsync(sshd, harness, context => context.Base with { PrivateKeyPath = sshd.PassphraseProtectedClientKeyPath });
		await using RemoteSessions sessions = new(harness.Connector);

		// The connection is open and the passphrase was accepted; the connector is about to remember it. The person closes the login in that moment.
		bool closeOnce = true;
		harness.Connector.AfterSessionOpened = async _ =>
		{
			if (!closeOnce)
				return;

			closeOnce = false;
			Assert.IsTrue(await sessions.DisconnectAsync(target), "a connection that is being made counts");
		};

		await Assert.ThrowsAsync<OperationCanceledException>(async () => await sessions.LeaseBrowsingAsync(target, Token));
		Assert.HasCount(1, harness.Interaction.PassphrasePrompts);
		Assert.IsEmpty(sessions.GetLogins());

		await using RemoteSessionLease again = await sessions.LeaseBrowsingAsync(target, Token);

		Assert.HasCount(2, harness.Interaction.PassphrasePrompts, "what was typed for a login that was closed in the meantime was not kept");
		Assert.AreEqual(RemoteSessionState.Connected, again.Session.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Disconnecting_a_login_that_was_never_used_does_nothing()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		(RemoteTarget target, _) = await TargetAsync(sshd, harness);
		await using RemoteSessions sessions = new(harness.Connector);

		Assert.IsFalse(await sessions.DisconnectAsync(target));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Disconnecting_while_a_connection_is_being_made_stops_it_and_nobody_gets_a_session()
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
		await using RemoteSessions sessions = new(harness.Connector);

		Task<RemoteSessionLease> leasing = sessions.LeaseBrowsingAsync(target, Token).AsTask();
		Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(30)));

		RemoteLoginInfo connecting = Assert.ContainsSingle(sessions.GetLogins());
		Assert.IsTrue(connecting.Connecting);
		Assert.IsFalse(connecting.SharedSessionOpen);

		Assert.IsTrue(await sessions.DisconnectAsync(target), "a connection that is being made counts");
		release.Set();

		await Assert.ThrowsAsync<OperationCanceledException>(() => leasing);
		Assert.IsEmpty(sessions.GetLogins());
		Assert.AreEqual(0, Accepted(sshd), "no login reached the server");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_connection_that_is_made_while_the_login_is_closed_is_closed_again_and_nobody_gets_it()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		(RemoteTarget target, _) = await TargetAsync(sshd, harness);
		await using RemoteSessions sessions = new(harness.Connector);

		TaskCompletionSource<IRemoteFileSession> connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource proceed = new(TaskCreationOptions.RunContinuationsAsynchronously);
		sessions.AfterConnected = async session =>
		{
			connected.TrySetResult(session);
			await proceed.Task;
		};

		Task<RemoteSessionLease> leasing = sessions.LeaseBrowsingAsync(target, Token).AsTask();
		IRemoteFileSession opened = await connected.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);

		Assert.IsTrue(await sessions.DisconnectAsync(target));
		proceed.SetResult();

		await Assert.ThrowsAsync<OperationCanceledException>(() => leasing);
		Assert.AreEqual(RemoteSessionState.Closed, opened.State, "the connection that nobody wants was closed");
		Assert.IsEmpty(sessions.GetLogins());

		sessions.AfterConnected = null;
		await using RemoteSessionLease later = await sessions.LeaseBrowsingAsync(target, Token);
		Assert.AreEqual(RemoteSessionState.Connected, later.Session.State);
	}

	// ---- The end ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Disposing_closes_everything_and_later_calls_fail()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		(RemoteTarget target, _) = await TargetAsync(sshd, harness);
		RemoteSessions sessions = new(harness.Connector);

		RemoteSessionLease shared = await sessions.LeaseBrowsingAsync(target, Token);
		RemoteSessionLease transfer = await sessions.LeaseTransferAsync(target, Token);
		IRemoteFileSession sharedSession = shared.Session;
		IRemoteFileSession transferSession = transfer.Session;

		await sessions.DisposeAsync();

		Assert.AreEqual(RemoteSessionState.Closed, sharedSession.State);
		Assert.AreEqual(RemoteSessionState.Closed, transferSession.State);
		await Assert.ThrowsAsync<ObjectDisposedException>(async () => await sessions.LeaseBrowsingAsync(target, Token));
		await Assert.ThrowsAsync<ObjectDisposedException>(async () => await sessions.LeaseTransferAsync(target, Token));
		Assert.IsFalse(await sessions.DisconnectAsync(target));

		await sessions.DisposeAsync();
		await transfer.DisposeAsync();
		await shared.DisposeAsync();
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Disposing_while_a_connection_is_being_made_stops_it()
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

		Task<RemoteSessionLease> leasing = sessions.LeaseBrowsingAsync(target, Token).AsTask();
		Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(30)));

		Task disposing = sessions.DisposeAsync().AsTask();
		release.Set();
		await disposing.WaitAsync(TimeSpan.FromSeconds(30), Token);

		await Assert.ThrowsAsync<OperationCanceledException>(() => leasing);
		Assert.AreEqual(0, Accepted(sshd), "no login reached the server");
	}

	// ---- Arguments ----

	[TestMethod]
	public async Task Arguments_and_options_are_checked()
	{
		Harness harness = new();
		await using RemoteSessions sessions = new(harness.Connector);

		Assert.Throws<ArgumentNullException>(() => new RemoteSessions(null!));
		Assert.Throws<ArgumentOutOfRangeException>(() => new RemoteSessions(harness.Connector, new RemoteSessionsOptions { MaxTransferSessions = 0 }));
		Assert.Throws<ArgumentOutOfRangeException>(() => new RemoteSessions(harness.Connector, new RemoteSessionsOptions { MaxTransferSessions = RemoteSessions.MaxTransferSessionsLimit + 1 }));
		await using RemoteSessions smallest = new(harness.Connector, new RemoteSessionsOptions { MaxTransferSessions = 1 });
		await using RemoteSessions largest = new(harness.Connector, new RemoteSessionsOptions { MaxTransferSessions = RemoteSessions.MaxTransferSessionsLimit });

		await Assert.ThrowsAsync<ArgumentNullException>(async () => await sessions.LeaseBrowsingAsync(null!, Token));
		await Assert.ThrowsAsync<ArgumentNullException>(async () => await sessions.LeaseTransferAsync(null!, Token));
		await Assert.ThrowsAsync<ArgumentNullException>(async () => await sessions.DisconnectAsync(null!));
	}

	[TestMethod]
	public void The_defaults_are_the_documented_ones()
	{
		RemoteSessionsOptions options = new();

		Assert.AreEqual(3, RemoteSessions.DefaultMaxTransferSessions);
		Assert.AreEqual(RemoteSessions.DefaultMaxTransferSessions, options.MaxTransferSessions);
		Assert.AreEqual(16, RemoteSessions.MaxTransferSessionsLimit);
		Assert.IsNull(options.Sftp);
	}

	[TestMethod]
	public async Task A_login_that_cannot_be_reached_is_reported_and_leaves_nothing_behind()
	{
		Harness harness = new();
		RemoteTarget target = RemoteTarget.ForUrl(RemoteUrl.CreateSftp("127.0.0.1", TestPorts.GetFreeTcpPort(), "someone"));
		await using RemoteSessions sessions = new(harness.Connector);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(async () => await sessions.LeaseBrowsingAsync(target, Token));

		Assert.AreEqual(RemoteConnectionFailure.ConnectionFailed, failure.Reason);
		Assert.IsEmpty(sessions.GetLogins());
	}
}
