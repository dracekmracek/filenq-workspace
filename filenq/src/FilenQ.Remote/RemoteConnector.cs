// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.Agent;
using FilenQ.Connections.Certificates;
using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using FilenQ.Ftp;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Secrets;
using FilenQ.RemoteFiles;
using FilenQ.Sftp;
using FilenQ.Terminal;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilenQ.Remote;

/// <summary>An open SFTP session and the folder to show first. The caller owns the session and disposes it.</summary>
/// <param name="Session">The open session.</param>
/// <param name="StartPath">The folder to show: the one that was asked for when it exists and is a folder, otherwise the folder the server starts in.</param>
/// <param name="StartPathFellBack">True when a folder was asked for (by the profile or by the address) and cannot be shown; the user interface says so.</param>
public sealed record RemoteSftpConnection(SftpSession Session, string StartPath, bool StartPathFellBack);

/// <summary>
/// Turns a profile's SSH endpoint, or an address that was typed, into an open SFTP session or a terminal, and asks the person for what is missing on the
/// way: a user name, a password, a key's passphrase, the answers to the questions of a server that asks them (keyboard-interactive), and whether to trust a server
/// they have not connected to before. Everything the layers below decide stays decided here: a key that has changed is never put to the person as a question,
/// a pinned fingerprint is never overruled, and nothing is sent to a server before its key is trusted.
/// </summary>
/// <remarks>
/// A stored password or passphrase is read from the secret store when the connection needs it, never earlier, and is not kept. When the server refuses
/// a password the person is asked again (up to <see cref="MaxPasswordAttempts"/> passwords in all, the stored one included). A question the person
/// cancels ends the connection with an <see cref="OperationCanceledException"/>, not with an error. The answers to the questions of a server are used for the
/// round that asked and then forgotten, and a login that they did not open is not tried again by itself: a code is good once, so the person connects again.
/// </remarks>
public sealed partial class RemoteConnector
{
	/// <summary>How many passwords the server may refuse (the stored one counts) before the connection is given up.</summary>
	public const int MaxPasswordAttempts = 3;

	/// <summary>
	/// The most that a login which asks questions (keyboard-interactive) may take from the moment the server was heard, the time of the person included (<see cref="SshConnectionOptions.LoginTimeout"/>). The
	/// socket and the key exchange keep the usual 15 seconds, so that a server that does not answer is given up on as soon as it is for any other login. A server has its own limit, often two minutes, and ends the
	/// login when it is over.
	/// </summary>
	public static readonly TimeSpan QuestionsLoginTimeout = TimeSpan.FromMinutes(3);

	private static readonly (LegacySshAlgorithms From, SshLegacyAlgorithms To)[] LegacyMap =
	[
		(LegacySshAlgorithms.DiffieHellmanSha1, SshLegacyAlgorithms.DiffieHellmanSha1),
		(LegacySshAlgorithms.CbcCiphers, SshLegacyAlgorithms.CbcCiphers),
		(LegacySshAlgorithms.TripleDesCbc, SshLegacyAlgorithms.TripleDesCbc),
		(LegacySshAlgorithms.HmacSha1, SshLegacyAlgorithms.HmacSha1),
		(LegacySshAlgorithms.RsaSha1HostKey, SshLegacyAlgorithms.RsaSha1HostKey),
	];

	private readonly IHostKeyStore _hostKeys;
	private readonly ISecretStore _secrets;
	private readonly IRemoteInteraction _interaction;
	private readonly ILogger _logger;
	private readonly TimeProvider _time;
	private readonly Func<CancellationToken, ValueTask<IReadOnlyList<HostProfile>>>? _profiles;
	private readonly ISshAgentTransport? _agent;
	private readonly ICertificateStore _certificates;

	/// <param name="hostKeys">The keys the person trusts. A key becomes trusted only through <see cref="IRemoteInteraction.ConfirmHostKeyAsync"/>.</param>
	/// <param name="secrets">Where the secrets that profiles refer to are kept.</param>
	/// <param name="interaction">Asks the person.</param>
	/// <param name="logger">Receives endpoints, user names, key fingerprints and failure reasons; never a password, a passphrase, a key or the path of a key file.</param>
	/// <param name="timeProvider">The time a key is recorded as trusted; the system time unless a test says otherwise.</param>
	/// <param name="profiles">
	/// The saved hosts as they are now, asked for when a login goes through a jump host: a jump host is another saved login, in this host or in another one, and is found by
	/// the reference that the login keeps. Without it a login that goes through a jump host cannot be connected (<see cref="RemoteConnectionFailure.InvalidProfile"/>).
	/// </param>
	/// <param name="agent">
	/// How the SSH agent of a login that signs in with one is reached. Without it the agent of the session is used, found when a connection needs it (<see cref="SshAgentLocator.Locate"/>:
	/// the socket that <c>SSH_AUTH_SOCK</c> names, on Windows the pipe of the OpenSSH agent); a test gives the agent that it started, so that the agent of the person who runs it is never touched.
	/// </param>
	/// <param name="certificates">
	/// The certificates that the person trusts for FTPS servers. A certificate becomes trusted only through <see cref="IRemoteInteraction.ConfirmCertificateAsync"/>. Without a store what the
	/// person trusts is remembered as long as this connector lives, and the person is asked again after that.
	/// </param>
	public RemoteConnector(
		IHostKeyStore hostKeys,
		ISecretStore secrets,
		IRemoteInteraction interaction,
		ILogger? logger = null,
		TimeProvider? timeProvider = null,
		Func<CancellationToken, ValueTask<IReadOnlyList<HostProfile>>>? profiles = null,
		ISshAgentTransport? agent = null,
		ICertificateStore? certificates = null)
	{
		ArgumentNullException.ThrowIfNull(hostKeys);
		ArgumentNullException.ThrowIfNull(secrets);
		ArgumentNullException.ThrowIfNull(interaction);

		_hostKeys = hostKeys;
		_secrets = secrets;
		_interaction = interaction;
		_logger = logger ?? NullLogger.Instance;
		_time = timeProvider ?? TimeProvider.System;
		_profiles = profiles;
		_agent = agent;
		_certificates = certificates ?? new InMemoryCertificateStore();
	}

	/// <summary>Opens an SFTP session to an SSH endpoint of a profile.</summary>
	/// <exception cref="RemoteConnectionException">The connection could not be made; see <see cref="RemoteConnectionFailure"/>.</exception>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled, or the person canceled a question.</exception>
	public async Task<RemoteSftpConnection> ConnectSftpAsync(HostProfile profile, SshEndpoint endpoint, SftpOptions? options = null, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(profile);
		ArgumentNullException.ThrowIfNull(endpoint);
		cancellationToken.ThrowIfCancellationRequested();

		Plan plan = await CreatePlanAsync(profile, endpoint, withStartFolder: true, cancellationToken).ConfigureAwait(false);

		return await ConnectSftpAsync(plan, options, null, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Opens a terminal on an SSH endpoint of a profile: a shell with a pseudo-terminal of the given size, on a connection of its own. The same questions
	/// are asked and the same rules hold as for <see cref="ConnectSftpAsync(HostProfile, SshEndpoint, SftpOptions?, CancellationToken)"/> (the server's
	/// key is decided first, nothing is sent before it is trusted, a refused password is asked for again), and what the person typed is not kept for another
	/// connection. The caller owns the session and disposes it.
	/// </summary>
	/// <param name="profile">The profile that the endpoint belongs to.</param>
	/// <param name="endpoint">The SSH endpoint to open the terminal on.</param>
	/// <param name="size">The size of the pseudo-terminal when it is opened; the session is resized when its window knows its size.</param>
	/// <param name="options">The settings of the session; the defaults when null.</param>
	/// <param name="cancellationToken">Cancels the connection.</param>
	/// <exception cref="RemoteConnectionException">The connection could not be made, or the server gave no terminal (<see cref="RemoteConnectionFailure.TerminalRefused"/>).</exception>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled, or the person canceled a question.</exception>
	public async Task<SshTerminalSession> ConnectTerminalAsync(HostProfile profile, SshEndpoint endpoint, TerminalSize size, SshTerminalOptions? options = null, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(profile);
		ArgumentNullException.ThrowIfNull(endpoint);
		cancellationToken.ThrowIfCancellationRequested();

		Plan plan = await CreatePlanAsync(profile, endpoint, withStartFolder: false, cancellationToken).ConfigureAwait(false);

		return await ConnectAsync(
			plan,
			null,
			RemoteLog.ConnectingTerminal,
			(connection, token) => SshTerminalSession.ConnectAsync(connection, size, options, token),
			null,
			static (session, _) => Task.FromResult(session),
			cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Opens a local forward through an SSH endpoint of a profile to a service that only the server can reach (a database, say): the tunnel listens on a free port of
	/// this computer's loopback address (<see cref="SshTunnel.LocalEndPoint"/>) and ends at <paramref name="remoteHost"/> and <paramref name="remotePort"/> as the
	/// server sees them. The same questions are asked and the same rules hold as for <see cref="ConnectSftpAsync(HostProfile, SshEndpoint, SftpOptions?, CancellationToken)"/>
	/// (the key of the server is decided first, nothing is sent before it is trusted, a refused password is asked for again), and what the person typed is not kept
	/// for another connection. The caller owns the tunnel and disposes it.
	/// </summary>
	/// <param name="profile">The profile that the endpoint belongs to.</param>
	/// <param name="endpoint">The SSH endpoint to forward through.</param>
	/// <param name="remoteHost">The host the server connects to, as the server sees it.</param>
	/// <param name="remotePort">The port the server connects to.</param>
	/// <param name="cancellationToken">Cancels the connection.</param>
	/// <exception cref="RemoteConnectionException">The connection could not be made, or the local port could not be opened (<see cref="RemoteConnectionFailure.TunnelFailed"/>).</exception>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled, or the person canceled a question.</exception>
	public Task<SshTunnel> ConnectTunnelAsync(HostProfile profile, SshEndpoint endpoint, string remoteHost, int remotePort, CancellationToken cancellationToken = default)
		=> ConnectTunnelAsync(profile, endpoint, remoteHost, remotePort, 0, cancellationToken);

	/// <summary>
	/// Opens a local forward as <see cref="ConnectTunnelAsync(HostProfile, SshEndpoint, string, int, CancellationToken)"/> does, on a port of this computer that the caller chose (a person who
	/// points a program at it needs it to stay the same). The port is on the loopback address, as ever; when another program holds it, the failure is
	/// <see cref="RemoteConnectionFailure.TunnelFailed"/>.
	/// </summary>
	/// <param name="localPort">The port to listen on, 1 to 65535; 0 takes a free one.</param>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="localPort"/> is not between 0 and 65535.</exception>
	public async Task<SshTunnel> ConnectTunnelAsync(HostProfile profile, SshEndpoint endpoint, string remoteHost, int remotePort, int localPort, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(profile);
		ArgumentNullException.ThrowIfNull(endpoint);
		ArgumentException.ThrowIfNullOrWhiteSpace(remoteHost);
		ArgumentOutOfRangeException.ThrowIfLessThan(remotePort, 1);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(remotePort, 65535);
		ArgumentOutOfRangeException.ThrowIfLessThan(localPort, 0);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(localPort, 65535);
		cancellationToken.ThrowIfCancellationRequested();

		Plan plan = await CreatePlanAsync(profile, endpoint, withStartFolder: false, cancellationToken).ConfigureAwait(false);

		return await ConnectAsync(
			plan,
			null,
			(logger, address) => RemoteLog.ConnectingTunnel(logger, address, remoteHost, remotePort),
			(connection, token) => StartTunnelAsync(SshTunnelOptions.From(connection, remoteHost, remotePort, localPort), token),
			null,
			static (tunnel, _) => Task.FromResult(tunnel),
			cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Opens an SFTP session to an address that was typed. There is no profile, so the person is asked for the password (and for the user name when the
	/// address names none); nothing is stored.
	/// </summary>
	/// <exception cref="RemoteConnectionException">The connection could not be made; see <see cref="RemoteConnectionFailure"/>.</exception>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled, or the person canceled a question.</exception>
	public async Task<RemoteSftpConnection> ConnectSftpAsync(RemoteUrl url, SftpOptions? options = null, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(url);
		cancellationToken.ThrowIfCancellationRequested();

		Plan plan = CreatePlan(url, withStartFolder: true);

		return await ConnectSftpAsync(plan, options, null, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Opens a session for <see cref="RemoteSessions"/>, whatever protocol the login speaks: the same questions and the same rules as <see cref="ConnectSftpAsync(HostProfile, SshEndpoint, SftpOptions?, CancellationToken)"/>,
	/// no start folder (the caller navigates itself), and the secrets that the person typed for an earlier connection of the same login are tried before the person is asked again.
	/// </summary>
	internal async Task<IRemoteFileSession> ConnectFilesAsync(RemoteTarget target, RemoteSessionsOptions options, RemoteCredentialCache credentials, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(target);
		ArgumentNullException.ThrowIfNull(options);

		return target.Protocol is RemoteProtocol.Ftp
			? await ConnectFtpSessionAsync(target, options.Ftp, credentials, cancellationToken).ConfigureAwait(false)
			: await ConnectSftpSessionAsync(target, options.Sftp, credentials, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>The SFTP session of a login that speaks SSH, opened as <see cref="ConnectFilesAsync"/> does.</summary>
	internal async Task<SftpSession> ConnectSftpSessionAsync(RemoteTarget target, SftpOptions? options, RemoteCredentialCache credentials, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(target);
		ArgumentNullException.ThrowIfNull(credentials);
		cancellationToken.ThrowIfCancellationRequested();

		Plan plan = target.Url is { } url
			? CreatePlan(url, withStartFolder: false)
			: await CreatePlanAsync(target.Profile!, target.ProfileEndpoint!, withStartFolder: false, cancellationToken).ConfigureAwait(false);

		RemoteSftpConnection connection = await ConnectSftpAsync(plan, options, credentials, cancellationToken).ConfigureAwait(false);

		return connection.Session;
	}

	internal static Plan CreatePlan(HostProfile profile, SshEndpoint endpoint, bool withStartFolder)
	{
		if (!profile.Endpoints.Any(candidate => candidate.Id == endpoint.Id))
			throw new RemoteConnectionException(RemoteConnectionFailure.InvalidProfile, "The endpoint does not belong to the profile.");

		HostEndpoint address = CreateEndpoint(endpoint.Host ?? profile.Address, endpoint.Port);

		if (endpoint.Authentication is SshAuthMethod.PrivateKey && string.IsNullOrWhiteSpace(endpoint.PrivateKeyPath))
			throw new RemoteConnectionException(RemoteConnectionFailure.InvalidProfile, "The endpoint logs in with a private key but names no key file.", address);

		return new Plan
		{
			ProfileName = profile.Name,
			Address = address,
			UserName = string.IsNullOrWhiteSpace(endpoint.UserName) ? null : endpoint.UserName,
			Authentication = endpoint.Authentication,
			Password = Usable(endpoint.Password),
			PrivateKeyPath = endpoint.PrivateKeyPath,
			KeyPassphrase = Usable(endpoint.KeyPassphrase),
			ThenQuestions = endpoint.ThenQuestions,
			Legacy = MapLegacyAlgorithms(endpoint.LegacyAlgorithms, address),
			HostKeyPin = string.IsNullOrWhiteSpace(endpoint.HostKeyPin) ? null : endpoint.HostKeyPin,
			StartFolder = withStartFolder && !string.IsNullOrWhiteSpace(endpoint.DefaultRemoteFolder) ? endpoint.DefaultRemoteFolder : null,
			JumpReference = endpoint.JumpHost is { IsEmpty: false } jump ? jump : null,
		};
	}

	/// <summary>
	/// The plan of an endpoint of a profile with the plans of its jump hosts: the one it goes through, and the one that goes through, as far as the chain
	/// goes. A jump host is found by its reference among the saved hosts as they are now.
	/// </summary>
	private async Task<Plan> CreatePlanAsync(HostProfile profile, SshEndpoint endpoint, bool withStartFolder, CancellationToken cancellationToken)
	{
		Plan plan = CreatePlan(profile, endpoint, withStartFolder);

		if (plan.JumpReference is { } first)
		{
			IReadOnlyList<HostProfile> saved = _profiles is null
				? throw Failure(RemoteConnectionFailure.InvalidProfile, "The login goes through a jump host, and this connection cannot look up saved hosts.", plan.Address)
				: await _profiles(cancellationToken).ConfigureAwait(false);

			HashSet<EndpointRef> seen = [new EndpointRef(profile.Id, endpoint.Id)];
			Plan last = plan;
			EndpointRef? next = first;
			int hops = 0;

			// The chain is checked when a host is saved; a file that was edited by hand, or a host that was removed since, is caught here.
			while (next is { } reference)
			{
				if (++hops > SshConnectionOptions.MaxJumpHosts)
					throw Failure(RemoteConnectionFailure.InvalidProfile, $"The login goes through more than {SshConnectionOptions.MaxJumpHosts} jump hosts.", plan.Address);

				if (!seen.Add(reference))
					throw Failure(RemoteConnectionFailure.InvalidProfile, "The jump hosts of the login form a cycle.", plan.Address);

				HostProfile? jumpProfile = saved.FirstOrDefault(candidate => candidate.Id == reference.ProfileId);
				SshEndpoint? jumpEndpoint = jumpProfile is null ? null : SshLogins.Of(jumpProfile).FirstOrDefault(candidate => candidate.Id == reference.EndpointId);

				if (jumpProfile is null || jumpEndpoint is null)
					throw Failure(RemoteConnectionFailure.InvalidProfile, "A jump host of the login is not among the saved hosts.", plan.Address);

				Plan hop = CreatePlan(jumpProfile, jumpEndpoint, withStartFolder: false);
				hop.Reference = reference;

				last.Via = hop;
				last = hop;
				next = hop.JumpReference;
			}
		}

		return plan;
	}

	internal static Plan CreatePlan(RemoteUrl url, bool withStartFolder)
	{
		if (url.Protocol is not RemoteProtocol.Sftp)
			throw new ArgumentException("The address is not an SFTP address.", nameof(url));

		return new Plan
		{
			ProfileName = null,
			Address = url.Endpoint,
			UserName = url.UserName,
			Authentication = SshAuthMethod.Password,
			StartFolder = withStartFolder ? url.Path : null,
		};
	}

	/// <summary>
	/// Forgets the keys that are trusted for a server, so that the next connection asks again whether to trust what the server presents. This is the one
	/// way to accept a server whose key has changed, and it is for the person to choose, after the administrator confirmed the new fingerprint.
	/// </summary>
	/// <returns>The number of keys that were forgotten.</returns>
	public ValueTask<int> ForgetHostKeyAsync(HostEndpoint endpoint, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(endpoint);

		return _hostKeys.RemoveHostAsync(endpoint, cancellationToken);
	}

	/// <summary>
	/// Forgets the certificate that is trusted for an FTPS server, so that the next connection asks again whether to trust what the server presents. This is the one way to accept a server
	/// whose certificate has changed, and it is for the person to choose, after the administrator confirmed the new fingerprint.
	/// </summary>
	/// <returns><see langword="true"/> when a certificate was forgotten.</returns>
	public ValueTask<bool> ForgetCertificateAsync(HostEndpoint endpoint, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(endpoint);

		return _certificates.RemoveHostAsync(endpoint, cancellationToken);
	}

	/// <summary>Test seam: starts the tunnel of <see cref="ConnectTunnelAsync(HostProfile, SshEndpoint, string, int, int, CancellationToken)"/>. A test makes it fail the way the layer below does, which a real server cannot be made to.</summary>
	internal Func<SshTunnelOptions, CancellationToken, Task<SshTunnel>> StartTunnelAsync { get; set; } = static (options, token) => SshTunnel.StartAsync(options, token);

	/// <summary>Test seam: runs when a connection was opened and before the folder to show is looked at, to make exactly that step fail or be canceled.</summary>
	internal Func<SftpSession, Task>? AfterSessionOpened { get; set; }

	/// <summary>The old algorithms of a profile as the connection knows them. A flag that this version does not know is an error, not something to leave out.</summary>
	internal static SshLegacyAlgorithms MapLegacyAlgorithms(LegacySshAlgorithms flags, HostEndpoint? endpoint = null)
	{
		SshLegacyAlgorithms result = SshLegacyAlgorithms.None;

		foreach ((LegacySshAlgorithms from, SshLegacyAlgorithms to) in LegacyMap)
		{
			if (flags.HasFlag(from))
			{
				result |= to;
				flags &= ~from;
			}
		}

		if (flags is not LegacySshAlgorithms.None)
			throw new RemoteConnectionException(RemoteConnectionFailure.InvalidProfile, "The endpoint asks for an old SSH algorithm that this version does not know.", endpoint);

		return result;
	}

	/// <summary>The path of a key file as the person wrote it: <c>~</c> is the user's folder and <c>%NAME%</c> is an environment variable.</summary>
	internal static string ExpandKeyPath(string path, string userProfile)
	{
		string expanded = path.Trim();

		if (expanded == "~")
			expanded = userProfile;
		else if (expanded.StartsWith("~/", StringComparison.Ordinal) || expanded.StartsWith("~\\", StringComparison.Ordinal))
			expanded = Path.Combine(userProfile, expanded[2..]);

		return Environment.ExpandEnvironmentVariables(expanded);
	}

	/// <summary>The folder to show, given the folder that was asked for and the one the server starts in. Pure.</summary>
	internal static string ResolveRequestedFolder(string requested, string initialDirectory)
	{
		string folder = requested.Trim();

		if (RemotePaths.IsAbsolute(folder))
			return RemotePaths.Normalize(folder);

		if (folder == "~")
			return initialDirectory;

		string relative = folder.StartsWith("~/", StringComparison.Ordinal) ? folder[2..] : folder;
		string joined = initialDirectory.EndsWith('/') ? initialDirectory + relative : $"{initialDirectory}/{relative}";

		return RemotePaths.Normalize(joined);
	}

	private static SecretRef? Usable(SecretRef? reference)
		=> reference is { IsEmpty: false } ? reference : null;

	internal static HostEndpoint CreateEndpoint(string host, int port)
	{
		if (port is < 1 or > 65535 || !HostAddress.TryNormalize(host, out string? normalized, out _))
			throw new RemoteConnectionException(RemoteConnectionFailure.InvalidProfile, "The address or the port of the endpoint is not valid.");

		try
		{
			return new HostEndpoint(normalized, port);
		}
		catch (ArgumentException ex)
		{
			throw new RemoteConnectionException(RemoteConnectionFailure.InvalidProfile, "The address or the port of the endpoint is not valid.", innerException: ex);
		}
	}

	private static RemoteConnectionException Failure(RemoteConnectionFailure reason, string message, HostEndpoint endpoint, Exception? inner = null)
		=> new(reason, message, endpoint, innerException: inner);

	internal static RemoteConnectionException Map(SshConnectionFailedException ex, HostEndpoint endpoint)
	{
		// The failure is about the server that the layer below says, which can be a jump host and not the one that was asked for.
		endpoint = ex.Server ?? endpoint;

		(RemoteConnectionFailure reason, string message) = ex.Reason switch
		{
			SshConnectionFailureReason.AuthenticationFailed => (RemoteConnectionFailure.AuthenticationFailed, $"The server {endpoint} refused the credentials."),
			SshConnectionFailureReason.KeyLoadFailed => (RemoteConnectionFailure.KeyLoadFailed, "The private key could not be used."),
			SshConnectionFailureReason.ConnectTimeout => (RemoteConnectionFailure.ConnectTimeout, $"Connecting to {endpoint} timed out."),
			SshConnectionFailureReason.NoCommonAlgorithm => (RemoteConnectionFailure.NoCommonAlgorithm, $"{endpoint} and this client share no algorithm."),
			SshConnectionFailureReason.ForwardFailed => (RemoteConnectionFailure.JumpHostFailed, ex.Message),

			// The words of these two are the library's: they name the agent, the file that names the key, or the server, and never an address of an agent, a signature or a key.
			SshConnectionFailureReason.AgentUnavailable => (RemoteConnectionFailure.AgentUnavailable, ex.Message),
			SshConnectionFailureReason.TooManyAttempts => (RemoteConnectionFailure.TooManyAttempts, ex.Message),
			_ => (RemoteConnectionFailure.ConnectionFailed, $"Could not connect to {endpoint}."),
		};

		return new RemoteConnectionException(reason, message, endpoint, innerException: ex);
	}

	/// <summary>A terminal that could not be opened on a connection that worked: the server gave none, or did not answer, or the connection was lost on the way.</summary>
	internal static RemoteConnectionException Map(TerminalException ex, HostEndpoint endpoint)
	{
		(RemoteConnectionFailure reason, string message) = ex.Reason switch
		{
			TerminalFailureReason.Refused => (RemoteConnectionFailure.TerminalRefused, $"The server {endpoint} did not start a terminal for this login."),
			TerminalFailureReason.TimedOut => (RemoteConnectionFailure.ConnectTimeout, $"Opening a terminal on {endpoint} timed out."),
			_ => (RemoteConnectionFailure.ConnectionFailed, $"The connection to {endpoint} was lost while the terminal was opened."),
		};

		return new RemoteConnectionException(reason, message, endpoint, innerException: ex);
	}

	private Task<RemoteSftpConnection> ConnectSftpAsync(Plan plan, SftpOptions? sftpOptions, RemoteCredentialCache? credentialCache, CancellationToken cancellationToken)
		=> ConnectAsync(
			plan,
			credentialCache,
			RemoteLog.Connecting,
			(connection, token) => SftpSession.ConnectAsync(connection, sftpOptions, token),
			AfterSessionOpened,
			(session, token) => ResolveStartAsync(session, plan, token),
			cancellationToken);

	/// <summary>
	/// The connection that every kind of session shares: what is checked before anything is sent, the server's identity, the user name, and the loop that
	/// asks for a password again when the server refuses one. What differs is passed in.
	/// </summary>
	/// <param name="plan">What to connect to and how.</param>
	/// <param name="credentialCache">What the person typed for earlier connections of the same login; <see langword="null"/> for none.</param>
	/// <param name="logConnecting">Writes the line that says what is being connected.</param>
	/// <param name="open">Opens the session with the options that carry the answers collected so far.</param>
	/// <param name="afterOpened">Runs when the session was opened and before the server's acceptance is recorded; a test seam.</param>
	/// <param name="complete">Finishes what the caller gets once the credentials are accepted. When it throws, the session is disposed.</param>
	private async Task<TResult> ConnectAsync<TSession, TResult>(
		Plan plan,
		RemoteCredentialCache? credentialCache,
		Action<ILogger, HostEndpoint> logConnecting,
		Func<SshConnectionOptions, CancellationToken, Task<TSession>> open,
		Func<TSession, Task>? afterOpened,
		Func<TSession, CancellationToken, Task<TResult>> complete,
		CancellationToken cancellationToken)
		where TSession : class, IAsyncDisposable
	{
		// The agent of a login is local: whether it can be used does not depend on any server, so it is found out before a server is asked about or contacted.
		for (Plan? step = plan; step is not null; step = step.Via)
			await CheckAgentAsync(step, cancellationToken).ConfigureAwait(false);

		SshJumpRoute? route = await OpenJumpRouteAsync(plan.Via, credentialCache, cancellationToken).ConfigureAwait(false);

		try
		{
			return await ConnectThroughAsync(plan, route, credentialCache, logConnecting, open, afterOpened, complete, cancellationToken).ConfigureAwait(false);
		}
		finally
		{
			// What was opened over the route holds on to it; what was not, ends here with the last handle.
			if (route is not null)
				await route.DisposeAsync().ConfigureAwait(false);
		}
	}

	/// <summary>The agent of a login, and the key that the login names in it, if any. The agent asks the person for whatever it wants to know itself; nothing is asked here, and nothing secret is held.</summary>
	private AgentAuthentication CreateAgentAuthentication(Plan plan)
		=> new(
			_agent,
			logger: _logger,
			keyFile: string.IsNullOrWhiteSpace(plan.PrivateKeyPath) ? null : ExpandKeyPath(plan.PrivateKeyPath, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));

	/// <exception cref="RemoteConnectionException">The login signs in with an agent that cannot be used (<see cref="RemoteConnectionFailure.AgentUnavailable"/>).</exception>
	private async Task CheckAgentAsync(Plan plan, CancellationToken cancellationToken)
	{
		if (plan.Authentication is not SshAuthMethod.Agent)
			return;

		try
		{
			await CreateAgentAuthentication(plan).CheckAsync(cancellationToken).ConfigureAwait(false);
		}
		catch (SshConnectionFailedException ex)
		{
			RemoteConnectionException mapped = Map(ex, plan.Address);
			RemoteLog.Failed(_logger, mapped.Endpoint ?? plan.Address, mapped.Reason);

			throw mapped;
		}
	}

	/// <summary>
	/// Opens the jump hosts of a login one after the other, the outermost first, each with the questions of a login of its own (its key, its user name, its
	/// password), and each through the one before it. What was typed for a jump host is kept for the logins that go through it in the cache of the login.
	/// </summary>
	/// <returns>The route to the last jump host, which the caller disposes; <see langword="null"/> when the login goes straight to its server.</returns>
	private async Task<SshJumpRoute?> OpenJumpRouteAsync(Plan? hop, RemoteCredentialCache? credentialCache, CancellationToken cancellationToken)
	{
		if (hop is null)
			return null;

		RemoteCredentialCache? hopCache = hop.Reference is { } reference ? credentialCache?.ForJumpHost(reference) : null;
		SshJumpRoute? previous = await OpenJumpRouteAsync(hop.Via, hopCache, cancellationToken).ConfigureAwait(false);

		try
		{
			return await ConnectThroughAsync<SshJumpRoute, SshJumpRoute>(
				hop,
				previous,
				hopCache,
				RemoteLog.ConnectingJumpHost,
				static (options, token) => SshJumpRoute.OpenAsync(options, token),
				null,
				static (route, _) => Task.FromResult(route),
				cancellationToken).ConfigureAwait(false);
		}
		finally
		{
			// The route that was opened holds on to this one.
			if (previous is not null)
				await previous.DisposeAsync().ConfigureAwait(false);
		}
	}

	private async Task<TResult> ConnectThroughAsync<TSession, TResult>(
		Plan plan,
		SshJumpRoute? route,
		RemoteCredentialCache? credentialCache,
		Action<ILogger, HostEndpoint> logConnecting,
		Func<SshConnectionOptions, CancellationToken, Task<TSession>> open,
		Func<TSession, Task>? afterOpened,
		Func<TSession, CancellationToken, Task<TResult>> complete,
		CancellationToken cancellationToken)
		where TSession : class, IAsyncDisposable
	{
		HostEndpoint endpoint = plan.Address;

		logConnecting(_logger, endpoint);

		// The server's identity first: nobody is asked for a user name or a password for a server they have not recognised.
		await EnsureHostKeyIsDecidedAsync(plan, route, cancellationToken).ConfigureAwait(false);

		string userName = plan.UserName ?? await AskUserNameAsync(plan.Address, plan.ProfileName, null, cancellationToken).ConfigureAwait(false);
		Credentials credentials = new(this, plan, userName, credentialCache);

		while (true)
		{
			cancellationToken.ThrowIfCancellationRequested();

			TSession? session = null;

			try
			{
				session = await open(credentials.CreateOptions(route), cancellationToken).ConfigureAwait(false);

				if (afterOpened is not null)
					await afterOpened(session).ConfigureAwait(false);

				credentials.Accepted();

				TResult result = await complete(session, cancellationToken).ConfigureAwait(false);

				// Ownership passes to the caller.
				session = null;

				return result;
			}
			catch (SshHostKeyVerificationException ex)
			{
				throw HostKeyFailure(ex);
			}
			catch (SshConnectionFailedException ex) when (credentials.Canceled is not null)
			{
				RemoteLog.CredentialCanceled(_logger, endpoint, credentials.Canceled);

				throw new OperationCanceledException($"The question for the {credentials.Canceled} was canceled.", ex);
			}
			catch (SshConnectionFailedException ex) when (ex.Reason is SshConnectionFailureReason.AuthenticationFailed && credentials.CanAskForPasswordAgain)
			{
				RemoteLog.PasswordRefused(_logger, endpoint, credentials.PasswordsTried);
			}
			catch (SshConnectionFailedException ex)
			{
				RemoteConnectionException mapped = Map(ex, endpoint);
				RemoteLog.Failed(_logger, mapped.Endpoint ?? endpoint, mapped.Reason);

				throw mapped;
			}
			catch (TerminalException ex)
			{
				RemoteConnectionException mapped = Map(ex, endpoint);
				RemoteLog.Failed(_logger, endpoint, mapped.Reason);

				throw mapped;
			}
			catch (SshTunnelException ex)
			{
				throw LoggedFailure(RemoteConnectionFailure.TunnelFailed, $"The login to {endpoint} worked, but the local port for the connection through it could not be opened.", endpoint, ex);
			}
			catch (HostKeyStoreException ex)
			{
				throw LoggedFailure(RemoteConnectionFailure.HostKeyStoreUnusable, "The file of trusted host keys cannot be used, so no server can be trusted.", endpoint, ex);
			}
			catch (SecretStoreException ex)
			{
				throw LoggedFailure(RemoteConnectionFailure.SecretStoreFailed, "A saved password or passphrase could not be read.", endpoint, ex);
			}
			finally
			{
				// Only a session that was opened and then not handed over is left here (it could not be finished, or the call was canceled).
				if (session is not null)
					await session.DisposeAsync().ConfigureAwait(false);
			}
		}
	}

	private RemoteConnectionException LoggedFailure(RemoteConnectionFailure reason, string message, HostEndpoint endpoint, Exception? inner = null)
	{
		RemoteLog.Failed(_logger, endpoint, reason);

		return Failure(reason, message, endpoint, inner);
	}

	/// <param name="beforeAsking">Runs before the person is asked, for what has to be settled first (the identity of the server); <see langword="null"/> for nothing.</param>
	private async Task<string> AskUserNameAsync(HostEndpoint address, string? profileName, Func<CancellationToken, Task>? beforeAsking, CancellationToken cancellationToken)
	{
		if (beforeAsking is not null)
			await beforeAsking(cancellationToken).ConfigureAwait(false);

		string? answer = await _interaction.RequestUserNameAsync(new UserNamePrompt(address, profileName), cancellationToken).ConfigureAwait(false);

		if (answer is null)
		{
			RemoteLog.CredentialCanceled(_logger, address, "user name");

			throw new OperationCanceledException("The question for the user name was canceled.");
		}

		string trimmed = answer.Trim();

		if (trimmed.Length == 0 || trimmed.AsSpan().ContainsAnyInRange('\0', '\u001F'))
			throw Failure(RemoteConnectionFailure.InvalidProfile, "No usable user name was given.", address);

		return trimmed;
	}

	/// <summary>
	/// Settles the server's identity before anything else is asked: a pinned fingerprint decides on its own; a server with trusted keys is checked by the
	/// connection itself; a server that is not known is asked for its key (nothing else is sent) and the person is asked whether to trust it.
	/// </summary>
	private async Task EnsureHostKeyIsDecidedAsync(Plan plan, SshJumpRoute? route, CancellationToken cancellationToken)
	{
		HostEndpoint endpoint = plan.Address;

		if (plan.HostKeyPin is not null)
			return;

		try
		{
			if ((await _hostKeys.GetKeysAsync(endpoint, cancellationToken).ConfigureAwait(false)).Count > 0)
				return;

			HostPublicKey key = await SshHostKeyProbe.FetchAsync(endpoint, route, plan.Legacy, logger: _logger, cancellationToken: cancellationToken).ConfigureAwait(false);

			await AskAboutHostKeyAsync(plan, key, cancellationToken).ConfigureAwait(false);
		}
		catch (SshConnectionFailedException ex)
		{
			RemoteConnectionException mapped = Map(ex, endpoint);
			RemoteLog.Failed(_logger, mapped.Endpoint ?? endpoint, mapped.Reason);

			throw mapped;
		}
		catch (HostKeyStoreException ex)
		{
			throw LoggedFailure(RemoteConnectionFailure.HostKeyStoreUnusable, "The file of trusted host keys cannot be used, so no server can be trusted.", endpoint, ex);
		}
	}

	private async Task AskAboutHostKeyAsync(Plan plan, HostPublicKey key, CancellationToken cancellationToken)
	{
		HostEndpoint endpoint = plan.Address;

		if (!await _interaction.ConfirmHostKeyAsync(new HostKeyPrompt(endpoint, key, plan.ProfileName), cancellationToken).ConfigureAwait(false))
		{
			RemoteLog.HostKeyDeclined(_logger, endpoint, key.KeyType, key.FingerprintSha256);

			throw new RemoteConnectionException(RemoteConnectionFailure.HostKeyDeclined, $"The key of {endpoint} was not trusted.", endpoint, new HostKeyVerdict(HostKeyTrust.UnknownHost, key, []));
		}

		try
		{
			await _hostKeys.AddAsync(new TrustedHostKey(endpoint, key, _time.GetUtcNow()), cancellationToken).ConfigureAwait(false);
		}
		catch (HostKeyConflictException conflict)
		{
			// Somebody trusted another key for this server since it was looked at: it is a changed key now.
			HostKeyVerdict verdict = new(HostKeyTrust.KeyChanged, conflict.Offered, [conflict.Trusted]);
			RemoteLog.HostKeyRefused(_logger, endpoint, verdict.Trust);

			throw new RemoteConnectionException(RemoteConnectionFailure.HostKeyChanged, ChangedMessage(endpoint), endpoint, verdict, conflict);
		}

		RemoteLog.HostKeyTrusted(_logger, endpoint, key.KeyType, key.FingerprintSha256);
	}

	private RemoteConnectionException HostKeyFailure(SshHostKeyVerificationException failure)
	{
		HostEndpoint endpoint = failure.Endpoint;
		HostKeyVerdict verdict = failure.Verdict;
		RemoteLog.HostKeyRefused(_logger, endpoint, verdict.Trust);

		return verdict.Trust switch
		{
			HostKeyTrust.KeyChanged => new RemoteConnectionException(RemoteConnectionFailure.HostKeyChanged, ChangedMessage(endpoint), endpoint, verdict, failure),
			HostKeyTrust.PinMismatch => new RemoteConnectionException(
				RemoteConnectionFailure.HostKeyPinMismatch,
				$"The key of {endpoint} is not the one that the profile pins.",
				endpoint,
				verdict,
				failure),

			// Unknown again after the person trusted the key a moment ago: the store did not keep it.
			_ => new RemoteConnectionException(
				RemoteConnectionFailure.HostKeyStoreUnusable,
				"The trusted key was not found again after it was saved, so the server cannot be trusted.",
				endpoint,
				verdict,
				failure),
		};
	}

	private static string ChangedMessage(HostEndpoint endpoint)
		=> $"The key of {endpoint} has changed. The connection was refused and nothing was sent.";

	/// <summary>Whether a failure of looking at the start folder only means that the folder cannot be shown (it is not there, not allowed, not a folder, or no path a server could take), so that the session is fine.</summary>
	internal static bool IsFolderProblem(Exception failure)
		=> failure is ArgumentException or RemoteFileException { Reason: RemoteFailureReason.NotFound or RemoteFailureReason.PermissionDenied or RemoteFailureReason.NotADirectory or RemoteFailureReason.Failure or RemoteFailureReason.Unsupported };

	/// <summary>The reason to report when the connection was lost, or the server stopped answering, while the start folder was looked at.</summary>
	internal static RemoteConnectionFailure LostConnectionReason(RemoteFailureReason reason)
		=> reason is RemoteFailureReason.OperationTimedOut ? RemoteConnectionFailure.ConnectTimeout : RemoteConnectionFailure.ConnectionFailed;

	private async Task<RemoteSftpConnection> ResolveStartAsync(SftpSession session, Plan plan, CancellationToken cancellationToken)
	{
		RemoteStartFolder start = await ResolveStartAsync(session, plan.Address, plan.StartFolder, cancellationToken).ConfigureAwait(false);

		return new RemoteSftpConnection(session, start.Path, start.FellBack);
	}

	/// <summary>The folder to show first on a session that was opened, whatever it speaks. A server that goes away while it is looked at is a failed connection, not a folder that cannot be shown.</summary>
	private async Task<RemoteStartFolder> ResolveStartAsync(IRemoteFileSession session, HostEndpoint address, string? requested, CancellationToken cancellationToken)
	{
		RemoteStartFolder start;

		try
		{
			start = await RemoteStart.ResolveAsync(session, requested, cancellationToken).ConfigureAwait(false);
		}
		catch (RemoteFileException ex)
		{
			throw LoggedFailure(LostConnectionReason(ex.Reason), $"The connection to {address} was lost.", address, ex);
		}

		if (start.FellBack)
			RemoteLog.StartFolderFellBack(_logger, address);

		return start;
	}

	internal sealed class Plan
	{
		public string? ProfileName { get; init; }

		public required HostEndpoint Address { get; init; }

		public string? UserName { get; init; }

		public required SshAuthMethod Authentication { get; init; }

		public SecretRef? Password { get; init; }

		public string? PrivateKeyPath { get; init; }

		public SecretRef? KeyPassphrase { get; init; }

		/// <summary>The server asks its questions after <see cref="Authentication"/> was accepted (a key and then a code). Not meant with <see cref="SshAuthMethod.KeyboardInteractive"/>, which is questions already.</summary>
		public bool ThenQuestions { get; init; }

		public SshLegacyAlgorithms Legacy { get; init; }

		public string? HostKeyPin { get; init; }

		public string? StartFolder { get; init; }

		/// <summary>The jump host that the endpoint of this plan goes through, as the endpoint names it.</summary>
		public EndpointRef? JumpReference { get; init; }

		/// <summary>The saved login that this plan was made from, for the plan of a jump host; <see langword="null"/> for the login that was asked for.</summary>
		public EndpointRef? Reference { get; set; }

		/// <summary>The plan of the jump host that this login goes through; <see langword="null"/> when it goes straight to its server.</summary>
		public Plan? Via { get; set; }
	}

	/// <summary>The answers one connection has collected so far, and the state of the questions: what was tried, and what the person canceled.</summary>
	internal sealed class Credentials(RemoteConnector owner, Plan plan, string userName, RemoteCredentialCache? cache)
	{
		private string? _lastPassword;
		private PasswordSource _lastPasswordSource;
		private string? _typedPassphrase;
		private string? _lastPassphrase;
		private PasswordSource _lastPassphraseSource;

		public int PasswordsTried { get; private set; }

		/// <summary>The rounds of questions that the server put on this connection and that were passed on to the person, over all the tries.</summary>
		public int QuestionRounds { get; private set; }

		/// <summary>What the person declined to give ("password", "key passphrase" or "login questions"), or <see langword="null"/>.</summary>
		public string? Canceled { get; private set; }

		/// <summary>
		/// Whether a refused password is asked for again. Not once the server has put its questions: a server asks them only after it took the password, so what it refused then was an
		/// answer, and answers are never asked for again.
		/// </summary>
		public bool CanAskForPasswordAgain
			=> plan.Authentication is SshAuthMethod.Password && QuestionRounds == 0 && PasswordsTried < MaxPasswordAttempts;

		/// <summary>Whether the login of this connection puts questions to the person: it is made of them, or the server asks them after the first login.</summary>
		private bool AsksQuestions
			=> plan.Authentication is SshAuthMethod.KeyboardInteractive || plan.ThenQuestions;

		public SshConnectionOptions CreateOptions(SshJumpRoute? route)
		{
			SshAuthentication authentication = plan.Authentication switch
			{
				SshAuthMethod.PrivateKey => new PrivateKeyAuthentication(
					ExpandKeyPath(plan.PrivateKeyPath!, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)),
					GetStoredPassphraseAsync,
					RequestPassphraseAsync),

				SshAuthMethod.Agent => owner.CreateAgentAuthentication(plan),
				SshAuthMethod.KeyboardInteractive => new KeyboardInteractiveAuthentication(AnswerQuestionsAsync),
				_ => new PasswordAuthentication(GetPasswordAsync),
			};

			// The questions come after the first login, the order in which a server that asks for both wants them.
			if (plan.ThenQuestions && plan.Authentication is not SshAuthMethod.KeyboardInteractive)
				authentication = new CombinedAuthentication(authentication, new KeyboardInteractiveAuthentication(AnswerQuestionsAsync));

			return new SshConnectionOptions
			{
				Host = plan.Address.Host,
				Port = plan.Address.Port,
				UserName = userName,
				Authentication = authentication,
				LoginTimeout = AsksQuestions ? QuestionsLoginTimeout : null,
				HostKeys = owner._hostKeys,
				PinnedHostKeyFingerprints = plan.HostKeyPin is { } pin ? [pin] : null,
				JumpRoute = route,
				LegacyAlgorithms = plan.Legacy,
				Logger = owner._logger,
			};
		}

		internal async ValueTask<string?> GetPasswordAsync(CancellationToken cancellationToken)
		{
			bool refusedBefore = PasswordsTried > 0;

			if (refusedBefore)
			{
				// What the server just refused is not remembered any longer, wherever it came from.
				if (_lastPasswordSource is PasswordSource.Remembered && _lastPassword is not null)
					cache?.ForgetPassword(_lastPassword);
			}
			else
			{
				// What the person typed for an earlier connection of this login first, then the saved password.
				if (cache?.Password is { } remembered)
				{
					PasswordsTried++;
					_lastPassword = remembered;
					_lastPasswordSource = PasswordSource.Remembered;

					return remembered;
				}

				if (plan.Password is { } reference)
				{
					string? stored = await owner._secrets.GetAsync(reference, cancellationToken).ConfigureAwait(false);

					if (stored is not null)
					{
						PasswordsTried++;
						_lastPassword = stored;
						_lastPasswordSource = PasswordSource.Saved;

						return stored;
					}
				}
			}

			string? typed = await owner._interaction.RequestPasswordAsync(new PasswordPrompt(plan.Address, userName, plan.ProfileName, refusedBefore), cancellationToken).ConfigureAwait(false);

			if (typed is null)
			{
				Canceled = "password";

				return null;
			}

			PasswordsTried++;
			_lastPassword = typed;
			_lastPasswordSource = PasswordSource.Typed;

			return typed;
		}

		/// <summary>
		/// The questions of the server, put to the person one round at a time. What is typed is not kept, not even for the next connection of the login: a code is good once, and a password that a
		/// server asks for as a question is not this layer's to remember.
		/// </summary>
		internal async ValueTask<IReadOnlyList<string>?> AnswerQuestionsAsync(KeyboardInteractiveRequest request, CancellationToken cancellationToken)
		{
			QuestionRounds++;

			IReadOnlyList<string>? answers = await owner._interaction.AnswerQuestionsAsync(new QuestionsPrompt(plan.Address, userName, plan.ProfileName, request), cancellationToken).ConfigureAwait(false);

			if (answers is null)
				Canceled = "login questions";

			return answers;
		}

		internal async ValueTask<string?> GetStoredPassphraseAsync(CancellationToken cancellationToken)
		{
			if (cache?.KeyPassphrase is { } remembered)
			{
				_lastPassphrase = remembered;
				_lastPassphraseSource = PasswordSource.Remembered;

				return remembered;
			}

			if (plan.KeyPassphrase is not { } reference)
				return null;

			string? stored = await owner._secrets.GetAsync(reference, cancellationToken).ConfigureAwait(false);
			_lastPassphrase = stored;
			_lastPassphraseSource = PasswordSource.Saved;

			return stored;
		}

		internal async ValueTask<string?> RequestPassphraseAsync(bool previousWasRefused, CancellationToken cancellationToken)
		{
			if (previousWasRefused && _lastPassphraseSource is PasswordSource.Remembered && _lastPassphrase is not null)
				cache?.ForgetPassphrase(_lastPassphrase);

			string keyFileName = Path.GetFileName(plan.PrivateKeyPath!.Trim());
			string? typed = await owner._interaction.RequestKeyPassphraseAsync(new PassphrasePrompt(plan.Address, keyFileName, plan.ProfileName, previousWasRefused), cancellationToken).ConfigureAwait(false);

			if (typed is null)
			{
				Canceled = "key passphrase";

				return null;
			}

			_typedPassphrase = typed;

			return typed;
		}

		/// <summary>The server accepted the credentials of this connection: what the person typed is kept for the next connection of the login.</summary>
		internal void Accepted()
		{
			if (cache is null)
				return;

			if (_lastPasswordSource is PasswordSource.Typed && _lastPassword is not null)
				cache.RememberPassword(_lastPassword);

			if (_typedPassphrase is not null)
				cache.RememberPassphrase(_typedPassphrase);
		}

		private enum PasswordSource
		{
			None = 0,
			Remembered,
			Saved,
			Typed,
		}
	}
}
