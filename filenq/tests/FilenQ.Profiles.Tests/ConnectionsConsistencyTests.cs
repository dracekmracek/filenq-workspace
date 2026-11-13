// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers.Binary;
using System.Text;
using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using FilenQ.Profiles.Endpoints;

namespace FilenQ.Profiles.Tests;

/// <summary>
/// A profile feeds <c>FilenQ.Connections</c>: its address becomes the identity of a trusted host, its host key pin is compared with the
/// key a server presents, and its legacy algorithm flags decide what the client offers. The two libraries must mean the same thing by all of
/// them, or a pin that looks valid would never match, an address would be trusted under two identities, and an opt-in the user saved would
/// switch on a different algorithm.
/// </summary>
[TestClass]
public sealed class ConnectionsConsistencyTests
{
	private static HostPublicKey SyntheticKey(byte seed)
	{
		byte[] type = Encoding.ASCII.GetBytes("ssh-ed25519");
		byte[] blob = new byte[4 + type.Length + 4 + 32];

		BinaryPrimitives.WriteUInt32BigEndian(blob, (uint)type.Length);
		type.CopyTo(blob, 4);
		BinaryPrimitives.WriteUInt32BigEndian(blob.AsSpan(4 + type.Length), 32);

		for (int i = 0; i < 32; i++)
			blob[4 + type.Length + 4 + i] = unchecked((byte)(seed + i));

		return new HostPublicKey(blob);
	}

	[TestMethod]
	public void A_fingerprint_computed_by_the_connection_library_is_accepted_as_a_pin()
	{
		string pin = SyntheticKey(1).FingerprintSha256;

		HostProfile profile = Samples.WithEndpoints(Samples.Profile(1), Samples.Ssh(1) with { HostKeyPin = pin });

		Assert.IsTrue(HostKeyPolicy.IsValidFingerprint(pin));
		Assert.IsEmpty(Samples.Problems(profile));
	}

	[TestMethod]
	[DataRow("SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
	[DataRow("  SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA  ")]
	[DataRow("SHA256:abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOP+")]
	[DataRow("SHA256:abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOP/")]
	[DataRow("sha256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
	[DataRow("SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
	[DataRow("SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
	[DataRow("SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
	[DataRow("SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA-")]
	[DataRow("SHA1:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
	[DataRow("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
	public void The_pin_shape_is_judged_the_same_in_both_libraries(string pin)
	{
		HostProfile profile = Samples.WithEndpoints(Samples.Profile(1), Samples.Ssh(1) with { HostKeyPin = pin });

		bool profilesAccept = !Samples.Problems(profile).Any(problem => problem.Path == "Endpoints[0].HostKeyPin");

		Assert.AreEqual(HostKeyPolicy.IsValidFingerprint(pin), profilesAccept, $"pin '{pin}'");
	}

	[TestMethod]
	[DataRow("Example.COM.")]
	[DataRow("[2001:DB8:0:0:0:0:0:1]")]
	[DataRow("m\u00fcnchen.example.test")]
	[DataRow("10.0.0.1")]
	[DataRow("2001:db8::1")]
	[DataRow("localhost")]
	public void A_canonical_address_is_its_own_host_identity(string input)
	{
		string canonical = HostAddress.Normalize(input);

		Assert.AreEqual(canonical, new HostEndpoint(canonical, 22).Host);
	}

	[TestMethod]
	public void Canonicalizing_is_what_makes_two_spellings_of_one_address_one_identity()
	{
		const string Long = "2001:DB8:0:0:0:0:0:1";
		const string Short = "2001:db8::1";

		Assert.AreNotEqual(new HostEndpoint(Long, 22).Host, new HostEndpoint(Short, 22).Host, "the connection library alone would trust one server under two identities");
		Assert.AreEqual(new HostEndpoint(HostAddress.Normalize(Long), 22).Host, new HostEndpoint(HostAddress.Normalize(Short), 22).Host);
	}

	[TestMethod]
	public void The_stored_legacy_algorithm_flags_mean_the_same_as_the_ones_the_connection_library_applies()
	{
		// The profile stores the flags as a number or a name; the connection library receives them by a cast. Every flag must exist under the
		// same name with the same value on both sides, and neither side may have one more.
		Dictionary<string, int> stored = Enum.GetValues<LegacySshAlgorithms>().ToDictionary(static v => v.ToString(), static v => (int)v);
		Dictionary<string, int> applied = Enum.GetValues<SshLegacyAlgorithms>().ToDictionary(static v => v.ToString(), static v => (int)v);

		CollectionAssert.AreEquivalent(stored.Keys.ToArray(), applied.Keys.ToArray(), "the two enums define different flags");

		foreach ((string name, int value) in stored)
			Assert.AreEqual(value, applied[name], $"{name} has a different value in the connection library");
	}
}
