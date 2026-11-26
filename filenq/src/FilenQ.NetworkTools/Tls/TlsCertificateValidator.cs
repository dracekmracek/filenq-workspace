// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FilenQ.NetworkTools.Tls;

/// <summary>What is wrong with the certificate a server presented, by the rules of FilenQ. Empty when nothing is. The numbers of the flags are those of <c>FtpCertificateProblems</c> in <c>FilenQ.Ftp</c>.</summary>
[Flags]
public enum TlsCertificateProblems
{
	None = 0,

	/// <summary>The server presented no certificate.</summary>
	NotPresented = 1,

	/// <summary>The certificate does not lead to an authority that is trusted: it is self-signed, or signed by an authority that this computer (or the root certificate that was given) does not know.</summary>
	UnknownAuthority = 2,

	/// <summary>The certificate does not name the server that was connected to. Only the names it lists count; its common name is ignored, as in every browser.</summary>
	NameMismatch = 4,

	/// <summary>The certificate has expired or is not valid yet.</summary>
	OutsideValidity = 8,

	/// <summary>Another defect of the certificate or its chain: a signature that does not verify, a certificate that may not be used for a server, a name constraint that is violated.</summary>
	Untrustworthy = 16,

	/// <summary>Only a pinned certificate is accepted and this one was not pinned; its chain and its names were not looked at.</summary>
	NotPinned = 64,
}

/// <summary>What the validator decided about one certificate.</summary>
/// <param name="Accepted">True when a connection may carry data with this certificate.</param>
/// <param name="Problems">Why it was not accepted; <see cref="TlsCertificateProblems.None"/> when it was.</param>
/// <param name="FingerprintSha256">The fingerprint of the certificate (<see cref="TlsCertificateFingerprint"/>), or <see langword="null"/> when the server presented none.</param>
public readonly record struct TlsCertificateVerdict(bool Accepted, TlsCertificateProblems Problems, string? FingerprintSha256);

/// <summary>
/// Decides whether the certificate of a TLS server is acceptable for a connection that carries data. It is the only place that does, and it has no switch that accepts what it cannot verify: a certificate
/// is accepted when its fingerprint is pinned, or (unless only a pinned certificate may be accepted) when its chain leads to a trusted authority and it lists the name that was connected to.
/// The result of the operating system's own check is not used, so a name that the connection was made with (an address, say) cannot change what is checked.
/// </summary>
/// <remarks>
/// <para>
/// Trusted authorities are those of the operating system, unless root certificates were given: then only those are trusted (a private authority is the way to reach a server whose certificate
/// the system does not know without pinning every renewal of it). Revocation is not checked: a private authority has no revocation service and an online check would tell a third party which servers are used.
/// For the same reason no certificate is downloaded: a missing intermediate is not fetched from the address that a certificate names (the server chose it), so a server that does not send its
/// intermediates has a chain that is incomplete, which is what an inspection should say and not hide.
/// </para>
/// <para>The rules are those of <c>FtpCertificateValidator</c> in <c>FilenQ.Ftp</c> (without its rule for data connections), written again here so that this library needs nothing but the class library.</para>
/// </remarks>
public sealed class TlsCertificateValidator
{
	private readonly string _serverName;
	private readonly X509Certificate2[]? _roots;
	private readonly HashSet<string> _pinned;
	private readonly bool _requirePinned;
	private readonly TimeProvider _time;
	private readonly Func<X509Chain, X509Certificate2, bool> _build;

	/// <param name="serverName">The name the certificate must list: the host that was connected to, or the name the caller asked for.</param>
	/// <param name="rootCertificates">The authorities to trust instead of those of the operating system, or <see langword="null"/> or empty for the system's.</param>
	/// <param name="pinnedFingerprints">Fingerprints (<see cref="TlsCertificateFingerprint"/>) of certificates that are accepted whatever their chain and names are.</param>
	/// <param name="time">The clock for the validity period; tests move it.</param>
	/// <param name="requirePinned">True to accept nothing but a pinned certificate: the chain and the names of any other are not consulted.</param>
	/// <exception cref="ArgumentException">A pin is not a fingerprint, or the name is empty.</exception>
	public TlsCertificateValidator(string serverName, IReadOnlyCollection<X509Certificate2>? rootCertificates = null, IReadOnlyCollection<string>? pinnedFingerprints = null, TimeProvider? time = null, bool requirePinned = false)
		: this(serverName, rootCertificates, pinnedFingerprints, time, requirePinned, static (chain, leaf) => chain.Build(leaf))
	{
	}

	/// <summary>Only for a test, which gives the building of the chain a failure that the platform makes only for certificates that cannot be made on purpose.</summary>
	internal TlsCertificateValidator(string serverName, IReadOnlyCollection<X509Certificate2>? rootCertificates, IReadOnlyCollection<string>? pinnedFingerprints, TimeProvider? time, bool requirePinned, Func<X509Chain, X509Certificate2, bool> build)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(serverName);

		foreach (string pin in pinnedFingerprints ?? [])
		{
			if (!TlsCertificateFingerprint.IsValid(pin))
				throw new ArgumentException("A pinned fingerprint must be 'SHA256:' and 43 characters of unpadded base64.", nameof(pinnedFingerprints));
		}

		_serverName = serverName;
		_roots = rootCertificates is { Count: > 0 } ? [.. rootCertificates] : null;
		_pinned = new HashSet<string>(pinnedFingerprints ?? [], StringComparer.Ordinal);
		_requirePinned = requirePinned;
		_time = time ?? TimeProvider.System;
		_build = build;
	}

	/// <param name="certificate">What the server presented.</param>
	/// <param name="presentedChain">The chain the TLS stack built from what the server sent; only its certificates are used (as intermediates), not its verdict.</param>
	public TlsCertificateVerdict Evaluate(X509Certificate? certificate, X509Chain? presentedChain)
	{
		if (certificate is null)
			return new TlsCertificateVerdict(false, TlsCertificateProblems.NotPresented, null);

		X509Certificate2 leaf = certificate as X509Certificate2 ?? X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());

		try
		{
			string fingerprint = TlsCertificateFingerprint.Compute(leaf.RawDataMemory.Span);

			if (_pinned.Contains(fingerprint))
				return new TlsCertificateVerdict(true, TlsCertificateProblems.None, fingerprint);

			if (_requirePinned)
				return new TlsCertificateVerdict(false, TlsCertificateProblems.NotPinned, fingerprint);

			TlsCertificateProblems problems = CheckChain(leaf, presentedChain);

			if (!TlsServerName.Matches(leaf, _serverName))
				problems |= TlsCertificateProblems.NameMismatch;

			return new TlsCertificateVerdict(problems is TlsCertificateProblems.None, problems, fingerprint);
		}
		finally
		{
			if (!ReferenceEquals(leaf, certificate))
				leaf.Dispose();
		}
	}

	/// <summary>What the statuses of a chain that did not build mean to a person. Never <see cref="TlsCertificateProblems.None"/>: a chain that failed and reported nothing we know is not given the benefit of the doubt.</summary>
	internal static TlsCertificateProblems ProblemsOf(IEnumerable<X509ChainStatusFlags> statuses)
	{
		TlsCertificateProblems problems = TlsCertificateProblems.None;

		foreach (X509ChainStatusFlags status in statuses)
		{
			problems |= status switch
			{
				X509ChainStatusFlags.NoError => TlsCertificateProblems.None,
				X509ChainStatusFlags.UntrustedRoot or X509ChainStatusFlags.PartialChain => TlsCertificateProblems.UnknownAuthority,
				X509ChainStatusFlags.NotTimeValid or X509ChainStatusFlags.NotTimeNested => TlsCertificateProblems.OutsideValidity,
				_ => TlsCertificateProblems.Untrustworthy,
			};
		}

		return problems is TlsCertificateProblems.None ? TlsCertificateProblems.Untrustworthy : problems;
	}

	private TlsCertificateProblems CheckChain(X509Certificate2 leaf, X509Chain? presentedChain)
	{
		using X509Chain chain = new();
		X509ChainPolicy policy = chain.ChainPolicy;

		policy.RevocationMode = X509RevocationMode.NoCheck;
		policy.DisableCertificateDownloads = true;
		policy.VerificationFlags = X509VerificationFlags.NoFlag;
		policy.VerificationTime = _time.GetUtcNow().UtcDateTime;
		policy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1", "Server Authentication"));

		if (_roots is not null)
		{
			policy.TrustMode = X509ChainTrustMode.CustomRootTrust;

			foreach (X509Certificate2 root in _roots)
				policy.CustomTrustStore.Add(root);
		}

		if (presentedChain is not null)
		{
			foreach (X509ChainElement element in presentedChain.ChainElements)
				policy.ExtraStore.Add(element.Certificate);
		}

		try
		{
			return _build(chain, leaf) ? TlsCertificateProblems.None : ProblemsOf(chain.ChainStatus.Select(static status => status.Status));
		}
		catch (CryptographicException)
		{
			// A certificate that the platform cannot even build a chain for is not trustworthy.
			return TlsCertificateProblems.Untrustworthy;
		}
	}
}
