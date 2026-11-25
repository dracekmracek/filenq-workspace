// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.Certificates;
using FilenQ.Connections.HostKeys;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Remote;
using FilenQ.Terminal;
using Files.App.Workspace.Hosts;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using Windows.Storage;

namespace Files.App.Workspace.Remote
{
	/// <summary>
	/// The one set of remote connections of this process, created on first use: the files of trusted host keys and of trusted certificates, the secret store, the
	/// connector that asks the person what it needs, and the registry of open sessions that browsing, operations and transfers share. Everything that talks to a
	/// server goes through here, so that a server is connected once, asked about once, and a failure is told once.
	/// </summary>
	internal static class RemoteSessionService
	{
		private const string FolderName = "FilenQ";

		private const string HostKeyFileName = "known-hosts.json";

		private const string CertificateFileName = "trusted-certificates.json";

		private const string WorkFolderName = "work";

		/// <summary>A copy of a server file that was not removed by the one that made it (the program ended, or was ended) is stale after this long.</summary>
		private static readonly TimeSpan StaleWork = TimeSpan.FromHours(24);

		/// <summary>How long a failure answers every further request of the same login: the burst of calls that one navigation makes.</summary>
		private static readonly TimeSpan FailureWindow = TimeSpan.FromSeconds(3);

		private static readonly Lazy<Services> Shared = new(Create, LazyThreadSafetyMode.ExecutionAndPublication);

		/// <summary>The login that an address stands for, by the address without its path; cleared when the host profiles change.</summary>
		private static readonly ConcurrentDictionary<string, RemoteTarget> Targets = new(StringComparer.Ordinal);

		/// <summary>
		/// Leases the shared session of the login that <paramref name="address"/> names, connecting (and asking) when it is not open. A failure is
		/// remembered for a moment: the next requests of the same login get it without another attempt.
		/// </summary>
		public static ValueTask<RemoteSessionLease> LeaseBrowsingAsync(RemoteUrl address, CancellationToken cancellationToken)
			=> LeaseAsync(address, static (sessions, target, token) => sessions.LeaseBrowsingAsync(target, token), cancellationToken);

		/// <summary>Leases a session of the login that is kept for transfers; failures are told and remembered as for <see cref="LeaseBrowsingAsync"/>.</summary>
		public static ValueTask<RemoteSessionLease> LeaseTransferAsync(RemoteUrl address, CancellationToken cancellationToken)
			=> LeaseAsync(address, static (sessions, target, token) => sessions.LeaseTransferAsync(target, token), cancellationToken);

		/// <summary>
		/// Leases a session of the login that is kept for transfers, for a login that is already known (the one that an edit of a file belongs to); failures are told and
		/// remembered as for <see cref="LeaseBrowsingAsync"/>.
		/// </summary>
		public static ValueTask<RemoteSessionLease> LeaseTransferAsync(RemoteTarget target, CancellationToken cancellationToken)
			=> LeaseAsync(target, static (sessions, login, token) => sessions.LeaseTransferAsync(login, token), cancellationToken);

		/// <summary>
		/// Opens a terminal on a login of a saved host, asking what the connection needs (the key of a server that is not known yet, the account, the password). The caller owns
		/// the session. A terminal is its own connection: it shares no session with the files of the login, and a failure is not remembered for other requests, because the person
		/// asked for this terminal and asking again is an answer. A failure is thrown, for the caller to show where the terminal would have been.
		/// </summary>
		public static Task<SshTerminalSession> ConnectTerminalAsync(HostProfile profile, SshEndpoint login, TerminalSize size, CancellationToken cancellationToken)
			=> Shared.Value.Connector.ConnectTerminalAsync(profile, login, size, cancellationToken: cancellationToken);

		/// <summary>
		/// The connector of the process, for what makes its own connections through it (a SQL window forwards its database connection through an SSH login of a host). It asks the
		/// person about host keys and passwords through <see cref="RemoteInteraction"/>, like every other connection.
		/// </summary>
		public static RemoteConnector Connector
			=> Shared.Value.Connector;

		/// <summary>
		/// The host keys that this computer trusts, the file that every connection of the process asks. For what adds keys that a person has seen the fingerprints of (the import of a
		/// known_hosts file); a connection never adds one on its own.
		/// </summary>
		public static IHostKeyStore HostKeys
			=> Shared.Value.HostKeys;

		/// <summary>The login that <paramref name="address"/> stands for: the profile whose address it is, or an ad-hoc login to the server.</summary>
		public static ValueTask<RemoteTarget> ResolveAsync(RemoteUrl address, CancellationToken cancellationToken)
			=> ResolveTargetAsync(address, cancellationToken);

		/// <summary>The folder for the copies of server files that wait to be read, or to be sent on; its stale folders were removed when the service started.</summary>
		public static WorkArea WorkArea
			=> Shared.Value.WorkArea;

		private static async ValueTask<RemoteSessionLease> LeaseAsync(
			RemoteUrl address,
			Func<RemoteSessions, RemoteTarget, CancellationToken, ValueTask<RemoteSessionLease>> lease,
			CancellationToken cancellationToken)
			=> await LeaseAsync(await ResolveTargetAsync(address, cancellationToken), lease, cancellationToken);

		private static async ValueTask<RemoteSessionLease> LeaseAsync(
			RemoteTarget target,
			Func<RemoteSessions, RemoteTarget, CancellationToken, ValueTask<RemoteSessionLease>> lease,
			CancellationToken cancellationToken)
		{
			var services = Shared.Value;

			if (services.Failures.GetRecent(target) is { } recent)
				throw recent;

			try
			{
				return await lease(services.Sessions, target, cancellationToken);
			}
			catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
			{
				// Also a question that the person declined: that is an OperationCanceledException of a token that was not canceled.
				services.Failures.Record(target, ex);

				if (ex is RemoteConnectionException { Reason: RemoteConnectionFailure.AuthenticationFailed, Endpoint: { } endpoint })
					RemoteInteraction.Instance.ForgetUserName(endpoint);

				throw;
			}
		}

		/// <summary>
		/// True when the login that <paramref name="address"/> names has its shared session open, so that a request on it connects nothing and asks nobody anything. For what is
		/// done on its own, such as reading the permissions of the item that was selected: it must not open a password dialog.
		/// </summary>
		public static async ValueTask<bool> IsOpenAsync(RemoteUrl address, CancellationToken cancellationToken)
		{
			var target = await ResolveTargetAsync(address, cancellationToken);

			return Shared.Value.Sessions.GetLogins().Any(login => login.SharedSessionOpen && string.Equals(login.Target.Key, target.Key, StringComparison.Ordinal));
		}

		/// <summary>Lets the next request of a login connect again: the person asked for it (opened or refreshed a folder).</summary>
		public static async ValueTask ForgetFailureAsync(RemoteUrl address, CancellationToken cancellationToken)
		{
			var services = Shared.Value;
			services.Failures.Forget(await ResolveTargetAsync(address, cancellationToken));
		}

		/// <summary>Forgets the key that is trusted for a server, so that the key it presents next is asked about. Returns how many keys were forgotten.</summary>
		public static ValueTask<int> ForgetHostKeyAsync(HostEndpoint endpoint)
			=> Shared.Value.Connector.ForgetHostKeyAsync(endpoint);

		/// <summary>Forgets the certificate that is trusted for an FTPS server, so that the certificate it presents next is asked about. Returns whether there was one.</summary>
		public static ValueTask<bool> ForgetCertificateAsync(HostEndpoint endpoint)
			=> Shared.Value.Connector.ForgetCertificateAsync(endpoint);

		private static async ValueTask<RemoteTarget> ResolveTargetAsync(RemoteUrl address, CancellationToken cancellationToken)
		{
			var key = address.WithPath(null).ToString();

			if (Targets.TryGetValue(key, out var known))
				return known;

			var snapshot = await HostProfileStore.Instance.LoadAsync(cancellationToken);
			var target = RemoteTargets.Resolve(address, snapshot.Profiles);

			Targets[key] = target;

			return target;
		}

		private static Services Create()
		{
			var directory = SystemIO.Path.Combine(ApplicationData.Current.LocalFolder.Path, FolderName);

			var hostKeys = new FileHostKeyStore(SystemIO.Path.Combine(directory, HostKeyFileName), App.Logger);
			var certificates = new FileCertificateStore(SystemIO.Path.Combine(directory, CertificateFileName), App.Logger);
			// A login that goes through a jump host finds it among the saved hosts as they are when the login is connected.
			var connector = new RemoteConnector(
				hostKeys,
				HostProfileStore.Secrets,
				RemoteInteraction.Instance,
				App.Logger,
				profiles: async cancellationToken => (await HostProfileStore.Instance.LoadAsync(cancellationToken)).Profiles,
				certificates: certificates);
			var sessions = new RemoteSessions(connector, logger: App.Logger);
			var workArea = new WorkArea(SystemIO.Path.Combine(directory, WorkFolderName));

			SweepInBackground(workArea);

			// A profile that was changed or removed is no longer what an address stood for.
			HostProfileStore.Instance.Changed += (_, _) => Targets.Clear();

			return new Services(connector, sessions, new RemoteFailureMemory(FailureWindow), workArea, hostKeys);
		}

		/// <summary>Removes the work folders that nothing has touched for a day, off the thread that asked for the service; a failure is logged and costs nothing else.</summary>
		private static void SweepInBackground(WorkArea workArea)
			=> _ = Task.Run(() =>
			{
				try
				{
					var removed = workArea.Sweep(StaleWork);

					if (removed > 0)
						App.Logger.LogInformation("Removed {Count} stale work folders of remote files.", removed);
				}
				catch (Exception ex) when (ex is SystemIO.IOException or UnauthorizedAccessException)
				{
					App.Logger.LogWarning(ex, "Stale work folders of remote files could not be removed.");
				}
			});

		private sealed record Services(RemoteConnector Connector, RemoteSessions Sessions, RemoteFailureMemory Failures, WorkArea WorkArea, IHostKeyStore HostKeys);
	}
}
