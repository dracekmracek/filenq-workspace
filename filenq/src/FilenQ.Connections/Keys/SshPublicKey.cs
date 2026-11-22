// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Text;
using FilenQ.Connections.HostKeys;

namespace FilenQ.Connections.Keys;

/// <summary>
/// A public SSH key as <c>ssh-keygen</c> writes it into a <c>.pub</c> file and as an <c>authorized_keys</c> file holds it: the key type, the key in base64 and a comment.
/// Reading is strict, because the key is checked before it is given to a server. The key type must be one that a server takes, the key must be built the way that type says
/// (the right length for Ed25519, a point of the right size on the right curve for ECDSA, a modulus of 1024 to 16384 bits for RSA), and the text must hold one key and
/// nothing else. What is written to a server is then built from these checked parts (<see cref="PublicKeyLine"/>), never from the text that was given.
/// </summary>
public sealed class SshPublicKey : IEquatable<SshPublicKey>
{
	/// <summary>The longest text that is read: OpenSSH reads public keys of at most 16 KiB.</summary>
	public const int MaxTextLength = 16 * 1024;

	/// <summary>What is said of a text that is longer than <see cref="MaxTextLength"/>; <see cref="SshPublicKeyFile"/> says the same of a file.</summary>
	internal const string TooLongProblem = "The text is too long to be a public key.";

	private const int MinRsaBits = 1024;
	private const int MaxRsaBits = 16384;
	private const int MaxRsaExponentBytes = 512;
	private const int MaxApplicationBytes = 1024;
	private const int MaxAlgorithmNameBytes = 64;
	private const int MaxCommentBytes = 512;

	private readonly byte[] _blob;

	private SshPublicKey(string algorithm, byte[] blob, string comment, int bits, string typeLabel)
	{
		Algorithm = algorithm;
		_blob = blob;
		Comment = comment;
		Bits = bits;
		TypeLabel = typeLabel;

		FingerprintSha256 = new HostPublicKey(blob).FingerprintSha256;
		PublicKeyLine = comment.Length is 0
			? $"{algorithm} {Convert.ToBase64String(blob)}"
			: $"{algorithm} {Convert.ToBase64String(blob)} {comment}";
	}

	/// <summary>The key type as the protocol names it, for example <c>ssh-ed25519</c>.</summary>
	public string Algorithm { get; }

	/// <summary>
	/// The comment of the key, without line breaks and other control characters (each was replaced by a space, and the ends were trimmed); empty when there is none.
	/// It is for people only: nothing decides by it.
	/// </summary>
	public string Comment { get; }

	/// <summary>The size of the key in bits, counted as <c>ssh-keygen -l</c> counts it: 256 for Ed25519, the size of the modulus for RSA, the size of the curve for ECDSA.</summary>
	public int Bits { get; }

	/// <summary>The kind of the key as <c>ssh-keygen -l</c> names it in brackets: <c>ED25519</c>, <c>RSA</c>, <c>ECDSA</c>, <c>ED25519-SK</c> or <c>ECDSA-SK</c>.</summary>
	public string TypeLabel { get; }

	/// <summary>The fingerprint as OpenSSH shows it: <c>SHA256:</c> and the unpadded base64 of the SHA-256 digest of the key.</summary>
	public string FingerprintSha256 { get; }

	/// <summary>The key as one line, without a line break: the key type, the key in base64 and the comment (when there is one). It is what an <c>authorized_keys</c> file gets.</summary>
	public string PublicKeyLine { get; }

	/// <summary>The key in the words of <c>ssh-keygen -l</c>: its size, its fingerprint, its comment (<c>no comment</c> when there is none) and its kind in brackets.</summary>
	public string Description
		=> string.Create(CultureInfo.InvariantCulture, $"{Bits} {FingerprintSha256} {(Comment.Length is 0 ? "no comment" : Comment)} ({TypeLabel})");

	/// <summary>The key in the SSH wire format (RFC 4253, section 6.6). It is what is hashed for the fingerprint and what is compared to find the key in a file.</summary>
	public ReadOnlySpan<byte> AsSpan()
		=> _blob;

	/// <summary>Reads one public key line (the text of a <c>.pub</c> file; a line break at its end and blank space around it are fine).</summary>
	/// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
	/// <exception cref="FormatException">The text is not one public key; the message says why in words for a person, and never repeats the text.</exception>
	public static SshPublicKey Parse(string text)
	{
		ArgumentNullException.ThrowIfNull(text);

		if (!TryParse(text, out SshPublicKey? key, out string? problem))
			throw new FormatException(problem);

		return key;
	}

	/// <summary>Reads one public key line; says why it cannot when it cannot (a message for a person, which never repeats the text).</summary>
	public static bool TryParse(string? text, [NotNullWhen(true)] out SshPublicKey? key, [NotNullWhen(false)] out string? problem)
	{
		key = null;
		problem = null;

		if (string.IsNullOrWhiteSpace(text))
		{
			problem = "There is no key.";
			return false;
		}

		if (text.Length > MaxTextLength)
		{
			problem = TooLongProblem;
			return false;
		}

		string line = text.Trim(' ', '\t', '\r', '\n');

		if (line.StartsWith("-----BEGIN", StringComparison.Ordinal))
		{
			problem = line.Contains("PRIVATE KEY", StringComparison.Ordinal)
				? "This is a private key. A private key is never given to anybody: use the public key, the file next to it that ends in .pub."
				: "This is a key in PEM form. Give the public key line instead, the one that starts with the key type, for example ssh-ed25519.";
			return false;
		}

		if (line.StartsWith("---- BEGIN SSH2 PUBLIC KEY", StringComparison.Ordinal))
		{
			problem = "This is a key in the format of RFC 4716, which PuTTY writes into a file. Give the line that starts with the key type, which PuTTYgen shows for pasting into authorized_keys.";
			return false;
		}

		if (line.Contains('\n', StringComparison.Ordinal) || line.Contains('\r', StringComparison.Ordinal))
		{
			problem = "There is more than one line. Give one public key at a time.";
			return false;
		}

		int algorithmEnd = line.AsSpan().IndexOfAny(' ', '\t');

		if (algorithmEnd < 0)
		{
			problem = "A public key line has a key type and the key, separated by a space.";
			return false;
		}

		string algorithm = line[..algorithmEnd];
		ReadOnlySpan<char> afterAlgorithm = line.AsSpan(algorithmEnd).TrimStart(" \t");
		int dataEnd = afterAlgorithm.IndexOfAny(' ', '\t');
		ReadOnlySpan<char> data = dataEnd < 0 ? afterAlgorithm : afterAlgorithm[..dataEnd];

		if (!IsSupported(algorithm))
		{
			problem = DescribeUnsupported(algorithm, data);
			return false;
		}

		string comment = dataEnd < 0 ? string.Empty : CleanComment(afterAlgorithm[dataEnd..]);
		byte[] blob = new byte[data.Length / 4 * 3];

		if (!Convert.TryFromBase64Chars(data, blob, out int blobLength))
		{
			problem = "The key is not valid base64.";
			return false;
		}

		blob = blob[..blobLength];

		if (!TryValidate(algorithm, blob, out int bits, out string? typeLabel, out string? blobProblem))
		{
			problem = blobProblem;
			return false;
		}

		// Only the canonical text is accepted: the line that is written to a server is made from the key again, and a text that is not canonical is not the text of this key.
		if (!Convert.ToBase64String(blob).AsSpan().SequenceEqual(data))
		{
			problem = "The key is not valid base64.";
			return false;
		}

		key = new SshPublicKey(algorithm, blob, comment, bits, typeLabel);
		return true;
	}

	/// <summary>
	/// Reads a key from the wire form in which an SSH agent lists its keys. The key is checked as strictly as a line of a file is: the key type must be one that this class takes (a
	/// certificate is not), and the key must be built the way the type says. The comment is the agent's, cleaned like the comment of a file and cut short when it is very long.
	/// </summary>
	internal static bool TryFromBlob(ReadOnlySpan<byte> blob, ReadOnlySpan<byte> comment, [NotNullWhen(true)] out SshPublicKey? key)
	{
		key = null;
		SshBlobReader reader = new(blob);

		if (!reader.TryReadString(out ReadOnlySpan<byte> name) || name.Length is 0 or > MaxAlgorithmNameBytes)
			return false;

		string algorithm = Encoding.ASCII.GetString(name);

		if (!IsSupported(algorithm) || !TryValidate(algorithm, blob, out int bits, out string? typeLabel, out _))
			return false;

		string text = Encoding.UTF8.GetString(comment[..Math.Min(comment.Length, MaxCommentBytes)]);
		key = new SshPublicKey(algorithm, blob.ToArray(), CleanComment(text), bits, typeLabel);

		return true;
	}

	/// <summary>The same key: the wire format holds the key type, so the key data alone decide. The comment is no part of a key.</summary>
	public bool Equals(SshPublicKey? other)
		=> other is not null && _blob.AsSpan().SequenceEqual(other._blob);

	public override bool Equals(object? obj)
		=> Equals(obj as SshPublicKey);

	public override int GetHashCode()
	{
		HashCode hash = new();
		hash.AddBytes(_blob);

		return hash.ToHashCode();
	}

	public override string ToString()
		=> $"{Algorithm} {FingerprintSha256}";

	/// <summary>True for the names of all kinds of key that a file of keys can hold (also the ones that this class does not take), so that a reader can tell a key type from an option.</summary>
	internal static bool IsKeyTypeName(ReadOnlySpan<byte> name)
	{
		return name.EndsWith("-cert-v01@openssh.com"u8)
			|| name.EndsWith("-cert-v00@openssh.com"u8)
			|| name.SequenceEqual("ssh-rsa"u8)
			|| name.SequenceEqual("ssh-dss"u8)
			|| name.SequenceEqual("ssh-ed25519"u8)
			|| name.SequenceEqual("ecdsa-sha2-nistp256"u8)
			|| name.SequenceEqual("ecdsa-sha2-nistp384"u8)
			|| name.SequenceEqual("ecdsa-sha2-nistp521"u8)
			|| name.SequenceEqual("sk-ssh-ed25519@openssh.com"u8)
			|| name.SequenceEqual("sk-ecdsa-sha2-nistp256@openssh.com"u8);
	}

	private static bool IsSupported(string algorithm)
	{
		return algorithm is "ssh-ed25519"
			or "ssh-rsa"
			or "ecdsa-sha2-nistp256"
			or "ecdsa-sha2-nistp384"
			or "ecdsa-sha2-nistp521"
			or "sk-ssh-ed25519@openssh.com"
			or "sk-ecdsa-sha2-nistp256@openssh.com";
	}

	/// <summary>What is wrong with a first word that is no key type this class takes. <paramref name="next"/> is the word after it.</summary>
	private static string DescribeUnsupported(string first, ReadOnlySpan<char> next)
	{
		if (first.EndsWith("-cert-v01@openssh.com", StringComparison.Ordinal) || first.EndsWith("-cert-v00@openssh.com", StringComparison.Ordinal))
			return "This is a certificate, not a public key. Give the public key.";

		if (first is "ssh-dss")
			return "DSA keys are not supported: OpenSSH has left them out.";

		// A line that was copied from an authorized_keys file starts with options, which are no part of a key.
		if (first.AsSpan().IndexOfAny('=', '"', ',') >= 0 || IsKeyTypeName(Encoding.ASCII.GetBytes(next.ToString())))
			return "The line starts with options. Give only the key: its type, the key itself and the comment.";

		return "This kind of key is not supported.";
	}

	private static string CleanComment(ReadOnlySpan<char> text)
	{
		StringBuilder clean = new(text.Length);

		foreach (char c in text)
			clean.Append(char.IsControl(c) ? ' ' : c);

		return clean.ToString().Trim(' ');
	}

	/// <summary>Checks that <paramref name="blob"/> is a key of <paramref name="algorithm"/>, built the way the type says, and nothing is left over.</summary>
	private static bool TryValidate(string algorithm, ReadOnlySpan<byte> blob, out int bits, [NotNullWhen(true)] out string? typeLabel, [NotNullWhen(false)] out string? problem)
	{
		bits = 0;
		typeLabel = null;
		problem = "The key is damaged, or it is not a key of the type the line says.";

		SshBlobReader reader = new(blob);

		if (!reader.TryReadString(out ReadOnlySpan<byte> name) || !name.SequenceEqual(Encoding.ASCII.GetBytes(algorithm)))
			return false;

		switch (algorithm)
		{
			case "ssh-ed25519":
				if (!reader.TryReadString(out ReadOnlySpan<byte> edKey) || edKey.Length != 32 || !reader.AtEnd)
					return false;

				bits = 256;
				typeLabel = "ED25519";
				break;

			case "sk-ssh-ed25519@openssh.com":
				if (!reader.TryReadString(out ReadOnlySpan<byte> skEdKey) || skEdKey.Length != 32 || !IsApplication(ref reader) || !reader.AtEnd)
					return false;

				bits = 256;
				typeLabel = "ED25519-SK";
				break;

			case "ecdsa-sha2-nistp256":
				if (!IsEcdsaPoint(ref reader, "nistp256", 256, 32, out bits) || !reader.AtEnd)
					return false;

				typeLabel = "ECDSA";
				break;

			case "ecdsa-sha2-nistp384":
				if (!IsEcdsaPoint(ref reader, "nistp384", 384, 48, out bits) || !reader.AtEnd)
					return false;

				typeLabel = "ECDSA";
				break;

			case "ecdsa-sha2-nistp521":
				if (!IsEcdsaPoint(ref reader, "nistp521", 521, 66, out bits) || !reader.AtEnd)
					return false;

				typeLabel = "ECDSA";
				break;

			case "sk-ecdsa-sha2-nistp256@openssh.com":
				if (!IsEcdsaPoint(ref reader, "nistp256", 256, 32, out bits) || !IsApplication(ref reader) || !reader.AtEnd)
					return false;

				typeLabel = "ECDSA-SK";
				break;

			case "ssh-rsa":
				if (!TryReadRsaBits(ref reader, out bits) || !reader.AtEnd)
					return false;

				if (bits is < MinRsaBits or > MaxRsaBits)
				{
					problem = $"An RSA key must have between {MinRsaBits} and {MaxRsaBits} bits, as OpenSSH takes no other.";
					return false;
				}

				typeLabel = "RSA";
				break;

			default:
				return false;
		}

		problem = null;
		return true;
	}

	private static bool IsApplication(ref SshBlobReader reader)
		=> reader.TryReadString(out ReadOnlySpan<byte> application) && application.Length is > 0 and <= MaxApplicationBytes;

	/// <summary>The curve and the point of an ECDSA key: the point is the uncompressed one (04, x, y), the size of the curve.</summary>
	private static bool IsEcdsaPoint(ref SshBlobReader reader, string expectedCurve, int curveBits, int coordinateBytes, out int bits)
	{
		bits = 0;

		if (!reader.TryReadString(out ReadOnlySpan<byte> curve) || !curve.SequenceEqual(Encoding.ASCII.GetBytes(expectedCurve)))
			return false;

		if (!reader.TryReadString(out ReadOnlySpan<byte> point) || point.Length != 1 + (2 * coordinateBytes) || point[0] != 0x04)
			return false;

		bits = curveBits;
		return true;
	}

	/// <summary>The public exponent and the modulus of an RSA key (two <c>mpint</c>s, positive and written the shortest way); the size of the modulus is what is counted.</summary>
	private static bool TryReadRsaBits(ref SshBlobReader reader, out int bits)
	{
		bits = 0;

		if (!reader.TryReadString(out ReadOnlySpan<byte> exponent) || !IsPositiveMpint(exponent) || exponent.Length > MaxRsaExponentBytes)
			return false;

		if (!reader.TryReadString(out ReadOnlySpan<byte> modulus) || !IsPositiveMpint(modulus))
			return false;

		ReadOnlySpan<byte> magnitude = modulus[0] is 0 ? modulus[1..] : modulus;

		bits = ((magnitude.Length - 1) * 8) + (32 - BitOperations.LeadingZeroCount((uint)magnitude[0]));

		return true;
	}

	/// <summary>A positive <c>mpint</c> that is written the shortest way: not negative, not empty, and a leading zero only where the next byte would else make it negative.</summary>
	private static bool IsPositiveMpint(ReadOnlySpan<byte> value)
	{
		if (value.IsEmpty || (value[0] & 0x80) != 0)
			return false;

		return value[0] != 0 || (value.Length > 1 && (value[1] & 0x80) != 0);
	}
}
