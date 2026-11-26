// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Security.Cryptography.X509Certificates;
using FilenQ.NetworkTools.Tls;

namespace FilenQ.NetworkTools.Http;

/// <summary>
/// What a probe may do and how long it may take. There is <b>no option that accepts a certificate that FilenQ's rules would not</b>: a server with a certificate of its own is reached by pinning that
/// certificate (<see cref="PinnedFingerprints"/>, which the TLS inspector shows), and one with a private authority by giving the authority (<see cref="RootCertificates"/>).
/// </summary>
public sealed record HttpProbeOptions
{
	/// <summary>The most redirects that may be followed.</summary>
	public const int MaxRedirectsLimit = 20;

	/// <summary>The most bytes of a body that may be asked for.</summary>
	public const int MaxResponseBodyLimit = 1 << 20;

	/// <summary>How long the system's resolver may take to answer.</summary>
	public TimeSpan ResolveTimeout { get; init; } = TimeSpan.FromSeconds(5);

	/// <summary>How long one connection may take to be made.</summary>
	public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(5);

	/// <summary>How long a TLS handshake may take.</summary>
	public TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(10);

	/// <summary>How long the whole probe may take, with every redirect: what is not done when it is used up is reported as a timeout.</summary>
	public TimeSpan TotalTimeout { get; init; } = TimeSpan.FromSeconds(30);

	/// <summary>How many of the addresses of a name are tried, in order, until one answers.</summary>
	public int MaxAddresses { get; init; } = 8;

	/// <summary>How many redirects are followed; zero follows none and shows the first answer.</summary>
	public int MaxRedirects { get; init; } = 5;

	/// <summary>How many bytes of the body of an answer are read and shown; the rest is not read.</summary>
	public int MaxResponseBodyBytes { get; init; } = 64 * 1024;

	/// <summary>
	/// True to follow a redirect that leads from an address on the internet to this computer or to a local network. The default is false: such a redirect is how a server on the internet would
	/// reach a service that only this network can reach, and the probe shows it and stops.
	/// </summary>
	public bool AllowRedirectsToLocalNetwork { get; init; }

	/// <summary>
	/// The name that the certificate is checked for and that is sent to the server to choose its certificate (SNI), instead of the host of the address; for a server that is reached by its address and
	/// serves several names. It is used for the requests to the same host and port as the first one: a redirect to another host is checked for that host. The <c>Host</c> header is not changed by it: give that too.
	/// </summary>
	public string? ServerName { get; init; }

	public TlsProtocolSelection Protocols { get; init; } = TlsProtocolSelection.Modern;

	/// <summary>The authorities to trust instead of those of the operating system.</summary>
	public IReadOnlyCollection<X509Certificate2>? RootCertificates { get; init; }

	/// <summary>Fingerprints (<see cref="TlsCertificateFingerprint"/>) of the certificates that are accepted whatever their chain and names are.</summary>
	public IReadOnlyCollection<string>? PinnedFingerprints { get; init; }

	/// <summary>True to accept nothing but a pinned certificate.</summary>
	public bool RequirePinned { get; init; }

	internal TlsInspectionOptions TlsOptions(string? serverName)
		=> new()
		{
			ServerName = serverName,
			Protocols = Protocols,
			ApplicationProtocols = [HttpProbe.ApplicationProtocol],
			RootCertificates = RootCertificates,
			PinnedFingerprints = PinnedFingerprints,
			RequirePinned = RequirePinned,
			ResolveTimeout = ResolveTimeout,
			ConnectTimeout = ConnectTimeout,
			HandshakeTimeout = HandshakeTimeout,
			TotalTimeout = TotalTimeout,
			MaxAddresses = MaxAddresses,
		};

	internal void Validate()
	{
		CheckTimeout(ResolveTimeout, nameof(ResolveTimeout));
		CheckTimeout(ConnectTimeout, nameof(ConnectTimeout));
		CheckTimeout(HandshakeTimeout, nameof(HandshakeTimeout));
		CheckTimeout(TotalTimeout, nameof(TotalTimeout));

		if (MaxAddresses is < 1 or > TcpCheckOptions.MaxAddressesLimit)
			throw new ArgumentOutOfRangeException(nameof(MaxAddresses), MaxAddresses, $"The number of addresses must be from 1 to {TcpCheckOptions.MaxAddressesLimit.ToString(CultureInfo.InvariantCulture)}.");

		if (MaxRedirects is < 0 or > MaxRedirectsLimit)
			throw new ArgumentOutOfRangeException(nameof(MaxRedirects), MaxRedirects, $"The number of redirects must be from 0 to {MaxRedirectsLimit.ToString(CultureInfo.InvariantCulture)}.");

		if (MaxResponseBodyBytes is < 1 or > MaxResponseBodyLimit)
			throw new ArgumentOutOfRangeException(nameof(MaxResponseBodyBytes), MaxResponseBodyBytes, $"The size of the body to read must be from 1 to {MaxResponseBodyLimit.ToString(CultureInfo.InvariantCulture)} bytes.");

		// The rules about names, pins and versions are those of the inspector, which also checks them.
		TlsOptions(ServerName).Validate();
	}

	private static void CheckTimeout(TimeSpan value, string name)
	{
		if (value <= TimeSpan.Zero || value > TcpCheckOptions.MaxTimeout)
			throw new ArgumentOutOfRangeException(name, value, "A time limit must be longer than zero and at most five minutes.");
	}
}
