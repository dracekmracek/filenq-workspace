// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using FilenQ.Connections.Ssh;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Secrets;
using FilenQ.Remote;
using FilenQ.Sql.PostgreSql;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilenQ.Databases;

/// <summary>
/// Turns a PostgreSQL endpoint of a host profile into an open <see cref="DatabaseConnection"/>, and asks the person for what is missing on the way: whether to
/// trust an SSH server they have not connected to before (through <see cref="RemoteConnector"/>, with the rules of every other SSH connection) and the password of
/// the database. Everything the layers below decide stays decided here: the certificate of the database is always checked against a name, a key of the SSH server
/// that has changed is never put to the person as a question, and nothing is sent to a server before it has proved who it is.
/// </summary>
/// <remarks>
/// A saved password is read from the secret store when the server asks for one, never earlier, and is not kept beyond the connection. A server that trusts the
/// login asks for none, and then nobody is asked. When the server refuses a password the person is asked again (up to <see cref="MaxPasswordAttempts"/> passwords in
/// all, the saved one included); what was typed is not remembered for another connection. A question that the person cancels ends the connection with an
/// <see cref="OperationCanceledException"/>, not with an error.
/// </remarks>
public sealed class DatabaseConnector : IDatabaseConnector
{
	/// <summary>How many passwords the server may refuse (the saved one counts) before the connection is given up.</summary>
	public const int MaxPasswordAttempts = 3;

	private readonly RemoteConnector _tunnels;
	private readonly ISecretStore _secrets;
	private readonly IDatabaseInteraction _interaction;
	private readonly Func<Guid, HostProfile?> _findProfile;
	private readonly ILogger _logger;

	/// <param name="tunnels">Opens the forward through an SSH server, with its questions.</param>
	/// <param name="secrets">Where the passwords that profiles refer to are kept.</param>
	/// <param name="interaction">Asks the person for a password.</param>
	/// <param name="findProfile">Finds a profile by its identity; the SSH login that an endpoint is forwarded through may be in another profile.</param>
	/// <param name="logger">Receives hosts, ports, database and user names and failure reasons; never a password, a connection string or the path of a file.</param>
	public DatabaseConnector(RemoteConnector tunnels, ISecretStore secrets, IDatabaseInteraction interaction, Func<Guid, HostProfile?> findProfile, ILogger? logger = null)
	{
		ArgumentNullException.ThrowIfNull(tunnels);
		ArgumentNullException.ThrowIfNull(secrets);
		ArgumentNullException.ThrowIfNull(interaction);
		ArgumentNullException.ThrowIfNull(findProfile);

		_tunnels = tunnels;
		_secrets = secrets;
		_interaction = interaction;
		_findProfile = findProfile;
		_logger = logger ?? NullLogger.Instance;
	}

	/// <inheritdoc/>
	async Task<IDatabaseConnection> IDatabaseConnector.ConnectPostgreSqlAsync(HostProfile profile, PostgreSqlEndpoint endpoint, DatabaseConnectOptions? options, CancellationToken cancellationToken)
		=> await ConnectPostgreSqlAsync(profile, endpoint, options, cancellationToken).ConfigureAwait(false);

	/// <summary>Opens a connection to a PostgreSQL endpoint of a profile. The caller owns it and disposes it.</summary>
	/// <exception cref="DatabaseConnectionException">The connection could not be made; see <see cref="DatabaseFailureReason"/>.</exception>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled, or the person canceled a question.</exception>
	public async Task<DatabaseConnection> ConnectPostgreSqlAsync(HostProfile profile, PostgreSqlEndpoint endpoint, DatabaseConnectOptions? options = null, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(profile);
		ArgumentNullException.ThrowIfNull(endpoint);
		cancellationToken.ThrowIfCancellationRequested();

		options ??= new DatabaseConnectOptions();
		options.Validate();

		Plan plan = CreatePlan(profile, endpoint);

		// What can be found wrong without the network is found first: nobody is asked about a server for a connection that cannot be made.
		PostgreSqlTlsTrust trust = plan.RootCertificatePath is { } path
			? await LoadTrustAsync(plan, path, cancellationToken).ConfigureAwait(false)
			: PostgreSqlTlsTrust.SystemStore;

		DatabaseLog.Connecting(_logger, plan.Host, plan.Port, plan.Database, plan.UserName, plan.Tunnel is not null, options.AllowWrites);

		SshTunnel? tunnel = null;

		try
		{
			IPEndPoint? forward = null;

			if (plan.Tunnel is { } route)
			{
				tunnel = await OpenTunnelAsync(plan, route, cancellationToken).ConfigureAwait(false);
				forward = tunnel.LocalEndPoint;
			}

			(PostgreSqlSession session, PostgreSqlServerInfo server) = await OpenSessionAsync(plan, options, trust, forward, cancellationToken).ConfigureAwait(false);
			DatabaseConnection connection = new(plan.Target, options.AllowWrites, server, session, tunnel, _logger);

			// Ownership passes to the connection.
			tunnel = null;

			DatabaseLog.Connected(_logger, plan.Host, plan.Port, plan.Database, server.ServerVersion, server.TlsProtocol);

			return connection;
		}
		finally
		{
			if (tunnel is not null)
				await tunnel.DisposeAsync().ConfigureAwait(false);
		}
	}

	internal Plan CreatePlan(HostProfile profile, PostgreSqlEndpoint endpoint)
	{
		string host = endpoint.Host ?? profile.Address;

		if (!profile.Endpoints.Any(candidate => candidate.Id == endpoint.Id))
			throw Failure(host, endpoint, DatabaseFailureReason.InvalidProfile, "The endpoint does not belong to the profile.");

		if (string.IsNullOrWhiteSpace(endpoint.UserName))
			throw Failure(host, endpoint, DatabaseFailureReason.InvalidProfile, "The database endpoint names no user to log in as.");

		if (string.IsNullOrWhiteSpace(endpoint.Database))
			throw Failure(host, endpoint, DatabaseFailureReason.InvalidProfile, "The database endpoint names no database.");

		if (endpoint.Port is < 1 or > 65535)
			throw Failure(host, endpoint, DatabaseFailureReason.InvalidProfile, "The port of the database endpoint is not between 1 and 65535.");

		TunnelRoute? route = null;

		if (endpoint.Tunnel is { } reference)
		{
			if (reference.IsEmpty)
				throw Failure(host, endpoint, DatabaseFailureReason.InvalidProfile, "The reference to the SSH login that the connection goes through is empty.");

			// The profile that holds the endpoint is looked at first: it may be the one that was passed in and not saved yet.
			HostProfile? owner = reference.ProfileId == profile.Id ? profile : _findProfile(reference.ProfileId);
			SshEndpoint? ssh = owner?.Endpoints.OfType<SshEndpoint>().FirstOrDefault(candidate => candidate.Id == reference.EndpointId);

			if (owner is null || ssh is null)
				throw Failure(host, endpoint, DatabaseFailureReason.InvalidProfile, "The SSH login that the connection goes through no longer exists, or is not an SSH login.");

			route = new TunnelRoute(owner, ssh);
		}

		string tlsName = string.IsNullOrWhiteSpace(endpoint.ServerName) ? host : endpoint.ServerName;

		return new Plan
		{
			Target = new DatabaseTarget(
				profile.Name,
				string.IsNullOrWhiteSpace(endpoint.Name) ? null : endpoint.Name,
				profile.Environment,
				host,
				endpoint.Port,
				endpoint.Database,
				endpoint.UserName,
				route is null ? null : route.Endpoint.Host ?? route.Profile.Address),
			Host = host,
			Port = endpoint.Port,
			TlsName = tlsName,
			Database = endpoint.Database,
			UserName = endpoint.UserName,
			Password = endpoint.Password is { IsEmpty: false } password ? password : null,
			RootCertificatePath = string.IsNullOrWhiteSpace(endpoint.RootCertificatePath) ? null : endpoint.RootCertificatePath,
			Tunnel = route,
		};
	}

	private async Task<PostgreSqlTlsTrust> LoadTrustAsync(Plan plan, string path, CancellationToken cancellationToken)
	{
		try
		{
			return await RootCertificateFile.LoadAsync(path, cancellationToken).ConfigureAwait(false);
		}
		catch (DatabaseConnectionException ex)
		{
			DatabaseLog.Failed(_logger, plan.Host, plan.Port, plan.Database, ex.Reason, null);

			throw;
		}
	}

	private async Task<SshTunnel> OpenTunnelAsync(Plan plan, TunnelRoute route, CancellationToken cancellationToken)
	{
		try
		{
			return await _tunnels.ConnectTunnelAsync(route.Profile, route.Endpoint, plan.Host, plan.Port, cancellationToken).ConfigureAwait(false);
		}
		catch (RemoteConnectionException ex)
		{
			// The words are those of every SSH connection; the reason and the host key are kept in the inner exception.
			DatabaseLog.Failed(_logger, plan.Host, plan.Port, plan.Database, DatabaseFailureReason.TunnelFailed, null);

			throw new DatabaseConnectionException(DatabaseFailureReason.TunnelFailed, ex.Message, innerException: ex);
		}
	}

	private async Task<(PostgreSqlSession Session, PostgreSqlServerInfo Server)> OpenSessionAsync(
		Plan plan,
		DatabaseConnectOptions connect,
		PostgreSqlTlsTrust trust,
		IPEndPoint? forward,
		CancellationToken cancellationToken)
	{
		bool previousWasSaved = false;

		for (int attempt = 1; ; attempt++)
		{
			cancellationToken.ThrowIfCancellationRequested();

			PasswordSource passwords = new(this, plan, attempt, previousWasSaved);
			PostgreSqlSession? session = null;

			try
			{
				session = PostgreSqlSession.Create(new PostgreSqlConnectionOptions
				{
					Host = plan.TlsName,
					Port = plan.Port,
					ConnectEndpoint = forward,

					// A server that is reached by its address, or by a name that its certificate does not list, is dialed as the profile says and
					// verified by the name that the endpoint gives. A forward does the dialing itself, and the SSH server is asked for the address.
					ConnectHost = forward is null && !string.Equals(plan.Host, plan.TlsName, StringComparison.Ordinal) ? plan.Host : null,
					Database = plan.Database,
					UserName = plan.UserName,
					PasswordProvider = passwords.GetAsync,
					TlsTrust = trust,
					AllowWrites = connect.AllowWrites,
					ConnectTimeout = connect.ConnectTimeout,
					MaxConnections = connect.MaxConnections,
					DedicatedConnection = connect.DedicatedConnection,
					Logger = _logger,
				});

				PostgreSqlServerInfo server = await session.ConnectAsync(cancellationToken).ConfigureAwait(false);
				PostgreSqlSession opened = session;

				// Ownership passes to the caller. The provider stays with the session, which asks it again when it opens another connection.
				session = null;

				return (opened, server);
			}
			catch (Exception ex) when (ex is not OperationCanceledException && passwords.Declined)
			{
				DatabaseLog.PasswordDeclined(_logger, plan.Host, plan.Port);

				throw new OperationCanceledException("The question for the password was canceled.", ex);
			}
			catch (OperationCanceledException) when (passwords.Declined)
			{
				DatabaseLog.PasswordDeclined(_logger, plan.Host, plan.Port);

				throw;
			}
			catch (Exception ex) when (passwords.SecretStoreFailure is not null && ex is not OperationCanceledException)
			{
				throw Fail(plan, DatabaseFailureReason.SecretStoreFailed, "A saved password could not be read.", inner: passwords.SecretStoreFailure);
			}
			catch (PostgreSqlException ex) when (ex.Reason is PostgreSqlFailureReason.AuthenticationFailed && passwords.WasAsked && attempt < MaxPasswordAttempts)
			{
				// A password was given and the server refused it: the next attempt asks again. A server that refused without asking for one has nothing to ask about.
				DatabaseLog.PasswordRefused(_logger, plan.Host, plan.Port, attempt);
				previousWasSaved = passwords.UsedSaved;
			}
			catch (PostgreSqlException ex)
			{
				throw Map(plan, ex);
			}
			catch (ArgumentException ex)
			{
				// What the driver's options refuse: a host with a space, a name that is too long.
				throw Fail(plan, DatabaseFailureReason.InvalidProfile, "The endpoint has a value that cannot be used to connect: " + ex.Message, inner: ex);
			}
			finally
			{
				if (session is not null)
					await session.DisposeAsync().ConfigureAwait(false);
			}
		}
	}

	private DatabaseConnectionException Map(Plan plan, PostgreSqlException failure)
	{
		bool tunneled = plan.Tunnel is not null;

		(DatabaseFailureReason reason, string message) = failure.Reason switch
		{
			PostgreSqlFailureReason.TlsVerificationFailed => (
				DatabaseFailureReason.TlsVerificationFailed,
				$"The server could not prove who it is: its certificate is not signed by an authority that is trusted, is not valid for the name {plan.TlsName}, or has expired. Nothing was sent to it."
					+ (plan.RootCertificatePath is null ? " A server with a certificate from an authority of your own needs the file of that authority in the endpoint." : string.Empty)),
			PostgreSqlFailureReason.AuthenticationFailed => (
				DatabaseFailureReason.AuthenticationFailed,
				"The server refused the user name or the password."),
			PostgreSqlFailureReason.Timeout => (
				DatabaseFailureReason.ConnectTimeout,
				$"The database on {plan.Host}:{plan.Port} did not answer in time."),
			PostgreSqlFailureReason.ServerError => (
				DatabaseFailureReason.ServerError,
				failure.Message),
			_ => (
				DatabaseFailureReason.ConnectionFailed,
				tunneled
					? $"The database on {plan.Host}:{plan.Port} did not answer through the SSH server. The address and the port must be the ones that the SSH server sees, and the database must accept connections from it."
					: $"The database server on {plan.Host}:{plan.Port} could not be reached, or it closed the connection."),
		};

		DatabaseLog.Failed(_logger, plan.Host, plan.Port, plan.Database, reason, failure.SqlState);

		return new DatabaseConnectionException(reason, message, failure.SqlState, failure);
	}

	private DatabaseConnectionException Fail(Plan plan, DatabaseFailureReason reason, string message, Exception? inner = null)
	{
		DatabaseLog.Failed(_logger, plan.Host, plan.Port, plan.Database, reason, null);

		return new DatabaseConnectionException(reason, message, innerException: inner);
	}

	private DatabaseConnectionException Failure(string host, PostgreSqlEndpoint endpoint, DatabaseFailureReason reason, string message)
	{
		DatabaseLog.Failed(_logger, host, endpoint.Port, endpoint.Database ?? string.Empty, reason, null);

		return new DatabaseConnectionException(reason, message);
	}

	internal sealed record TunnelRoute(HostProfile Profile, SshEndpoint Endpoint);

	internal sealed class Plan
	{
		public required DatabaseTarget Target { get; init; }

		/// <summary>The server's address, as the profile names it: what is dialed, and what the SSH server is asked to connect to.</summary>
		public required string Host { get; init; }

		public required int Port { get; init; }

		/// <summary>The name that the certificate of the server must carry.</summary>
		public required string TlsName { get; init; }

		public required string Database { get; init; }

		public required string UserName { get; init; }

		public SecretRef? Password { get; init; }

		public string? RootCertificatePath { get; init; }

		public TunnelRoute? Tunnel { get; init; }
	}

	/// <summary>
	/// The password for one attempt, asked for when the server wants one. The first attempt tries the saved password; every later one asks the person. What was
	/// resolved is kept for as long as the attempt's session lives, because the session asks again whenever it opens another connection. It does not serialize
	/// concurrent calls: that happens only when a server starts to ask for a password after the connection was made, and the interaction queues its questions.
	/// </summary>
	private sealed class PasswordSource(DatabaseConnector owner, Plan plan, int attempt, bool previousWasSaved)
	{
		private volatile string? _password;

		/// <summary>The server asked for a password during this attempt.</summary>
		public bool WasAsked { get; private set; }

		/// <summary>The person declined to give one.</summary>
		public bool Declined { get; private set; }

		/// <summary>The password that was given to the server in this attempt was the saved one, and not one that was typed.</summary>
		public bool UsedSaved { get; private set; }

		/// <summary>The secret store could not be read.</summary>
		public SecretStoreException? SecretStoreFailure { get; private set; }

		public async ValueTask<string> GetAsync(CancellationToken cancellationToken)
		{
			if (_password is { } known)
				return known;

			WasAsked = true;

			if (attempt == 1 && plan.Password is { } reference)
			{
				string? stored;

				try
				{
					stored = await owner._secrets.GetAsync(reference, cancellationToken).ConfigureAwait(false);
				}
				catch (SecretStoreException ex)
				{
					SecretStoreFailure = ex;

					throw;
				}

				if (stored is not null)
				{
					_password = stored;
					UsedSaved = true;

					return stored;
				}
			}

			string? typed = await owner._interaction.RequestPasswordAsync(
				new DatabasePasswordPrompt(plan.Host, plan.Port, plan.Database, plan.UserName, plan.Target.ProfileName, PreviousWasRefused: attempt > 1, PreviousWasSaved: previousWasSaved),
				cancellationToken).ConfigureAwait(false);

			if (typed is null)
			{
				Declined = true;

				throw new OperationCanceledException("The question for the password was canceled.");
			}

			_password = typed;

			return typed;
		}
	}
}
