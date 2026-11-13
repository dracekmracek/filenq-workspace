// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text.RegularExpressions;

namespace FilenQ.Connections.HostKeys;

public enum HostKeyTrust
{
	/// <summary>The presented key is pinned by fingerprint or already trusted for this host.</summary>
	Trusted,

	/// <summary>No key is known for this host. A human must approve the fingerprint before it is stored.</summary>
	UnknownHost,

	/// <summary>Keys are stored for this host but none matches. Possible man-in-the-middle; never connect.</summary>
	KeyChanged,

	/// <summary>A fingerprint pin was configured and the presented key does not match it.</summary>
	PinMismatch,
}

/// <param name="Trust">The decision.</param>
/// <param name="Presented">The key the server presented.</param>
/// <param name="Expected">Keys that were trusted for the host (only populated for <see cref="HostKeyTrust.KeyChanged"/>).</param>
public sealed record HostKeyVerdict(HostKeyTrust Trust, HostPublicKey Presented, IReadOnlyList<HostPublicKey> Expected)
{
	public bool IsTrusted => Trust is HostKeyTrust.Trusted;
}

/// <summary>
/// Pure host key trust decision. There is intentionally no "accept anyway" outcome and no mode that
/// trusts an unknown or changed key: a key becomes trusted only by being added to the store (after
/// explicit user approval) or by matching a configured fingerprint pin.
/// </summary>
public static partial class HostKeyPolicy
{
	/// <param name="presented">The key presented by the server during key exchange.</param>
	/// <param name="storedKeys">Keys already trusted for this host. May be empty.</param>
	/// <param name="pinnedFingerprints">
	/// Optional <c>SHA256:...</c> fingerprints configured for the connection. When present they take precedence:
	/// the host store is ignored and only a pinned key is trusted.
	/// </param>
	public static HostKeyVerdict Evaluate(
		HostPublicKey presented,
		IReadOnlyList<HostPublicKey> storedKeys,
		IReadOnlyCollection<string>? pinnedFingerprints = null)
	{
		ArgumentNullException.ThrowIfNull(presented);
		ArgumentNullException.ThrowIfNull(storedKeys);

		if (pinnedFingerprints is { Count: > 0 })
		{
			foreach (string pin in pinnedFingerprints)
			{
				if (string.Equals(pin.Trim(), presented.FingerprintSha256, StringComparison.Ordinal))
					return new HostKeyVerdict(HostKeyTrust.Trusted, presented, []);
			}

			return new HostKeyVerdict(HostKeyTrust.PinMismatch, presented, []);
		}

		if (storedKeys.Count is 0)
			return new HostKeyVerdict(HostKeyTrust.UnknownHost, presented, []);

		foreach (HostPublicKey stored in storedKeys)
		{
			if (stored.Equals(presented))
				return new HostKeyVerdict(HostKeyTrust.Trusted, presented, []);
		}

		return new HostKeyVerdict(HostKeyTrust.KeyChanged, presented, storedKeys);
	}

	/// <summary>True for a well-formed OpenSSH SHA-256 fingerprint (<c>SHA256:</c> + 43 unpadded base64 characters).</summary>
	public static bool IsValidFingerprint(string? value)
		=> value is not null && FingerprintRegex().IsMatch(value.Trim());

	// A SHA-256 digest is 32 bytes -> 43 unpadded base64 characters. Legacy MD5 fingerprints are deliberately rejected.
	[GeneratedRegex("^SHA256:[A-Za-z0-9+/]{43}$", RegexOptions.CultureInvariant)]
	private static partial Regex FingerprintRegex();
}
