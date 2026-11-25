// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging;

namespace FilenQ.Ftp;

/// <summary>
/// What a connection to an FTP server needs: where it is, who connects, how the connection is protected and which certificates are accepted. There is no
/// setting that accepts any certificate, none that goes on without encryption when the server does not offer it, and none that trusts what a server says
/// about where its data connections go.
/// </summary>
public sealed class FtpConnectionOptions
{
	public const int DefaultPort = 21;
	public const int DefaultImplicitPort = 990;

	/// <summary>The host name or the IP address of the server.</summary>
	public required string Host { get; init; }

	/// <summary>The TCP port, or 0 for the usual one (<see cref="DefaultPort"/>, and <see cref="DefaultImplicitPort"/> for <see cref="FtpEncryption.Implicit"/>).</summary>
	public int Port { get; init; }

	/// <summary>The account. <c>anonymous</c> is a user name like any other.</summary>
	public required string UserName { get; init; }

	/// <summary>
	/// The password, which may be empty. It is held as a string for as long as the options live and handed to the client library, which keeps it while the session is open.
	/// It is sent after the encryption is on (<see cref="Encryption"/> is not <see cref="FtpEncryption.None"/>), and never written to a log.
	/// </summary>
	public required string Password { get; init; }

	/// <summary>How the connection is protected. Explicit TLS unless the caller says otherwise.</summary>
	public FtpEncryption Encryption { get; init; } = FtpEncryption.Explicit;

	/// <summary>
	/// The name that the server's certificate must list, when it is not <see cref="Host"/>: a server that is reached by its address, or by a name that its certificate does not
	/// list. <see langword="null"/> means the host. The certificate is always checked against a name; there is no way to skip the check except a pin.
	/// </summary>
	public string? ServerName { get; init; }

	/// <summary>
	/// The authorities that sign the server's certificate, for a server whose authority the operating system does not know. When any are given, only they are trusted for this
	/// connection (the system's are not), which is the way to reach a server of a private authority without pinning every renewal of its certificate. The caller keeps ownership.
	/// </summary>
	public IReadOnlyList<X509Certificate2>? RootCertificates { get; init; }

	/// <summary>
	/// Fingerprints (<see cref="FtpCertificateFingerprint"/>) of certificates that the user has decided to trust for this server. A certificate with a fingerprint on the list is accepted
	/// whatever its chain, its names and its validity are; any other certificate has to pass the checks. A fingerprint is added to the list only after a person looked at the certificate
	/// that an <see cref="FtpCertificateException"/> carried: nothing in the library does it.
	/// </summary>
	public IReadOnlyCollection<string>? TrustedCertificateFingerprints { get; init; }

	/// <summary>
	/// Accept only a certificate whose fingerprint is in <see cref="TrustedCertificateFingerprints"/>, which must then hold one. The chain, the names and the validity of any other certificate are not
	/// looked at, so a certificate that an authority signed for this very name is refused as well: this is for a person who pinned the certificate of a server and wants nothing else to answer in its
	/// place. Without it, a pin only lets one more certificate through, and the certificates that pass the checks are accepted beside it.
	/// </summary>
	public bool RequirePinnedCertificate { get; init; }

	/// <summary>How long the connection, the encryption and the login may take together.</summary>
	public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(15);

	public ILogger? Logger { get; init; }

	/// <summary>The port that is used: <see cref="Port"/>, or the usual one when it is 0.</summary>
	public int EffectivePort
		=> Port is not 0 ? Port : Encryption is FtpEncryption.Implicit ? DefaultImplicitPort : DefaultPort;

	/// <summary>The name the certificate is checked against.</summary>
	internal string CertificateName
		=> string.IsNullOrWhiteSpace(ServerName) ? Host : ServerName;

	internal void Validate()
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(Host);
		ArgumentException.ThrowIfNullOrWhiteSpace(UserName);
		ArgumentNullException.ThrowIfNull(Password);

		ThrowIfNotPlain(Host, nameof(Host));
		ThrowIfNotPlain(UserName, nameof(UserName));
		ThrowIfNotPlain(Password, nameof(Password));

		if (ServerName is not null)
			ThrowIfNotPlain(ServerName, nameof(ServerName));

		if (!Enum.IsDefined(Encryption))
			throw new ArgumentOutOfRangeException(nameof(Encryption), "The encryption is not one of the defined values.");

		ArgumentOutOfRangeException.ThrowIfLessThan(Port, 0);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(Port, 65535);

		if (ConnectTimeout <= TimeSpan.Zero || ConnectTimeout > TimeSpan.FromMinutes(5))
			throw new ArgumentOutOfRangeException(nameof(ConnectTimeout), "The connect timeout must be between 0 and 5 minutes.");

		if (TrustedCertificateFingerprints is not null)
		{
			foreach (string pin in TrustedCertificateFingerprints)
			{
				if (!FtpCertificateFingerprint.IsValid(pin))
					throw new ArgumentException("Pinned certificate fingerprints must use the 'SHA256:<base64>' format.", nameof(TrustedCertificateFingerprints));
			}
		}

		if (RequirePinnedCertificate && TrustedCertificateFingerprints is not { Count: > 0 })
			throw new ArgumentException("A connection that accepts only a pinned certificate needs a pin.", nameof(RequirePinnedCertificate));
	}

	/// <summary>A command of the protocol is one line, so what goes into one must not hold a line break (or any other control character).</summary>
	private static void ThrowIfNotPlain(string value, string parameterName)
	{
		if (FtpPath.HasControlCharacter(value))
			throw new ArgumentException("The value must not contain a control character.", parameterName);
	}
}

/// <summary>Settings of an FTP session that are not about how to reach and trust the server (that is <see cref="FtpConnectionOptions"/>).</summary>
public sealed class FtpOptions
{
	public const int MinEntriesPerFolder = 100;
	public const int MinBufferSize = 4 * 1024;
	public const int MaxBufferSize = 1024 * 1024;

	/// <summary>
	/// How long a request may wait for the server's answer, and how long a data connection may stay silent, before the call fails with <see cref="FtpFailureReason.OperationTimedOut"/>.
	/// Without a limit a server that stops answering would hold an operation forever. It is not the length of a transfer: a transfer that keeps moving data is never limited, and neither is a
	/// listing that keeps arriving. A request that its caller has canceled is given this long (and a short grace) to end, and the session ends when it does not.
	/// </summary>
	public TimeSpan OperationTimeout { get; init; } = TimeSpan.FromSeconds(60);

	/// <summary>
	/// How long the control connection may be idle before the client sends a <c>NOOP</c>, so that a server does not close it for being idle (many do after a few minutes).
	/// <see cref="TimeSpan.Zero"/> sends nothing.
	/// </summary>
	public TimeSpan KeepAliveInterval { get; init; } = TimeSpan.FromSeconds(60);

	/// <summary>
	/// How long a <c>NOOP</c> may stay unanswered when it asks whether the connection still lives: the one that keeps an idle connection alive, and the one that precedes a request after the connection has
	/// been idle for ten seconds. The client library does not notice that a server has closed a connection (a restart, an idle limit of the server, a computer that was asleep): it sends the request and
	/// waits for a reply that cannot come, for the whole <see cref="OperationTimeout"/>, and the person at the screen waits with it. This question finds out in this time at most, and costs a round trip
	/// only for a request that follows a pause. A connection that does not answer is lost (<see cref="FtpFailureReason.ConnectionLost"/>). <see cref="TimeSpan.Zero"/> asks nothing before a request, and
	/// the keep-alive <c>NOOP</c> then has <see cref="OperationTimeout"/>. A value above <see cref="OperationTimeout"/> is not more than that.
	/// </summary>
	public TimeSpan ConnectionCheckTimeout { get; init; } = TimeSpan.FromSeconds(10);

	/// <summary>
	/// The most entries of one folder that a listing hands out and that the session keeps. A listing that is longer ends with an <see cref="FtpOperationException"/> after this many entries.
	/// It bounds what the session keeps and returns, not what the client library holds while the listing arrives: the library reads a listing completely before it hands out the first entry, so
	/// a server that never ends a listing is stopped by the caller (canceling lets the caller go at once and ends the session after <see cref="OperationTimeout"/>) or by closing the session.
	/// </summary>
	public int MaxEntriesPerFolder { get; init; } = 200_000;

	/// <summary>Size of the blocks of data of a transfer in bytes.</summary>
	public int BufferSize { get; init; } = 64 * 1024;

	/// <summary>
	/// Ask for the entries whose names start with a dot as well. A machine-readable listing has them always; the listing in the style of <c>ls -l</c> leaves them out unless asked with
	/// <c>-a</c>, which a few servers do not understand (the library then asks again without it).
	/// </summary>
	public bool ListHiddenEntries { get; init; } = true;

	internal void Validate()
	{
		if (OperationTimeout <= TimeSpan.Zero || OperationTimeout > TimeSpan.FromHours(1))
			throw new ArgumentOutOfRangeException(nameof(OperationTimeout), "The operation timeout must be between 0 and 1 hour.");

		if (KeepAliveInterval < TimeSpan.Zero || (KeepAliveInterval > TimeSpan.Zero && KeepAliveInterval < TimeSpan.FromSeconds(1)))
			throw new ArgumentOutOfRangeException(nameof(KeepAliveInterval), "The keep-alive interval must be zero (off) or at least one second.");

		if (ConnectionCheckTimeout < TimeSpan.Zero || (ConnectionCheckTimeout > TimeSpan.Zero && ConnectionCheckTimeout < TimeSpan.FromSeconds(1)) || ConnectionCheckTimeout > TimeSpan.FromHours(1))
			throw new ArgumentOutOfRangeException(nameof(ConnectionCheckTimeout), "The connection check timeout must be zero (off) or between 1 second and 1 hour.");

		ArgumentOutOfRangeException.ThrowIfLessThan(MaxEntriesPerFolder, MinEntriesPerFolder);
		ArgumentOutOfRangeException.ThrowIfLessThan(BufferSize, MinBufferSize);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(BufferSize, MaxBufferSize);
	}
}
