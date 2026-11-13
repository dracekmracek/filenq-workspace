// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections;
using FilenQ.Connections.Ssh;
using Renci.SshNet;

namespace FilenQ.Connections.Tests;

/// <summary>
/// Which SSH algorithms a connection offers. SSH.NET offers old ones by default; the policy removes them unless the user opted in
/// for the host. No server is involved: the tests look at what the connection would offer. <see cref="SshLegacyServerTests"/> shows,
/// against a real server that speaks only old algorithms, that the offer decides whether the connection works.
/// </summary>
[TestClass]
public sealed class SshAlgorithmPolicyTests
{
	private static readonly SshLegacyAlgorithms[] SingleFlags =
	[
		SshLegacyAlgorithms.DiffieHellmanSha1,
		SshLegacyAlgorithms.CbcCiphers,
		SshLegacyAlgorithms.TripleDesCbc,
		SshLegacyAlgorithms.HmacSha1,
		SshLegacyAlgorithms.RsaSha1HostKey,
	];

	[TestMethod]
	public void Every_algorithm_that_the_ssh_library_offers_has_been_classified()
	{
		// An upgrade of SSH.NET can start offering an algorithm. It must not reach a server before somebody decided whether it is
		// modern or a legacy opt-in; otherwise the policy would silently let it through or silently drop a good one.
		List<string> unclassified = [];

		foreach ((string group, IReadOnlyList<string> names) in Offer(NewInfo()))
		{
			foreach (string name in names)
			{
				if (!SshAlgorithmPolicy.IsClassified(name))
					unclassified.Add($"{group}: {name}");
			}
		}

		Assert.IsEmpty(unclassified, "classify these algorithms in SshAlgorithmPolicy: " + string.Join("; ", unclassified));
	}

	[TestMethod]
	public void By_default_no_legacy_algorithm_is_offered()
	{
		ConnectionInfo info = NewInfo();
		SshAlgorithmPolicy.Apply(info, SshLegacyAlgorithms.None);

		foreach ((string group, IReadOnlyList<string> names) in Offer(info))
		{
			Assert.IsNotEmpty(names, $"{group} would be empty, so no server could be reached");

			foreach (string name in names)
				Assert.AreEqual(SshLegacyAlgorithms.None, SshAlgorithmPolicy.FlagFor(name), $"{group}: {name} is a legacy algorithm and was offered without an opt-in");
		}
	}

	[TestMethod]
	public void The_default_offer_covers_what_current_servers_need()
	{
		HashSet<string> everything = [.. Offer(NewInfo()).SelectMany(static g => g.Names)];
		ConnectionInfo info = NewInfo();
		SshAlgorithmPolicy.Apply(info, SshLegacyAlgorithms.None);
		HashSet<string> offered = [.. Offer(info).SelectMany(static g => g.Names)];

		// What OpenSSH offers by default and what the widely deployed servers (OpenSSH 8.x to 10.x, Dropbear, Windows OpenSSH) agree on.
		foreach (string required in new[]
		{
			"curve25519-sha256",
			"ecdh-sha2-nistp256",
			"diffie-hellman-group14-sha256",
			"aes256-ctr",
			"aes256-gcm@openssh.com",
			"chacha20-poly1305@openssh.com",
			"hmac-sha2-256-etm@openssh.com",
			"hmac-sha2-256",
			"ssh-ed25519",
			"ecdsa-sha2-nistp256",
			"rsa-sha2-512",
			"rsa-sha2-256",
		})
		{
			Assert.Contains(required, everything, $"{required} is no longer offered by SSH.NET at all");
			Assert.Contains(required, offered, $"{required} was removed by the policy");
		}
	}

	[TestMethod]
	public void Each_flag_enables_exactly_its_own_algorithms()
	{
		foreach (SshLegacyAlgorithms flag in SingleFlags)
		{
			ConnectionInfo info = NewInfo();
			SshAlgorithmPolicy.Apply(info, flag);

			HashSet<string> legacyOffered = [.. Offer(info).SelectMany(static g => g.Names).Where(static n => SshAlgorithmPolicy.FlagFor(n) is not SshLegacyAlgorithms.None)];
			HashSet<string> expected = [.. SshAlgorithmPolicy.NamesOf(flag)];

			Assert.IsNotEmpty(expected, $"{flag} must enable something");
			Assert.IsTrue(expected.SetEquals(legacyOffered), $"{flag}: offered legacy [{string.Join(", ", legacyOffered.Order())}], expected [{string.Join(", ", expected.Order())}]");
		}
	}

	[TestMethod]
	public void With_every_flag_set_every_algorithm_that_the_library_offers_is_available_again()
	{
		HashSet<string> before = [.. Offer(NewInfo()).SelectMany(static g => g.Names)];

		ConnectionInfo info = NewInfo();
		SshAlgorithmPolicy.Apply(info, SshAlgorithmPolicy.AllFlags);
		HashSet<string> after = [.. Offer(info).SelectMany(static g => g.Names)];

		Assert.IsTrue(before.SetEquals(after), "the opt-ins together must restore the library's own offer; removed: " + string.Join(", ", before.Except(after)));
	}

	[TestMethod]
	public void Legacy_algorithms_come_after_every_modern_one_so_a_server_that_has_both_uses_the_modern_one()
	{
		ConnectionInfo info = NewInfo();
		SshAlgorithmPolicy.Apply(info, SshAlgorithmPolicy.AllFlags);

		foreach ((string group, IReadOnlyList<string> names) in Offer(info))
		{
			int lastModern = -1;
			int firstLegacy = int.MaxValue;

			for (int i = 0; i < names.Count; i++)
			{
				if (SshAlgorithmPolicy.FlagFor(names[i]) is SshLegacyAlgorithms.None)
					lastModern = i;
				else
					firstLegacy = Math.Min(firstLegacy, i);
			}

			Assert.IsLessThan(firstLegacy, lastModern, $"{group}: a legacy algorithm is preferred over a modern one: {string.Join(", ", names)}");
		}
	}

	[TestMethod]
	public void The_order_of_the_modern_algorithms_is_not_changed()
	{
		ConnectionInfo untouched = NewInfo();
		ConnectionInfo restricted = NewInfo();
		SshAlgorithmPolicy.Apply(restricted, SshLegacyAlgorithms.None);

		foreach (((string group, IReadOnlyList<string> original), (_, IReadOnlyList<string> kept)) in Offer(untouched).Zip(Offer(restricted)))
		{
			string[] expected = [.. original.Where(kept.Contains)];
			CollectionAssert.AreEqual(expected, kept.ToArray(), $"{group}: the policy must only remove, never reorder");
		}
	}

	[TestMethod]
	public void Dsa_host_keys_are_never_offered()
	{
		ConnectionInfo info = NewInfo();
		SshAlgorithmPolicy.Apply(info, SshAlgorithmPolicy.AllFlags);

		Assert.DoesNotContain("ssh-dss", Offer(info).SelectMany(static g => g.Names));
	}

	[TestMethod]
	public void The_policy_names_the_algorithms_for_the_screen_that_asks_for_the_opt_in()
	{
		CollectionAssert.AreEquivalent(
			new[] { "diffie-hellman-group-exchange-sha1", "diffie-hellman-group14-sha1", "diffie-hellman-group1-sha1" },
			SshAlgorithmPolicy.NamesOf(SshLegacyAlgorithms.DiffieHellmanSha1).ToArray());
		CollectionAssert.AreEquivalent(new[] { "3des-cbc" }, SshAlgorithmPolicy.NamesOf(SshLegacyAlgorithms.TripleDesCbc).ToArray());
		Assert.IsEmpty(SshAlgorithmPolicy.NamesOf(SshLegacyAlgorithms.None));
	}

	[TestMethod]
	public void Negotiated_algorithms_report_which_opt_ins_the_connection_really_needed()
	{
		SshNegotiatedAlgorithms modern = new("curve25519-sha256", "ssh-ed25519", "chacha20-poly1305@openssh.com", "chacha20-poly1305@openssh.com", string.Empty, string.Empty);
		Assert.IsEmpty(modern.LegacyInUse);
		Assert.AreEqual(SshLegacyAlgorithms.None, modern.LegacyFlagsInUse);

		SshNegotiatedAlgorithms old = new("diffie-hellman-group14-sha1", "ssh-rsa", "aes128-cbc", "aes128-cbc", "hmac-sha1", "hmac-sha1");
		CollectionAssert.AreEquivalent(new[] { "diffie-hellman-group14-sha1", "ssh-rsa", "aes128-cbc", "hmac-sha1" }, old.LegacyInUse.ToArray());
		Assert.AreEqual(
			SshLegacyAlgorithms.DiffieHellmanSha1 | SshLegacyAlgorithms.RsaSha1HostKey | SshLegacyAlgorithms.CbcCiphers | SshLegacyAlgorithms.HmacSha1,
			old.LegacyFlagsInUse);
	}

	private static ConnectionInfo NewInfo()
		=> new("ssh.example.test", 22, "user", new PasswordAuthenticationMethod("user", "unused"));

	/// <summary>The algorithm groups of a connection info, in the order in which they would be offered.</summary>
	private static IEnumerable<(string Group, IReadOnlyList<string> Names)> Offer(ConnectionInfo info)
	{
		yield return ("key exchange", KeysOf(info.KeyExchangeAlgorithms));
		yield return ("cipher", KeysOf(info.Encryptions));
		yield return ("MAC", KeysOf(info.HmacAlgorithms));
		yield return ("host key", KeysOf(info.HostKeyAlgorithms));
		yield return ("compression", KeysOf(info.CompressionAlgorithms));
	}

	private static IReadOnlyList<string> KeysOf<TValue>(IDictionary<string, TValue> dictionary)
		=> [.. ((IEnumerable)dictionary.Keys).Cast<string>()];
}
