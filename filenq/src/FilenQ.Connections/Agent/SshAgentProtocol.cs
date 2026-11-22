// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.Connections.Keys;

namespace FilenQ.Connections.Agent;

/// <summary>Which hash a signature is made with. Only an RSA key has a choice; the protocol carries it as the flags of the request to sign.</summary>
public enum SshAgentSignatureHash : uint
{
	/// <summary>The signature that the key type has by itself. For an RSA key that is <c>ssh-rsa</c>, a signature made with SHA-1, which servers have been leaving out for years.</summary>
	Default = 0,

	/// <summary>An RSA signature made with SHA-256 (<c>rsa-sha2-256</c>).</summary>
	Sha256 = 2,

	/// <summary>An RSA signature made with SHA-512 (<c>rsa-sha2-512</c>).</summary>
	Sha512 = 4,
}

/// <summary>The keys that an SSH agent holds, as far as this library can use them.</summary>
/// <param name="Keys">The keys, in the order the agent lists them. A key is held once: a second entry for a key that was listed is not repeated.</param>
/// <param name="Skipped">
/// How many entries of the agent's list are not in <paramref name="Keys"/>: certificates, a key type that this library does not take, an entry that is damaged, and a key that was listed twice.
/// </param>
public sealed record SshAgentIdentities(IReadOnlyList<SshPublicKey> Keys, int Skipped);

/// <summary>
/// The two requests of the SSH agent protocol that a client needs, listing the keys and signing, and the strict reading of their answers (draft-miller-ssh-agent, sections 3.1
/// and 3.2; OpenSSH's agent is its reference). An answer is read from what it says and nothing more: a length that reaches beyond the message, a count that does not
/// match the entries, and bytes that are left over are all refused, because the agent is another program whose answers are no more trusted than a server's.
/// </summary>
internal static class SshAgentProtocol
{
	internal const byte MessageFailure = 5;
	internal const byte MessageRequestIdentities = 11;
	internal const byte MessageIdentitiesAnswer = 12;
	internal const byte MessageSignRequest = 13;
	internal const byte MessageSignResponse = 14;

	/// <summary>The longest message that is sent or read: the limit of OpenSSH's agent (256 KiB), which bounds what a broken agent can make this process hold.</summary>
	internal const int MaxMessageLength = 256 * 1024;

	/// <summary>The most entries that an answer may list; <c>ssh-add</c> takes no more.</summary>
	internal const int MaxIdentities = 2048;

	/// <summary>The most bytes a signature that is asked for may cover. What an SSH login signs is a few hundred bytes (the session identifier and the request).</summary>
	internal const int MaxSignedDataLength = 64 * 1024;

	/// <summary>The longest signature that is taken: the signature of an RSA key of 16384 bits is 2048 bytes.</summary>
	internal const int MaxSignatureLength = 8 * 1024;

	internal static byte[] RequestIdentities()
		=> [MessageRequestIdentities];

	internal static byte[] SignRequest(ReadOnlySpan<byte> keyBlob, ReadOnlySpan<byte> data, SshAgentSignatureHash hash)
	{
		SshWireWriter writer = new(keyBlob.Length + data.Length + 16);

		return writer
			.WriteByte(MessageSignRequest)
			.WriteString(keyBlob)
			.WriteString(data)
			.WriteUInt32((uint)hash)
			.ToArray();
	}

	/// <summary>The name of the signature that a key makes with the hash, which the agent writes in front of the signature and which the server's list of accepted algorithms is matched against.</summary>
	/// <exception cref="ArgumentException">The hash does not belong to the key: a hash other than the default for a key that is not an RSA key, or a value that is no hash.</exception>
	internal static string SignatureAlgorithm(SshPublicKey key, SshAgentSignatureHash hash)
	{
		if (key.Algorithm is "ssh-rsa")
		{
			return hash switch
			{
				SshAgentSignatureHash.Default => "ssh-rsa",
				SshAgentSignatureHash.Sha256 => "rsa-sha2-256",
				SshAgentSignatureHash.Sha512 => "rsa-sha2-512",
				_ => throw new ArgumentException("An RSA key signs with SHA-256 or SHA-512, or with the default, which is the old SHA-1 signature.", nameof(hash)),
			};
		}

		return hash is SshAgentSignatureHash.Default
			? key.Algorithm
			: throw new ArgumentException("Only an RSA key has a choice of hash.", nameof(hash));
	}

	/// <summary>Reads the answer to a request for the keys.</summary>
	/// <exception cref="SshAgentException">The agent refused (<see cref="SshAgentFailureReason.Refused"/>), or the answer is not an answer to this request (<see cref="SshAgentFailureReason.BadAnswer"/>).</exception>
	internal static SshAgentIdentities ParseIdentities(ReadOnlySpan<byte> answer)
	{
		SshBlobReader reader = StartAnswer(answer, MessageIdentitiesAnswer, "The SSH agent refused to list its keys.");

		if (!reader.TryReadUInt32(out uint count) || count > MaxIdentities)
			throw BadAnswer("The list of keys of the SSH agent is not valid.");

		List<SshPublicKey> keys = [];
		HashSet<SshPublicKey> seen = [];
		int skipped = 0;

		for (uint entry = 0; entry < count; entry++)
		{
			if (!reader.TryReadString(out ReadOnlySpan<byte> blob) || !reader.TryReadString(out ReadOnlySpan<byte> comment))
				throw BadAnswer("The list of keys of the SSH agent ends in the middle of a key.");

			if (SshPublicKey.TryFromBlob(blob, comment, out SshPublicKey? key) && seen.Add(key))
				keys.Add(key);
			else
				skipped++;
		}

		if (!reader.AtEnd)
			throw BadAnswer("The list of keys of the SSH agent holds more than it says.");

		return new SshAgentIdentities(keys, skipped);
	}

	/// <summary>Reads the answer to a request to sign, and checks that the signature is of the kind that was asked for.</summary>
	/// <returns>The signature in the form that goes into a login request: the name of the algorithm and the signature, each as a string.</returns>
	/// <exception cref="SshAgentException">The agent refused (<see cref="SshAgentFailureReason.Refused"/>), or the answer is not a signature of the kind that was asked for (<see cref="SshAgentFailureReason.BadAnswer"/>).</exception>
	internal static byte[] ParseSignature(ReadOnlySpan<byte> answer, SshPublicKey key, SshAgentSignatureHash hash)
	{
		SshBlobReader reader = StartAnswer(answer, MessageSignResponse, "The SSH agent would not sign: it may be locked, or the use of the key may have been declined.");

		if (!reader.TryReadString(out ReadOnlySpan<byte> signature) || !reader.AtEnd)
			throw BadAnswer("The signature of the SSH agent is not valid.");

		// What the server is given is the agent's blob as it is, so what it holds is read here once more, and has to be what was asked for.
		SshBlobReader parts = new(signature);

		if (!parts.TryReadString(out ReadOnlySpan<byte> name) || !parts.TryReadString(out ReadOnlySpan<byte> value) || !parts.AtEnd
			|| value.IsEmpty || value.Length > MaxSignatureLength)
		{
			throw BadAnswer("The signature of the SSH agent is not valid.");
		}

		if (!name.SequenceEqual(Encoding.ASCII.GetBytes(SignatureAlgorithm(key, hash))))
			throw BadAnswer("The SSH agent signed in another way than it was asked to.");

		return signature.ToArray();
	}

	private static SshBlobReader StartAnswer(ReadOnlySpan<byte> answer, byte expectedType, string refusal)
	{
		SshBlobReader reader = new(answer);

		if (!reader.TryReadByte(out byte type))
			throw BadAnswer("The SSH agent sent an empty answer.");

		if (type is MessageFailure)
			throw new SshAgentException(SshAgentFailureReason.Refused, refusal);

		if (type != expectedType)
			throw BadAnswer($"The SSH agent answered with a message of type {type}, which does not answer the request.");

		return reader;
	}

	private static SshAgentException BadAnswer(string message)
		=> new(SshAgentFailureReason.BadAnswer, message);
}
