// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FilenQ.Ftp;

/// <summary>What the validator decided about one certificate.</summary>
/// <param name="Accepted">True when the connection may go on with this certificate.</param>
/// <param name="Certificate">The certificate as a person sees it, or <see langword="null"/> when the server presented none.</param>
/// <param name="Problems">Why it was not accepted; <see cref="FtpCertificateProblems.None"/> when it was.</param>
internal readonly record struct FtpCertificateVerdict(bool Accepted, FtpCertificateInfo? Certificate, FtpCertificateProblems Problems);

/// <summary>
/// Decides whether the certificate of an FTPS server is accepted. It is the only place that does, and it has no switch that accepts what it cannot verify: a
/// certificate is accepted when its fingerprint is pinned, or (unless only a pinned certificate may be accepted) when its chain leads to a trusted authority and it lists the name that was connected to.
/// The result of the operating system's own check is not used, so a name that the connection was made with (an address, say) cannot change what is checked.
/// </summary>
/// <remarks>
/// <para>
/// Trusted authorities are those of the operating system, unless root certificates were given: then only those are trusted (a private authority is the
/// way to reach a server whose certificate the system does not know without pinning every renewal of it). Revocation is not checked: a private authority has
/// no revocation service and an online check would tell a third party which servers are used. That is a known limit, see KNOWN_LIMITATIONS.
/// </para>
/// <para>
/// A server has one certificate. The first one that is accepted on the control connection is remembered, and a data connection that is answered with any
/// other certificate is refused even when that one would pass the checks on its own: with the data of every transfer inside TLS, a data connection
/// that ends at another machine is exactly what the encryption is there to stop.
/// </para>
/// </remarks>
internal sealed class FtpCertificateValidator
{
	private readonly string _serverName;
	private readonly X509Certificate2[]? _roots;
	private readonly HashSet<string> _pinned;
	private readonly bool _requirePinned;
	private readonly TimeProvider _time;
	private readonly Lock _gate = new();
	private string? _controlFingerprint;
	private FtpCertificateVerdict? _lastRejected;

	/// <param name="serverName">The name the certificate must list: the host that was connected to, or the name the caller asked for.</param>
	/// <param name="rootCertificates">The authorities to trust instead of those of the operating system, or <see langword="null"/> or empty for the system's.</param>
	/// <param name="pinnedFingerprints">Fingerprints (<see cref="FtpCertificateFingerprint"/>) of certificates that are accepted whatever their chain and names are.</param>
	/// <param name="time">The clock for the validity period; tests move it.</param>
	/// <param name="requirePinned">True to accept nothing but a pinned certificate: the chain and the names of any other are not consulted.</param>
	public FtpCertificateValidator(string serverName, IReadOnlyCollection<X509Certificate2>? rootCertificates, IReadOnlyCollection<string>? pinnedFingerprints, TimeProvider? time = null, bool requirePinned = false)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(serverName);

		_serverName = FtpServerName.Normalize(serverName);
		_roots = rootCertificates is { Count: > 0 } ? [.. rootCertificates] : null;
		_pinned = new HashSet<string>(pinnedFingerprints ?? [], StringComparer.Ordinal);
		_requirePinned = requirePinned;
		_time = time ?? TimeProvider.System;
	}

	/// <summary>The last certificate that was refused, or <see langword="null"/> when none was. It is what the caller reports when the connection fails.</summary>
	public FtpCertificateVerdict? LastRejected
	{
		get
		{
			lock (_gate)
				return _lastRejected;
		}
	}

	/// <param name="certificate">What the server presented.</param>
	/// <param name="presentedChain">The chain the TLS stack built from what the server sent; only its certificates are used (as intermediates), not its verdict.</param>
	/// <param name="isDataConnection">True for the connection that carries a transfer, false for the control connection.</param>
	public FtpCertificateVerdict Evaluate(X509Certificate? certificate, X509Chain? presentedChain, bool isDataConnection)
	{
		FtpCertificateVerdict verdict = Decide(certificate, presentedChain, isDataConnection);

		lock (_gate)
		{
			if (!verdict.Accepted)
				_lastRejected = verdict;
			else if (!isDataConnection && verdict.Certificate is not null)
				_controlFingerprint = verdict.Certificate.FingerprintSha256;
		}

		return verdict;
	}

	private FtpCertificateVerdict Decide(X509Certificate? certificate, X509Chain? presentedChain, bool isDataConnection)
	{
		if (certificate is null)
			return new FtpCertificateVerdict(false, null, FtpCertificateProblems.NotPresented);

		X509Certificate2 leaf = certificate as X509Certificate2 ?? X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());

		try
		{
			FtpCertificateInfo info = FtpCertificateInfo.From(leaf);

			if (isDataConnection)
			{
				string? control;

				lock (_gate)
					control = _controlFingerprint;

				if (control is not null && !string.Equals(control, info.FingerprintSha256, StringComparison.Ordinal))
					return new FtpCertificateVerdict(false, info, FtpCertificateProblems.NotTheControlCertificate);
			}

			if (_pinned.Contains(info.FingerprintSha256))
				return new FtpCertificateVerdict(true, info, FtpCertificateProblems.None);

			if (_requirePinned)
				return new FtpCertificateVerdict(false, info, FtpCertificateProblems.NotPinned);

			FtpCertificateProblems problems = CheckChain(leaf, presentedChain);

			if (!FtpServerName.Matches(leaf, _serverName))
				problems |= FtpCertificateProblems.NameMismatch;

			return new FtpCertificateVerdict(problems is FtpCertificateProblems.None, info, problems);
		}
		finally
		{
			if (!ReferenceEquals(leaf, certificate))
				leaf.Dispose();
		}
	}

	private FtpCertificateProblems CheckChain(X509Certificate2 leaf, X509Chain? presentedChain)
	{
		using X509Chain chain = new();
		X509ChainPolicy policy = chain.ChainPolicy;

		policy.RevocationMode = X509RevocationMode.NoCheck;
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

		return chain.Build(leaf) ? FtpCertificateProblems.None : ProblemsOf(chain.ChainStatus.Select(status => status.Status));
	}

	/// <summary>What the statuses of a chain that did not build mean to a person. Never <see cref="FtpCertificateProblems.None"/>: a chain that failed and reported nothing we know is not given the benefit of the doubt.</summary>
	internal static FtpCertificateProblems ProblemsOf(IEnumerable<X509ChainStatusFlags> statuses)
	{
		FtpCertificateProblems problems = FtpCertificateProblems.None;

		foreach (X509ChainStatusFlags status in statuses)
		{
			problems |= status switch
			{
				X509ChainStatusFlags.NoError => FtpCertificateProblems.None,
				X509ChainStatusFlags.UntrustedRoot or X509ChainStatusFlags.PartialChain => FtpCertificateProblems.UnknownAuthority,
				X509ChainStatusFlags.NotTimeValid or X509ChainStatusFlags.NotTimeNested => FtpCertificateProblems.OutsideValidity,
				_ => FtpCertificateProblems.Untrustworthy,
			};
		}

		return problems is FtpCertificateProblems.None ? FtpCertificateProblems.Untrustworthy : problems;
	}
}
