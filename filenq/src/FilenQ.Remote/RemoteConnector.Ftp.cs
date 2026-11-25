// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using FilenQ.Connections.Certificates;
using FilenQ.Connections.HostKeys;
using FilenQ.Ftp;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Secrets;
using FilenQ.RemoteFiles;

namespace FilenQ.Remote;

/// <summary>An open FTP session and the folder to show first. The caller owns the session and disposes it.</summary>
/// <param name="Session">The open session.</param>
/// <param name="StartPath">The folder to show: the one that was asked for when it exists and is a folder, otherwise the folder the server starts in.</param>
/// <param name="StartPathFellBack">True when a folder was asked for (by the profile) and cannot be shown; the user interface says so.</param>
public sealed record RemoteFtpConnection(FtpSession Session, string StartPath, bool StartPathFellBack);

/// <summary>
/// The FTP and FTPS side of the connector: the same promises as for SSH, with the certificate of the server where SSH has its host key. The server's identity is settled before the person is
/// asked for anything, and a certificate is trusted only when the person said so for this server; a certificate that has changed, or that does not match the pin of the login, is a refusal
/// and never a question that "yes" settles. A login that asks for encryption never falls back to plain FTP.
/// </summary>
public sealed partial class RemoteConnector
{
	internal const long MaxRootCertificateFileBytes = 1024 * 1024;
	internal const int MaxRootCertificates = 16;

	/// <summary>The user name of the options of a certificate check, which never sends one: the options of a session want one.</summary>
	private const string UnusedUserName = "-";

	/// <summary>
	/// Opens an FTP session to an FTP endpoint of a profile: the certificate of the server is decided first (a pin of the endpoint decides on its own, and a certificate that this computer
	/// cannot vouch for is put to the person once), then the user name and the password are asked for as far as the endpoint does not hold them, and a password that the server refuses is
	/// asked for again (up to <see cref="MaxPasswordAttempts"/> in all, the saved one included). Nobody is asked for a password before the certificate of the server is decided.
	/// </summary>
	/// <exception cref="RemoteConnectionException">The connection could not be made; see <see cref="RemoteConnectionFailure"/>.</exception>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled, or the person canceled a question.</exception>
	public async Task<RemoteFtpConnection> ConnectFtpAsync(HostProfile profile, FtpEndpoint endpoint, FtpOptions? options = null, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(profile);
		ArgumentNullException.ThrowIfNull(endpoint);
		cancellationToken.ThrowIfCancellationRequested();

		FtpPlan plan = CreateFtpPlan(profile, endpoint, withStartFolder: true);

		return await ConnectFtpAsync(plan, options, null, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Opens an FTP session to an address that was typed. There is no profile, so the person is asked for the password (and for the user name when the address names none); nothing is stored but
	/// a certificate that the person decides to trust. An address that asks for no encryption (<c>ftp-insecure://</c>) names no login that may be used and is refused: plain FTP is only used for a saved login.
	/// </summary>
	/// <exception cref="RemoteConnectionException">The connection could not be made; see <see cref="RemoteConnectionFailure"/>.</exception>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled, or the person canceled a question.</exception>
	public async Task<RemoteFtpConnection> ConnectFtpAsync(RemoteUrl url, FtpOptions? options = null, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(url);
		cancellationToken.ThrowIfCancellationRequested();

		FtpPlan plan = CreateFtpPlan(url, withStartFolder: true);

		return await ConnectFtpAsync(plan, options, null, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>The FTP session of a login, opened as <see cref="ConnectFilesAsync"/> does: no start folder, and the password that the person typed for an earlier connection of the same login is tried first.</summary>
	internal async Task<FtpSession> ConnectFtpSessionAsync(RemoteTarget target, FtpOptions? options, RemoteCredentialCache credentials, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(target);
		ArgumentNullException.ThrowIfNull(credentials);
		cancellationToken.ThrowIfCancellationRequested();

		FtpPlan plan = target.Url is { } url
			? CreateFtpPlan(url, withStartFolder: false)
			: CreateFtpPlan(
				target.Profile ?? throw new InvalidOperationException("A target of an FTP login belongs to a profile or an address."),
				target.ProfileFtpEndpoint ?? throw new InvalidOperationException("This target is not an FTP login."),
				withStartFolder: false);

		RemoteFtpConnection connection = await ConnectFtpAsync(plan, options, credentials, cancellationToken).ConfigureAwait(false);

		return connection.Session;
	}

	internal static FtpPlan CreateFtpPlan(HostProfile profile, FtpEndpoint endpoint, bool withStartFolder)
	{
		if (!profile.Endpoints.Any(candidate => candidate.Id == endpoint.Id))
			throw new RemoteConnectionException(RemoteConnectionFailure.InvalidProfile, "The endpoint does not belong to the profile.");

		HostEndpoint address = CreateEndpoint(endpoint.Host ?? profile.Address, endpoint.Port);

		FtpEncryption encryption = endpoint.Security switch
		{
			FtpSecurity.ExplicitTls => FtpEncryption.Explicit,
			FtpSecurity.ImplicitTls => FtpEncryption.Implicit,
			FtpSecurity.None => FtpEncryption.None,
			_ => throw new RemoteConnectionException(RemoteConnectionFailure.InvalidProfile, "The endpoint asks for a kind of protection that this version does not know.", address),
		};

		string? pin = string.IsNullOrWhiteSpace(endpoint.CertificatePin) ? null : endpoint.CertificatePin.Trim();

		if (pin is not null && !FtpCertificateFingerprint.IsValid(pin))
			throw new RemoteConnectionException(RemoteConnectionFailure.InvalidProfile, "The fingerprint that the endpoint pins is not valid.", address);

		if (pin is not null && encryption is FtpEncryption.None)
			throw new RemoteConnectionException(RemoteConnectionFailure.InvalidProfile, "The endpoint pins a certificate but asks for no encryption.", address);

		return new FtpPlan
		{
			ProfileName = profile.Name,
			Address = address,
			UserName = string.IsNullOrWhiteSpace(endpoint.UserName) ? null : endpoint.UserName,
			Password = Usable(endpoint.Password),
			Encryption = encryption,
			ServerName = string.IsNullOrWhiteSpace(endpoint.ServerName) ? null : endpoint.ServerName.Trim(),
			RootCertificatePath = string.IsNullOrWhiteSpace(endpoint.RootCertificatePath) ? null : endpoint.RootCertificatePath,
			CertificatePin = pin,
			StartFolder = withStartFolder && !string.IsNullOrWhiteSpace(endpoint.DefaultRemoteFolder) ? endpoint.DefaultRemoteFolder : null,
		};
	}

	internal static FtpPlan CreateFtpPlan(RemoteUrl url, bool withStartFolder)
	{
		if (url.Protocol is not RemoteProtocol.Ftp)
			throw new ArgumentException("The address is not an FTP address.", nameof(url));

		FtpEncryption encryption = url.Scheme switch
		{
			RemoteUrlScheme.FtpExplicit => FtpEncryption.Explicit,
			RemoteUrlScheme.FtpImplicit => FtpEncryption.Implicit,
			_ => throw new RemoteConnectionException(
				RemoteConnectionFailure.InvalidProfile,
				"The address asks for no encryption. Plain FTP is only used for a saved login that asks for no encryption; use ftpes:// or ftps://, or save the login.",
				url.Endpoint),
		};

		return new FtpPlan
		{
			ProfileName = null,
			Address = url.Endpoint,
			UserName = url.UserName,
			Password = null,
			Encryption = encryption,
			StartFolder = withStartFolder ? url.Path : null,
		};
	}

	/// <summary>Test seam: runs when a session was opened and before the folder to show is looked at, to make exactly that step fail or be canceled.</summary>
	internal Func<FtpSession, Task>? AfterFtpSessionOpened { get; set; }

	/// <summary>Why an FTP library failure that is not about a certificate ends a connection. The words are this layer's; what the server said is in the inner exception and in nothing else.</summary>
	internal static RemoteConnectionException Map(FtpOperationException ex, HostEndpoint endpoint)
	{
		(RemoteConnectionFailure reason, string message) = ex.Reason switch
		{
			FtpFailureReason.LoginFailed => (RemoteConnectionFailure.AuthenticationFailed, $"The server {endpoint} refused the login."),
			FtpFailureReason.EncryptionNotAvailable => (RemoteConnectionFailure.EncryptionNotAvailable, $"The server {endpoint} does not offer the encryption that the login asks for. Nothing was sent."),
			FtpFailureReason.OperationTimedOut => (RemoteConnectionFailure.ConnectTimeout, $"Connecting to {endpoint} timed out."),
			FtpFailureReason.ServiceUnavailable => (RemoteConnectionFailure.ConnectionFailed, $"The server {endpoint} is not available at the moment."),
			_ => (RemoteConnectionFailure.ConnectionFailed, $"Could not connect to {endpoint}."),
		};

		return new RemoteConnectionException(reason, message, endpoint, innerException: ex);
	}

	private async Task<RemoteFtpConnection> ConnectFtpAsync(FtpPlan plan, FtpOptions? ftpOptions, RemoteCredentialCache? credentialCache, CancellationToken cancellationToken)
	{
		HostEndpoint endpoint = plan.Address;
		string protection = RemoteLog.Name(plan.Encryption);

		RemoteLog.ConnectingFtp(_logger, endpoint, protection);

		if (plan.Encryption is FtpEncryption.None)
			RemoteLog.PlainFtp(_logger, endpoint);

		IReadOnlyList<X509Certificate2>? roots = await LoadRootCertificatesAsync(plan, cancellationToken).ConfigureAwait(false);

		try
		{
			FtpIdentity identity = await FindTrustedCertificateAsync(plan, cancellationToken).ConfigureAwait(false);

			// The server's identity first: nobody is asked for a user name or a password for a server they have not recognised. It is settled when the first question is about to be asked, and
			// only then, so that a login that holds everything it needs is not asked for anything and costs no connection but its own.
			Task DecideAsync(CancellationToken token)
				=> EnsureCertificateIsDecidedAsync(plan, roots, identity, token);

			string userName = plan.UserName ?? await AskUserNameAsync(endpoint, plan.ProfileName, DecideAsync, cancellationToken).ConfigureAwait(false);
			FtpCredentials credentials = new(this, plan, userName, credentialCache, DecideAsync);

			while (true)
			{
				cancellationToken.ThrowIfCancellationRequested();

				FtpSession? session = null;

				try
				{
					string password = await credentials.GetPasswordAsync(cancellationToken).ConfigureAwait(false);

					session = await FtpSession.ConnectAsync(CreateFtpConnection(plan, userName, password, roots, identity.Pins), ftpOptions, cancellationToken).ConfigureAwait(false);

					if (AfterFtpSessionOpened is not null)
						await AfterFtpSessionOpened(session).ConfigureAwait(false);

					credentials.Accepted();

					RemoteStartFolder start = await ResolveStartAsync(session, endpoint, plan.StartFolder, cancellationToken).ConfigureAwait(false);
					RemoteFtpConnection result = new(session, start.Path, start.FellBack);

					// Ownership passes to the caller.
					session = null;

					return result;
				}
				catch (FtpCertificateException ex)
				{
					// Nothing was sent: the certificate is checked before the first credential. When the person trusts it, the connection is tried again with it.
					await DecideAboutCertificateAsync(plan, identity, ex, cancellationToken).ConfigureAwait(false);
					identity.Decided = true;
				}
				catch (FtpOperationException ex)
				{
					// A refused password is asked for again until the allowed number of passwords was refused.
					if (ex.Reason is FtpFailureReason.LoginFailed && credentials.Refused())
					{
						RemoteLog.PasswordRefused(_logger, endpoint, credentials.PasswordsTried);

						continue;
					}

					RemoteConnectionException mapped = Map(ex, endpoint);
					RemoteLog.Failed(_logger, endpoint, mapped.Reason);

					throw mapped;
				}
				finally
				{
					// Only a session that was opened and then not handed over is left here (it could not be finished, or the call was canceled).
					if (session is not null)
						await session.DisposeAsync().ConfigureAwait(false);
				}
			}
		}
		catch (ArgumentException ex) when (ex is not ArgumentNullException)
		{
			throw LoggedFailure(RemoteConnectionFailure.InvalidProfile, $"The login to {endpoint} holds something that FTP cannot send: a user name or password with a control character, or a name of the server that is not valid.", endpoint, ex);
		}
		catch (CertificateStoreException ex)
		{
			throw LoggedFailure(RemoteConnectionFailure.CertificateStoreUnusable, "The file of trusted certificates cannot be used, so no server can be trusted.", endpoint, ex);
		}
		catch (SecretStoreException ex)
		{
			throw LoggedFailure(RemoteConnectionFailure.SecretStoreFailed, "A saved password could not be read.", endpoint, ex);
		}
	}

	private FtpConnectionOptions CreateFtpConnection(FtpPlan plan, string userName, string password, IReadOnlyList<X509Certificate2>? roots, IReadOnlyCollection<string> trusted)
		=> new()
		{
			Host = plan.Address.Host,
			Port = plan.Address.Port,
			UserName = userName,
			Password = password,
			Encryption = plan.Encryption,
			ServerName = plan.ServerName,
			RootCertificates = roots,
			TrustedCertificateFingerprints = trusted,
			RequirePinnedCertificate = plan.CertificatePin is not null,
			Logger = _logger,
		};

	/// <summary>
	/// The certificates that decide for this connection: the one that the endpoint pins, which decides alone, or the one that the person trusted for the server, which is accepted besides
	/// whatever this computer can vouch for.
	/// </summary>
	private async Task<FtpIdentity> FindTrustedCertificateAsync(FtpPlan plan, CancellationToken cancellationToken)
	{
		if (plan.Encryption is FtpEncryption.None)
			return new FtpIdentity([], null);

		if (plan.CertificatePin is { } pin)
			return new FtpIdentity([pin], null);

		TrustedCertificate? trusted = await _certificates.FindAsync(plan.Address, cancellationToken).ConfigureAwait(false);

		return new FtpIdentity(trusted is null ? [] : [trusted.FingerprintSha256], trusted);
	}

	/// <summary>
	/// Looks at the certificate of the server without logging in (nothing but the request for encryption and the handshake is sent), and puts it to the person when this computer cannot
	/// vouch for it. A login that pins a certificate is looked at as well, and refused without a question when the server presents another one: the pin decides, but it decides before
	/// anybody types a password. A login without encryption has no certificate to look at.
	/// </summary>
	private async Task EnsureCertificateIsDecidedAsync(FtpPlan plan, IReadOnlyList<X509Certificate2>? roots, FtpIdentity identity, CancellationToken cancellationToken)
	{
		if (identity.Decided || plan.Encryption is FtpEncryption.None)
			return;

		identity.Decided = true;

		try
		{
			_ = await FtpCertificateProbe.CheckAsync(CreateFtpConnection(plan, plan.UserName ?? UnusedUserName, string.Empty, roots, identity.Pins), cancellationToken).ConfigureAwait(false);
		}
		catch (FtpCertificateException ex)
		{
			await DecideAboutCertificateAsync(plan, identity, ex, cancellationToken).ConfigureAwait(false);
		}
		catch (FtpOperationException ex)
		{
			RemoteConnectionException mapped = Map(ex, plan.Address);
			RemoteLog.Failed(_logger, plan.Address, mapped.Reason);

			throw mapped;
		}
	}

	/// <summary>
	/// What to do with a certificate that this computer cannot vouch for: refuse it when the login pins another one, refuse it when another one is trusted for the server (the person forgets
	/// that one first, knowing why), refuse what cannot be asked about, and otherwise put it to the person. When it returns, the certificate is trusted and the caller connects with it.
	/// </summary>
	private async Task DecideAboutCertificateAsync(FtpPlan plan, FtpIdentity identity, FtpCertificateException failure, CancellationToken cancellationToken)
	{
		HostEndpoint endpoint = plan.Address;
		FtpCertificateInfo? presented = failure.Certificate;
		ServerCertificate? shown = presented is null ? null : ServerCertificate.From(presented);

		if (plan.CertificatePin is { } pin)
			throw CertificateRefusal(RemoteConnectionFailure.CertificatePinMismatch, $"The certificate of {endpoint} is not the one that the login pins.", endpoint, new CertificateVerdict(shown, null, pin), failure);

		if (presented is null || failure.Problems.HasFlag(FtpCertificateProblems.NotPresented))
			throw LoggedFailure(RemoteConnectionFailure.EncryptionNotAvailable, $"The server {endpoint} presented no certificate, so the connection cannot be encrypted.", endpoint, failure);

		if (identity.Trusted is { } trusted)
			throw CertificateRefusal(RemoteConnectionFailure.CertificateChanged, $"The certificate of {endpoint} has changed. The connection was refused and nothing was sent.", endpoint, new CertificateVerdict(shown, trusted, null), failure);

		const FtpCertificateProblems Askable = FtpCertificateProblems.UnknownAuthority | FtpCertificateProblems.NameMismatch | FtpCertificateProblems.OutsideValidity | FtpCertificateProblems.Untrustworthy;

		if (failure.Problems is FtpCertificateProblems.None || (failure.Problems & ~Askable) is not FtpCertificateProblems.None)
			throw LoggedFailure(RemoteConnectionFailure.ConnectionFailed, $"The certificate of {endpoint} cannot be accepted.", endpoint, failure);

		CertificatePrompt prompt = new(endpoint, shown!, ServerCertificate.Describe(failure.Problems), plan.ServerName ?? endpoint.Host, plan.ProfileName);

		if (!await _interaction.ConfirmCertificateAsync(prompt, cancellationToken).ConfigureAwait(false))
		{
			RemoteLog.CertificateDeclined(_logger, endpoint, presented.FingerprintSha256);

			throw new RemoteConnectionException(
				RemoteConnectionFailure.CertificateDeclined,
				$"The certificate of {endpoint} was not trusted.",
				endpoint,
				certificateVerdict: new CertificateVerdict(shown, null, null));
		}

		TrustedCertificate certificate = new(endpoint, presented.FingerprintSha256, shown!.Subject, presented.NotAfter, _time.GetUtcNow());

		try
		{
			await _certificates.AddAsync(certificate, cancellationToken).ConfigureAwait(false);
		}
		catch (CertificateConflictException conflict)
		{
			// Somebody trusted another certificate for this server since it was looked at: it is a changed certificate now.
			throw CertificateRefusal(RemoteConnectionFailure.CertificateChanged, $"The certificate of {endpoint} has changed. The connection was refused and nothing was sent.", endpoint, new CertificateVerdict(shown, conflict.Trusted, null), conflict);
		}

		identity.Trusted = certificate;
		identity.Pins = [certificate.FingerprintSha256];

		RemoteLog.CertificateTrusted(_logger, endpoint, certificate.FingerprintSha256);
	}

	private RemoteConnectionException CertificateRefusal(RemoteConnectionFailure reason, string message, HostEndpoint endpoint, CertificateVerdict verdict, Exception inner)
	{
		RemoteLog.CertificateRefused(_logger, endpoint, reason);

		return new RemoteConnectionException(reason, message, endpoint, innerException: inner, certificateVerdict: verdict);
	}

	/// <summary>The certificates of the authority that a login names, as the session needs them for its whole life (data connections are checked against them too). The file is a PEM with up to <see cref="MaxRootCertificates"/> certificates.</summary>
	private async Task<IReadOnlyList<X509Certificate2>?> LoadRootCertificatesAsync(FtpPlan plan, CancellationToken cancellationToken)
	{
		if (plan.RootCertificatePath is not { } configured)
			return null;

		string path = ExpandKeyPath(configured, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

		try
		{
			await using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);

			if (stream.Length is 0 or > MaxRootCertificateFileBytes)
				throw new CryptographicException("The file is empty or larger than a file of certificates is.");

			byte[] bytes = new byte[(int)stream.Length];
			await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);

			X509Certificate2Collection collection = [];
			collection.ImportFromPem(Encoding.UTF8.GetString(bytes));

			if (collection.Count is 0 or > MaxRootCertificates)
				throw new CryptographicException("The file holds no certificate, or more than a file of an authority does.");

			return [.. collection];
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException or NotSupportedException)
		{
			// The path is the person's own and says nothing a message needs; the reason is in the inner exception for the log.
			throw LoggedFailure(RemoteConnectionFailure.InvalidProfile, $"The file with the certificate of the authority that the login names cannot be used for {plan.Address}: it is missing, unreadable or holds no certificate.", plan.Address, ex);
		}
	}

	/// <summary>What one FTP connection knows about the certificate of its server.</summary>
	private sealed class FtpIdentity(IReadOnlyCollection<string> pins, TrustedCertificate? trusted)
	{
		/// <summary>The fingerprints that the connection accepts besides what this computer can vouch for.</summary>
		public IReadOnlyCollection<string> Pins { get; set; } = pins;

		/// <summary>The certificate that the person trusted for the server, before the connection or during it.</summary>
		public TrustedCertificate? Trusted { get; set; } = trusted;

		/// <summary>True when the certificate was looked at (or does not need to be) before the first question.</summary>
		public bool Decided { get; set; }
	}

	/// <summary>What to connect to and how, for an FTP login.</summary>
	internal sealed class FtpPlan
	{
		public string? ProfileName { get; init; }

		public required HostEndpoint Address { get; init; }

		public string? UserName { get; init; }

		public SecretRef? Password { get; init; }

		public required FtpEncryption Encryption { get; init; }

		public string? ServerName { get; init; }

		public string? RootCertificatePath { get; init; }

		public string? CertificatePin { get; init; }

		public string? StartFolder { get; init; }
	}

	/// <summary>
	/// The passwords one FTP connection has tried, and where they came from: what the person typed for an earlier connection, what is saved, or what was typed just now. A password is
	/// tried once it reaches the server: a connection that was given up before the login (the certificate was asked about) is tried again with the same password, which is not a second try.
	/// </summary>
	private sealed class FtpCredentials(RemoteConnector owner, FtpPlan plan, string userName, RemoteCredentialCache? cache, Func<CancellationToken, Task> decideCertificate)
	{
		private string? _current;
		private PasswordSource _source;

		/// <summary>How many passwords the server has refused.</summary>
		public int PasswordsTried { get; private set; }

		/// <exception cref="OperationCanceledException">The person canceled the question for the password.</exception>
		public async ValueTask<string> GetPasswordAsync(CancellationToken cancellationToken)
		{
			if (_current is not null)
				return _current;

			if (PasswordsTried is 0)
			{
				// What the person typed for an earlier connection of this login first, then the saved password.
				if (cache?.Password is { } remembered)
					return Use(remembered, PasswordSource.Remembered);

				if (plan.Password is { } reference)
				{
					string? stored = await owner._secrets.GetAsync(reference, cancellationToken).ConfigureAwait(false);

					if (stored is not null)
						return Use(stored, PasswordSource.Saved);
				}
			}

			await decideCertificate(cancellationToken).ConfigureAwait(false);

			string? typed = await owner._interaction.RequestPasswordAsync(new PasswordPrompt(plan.Address, userName, plan.ProfileName, PreviousWasRefused: PasswordsTried > 0), cancellationToken).ConfigureAwait(false);

			if (typed is null)
			{
				RemoteLog.CredentialCanceled(owner._logger, plan.Address, "password");

				throw new OperationCanceledException("The question for the password was canceled.");
			}

			return Use(typed, PasswordSource.Typed);
		}

		/// <summary>The server refused the password that was tried.</summary>
		/// <returns>True when the person may be asked for another one: fewer than <see cref="MaxPasswordAttempts"/> passwords were refused.</returns>
		public bool Refused()
		{
			// What the server just refused is not remembered any longer, wherever it came from.
			if (_source is PasswordSource.Remembered && _current is not null)
				cache?.ForgetPassword(_current);

			_current = null;
			PasswordsTried++;

			return PasswordsTried < MaxPasswordAttempts;
		}

		/// <summary>The server accepted the login of this connection: what the person typed is kept for the next connection of the login.</summary>
		public void Accepted()
		{
			if (cache is not null && _source is PasswordSource.Typed && _current is not null)
				cache.RememberPassword(_current);
		}

		private string Use(string password, PasswordSource source)
		{
			_current = password;
			_source = source;

			return password;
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
