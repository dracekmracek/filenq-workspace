// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Parameters;

namespace FilenQ.Connections.Keys;

/// <summary>
/// Makes SSH key pairs of the kinds in <see cref="SshKeyKind"/> from the random numbers of the operating system, and gives them in the formats that OpenSSH reads and writes.
/// RSA and ECDSA keys come from the platform's cryptography; .NET has no Ed25519, so those come from BouncyCastle, which SSH.NET brings along anyway.
/// </summary>
public static class SshKeyGenerator
{
	/// <summary>The longest comment that a key can carry.</summary>
	public const int MaxCommentLength = 255;

	private const string Ed25519Name = "ssh-ed25519";
	private const string RsaName = "ssh-rsa";
	private const int Ed25519SeedLength = 32;

	/// <summary>Makes a key pair. The call keeps a processor busy for as long as the key takes: a few seconds for 4096 bits of RSA, so a user interface calls <see cref="GenerateAsync"/>.</summary>
	/// <param name="kind">The kind of key.</param>
	/// <param name="comment">What is written after the key in its public line and stored in the private key: usually <c>user@computer</c>. It may be empty.</param>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> is not a kind that exists.</exception>
	/// <exception cref="ArgumentException">The comment is too long or contains a control character.</exception>
	public static GeneratedSshKey Generate(SshKeyKind kind, string comment = "")
	{
		ValidateComment(comment);

		return kind switch
		{
			SshKeyKind.Ed25519 => FromEd25519Seed(RandomNumberGenerator.GetBytes(Ed25519SeedLength), comment),
			SshKeyKind.Rsa3072 => NewRsa(kind, 3072, comment),
			SshKeyKind.Rsa4096 => NewRsa(kind, 4096, comment),
			SshKeyKind.EcdsaP256 => NewEcdsa(kind, ECCurve.NamedCurves.nistP256, "nistp256", 256, comment),
			SshKeyKind.EcdsaP384 => NewEcdsa(kind, ECCurve.NamedCurves.nistP384, "nistp384", 384, comment),
			SshKeyKind.EcdsaP521 => NewEcdsa(kind, ECCurve.NamedCurves.nistP521, "nistp521", 521, comment),
			_ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "This kind of key is not known."),
		};
	}

	/// <summary>
	/// Makes a key pair on a thread of the pool, for a caller that must not wait for it. The work cannot be stopped once it has begun: when the token is canceled meanwhile, the call ends
	/// with <see cref="OperationCanceledException"/> as soon as the work is done and the key that it made is disposed, never handed out.
	/// </summary>
	/// <param name="kind">The kind of key.</param>
	/// <param name="comment">What is written after the key in its public line and stored in the private key. It may be empty.</param>
	/// <param name="cancellationToken">Cancels the call.</param>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> is not a kind that exists.</exception>
	/// <exception cref="ArgumentException">The comment is too long or contains a control character.</exception>
	public static async Task<GeneratedSshKey> GenerateAsync(SshKeyKind kind, string comment = "", CancellationToken cancellationToken = default)
	{
		ValidateComment(comment);

		if (!Enum.IsDefined(kind))
			throw new ArgumentOutOfRangeException(nameof(kind), kind, "This kind of key is not known.");

		cancellationToken.ThrowIfCancellationRequested();

		GeneratedSshKey key = await Task.Run(() => Generate(kind, comment), CancellationToken.None).ConfigureAwait(false);

		if (cancellationToken.IsCancellationRequested)
		{
			key.Dispose();
			cancellationToken.ThrowIfCancellationRequested();
		}

		return key;
	}

	/// <summary>The file name that <c>ssh-keygen</c> proposes for a key of this kind (<c>id_ed25519</c>, <c>id_rsa</c> or <c>id_ecdsa</c>).</summary>
	public static string DefaultFileName(SshKeyKind kind)
		=> kind switch
		{
			SshKeyKind.Ed25519 => "id_ed25519",
			SshKeyKind.Rsa3072 or SshKeyKind.Rsa4096 => "id_rsa",
			SshKeyKind.EcdsaP256 or SshKeyKind.EcdsaP384 or SshKeyKind.EcdsaP521 => "id_ecdsa",
			_ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "This kind of key is not known."),
		};

	/// <summary>The key of a given seed: what a test needs to compare with the vectors of RFC 8032. The seed is overwritten with zeros when the key is made.</summary>
	internal static GeneratedSshKey FromEd25519Seed(byte[] seed, string comment)
	{
		byte[] publicKey = new Ed25519PrivateKeyParameters(seed, 0).GeneratePublicKey().GetEncoded();
		SshWireWriter blob = new();
		SshWireWriter fields = new();

		try
		{
			blob.WriteString(Ed25519Name).WriteString(publicKey);

			// The private part of an Ed25519 key in the OpenSSH format is the seed followed by the public key.
			byte[] expanded = new byte[Ed25519SeedLength + publicKey.Length];
			seed.CopyTo(expanded, 0);
			publicKey.CopyTo(expanded, Ed25519SeedLength);

			try
			{
				fields.WriteString(publicKey).WriteString(expanded);
			}
			finally
			{
				CryptographicOperations.ZeroMemory(expanded);
			}

			return new GeneratedSshKey(SshKeyKind.Ed25519, Ed25519Name, 256, blob.ToArray(), fields.ToArray(), comment);
		}
		finally
		{
			CryptographicOperations.ZeroMemory(seed);
			fields.Clear();
		}
	}

	private static GeneratedSshKey NewRsa(SshKeyKind kind, int bits, string comment)
	{
		using RSA rsa = RSA.Create(bits);
		RSAParameters parameters = rsa.ExportParameters(includePrivateParameters: true);
		SshWireWriter blob = new();
		SshWireWriter fields = new();

		try
		{
			// The public key is the exponent and then the modulus; the private part repeats both, in the other order.
			blob.WriteString(RsaName).WriteMpint(parameters.Exponent!).WriteMpint(parameters.Modulus!);
			fields
				.WriteMpint(parameters.Modulus!)
				.WriteMpint(parameters.Exponent!)
				.WriteMpint(parameters.D!)
				.WriteMpint(parameters.InverseQ!)
				.WriteMpint(parameters.P!)
				.WriteMpint(parameters.Q!);

			return new GeneratedSshKey(kind, RsaName, bits, blob.ToArray(), fields.ToArray(), comment);
		}
		finally
		{
			ZeroAll(parameters.D, parameters.P, parameters.Q, parameters.DP, parameters.DQ, parameters.InverseQ);
			fields.Clear();
		}
	}

	private static GeneratedSshKey NewEcdsa(SshKeyKind kind, ECCurve curve, string curveName, int bits, string comment)
	{
		using ECDsa ecdsa = ECDsa.Create(curve);
		ECParameters parameters = ecdsa.ExportParameters(includePrivateParameters: true);
		string keyType = "ecdsa-sha2-" + curveName;
		SshWireWriter blob = new();
		SshWireWriter fields = new();

		try
		{
			// The point is the uncompressed form of SEC 1: 0x04, then the two coordinates.
			byte[] point = new byte[1 + parameters.Q.X!.Length + parameters.Q.Y!.Length];
			point[0] = 0x04;
			parameters.Q.X.CopyTo(point, 1);
			parameters.Q.Y.CopyTo(point, 1 + parameters.Q.X.Length);

			blob.WriteString(keyType).WriteString(curveName).WriteString(point);
			fields.WriteString(curveName).WriteString(point).WriteMpint(parameters.D!);

			return new GeneratedSshKey(kind, keyType, bits, blob.ToArray(), fields.ToArray(), comment);
		}
		finally
		{
			ZeroAll(parameters.D);
			fields.Clear();
		}
	}

	private static void ValidateComment(string comment)
	{
		ArgumentNullException.ThrowIfNull(comment);

		if (comment.Length > MaxCommentLength)
			throw new ArgumentException($"A comment can have at most {MaxCommentLength} characters.", nameof(comment));

		foreach (char c in comment)
		{
			if (char.IsControl(c))
				throw new ArgumentException("A comment must not contain a control character or a line break.", nameof(comment));
		}
	}

	private static void ZeroAll(params byte[]?[] buffers)
	{
		foreach (byte[]? buffer in buffers)
		{
			if (buffer is not null)
				CryptographicOperations.ZeroMemory(buffer);
		}
	}
}
