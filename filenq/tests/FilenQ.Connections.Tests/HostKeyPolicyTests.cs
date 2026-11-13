// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;

namespace FilenQ.Connections.Tests;

[TestClass]
public sealed class HostKeyPolicyTests
{
	private static readonly HostPublicKey KeyA = TestKeys.Key(1);
	private static readonly HostPublicKey KeyB = TestKeys.Key(2);
	private static readonly HostPublicKey KeyC = TestKeys.Key(3, "ssh-rsa");

	[TestMethod]
	public void Unknown_host_is_not_trusted()
	{
		HostKeyVerdict verdict = HostKeyPolicy.Evaluate(KeyA, []);

		Assert.AreEqual(HostKeyTrust.UnknownHost, verdict.Trust);
		Assert.IsFalse(verdict.IsTrusted);
		Assert.AreEqual(KeyA, verdict.Presented);
	}

	[TestMethod]
	public void Stored_key_is_trusted()
	{
		HostKeyVerdict verdict = HostKeyPolicy.Evaluate(KeyA, [KeyA]);

		Assert.AreEqual(HostKeyTrust.Trusted, verdict.Trust);
		Assert.IsTrue(verdict.IsTrusted);
	}

	[TestMethod]
	public void Any_of_several_stored_keys_is_trusted()
	{
		Assert.IsTrue(HostKeyPolicy.Evaluate(KeyC, [KeyA, KeyC]).IsTrusted);
		Assert.IsTrue(HostKeyPolicy.Evaluate(KeyA, [KeyA, KeyC]).IsTrusted);
	}

	[TestMethod]
	public void Different_key_for_a_known_host_is_a_changed_key_and_reports_what_was_trusted()
	{
		HostKeyVerdict verdict = HostKeyPolicy.Evaluate(KeyB, [KeyA, KeyC]);

		Assert.AreEqual(HostKeyTrust.KeyChanged, verdict.Trust);
		Assert.IsFalse(verdict.IsTrusted);
		CollectionAssert.AreEquivalent(new[] { KeyA, KeyC }, verdict.Expected.ToArray());
	}

	[TestMethod]
	public void A_matching_pin_trusts_the_key_even_for_an_unknown_host()
	{
		HostKeyVerdict verdict = HostKeyPolicy.Evaluate(KeyA, [], [KeyA.FingerprintSha256]);

		Assert.AreEqual(HostKeyTrust.Trusted, verdict.Trust);
	}

	[TestMethod]
	public void A_mismatching_pin_is_rejected_even_when_the_key_is_stored()
	{
		HostKeyVerdict verdict = HostKeyPolicy.Evaluate(KeyA, [KeyA], [KeyB.FingerprintSha256]);

		Assert.AreEqual(HostKeyTrust.PinMismatch, verdict.Trust);
		Assert.IsFalse(verdict.IsTrusted);
	}

	[TestMethod]
	public void Any_of_several_pins_matches()
	{
		Assert.IsTrue(HostKeyPolicy.Evaluate(KeyB, [], [KeyA.FingerprintSha256, KeyB.FingerprintSha256]).IsTrusted);
	}

	[TestMethod]
	public void An_empty_pin_list_means_no_pinning()
	{
		Assert.AreEqual(HostKeyTrust.UnknownHost, HostKeyPolicy.Evaluate(KeyA, [], []).Trust);
		Assert.AreEqual(HostKeyTrust.Trusted, HostKeyPolicy.Evaluate(KeyA, [KeyA], []).Trust);
	}

	[TestMethod]
	public void Pin_comparison_is_case_sensitive_because_base64_is()
	{
		string lowered = KeyA.FingerprintSha256.ToLowerInvariant();

		Assert.AreEqual(HostKeyTrust.PinMismatch, HostKeyPolicy.Evaluate(KeyA, [], [lowered]).Trust);
	}

	[TestMethod]
	public void Only_sha256_fingerprints_are_valid_pins()
	{
		Assert.IsTrue(HostKeyPolicy.IsValidFingerprint(KeyA.FingerprintSha256));
		Assert.IsTrue(HostKeyPolicy.IsValidFingerprint("  " + KeyA.FingerprintSha256 + "  "));

		Assert.IsFalse(HostKeyPolicy.IsValidFingerprint(null));
		Assert.IsFalse(HostKeyPolicy.IsValidFingerprint(string.Empty));
		Assert.IsFalse(HostKeyPolicy.IsValidFingerprint("SHA256:tooshort"));
		Assert.IsFalse(HostKeyPolicy.IsValidFingerprint(KeyA.FingerprintSha256 + "="), "padded base64 is not the OpenSSH format");
		Assert.IsFalse(HostKeyPolicy.IsValidFingerprint("MD5:aa:bb:cc:dd:ee:ff:00:11:22:33:44:55:66:77:88:99"), "legacy MD5 fingerprints are rejected");
		Assert.IsFalse(HostKeyPolicy.IsValidFingerprint(KeyA.FingerprintSha256.Replace("SHA256:", "sha256:", StringComparison.Ordinal)));
	}
}
