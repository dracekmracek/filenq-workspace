// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FilenQ.NetworkTools.Tests;

/// <summary>What the platform itself says, for the message of an assertion that holds on one platform and fails on another.</summary>
internal static class TlsDiagnostics
{
	/// <summary>
	/// The statuses that the platform gives a chain that is built for <paramref name="leaf"/> the way the validator builds it (the given roots only, no revocation check, no downloads, the
	/// purpose of a server). They are what the validator turns into the problems that a person reads.
	/// </summary>
	public static string ChainStatuses(X509Certificate2 leaf, IReadOnlyCollection<X509Certificate2> roots)
	{
		using X509Chain chain = new();
		X509ChainPolicy policy = chain.ChainPolicy;

		policy.RevocationMode = X509RevocationMode.NoCheck;
		policy.DisableCertificateDownloads = true;
		policy.VerificationFlags = X509VerificationFlags.NoFlag;
		policy.VerificationTime = DateTime.UtcNow;
		policy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1", "Server Authentication"));
		policy.TrustMode = X509ChainTrustMode.CustomRootTrust;

		foreach (X509Certificate2 root in roots)
			policy.CustomTrustStore.Add(root);

		try
		{
			bool built = chain.Build(leaf);

			return $"The platform says: Build={built}, {chain.ChainElements.Count} element(s), statuses [{string.Join("; ", chain.ChainStatus.Select(static status => $"{status.Status}: {status.StatusInformation.Trim()}"))}] on {Environment.OSVersion}.";
		}
		catch (CryptographicException ex)
		{
			return $"The platform failed to build a chain: {ex.GetType().Name} 0x{ex.HResult:X8} {ex.Message}";
		}
	}
}
