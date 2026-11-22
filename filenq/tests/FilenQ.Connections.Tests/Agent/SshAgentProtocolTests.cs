// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.Agent;
using FilenQ.Connections.Keys;

namespace FilenQ.Connections.Tests.Agent;

/// <summary>What is said to an SSH agent and how its answers are read. Pure: no agent and no socket, only bytes.</summary>
[TestClass]
public sealed class SshAgentProtocolTests
{
	// ---- Requests ----

	[TestMethod]
	public void The_request_for_the_keys_is_one_byte_of_type_11()
		=> CollectionAssert.AreEqual(new byte[] { 11 }, SshAgentProtocol.RequestIdentities());

	[TestMethod]
	public void A_request_to_sign_is_type_13_the_key_the_data_and_the_flags()
	{
		byte[] blob = AgentTestData.Ed25519Blob();
		byte[] data = [0xAA, 0xBB, 0xCC];

		byte[] request = SshAgentProtocol.SignRequest(blob, data, SshAgentSignatureHash.Sha512);

		byte[] expected = new SshWireWriter().WriteByte(13).WriteString(blob).WriteString(data).WriteUInt32(4).ToArray();
		CollectionAssert.AreEqual(expected, request);
	}

	[TestMethod]
	[DataRow(SshAgentSignatureHash.Default, 0u)]
	[DataRow(SshAgentSignatureHash.Sha256, 2u)]
	[DataRow(SshAgentSignatureHash.Sha512, 4u)]
	public void The_hash_goes_out_as_the_flags_the_protocol_defines(SshAgentSignatureHash hash, uint flags)
	{
		byte[] request = SshAgentProtocol.SignRequest(AgentTestData.Ed25519Blob(), [1], hash);

		Assert.AreEqual(flags, System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(request.AsSpan(request.Length - 4)));
	}

	// ---- The name of a signature ----

	[TestMethod]
	[DataRow("ed25519", SshAgentSignatureHash.Default, "ssh-ed25519")]
	[DataRow("ecdsa256", SshAgentSignatureHash.Default, "ecdsa-sha2-nistp256")]
	[DataRow("ecdsa384", SshAgentSignatureHash.Default, "ecdsa-sha2-nistp384")]
	[DataRow("ecdsa521", SshAgentSignatureHash.Default, "ecdsa-sha2-nistp521")]
	[DataRow("rsa", SshAgentSignatureHash.Default, "ssh-rsa")]
	[DataRow("rsa", SshAgentSignatureHash.Sha256, "rsa-sha2-256")]
	[DataRow("rsa", SshAgentSignatureHash.Sha512, "rsa-sha2-512")]
	public void The_name_of_the_signature_follows_the_key_and_the_hash(string kind, SshAgentSignatureHash hash, string expected)
		=> Assert.AreEqual(expected, SshAgentProtocol.SignatureAlgorithm(KeyOf(kind), hash));

	[TestMethod]
	[DataRow("ed25519", SshAgentSignatureHash.Sha256)]
	[DataRow("ecdsa256", SshAgentSignatureHash.Sha512)]
	public void Only_an_rsa_key_has_a_choice_of_hash(string kind, SshAgentSignatureHash hash)
		=> Assert.ThrowsExactly<ArgumentException>(() => SshAgentProtocol.SignatureAlgorithm(KeyOf(kind), hash));

	[TestMethod]
	public void A_number_that_is_no_hash_is_refused_for_an_rsa_key()
		=> Assert.ThrowsExactly<ArgumentException>(() => SshAgentProtocol.SignatureAlgorithm(KeyOf("rsa"), (SshAgentSignatureHash)6));

	// ---- The list of keys ----

	[TestMethod]
	public void An_empty_list_has_no_keys_and_skips_nothing()
	{
		SshAgentIdentities identities = SshAgentProtocol.ParseIdentities(AgentTestData.IdentitiesAnswer([]));

		Assert.IsEmpty(identities.Keys);
		Assert.AreEqual(0, identities.Skipped);
	}

	[TestMethod]
	public void The_keys_are_read_in_the_order_the_agent_lists_them_with_their_types_and_sizes()
	{
		byte[] answer = AgentTestData.IdentitiesAnswer(
		[
			(AgentTestData.RsaBlob(3072, 4), "rsa key"),
			(AgentTestData.Ed25519Blob(1), "ed key"),
			(AgentTestData.EcdsaBlob("nistp384", 2), "ecdsa key"),
		]);

		SshAgentIdentities identities = SshAgentProtocol.ParseIdentities(answer);

		Assert.HasCount(3, identities.Keys);
		Assert.AreEqual(0, identities.Skipped);
		Assert.AreEqual("ssh-rsa", identities.Keys[0].Algorithm);
		Assert.AreEqual(3072, identities.Keys[0].Bits);
		Assert.AreEqual("ssh-ed25519", identities.Keys[1].Algorithm);
		Assert.AreEqual("ecdsa-sha2-nistp384", identities.Keys[2].Algorithm);
		Assert.AreEqual(384, identities.Keys[2].Bits);
		Assert.AreEqual("ed key", identities.Keys[1].Comment);
		Assert.StartsWith("SHA256:", identities.Keys[1].FingerprintSha256, StringComparison.Ordinal);
	}

	[TestMethod]
	public void A_key_is_the_same_key_as_the_one_a_public_key_line_names()
	{
		byte[] blob = AgentTestData.Ed25519Blob(9);
		SshPublicKey fromFile = SshPublicKey.Parse("ssh-ed25519 " + Convert.ToBase64String(blob) + " from a file");

		SshAgentIdentities identities = SshAgentProtocol.ParseIdentities(AgentTestData.IdentitiesAnswer([(blob, "from the agent")]));

		Assert.AreEqual(fromFile, identities.Keys[0]);
		Assert.AreEqual(fromFile.FingerprintSha256, identities.Keys[0].FingerprintSha256);
	}

	[TestMethod]
	public void A_comment_loses_its_control_characters_and_is_cut_short_when_it_is_very_long()
	{
		string nasty = "line one\nline two\r\u001b[31mred\u0000end";
		string endless = new('x', 5000);

		SshAgentIdentities identities = SshAgentProtocol.ParseIdentities(AgentTestData.IdentitiesAnswer(
		[
			(AgentTestData.Ed25519Blob(1), nasty),
			(AgentTestData.Ed25519Blob(2), endless),
		]));

		Assert.IsFalse(identities.Keys[0].Comment.Any(char.IsControl), "a comment has no control characters");
		Assert.AreEqual("line one line two  [31mred end", identities.Keys[0].Comment);
		Assert.IsLessThanOrEqualTo(512, identities.Keys[1].Comment.Length);
		Assert.IsGreaterThan(100, identities.Keys[1].Comment.Length);
	}

	[TestMethod]
	public void A_certificate_a_damaged_key_and_a_key_type_that_is_not_known_are_skipped_not_fatal()
	{
		byte[] unknownType = new SshWireWriter().WriteString("ssh-made-up").WriteString(AgentTestData.Pattern(32, 3)).ToArray();

		SshAgentIdentities identities = SshAgentProtocol.ParseIdentities(AgentTestData.IdentitiesAnswer(
		[
			(AgentTestData.CertificateBlob(), "certificate"),
			(AgentTestData.Ed25519Blob(1), "good"),
			(AgentTestData.Ed25519Blob(2, keyLength: 31), "too short"),
			(unknownType, "unknown"),
			(Array.Empty<byte>(), "nothing"),
			(AgentTestData.Ed25519Blob(3), "good as well"),
		]));

		Assert.HasCount(2, identities.Keys);
		Assert.AreEqual(4, identities.Skipped);
		Assert.AreEqual("good", identities.Keys[0].Comment);
		Assert.AreEqual("good as well", identities.Keys[1].Comment);
	}

	[TestMethod]
	public void A_key_that_is_listed_twice_is_held_once()
	{
		byte[] blob = AgentTestData.Ed25519Blob(5);

		SshAgentIdentities identities = SshAgentProtocol.ParseIdentities(AgentTestData.IdentitiesAnswer([(blob, "first"), (blob, "second")]));

		Assert.HasCount(1, identities.Keys);
		Assert.AreEqual("first", identities.Keys[0].Comment);
		Assert.AreEqual(1, identities.Skipped);
	}

	[TestMethod]
	public void A_key_in_a_security_key_is_listed_as_a_key_and_left_to_whoever_offers_keys()
	{
		SshAgentIdentities identities = SshAgentProtocol.ParseIdentities(AgentTestData.IdentitiesAnswer([(AgentTestData.SecurityKeyBlob(), "token")]));

		Assert.HasCount(1, identities.Keys);
		Assert.AreEqual("sk-ssh-ed25519@openssh.com", identities.Keys[0].Algorithm);
	}

	[TestMethod]
	public void A_list_of_the_most_entries_that_are_allowed_is_read_and_one_more_is_not()
	{
		byte[] blob = AgentTestData.Ed25519Blob(1);
		(byte[], string)[] most = [.. Enumerable.Range(0, 2048).Select(_ => (blob, string.Empty))];

		SshAgentIdentities identities = SshAgentProtocol.ParseIdentities(AgentTestData.IdentitiesAnswer(most));

		Assert.HasCount(1, identities.Keys);
		Assert.AreEqual(2047, identities.Skipped);

		SshAgentException failure = Assert.ThrowsExactly<SshAgentException>(
			() => SshAgentProtocol.ParseIdentities(AgentTestData.IdentitiesAnswer([.. most, (blob, string.Empty)])));

		Assert.AreEqual(SshAgentFailureReason.BadAnswer, failure.Reason);
	}

	[TestMethod]
	public void A_count_that_is_larger_than_the_message_can_hold_is_refused_without_reading_on()
	{
		byte[] answer = AgentTestData.IdentitiesAnswer([(AgentTestData.Ed25519Blob(), "one")], count: uint.MaxValue);

		Assert.AreEqual(SshAgentFailureReason.BadAnswer, Assert.ThrowsExactly<SshAgentException>(() => SshAgentProtocol.ParseIdentities(answer)).Reason);
	}

	[TestMethod]
	public void A_count_that_is_larger_than_the_entries_is_refused()
	{
		byte[] answer = AgentTestData.IdentitiesAnswer([(AgentTestData.Ed25519Blob(), "one")], count: 2);

		Assert.AreEqual(SshAgentFailureReason.BadAnswer, Assert.ThrowsExactly<SshAgentException>(() => SshAgentProtocol.ParseIdentities(answer)).Reason);
	}

	[TestMethod]
	public void A_count_that_is_smaller_than_the_entries_is_refused_because_something_is_left_over()
	{
		byte[] answer = AgentTestData.IdentitiesAnswer([(AgentTestData.Ed25519Blob(1), "one"), (AgentTestData.Ed25519Blob(2), "two")], count: 1);

		Assert.AreEqual(SshAgentFailureReason.BadAnswer, Assert.ThrowsExactly<SshAgentException>(() => SshAgentProtocol.ParseIdentities(answer)).Reason);
	}

	[TestMethod]
	public void A_byte_after_the_last_entry_is_refused()
	{
		byte[] answer = [.. AgentTestData.IdentitiesAnswer([(AgentTestData.Ed25519Blob(), "one")]), 0];

		Assert.AreEqual(SshAgentFailureReason.BadAnswer, Assert.ThrowsExactly<SshAgentException>(() => SshAgentProtocol.ParseIdentities(answer)).Reason);
	}

	[TestMethod]
	public void A_list_that_stops_in_the_middle_of_an_entry_is_refused_wherever_it_stops()
	{
		byte[] answer = AgentTestData.IdentitiesAnswer([(AgentTestData.Ed25519Blob(), "one"), (AgentTestData.EcdsaBlob(), "two")]);

		for (int length = 1; length < answer.Length; length++)
		{
			byte[] cut = answer[..length];
			SshAgentException failure = Assert.ThrowsExactly<SshAgentException>(() => SshAgentProtocol.ParseIdentities(cut), $"an answer cut to {length} bytes");
			Assert.AreEqual(SshAgentFailureReason.BadAnswer, failure.Reason, $"an answer cut to {length} bytes");
		}
	}

	[TestMethod]
	public void A_length_that_reaches_beyond_the_message_is_refused()
	{
		// The first entry says that its key is 1 GiB long.
		byte[] answer = new SshWireWriter().WriteByte(12).WriteUInt32(1).WriteUInt32(0x4000_0000).WriteRaw([1, 2, 3]).ToArray();

		Assert.AreEqual(SshAgentFailureReason.BadAnswer, Assert.ThrowsExactly<SshAgentException>(() => SshAgentProtocol.ParseIdentities(answer)).Reason);
	}

	[TestMethod]
	public void An_answer_with_nothing_in_it_is_refused()
		=> Assert.AreEqual(SshAgentFailureReason.BadAnswer, Assert.ThrowsExactly<SshAgentException>(() => SshAgentProtocol.ParseIdentities([])).Reason);

	[TestMethod]
	[DataRow((byte)6)]
	[DataRow((byte)14)]
	[DataRow((byte)0)]
	[DataRow((byte)255)]
	public void An_answer_of_another_type_than_a_list_is_refused(byte type)
	{
		SshAgentException failure = Assert.ThrowsExactly<SshAgentException>(() => SshAgentProtocol.ParseIdentities(AgentTestData.IdentitiesAnswer([], type: type)));

		Assert.AreEqual(SshAgentFailureReason.BadAnswer, failure.Reason);
		Assert.Contains($"type {type}", failure.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void An_empty_answer_is_not_an_answer_and_says_so()
	{
		SshAgentException list = Assert.ThrowsExactly<SshAgentException>(() => SshAgentProtocol.ParseIdentities([]));
		SshAgentException sign = Assert.ThrowsExactly<SshAgentException>(() => SshAgentProtocol.ParseSignature([], KeyOf("ed25519"), SshAgentSignatureHash.Default));

		Assert.AreEqual(SshAgentFailureReason.BadAnswer, list.Reason);
		Assert.Contains("empty answer", list.Message, StringComparison.Ordinal);
		Assert.AreEqual(SshAgentFailureReason.BadAnswer, sign.Reason);
		Assert.Contains("empty answer", sign.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	public void A_failure_message_is_the_agent_declining_to_list_its_keys()
	{
		SshAgentException failure = Assert.ThrowsExactly<SshAgentException>(() => SshAgentProtocol.ParseIdentities([5]));

		Assert.AreEqual(SshAgentFailureReason.Refused, failure.Reason);
	}

	// ---- The signature ----

	[TestMethod]
	public void A_signature_of_the_kind_that_was_asked_for_is_given_on_as_the_agent_made_it()
	{
		SshPublicKey key = KeyOf("ed25519");
		byte[] signature = AgentTestData.Pattern(64, 9);

		byte[] blob = SshAgentProtocol.ParseSignature(AgentTestData.SignAnswer("ssh-ed25519", signature), key, SshAgentSignatureHash.Default);

		CollectionAssert.AreEqual(new SshWireWriter().WriteString("ssh-ed25519").WriteString(signature).ToArray(), blob);
	}

	[TestMethod]
	[DataRow(SshAgentSignatureHash.Sha256, "rsa-sha2-256")]
	[DataRow(SshAgentSignatureHash.Sha512, "rsa-sha2-512")]
	[DataRow(SshAgentSignatureHash.Default, "ssh-rsa")]
	public void An_rsa_signature_is_taken_when_it_has_the_name_of_the_hash_that_was_asked_for(SshAgentSignatureHash hash, string name)
	{
		byte[] blob = SshAgentProtocol.ParseSignature(AgentTestData.SignAnswer(name, AgentTestData.Pattern(384, 1)), KeyOf("rsa"), hash);

		Assert.IsNotEmpty(blob);
	}

	[TestMethod]
	[DataRow(SshAgentSignatureHash.Sha512, "rsa-sha2-256")]
	[DataRow(SshAgentSignatureHash.Sha512, "ssh-rsa")]
	[DataRow(SshAgentSignatureHash.Sha256, "rsa-sha2-512")]
	[DataRow(SshAgentSignatureHash.Default, "rsa-sha2-512")]
	public void A_signature_with_another_name_than_the_one_asked_for_is_refused_so_that_an_old_hash_never_sneaks_in(SshAgentSignatureHash hash, string name)
	{
		SshAgentException failure = Assert.ThrowsExactly<SshAgentException>(
			() => SshAgentProtocol.ParseSignature(AgentTestData.SignAnswer(name, AgentTestData.Pattern(384, 1)), KeyOf("rsa"), hash));

		Assert.AreEqual(SshAgentFailureReason.BadAnswer, failure.Reason);
	}

	[TestMethod]
	public void A_signature_of_another_key_type_than_the_key_is_refused()
	{
		SshAgentException failure = Assert.ThrowsExactly<SshAgentException>(
			() => SshAgentProtocol.ParseSignature(AgentTestData.SignAnswer("ecdsa-sha2-nistp256", AgentTestData.Pattern(70, 1)), KeyOf("ed25519"), SshAgentSignatureHash.Default));

		Assert.AreEqual(SshAgentFailureReason.BadAnswer, failure.Reason);
	}

	[TestMethod]
	public void An_empty_signature_and_one_that_is_too_long_are_refused()
	{
		SshPublicKey key = KeyOf("ed25519");

		Assert.AreEqual(
			SshAgentFailureReason.BadAnswer,
			Assert.ThrowsExactly<SshAgentException>(() => SshAgentProtocol.ParseSignature(AgentTestData.SignAnswer("ssh-ed25519", []), key, SshAgentSignatureHash.Default)).Reason);

		byte[] longest = AgentTestData.Pattern(8 * 1024, 1);
		Assert.IsNotEmpty(SshAgentProtocol.ParseSignature(AgentTestData.SignAnswer("ssh-ed25519", longest), key, SshAgentSignatureHash.Default));

		Assert.AreEqual(
			SshAgentFailureReason.BadAnswer,
			Assert.ThrowsExactly<SshAgentException>(() => SshAgentProtocol.ParseSignature(AgentTestData.SignAnswer("ssh-ed25519", AgentTestData.Pattern((8 * 1024) + 1, 1)), key, SshAgentSignatureHash.Default)).Reason);
	}

	[TestMethod]
	public void Bytes_after_the_signature_are_refused_inside_it_and_after_it()
	{
		SshPublicKey key = KeyOf("ed25519");
		byte[] inner = new SshWireWriter().WriteString("ssh-ed25519").WriteString(AgentTestData.Pattern(64, 1)).WriteByte(0).ToArray();
		byte[] insideTooLong = new SshWireWriter().WriteByte(14).WriteString(inner).ToArray();
		byte[] afterIt = [.. AgentTestData.SignAnswer("ssh-ed25519", AgentTestData.Pattern(64, 1)), 0];

		Assert.AreEqual(SshAgentFailureReason.BadAnswer, Assert.ThrowsExactly<SshAgentException>(() => SshAgentProtocol.ParseSignature(insideTooLong, key, SshAgentSignatureHash.Default)).Reason);
		Assert.AreEqual(SshAgentFailureReason.BadAnswer, Assert.ThrowsExactly<SshAgentException>(() => SshAgentProtocol.ParseSignature(afterIt, key, SshAgentSignatureHash.Default)).Reason);
	}

	[TestMethod]
	public void A_signature_that_stops_in_the_middle_is_refused_wherever_it_stops()
	{
		SshPublicKey key = KeyOf("ed25519");
		byte[] answer = AgentTestData.SignAnswer("ssh-ed25519", AgentTestData.Pattern(64, 1));

		for (int length = 1; length < answer.Length; length++)
		{
			byte[] cut = answer[..length];
			Assert.AreEqual(
				SshAgentFailureReason.BadAnswer,
				Assert.ThrowsExactly<SshAgentException>(() => SshAgentProtocol.ParseSignature(cut, key, SshAgentSignatureHash.Default), $"an answer cut to {length} bytes").Reason,
				$"an answer cut to {length} bytes");
		}
	}

	[TestMethod]
	public void A_failure_message_is_the_agent_declining_to_sign()
	{
		SshAgentException failure = Assert.ThrowsExactly<SshAgentException>(() => SshAgentProtocol.ParseSignature([5], KeyOf("ed25519"), SshAgentSignatureHash.Default));

		Assert.AreEqual(SshAgentFailureReason.Refused, failure.Reason);
	}

	[TestMethod]
	[DataRow((byte)6)]
	[DataRow((byte)12)]
	[DataRow((byte)0)]
	public void An_answer_of_another_type_than_a_signature_is_refused(byte type)
	{
		SshAgentException failure = Assert.ThrowsExactly<SshAgentException>(
			() => SshAgentProtocol.ParseSignature(AgentTestData.SignAnswer("ssh-ed25519", AgentTestData.Pattern(64, 1), type), KeyOf("ed25519"), SshAgentSignatureHash.Default));

		Assert.AreEqual(SshAgentFailureReason.BadAnswer, failure.Reason);
	}

	[TestMethod]
	public void No_message_of_the_agent_is_repeated_in_what_a_failure_says()
	{
		// The messages are shown to people and written to logs: they say what went wrong in general words, never what the agent sent.
		byte[] hostile = AgentTestData.IdentitiesAnswer([(AgentTestData.Ed25519Blob(), "SECRET-COMMENT")], count: 7);

		SshAgentException failure = Assert.ThrowsExactly<SshAgentException>(() => SshAgentProtocol.ParseIdentities(hostile));

		Assert.DoesNotContain("SECRET-COMMENT", failure.ToString(), StringComparison.Ordinal);
	}

	private static SshPublicKey KeyOf(string kind)
	{
		return kind switch
		{
			"ed25519" => AgentTestData.Key(AgentTestData.Ed25519Blob()),
			"ecdsa256" => AgentTestData.Key(AgentTestData.EcdsaBlob("nistp256")),
			"ecdsa384" => AgentTestData.Key(AgentTestData.EcdsaBlob("nistp384")),
			"ecdsa521" => AgentTestData.Key(AgentTestData.EcdsaBlob("nistp521")),
			"rsa" => AgentTestData.Key(AgentTestData.RsaBlob()),
			_ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
		};
	}
}
