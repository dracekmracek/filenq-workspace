// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.Ftp;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.RemoteFiles;
using FilenQ.TestSupport;

namespace FilenQ.Remote.Tests;

/// <summary>
/// The registry of open sessions with FTP logins against a real FTP server (pyftpdlib) with TLS: one connection and one question about the certificate for concurrent first leases, sessions of
/// their own for transfers that reuse what the person typed and what they approved, a session that was lost and is replaced, and what a disconnect forgets.
/// </summary>
[TestClass]
public sealed class RemoteSessionsFtpTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	private static int Logins(FtpServerFixture server)
		=> server.ReadCommands().Count(static command => command.StartsWith("USER", StringComparison.Ordinal));

	private static async Task WaitUntilAsync(Func<bool> condition, string what)
	{
		for (int attempt = 0; attempt < 300 && !condition(); attempt++)
			await Task.Delay(100);

		Assert.IsTrue(condition(), what);
	}

	// ---- The shared session ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Concurrent_first_leases_share_one_connection_and_one_question_about_the_certificate()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		Harness harness = new();
		harness.Interaction.OnCertificate = _ =>
		{
			Thread.Sleep(300);

			return true;
		};
		(HostProfile profile, FtpEndpoint endpoint) = await FtpTestProfiles.MakeWithSavedPasswordAsync(server, harness);
		RemoteTarget target = RemoteTarget.ForProfile(profile, endpoint);
		await using RemoteSessions sessions = new(harness.Connector, logger: harness.Logger);

		RemoteSessionLease[] leases = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => sessions.LeaseBrowsingAsync(target, Token).AsTask()));

		try
		{
			Assert.AreEqual(1, leases.Select(static lease => lease.Session).Distinct().Count(), "one session for all of them");
			Assert.IsFalse(leases.Any(static lease => lease.IsTransfer));
			Assert.IsTrue(leases.All(lease => lease.Target.Equals(target)));
			Assert.AreEqual(RemoteProtocol.Ftp, leases[0].Session.Protocol);
			Assert.HasCount(1, harness.Interaction.CertificatePrompts, "the person was asked once");
			Assert.AreEqual(1, Logins(server), "and the server saw one login");
			await FtpTestProfiles.AssertWorksAsync(server, leases[0].Session, Token);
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
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		Harness harness = new();
		harness.Interaction.OnCertificate = _ => true;
		(HostProfile profile, FtpEndpoint endpoint) = await FtpTestProfiles.MakeWithSavedPasswordAsync(server, harness);
		RemoteTarget target = RemoteTarget.ForProfile(profile, endpoint);
		await using RemoteSessions sessions = new(harness.Connector);

		RemoteSessionLease first = await sessions.LeaseBrowsingAsync(target, Token);
		IRemoteFileSession session = first.Session;
		await first.DisposeAsync();

		Assert.AreEqual(RemoteSessionState.Connected, session.State);

		await using RemoteSessionLease second = await sessions.LeaseBrowsingAsync(target, Token);

		Assert.AreSame(session, second.Session);
		await FtpTestProfiles.AssertWorksAsync(server, second.Session, Token);
		Assert.AreEqual(1, Logins(server));
		Assert.HasCount(1, harness.Interaction.CertificatePrompts);
	}

	// ---- Sessions for transfers ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_transfer_gets_a_session_of_its_own_and_asks_nobody_for_what_was_answered_already()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		Harness harness = new();
		harness.Interaction.OnCertificate = _ => true;
		harness.Interaction.OnPassword = _ => server.Password;
		(HostProfile profile, FtpEndpoint endpoint) = FtpTestProfiles.Make(server);
		RemoteTarget target = RemoteTarget.ForProfile(profile, endpoint);
		await using RemoteSessions sessions = new(harness.Connector);

		await using RemoteSessionLease shared = await sessions.LeaseBrowsingAsync(target, Token);
		Assert.HasCount(1, harness.Interaction.PasswordPrompts);
		Assert.HasCount(1, harness.Interaction.CertificatePrompts);

		RemoteSessionLease firstTransfer = await sessions.LeaseTransferAsync(target, Token);
		await using RemoteSessionLease secondTransfer = await sessions.LeaseTransferAsync(target, Token);
		IRemoteFileSession transferSession = firstTransfer.Session;

		Assert.IsTrue(firstTransfer.IsTransfer);
		Assert.AreNotSame(shared.Session, transferSession);
		Assert.AreNotSame(firstTransfer.Session, secondTransfer.Session);
		Assert.HasCount(1, harness.Interaction.PasswordPrompts, "the sessions for the transfers asked nobody for the password");
		Assert.HasCount(1, harness.Interaction.CertificatePrompts, "and nobody about the certificate that the person approved");
		Assert.AreEqual(3, Logins(server));
		await FtpTestProfiles.AssertWorksAsync(server, transferSession, Token);
		await FtpTestProfiles.AssertWorksAsync(server, shared.Session, Token);

		RemoteLoginInfo info = Assert.ContainsSingle(sessions.GetLogins());
		Assert.AreEqual(target, info.Target);
		Assert.IsTrue(info.SharedSessionOpen);
		Assert.AreEqual(2, info.TransferSessions);

		await firstTransfer.DisposeAsync();
		await firstTransfer.DisposeAsync();

		Assert.AreEqual(RemoteSessionState.Closed, transferSession.State);
		Assert.AreEqual(RemoteSessionState.Connected, shared.Session.State, "the shared session is not touched");
		Assert.AreEqual(1, Assert.ContainsSingle(sessions.GetLogins()).TransferSessions);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_sessions_of_transfers_are_bounded_and_the_next_one_waits_for_a_session_to_end()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		Harness harness = new();
		harness.Interaction.OnCertificate = _ => true;
		(HostProfile profile, FtpEndpoint endpoint) = await FtpTestProfiles.MakeWithSavedPasswordAsync(server, harness);
		RemoteTarget target = RemoteTarget.ForProfile(profile, endpoint);
		await using RemoteSessions sessions = new(harness.Connector, new RemoteSessionsOptions { MaxTransferSessions = 1 });

		RemoteSessionLease first = await sessions.LeaseTransferAsync(target, Token);
		Task<RemoteSessionLease> second = sessions.LeaseTransferAsync(target, Token).AsTask();

		await Task.Delay(500, Token);
		Assert.IsFalse(second.IsCompleted, "the one place is taken");

		await first.DisposeAsync();
		await using RemoteSessionLease next = await second.WaitAsync(TimeSpan.FromSeconds(30), Token);

		Assert.AreEqual(RemoteSessionState.Connected, next.Session.State);
		await FtpTestProfiles.AssertWorksAsync(server, next.Session, Token);
	}

	// ---- A lost connection ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_session_that_was_lost_is_replaced_by_the_next_lease_and_the_holder_sees_what_happened()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		await using LinkSimulator link = LinkSimulator.Start(server.Port);
		Harness harness = new();
		harness.Interaction.OnCertificate = _ => true;
		(HostProfile profile, FtpEndpoint endpoint) = await FtpTestProfiles.MakeWithSavedPasswordAsync(server, harness, context => context.Base with { Port = link.Port });
		RemoteTarget target = RemoteTarget.ForProfile(profile, endpoint);
		await using RemoteSessions sessions = new(harness.Connector, logger: harness.Logger);

		TaskCompletionSource<RemoteSessionLostEventArgs> lost = new(TaskCreationOptions.RunContinuationsAsynchronously);
		sessions.SessionLost += (_, e) => lost.TrySetResult(e);

		RemoteSessionLease first = await sessions.LeaseBrowsingAsync(target, Token);
		IRemoteFileSession firstSession = first.Session;
		await FtpTestProfiles.AssertWorksAsync(server, firstSession, Token);

		link.CutConnections();

		// An FTP session notices a lost connection when it uses it (the root folder is known without asking the server, so the test asks for a listing).
		RemoteFileException seen = await Assert.ThrowsAsync<RemoteFileException>(() => FtpTestProfiles.ListRootAsync(firstSession, Token));
		Assert.AreEqual(RemoteFailureReason.ConnectionLost, seen.Reason);

		RemoteSessionLostEventArgs args = await lost.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);
		Assert.AreEqual(target, args.Target);
		Assert.IsFalse(args.IsTransfer);
		Assert.AreEqual(RemoteFailureReason.ConnectionLost, args.Exception.Reason);
		Assert.AreEqual(RemoteSessionState.Faulted, firstSession.State, "the holder still has the session that was lost, not a closed one");

		await using RemoteSessionLease second = await sessions.LeaseBrowsingAsync(target, Token);

		Assert.AreNotSame(firstSession, second.Session);
		Assert.AreEqual(RemoteSessionState.Connected, second.Session.State);
		await FtpTestProfiles.AssertWorksAsync(server, second.Session, Token);
		Assert.HasCount(1, harness.Interaction.CertificatePrompts, "the new connection asked nobody about the certificate again");
		Assert.AreEqual(0, harness.Interaction.PasswordPrompts.Count);

		await first.DisposeAsync();
		Assert.AreEqual(RemoteSessionState.Closed, firstSession.State, "closed when the last lease on it ended");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_transfer_session_that_was_lost_is_reported_as_one()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		await using LinkSimulator link = LinkSimulator.Start(server.Port);
		Harness harness = new();
		harness.Interaction.OnCertificate = _ => true;
		(HostProfile profile, FtpEndpoint endpoint) = await FtpTestProfiles.MakeWithSavedPasswordAsync(server, harness, context => context.Base with { Port = link.Port });
		RemoteTarget target = RemoteTarget.ForProfile(profile, endpoint);
		await using RemoteSessions sessions = new(harness.Connector, logger: harness.Logger);

		TaskCompletionSource<RemoteSessionLostEventArgs> lost = new(TaskCreationOptions.RunContinuationsAsynchronously);
		sessions.SessionLost += (_, e) => lost.TrySetResult(e);

		await using RemoteSessionLease transfer = await sessions.LeaseTransferAsync(target, Token);
		await FtpTestProfiles.AssertWorksAsync(server, transfer.Session, Token);

		link.CutConnections();
		await Assert.ThrowsAsync<RemoteFileException>(() => FtpTestProfiles.ListRootAsync(transfer.Session, Token));

		RemoteSessionLostEventArgs args = await lost.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);
		Assert.IsTrue(args.IsTransfer);
		Assert.AreEqual(target, args.Target);
	}

	// ---- Disconnecting, failing, ending ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Disconnecting_closes_every_session_forgets_the_password_and_the_next_lease_asks_for_it_again_but_not_for_the_certificate()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		Harness harness = new();
		harness.Interaction.OnCertificate = _ => true;
		harness.Interaction.OnPassword = _ => server.Password;
		(HostProfile profile, FtpEndpoint endpoint) = FtpTestProfiles.Make(server);
		RemoteTarget target = RemoteTarget.ForProfile(profile, endpoint);
		await using RemoteSessions sessions = new(harness.Connector);

		RemoteSessionLease shared = await sessions.LeaseBrowsingAsync(target, Token);
		RemoteSessionLease transfer = await sessions.LeaseTransferAsync(target, Token);
		IRemoteFileSession sharedSession = shared.Session;
		IRemoteFileSession transferSession = transfer.Session;
		Assert.HasCount(1, harness.Interaction.PasswordPrompts);

		Assert.IsTrue(await sessions.DisconnectAsync(target));

		Assert.AreEqual(RemoteSessionState.Closed, sharedSession.State);
		Assert.AreEqual(RemoteSessionState.Closed, transferSession.State);
		Assert.IsEmpty(sessions.GetLogins());
		await Assert.ThrowsAsync<ObjectDisposedException>(() => FtpTestProfiles.ListRootAsync(sharedSession, Token));

		await using RemoteSessionLease again = await sessions.LeaseBrowsingAsync(target, Token);

		Assert.HasCount(2, harness.Interaction.PasswordPrompts, "what was typed was forgotten with the login");
		Assert.HasCount(1, harness.Interaction.CertificatePrompts, "the certificate that the person approved is not forgotten: it belongs to the server");
		await FtpTestProfiles.AssertWorksAsync(server, again.Session, Token);

		await shared.DisposeAsync();
		await transfer.DisposeAsync();
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_login_that_cannot_be_reached_is_reported_and_leaves_nothing_behind()
	{
		Harness harness = new();
		(HostProfile profile, FtpEndpoint endpoint) = FtpTestProfiles.MakeFor(UnusedPort(), customize: context => context.Base with { Password = context.Secret(FilenQ.Profiles.Secrets.SecretPurpose.Password) });
		await harness.Secrets.SetAsync(endpoint.Password!.Value, "never-sent-password-9c1d", Token);
		RemoteTarget target = RemoteTarget.ForProfile(profile, endpoint);
		await using RemoteSessions sessions = new(harness.Connector, logger: harness.Logger);

		RemoteConnectionException failure = await Assert.ThrowsAsync<RemoteConnectionException>(async () => await sessions.LeaseBrowsingAsync(target, Token));
		RemoteConnectionException transferFailure = await Assert.ThrowsAsync<RemoteConnectionException>(async () => await sessions.LeaseTransferAsync(target, Token));

		Assert.AreEqual(RemoteConnectionFailure.ConnectionFailed, failure.Reason);
		Assert.AreEqual(RemoteConnectionFailure.ConnectionFailed, transferFailure.Reason);
		Assert.IsFalse(sessions.GetLogins().Any(static login => login.SharedSessionOpen || login.TransferSessions > 0));
		Assert.DoesNotContain("never-sent-password", harness.Logger.All, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_certificate_that_the_person_declines_is_not_remembered_and_the_next_lease_asks_again()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		Harness harness = new();
		int answers = 0;
		harness.Interaction.OnCertificate = _ => ++answers > 1;
		(HostProfile profile, FtpEndpoint endpoint) = await FtpTestProfiles.MakeWithSavedPasswordAsync(server, harness);
		RemoteTarget target = RemoteTarget.ForProfile(profile, endpoint);
		await using RemoteSessions sessions = new(harness.Connector);

		RemoteConnectionException declined = await Assert.ThrowsAsync<RemoteConnectionException>(async () => await sessions.LeaseBrowsingAsync(target, Token));

		Assert.AreEqual(RemoteConnectionFailure.CertificateDeclined, declined.Reason);
		Assert.IsFalse(FtpTestProfiles.LoggedIn(server), "nothing was sent to a server whose certificate the person declined");
		Assert.IsEmpty(sessions.GetLogins());

		await using RemoteSessionLease lease = await sessions.LeaseBrowsingAsync(target, Token);

		Assert.HasCount(2, harness.Interaction.CertificatePrompts);
		await FtpTestProfiles.AssertWorksAsync(server, lease.Session, Token);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Disposing_closes_everything_and_later_calls_fail()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		Harness harness = new();
		harness.Interaction.OnCertificate = _ => true;
		(HostProfile profile, FtpEndpoint endpoint) = await FtpTestProfiles.MakeWithSavedPasswordAsync(server, harness);
		RemoteTarget target = RemoteTarget.ForProfile(profile, endpoint);
		RemoteSessions sessions = new(harness.Connector);

		RemoteSessionLease shared = await sessions.LeaseBrowsingAsync(target, Token);
		RemoteSessionLease transfer = await sessions.LeaseTransferAsync(target, Token);
		IRemoteFileSession sharedSession = shared.Session;
		IRemoteFileSession transferSession = transfer.Session;

		await sessions.DisposeAsync();

		Assert.AreEqual(RemoteSessionState.Closed, sharedSession.State);
		Assert.AreEqual(RemoteSessionState.Closed, transferSession.State);
		await Assert.ThrowsAsync<ObjectDisposedException>(async () => await sessions.LeaseBrowsingAsync(target, Token));
		await shared.DisposeAsync();
		await transfer.DisposeAsync();
	}

	// ---- A login that is an address ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_typed_address_is_a_login_of_its_own_whose_answers_the_transfer_sessions_reuse()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		Harness harness = new();
		harness.Interaction.OnCertificate = _ => true;
		harness.Interaction.OnPassword = _ => server.Password;
		RemoteUrl url = RemoteUrl.Create(RemoteUrlScheme.FtpExplicit, FtpServerFixture.Host, server.Port, FtpServerFixture.UserName, "/docs");
		RemoteTarget target = RemoteTargets.Resolve(url, []);
		await using RemoteSessions sessions = new(harness.Connector);

		await using RemoteSessionLease shared = await sessions.LeaseBrowsingAsync(target, Token);
		await using RemoteSessionLease transfer = await sessions.LeaseTransferAsync(target, Token);

		Assert.AreEqual(RemoteProtocol.Ftp, shared.Session.Protocol);
		Assert.AreEqual(RemoteProtocol.Ftp, transfer.Session.Protocol);
		Assert.AreNotSame(shared.Session, transfer.Session);
		Assert.HasCount(1, harness.Interaction.PasswordPrompts, "the transfer session reused the password that was typed");
		Assert.IsNull(harness.Interaction.PasswordPrompts[0].ProfileName, "no saved login is involved");
		Assert.HasCount(1, harness.Interaction.CertificatePrompts, "and the certificate that was approved");
		Assert.AreEqual(2, Logins(server));
		await FtpTestProfiles.AssertWorksAsync(server, shared.Session, Token);
		await FtpTestProfiles.AssertWorksAsync(server, transfer.Session, Token);

		RemoteLoginInfo info = Assert.ContainsSingle(sessions.GetLogins());
		Assert.AreEqual(target, info.Target);
		Assert.AreEqual(target, shared.Target);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_typed_address_of_a_saved_login_is_connected_with_that_login_and_asks_nobody_for_anything()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		using TempDirectory directory = new("authority");
		Harness harness = new();
		(HostProfile profile, FtpEndpoint endpoint) = await FtpTestProfiles.MakeWithSavedPasswordAsync(server, harness, context => context.Base with { RootCertificatePath = FtpTestProfiles.WriteAuthority(server, directory) });
		RemoteUrl url = RemoteUrl.Create(RemoteUrlScheme.FtpExplicit, FtpServerFixture.Host, server.Port, FtpServerFixture.UserName, "/docs");

		RemoteTarget target = RemoteTargets.Resolve(url, [profile]);

		Assert.AreEqual(RemoteTarget.ForProfile(profile, endpoint), target, "the address names the saved login");

		await using RemoteSessions sessions = new(harness.Connector);
		await using RemoteSessionLease lease = await sessions.LeaseBrowsingAsync(target, Token);

		Assert.AreEqual(0, harness.Interaction.Questions, "the saved password and the authority of the saved login were enough");
		await FtpTestProfiles.AssertWorksAsync(server, lease.Session, Token);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_typed_address_with_another_protection_than_the_saved_login_is_not_connected_with_it()
	{
		await using FtpServerFixture server = await FtpTestProfiles.StartAsync();
		using TempDirectory directory = new("authority");
		Harness harness = new();
		(HostProfile profile, FtpEndpoint endpoint) = await FtpTestProfiles.MakeWithSavedPasswordAsync(server, harness, context => context.Base with { RootCertificatePath = FtpTestProfiles.WriteAuthority(server, directory) });
		RemoteUrl implicitTls = RemoteUrl.Create(RemoteUrlScheme.FtpImplicit, FtpServerFixture.Host, server.Port, FtpServerFixture.UserName);

		RemoteTarget target = RemoteTargets.Resolve(implicitTls, [profile]);

		Assert.AreNotEqual(RemoteTarget.ForProfile(profile, endpoint), target, "the saved login asks for explicit TLS and the address for implicit TLS");
		Assert.IsNull(target.Profile);
		Assert.AreEqual(implicitTls, target.Url);
	}

	private static int UnusedPort()
	{
		using System.Net.Sockets.TcpListener listener = new(System.Net.IPAddress.Loopback, 0);
		listener.Start();

		return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
	}
}
