// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Net;
using System.Security.Cryptography.X509Certificates;

namespace FilenQ.NetworkTools.Tls;

/// <summary>The version of TLS that was negotiated.</summary>
public enum TlsProtocolVersion
{
	/// <summary>The handshake did not complete, so nothing was negotiated.</summary>
	Unknown = 0,

	Tls12,

	Tls13,

	/// <summary>Another version. FilenQ does not offer any, so this is not expected; it is reported and not hidden.</summary>
	Other,
}

/// <summary>Which versions of TLS the inspector offers. FilenQ offers no version older than 1.2, in the tools as in its connections.</summary>
public enum TlsProtocolSelection
{
	/// <summary>1.2 and 1.3: the best that both sides speak.</summary>
	Modern = 0,

	/// <summary>1.2 only: shows whether a server still speaks it.</summary>
	Tls12,

	/// <summary>1.3 only: shows whether a server speaks it.</summary>
	Tls13,
}

/// <summary>How an inspection ended.</summary>
public enum TlsInspectionOutcome
{
	/// <summary>The handshake completed and the connection was closed again. The certificate may still be one that FilenQ would not accept: <see cref="TlsInspection.Problems"/> says.</summary>
	Completed = 0,

	/// <summary>The name of the target could not be turned into an address; <see cref="TlsInspection.Resolution"/> says why.</summary>
	ResolveFailed,

	/// <summary>No connection could be made to any address; <see cref="TlsInspection.Attempts"/> says what happened to each.</summary>
	ConnectFailed,

	/// <summary>The connection was made but the handshake did not complete in the time that was given.</summary>
	TimedOut,

	/// <summary>The connection was made but the handshake failed: the server does not speak TLS, offers no version or cipher that was offered to it, or hung up.</summary>
	HandshakeFailed,
}

/// <summary>What an inspection may do and how long it may take.</summary>
public sealed record TlsInspectionOptions
{
	/// <summary>The most protocols that may be offered through ALPN.</summary>
	public const int MaxApplicationProtocols = 8;

	/// <summary>
	/// The name that the certificate is checked for and that is sent to the server to choose its certificate (SNI). The default is the host of the target; it is another name when a server is
	/// reached by its address but serves several names. An address is never sent as a name.
	/// </summary>
	public string? ServerName { get; init; }

	public TlsProtocolSelection Protocols { get; init; } = TlsProtocolSelection.Modern;

	/// <summary>The protocols offered through ALPN (<c>h2</c>, <c>http/1.1</c>), most wanted first. The server's choice is in <see cref="TlsInspection.ApplicationProtocol"/>.</summary>
	public IReadOnlyList<string> ApplicationProtocols { get; init; } = [];

	/// <summary>The authorities to trust instead of those of the operating system, for the verdict of FilenQ's rules.</summary>
	public IReadOnlyCollection<X509Certificate2>? RootCertificates { get; init; }

	/// <summary>Fingerprints (<see cref="TlsCertificateFingerprint"/>) of certificates that FilenQ's rules accept whatever their chain and names are.</summary>
	public IReadOnlyCollection<string>? PinnedFingerprints { get; init; }

	/// <summary>True to accept (in the verdict) nothing but a pinned certificate.</summary>
	public bool RequirePinned { get; init; }

	/// <summary>How long the system's resolver may take to answer.</summary>
	public TimeSpan ResolveTimeout { get; init; } = TimeSpan.FromSeconds(5);

	/// <summary>How long one connection may take to be made.</summary>
	public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(5);

	/// <summary>How long the handshake may take.</summary>
	public TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(10);

	/// <summary>How long the whole inspection may take.</summary>
	public TimeSpan TotalTimeout { get; init; } = TimeSpan.FromSeconds(30);

	/// <summary>How many of the addresses of a name are tried, in order, until one answers.</summary>
	public int MaxAddresses { get; init; } = 8;

	internal void Validate()
	{
		CheckTimeout(ResolveTimeout, nameof(ResolveTimeout));
		CheckTimeout(ConnectTimeout, nameof(ConnectTimeout));
		CheckTimeout(HandshakeTimeout, nameof(HandshakeTimeout));
		CheckTimeout(TotalTimeout, nameof(TotalTimeout));

		if (MaxAddresses is < 1 or > TcpCheckOptions.MaxAddressesLimit)
			throw new ArgumentOutOfRangeException(nameof(MaxAddresses), MaxAddresses, $"The number of addresses must be from 1 to {TcpCheckOptions.MaxAddressesLimit.ToString(CultureInfo.InvariantCulture)}.");

		if (!Enum.IsDefined(Protocols))
			throw new ArgumentOutOfRangeException(nameof(Protocols), Protocols, "Not a selection of protocols.");

		ArgumentNullException.ThrowIfNull(ApplicationProtocols);

		if (ApplicationProtocols.Count > MaxApplicationProtocols)
			throw new ArgumentException($"At most {MaxApplicationProtocols.ToString(CultureInfo.InvariantCulture)} application protocols may be offered.", nameof(ApplicationProtocols));

		foreach (string protocol in ApplicationProtocols)
		{
			if (string.IsNullOrEmpty(protocol) || protocol.Length > 255 || protocol.Any(static c => c is < ' ' or > '~'))
				throw new ArgumentException("An application protocol is 1 to 255 printable ASCII characters (h2, http/1.1).", nameof(ApplicationProtocols));
		}

		foreach (string pin in PinnedFingerprints ?? [])
		{
			if (!TlsCertificateFingerprint.IsValid(pin))
				throw new ArgumentException("A pinned fingerprint must be 'SHA256:' and 43 characters of unpadded base64.", nameof(PinnedFingerprints));
		}

		if (ServerName is not null && ParseServerName(ServerName) is null)
			throw new ArgumentException("The server name must be a host name or an address, without a port.", nameof(ServerName));
	}

	internal string EffectiveServerName(NetworkTarget target)
	{
		return ServerName is null ? target.Host : ParseServerName(ServerName)!.Host;
	}

	/// <summary>The name in its one form, or <see langword="null"/> when it is not a host name or an address. A port is not a part of a name: the constructor, not <see cref="NetworkTarget.TryParse"/>, is the one that refuses it.</summary>
	private static NetworkTarget? ParseServerName(string name)
	{
		try
		{
			return new NetworkTarget(name, 443);
		}
		catch (ArgumentException)
		{
			return null;
		}
	}

	private static void CheckTimeout(TimeSpan value, string name)
	{
		if (value <= TimeSpan.Zero || value > TcpCheckOptions.MaxTimeout)
			throw new ArgumentOutOfRangeException(name, value, "A time limit must be longer than zero and at most five minutes.");
	}
}

/// <summary>What an inspection found. It describes the server and what it would take to connect to it; nothing was sent to the server but the hello of the handshake and, at the end, the message that closes it.</summary>
/// <param name="Target">What was inspected.</param>
/// <param name="ServerName">The name that the certificate was checked for.</param>
/// <param name="Outcome">How it ended.</param>
public sealed record TlsInspection(NetworkTarget Target, string ServerName, TlsInspectionOutcome Outcome)
{
	/// <summary>What became of the name; <see cref="NameResolution.NotNeeded"/> for an address.</summary>
	public NameResolution Resolution { get; init; }

	/// <summary>The connections that were tried, in order, until one was made (or all had failed).</summary>
	public IReadOnlyList<TcpAttempt> Attempts { get; init; } = [];

	/// <summary>The address that the handshake was made with, or <see langword="null"/> when no connection was made.</summary>
	public IPAddress? Address { get; init; }

	/// <summary>How long the connection took to be made.</summary>
	public TimeSpan ConnectElapsed { get; init; }

	/// <summary>How long the handshake took; zero when there was none.</summary>
	public TimeSpan HandshakeElapsed { get; init; }

	/// <summary>The version of TLS that was negotiated, or <see cref="TlsProtocolVersion.Unknown"/>.</summary>
	public TlsProtocolVersion Protocol { get; init; }

	/// <summary>The cipher suite that was negotiated, as its standard name (<c>TLS_AES_256_GCM_SHA384</c>), or <see langword="null"/>.</summary>
	public string? CipherSuite { get; init; }

	/// <summary>The protocol that the server chose from those offered through ALPN, or <see langword="null"/> when none was offered or the server chose none.</summary>
	public string? ApplicationProtocol { get; init; }

	/// <summary>The certificates of the chain as the platform built it from what the server sent, the certificate of the server first. Empty when the server presented none.</summary>
	public IReadOnlyList<TlsCertificateInfo> Chain { get; init; } = [];

	/// <summary>Why FilenQ's rules would not accept the certificate; <see cref="TlsCertificateProblems.None"/> when they would.</summary>
	public TlsCertificateProblems Problems { get; init; }

	/// <summary>True when a connection of FilenQ that carries data would be made with this certificate: it is pinned, or its chain is trusted and it lists the name.</summary>
	public bool Accepted { get; init; }

	/// <summary>When the inspection took place: the validity of the certificate is compared with it.</summary>
	public DateTimeOffset InspectedAt { get; init; }

	/// <summary>The words of the system for a failed handshake (made safe to show), or <see langword="null"/>.</summary>
	public string? FailureDetail { get; init; }

	/// <summary>How long the certificate of the server stays valid, counted from <see cref="InspectedAt"/>; negative when it has expired. <see langword="null"/> when there is no certificate.</summary>
	public TimeSpan? RemainingValidity => Chain.Count > 0 ? Chain[0].NotAfter - InspectedAt : null;
}
