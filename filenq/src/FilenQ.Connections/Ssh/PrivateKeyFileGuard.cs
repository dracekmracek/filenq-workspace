// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Text;
using FilenQ.Connections.Keys;

namespace FilenQ.Connections.Ssh;

/// <summary>
/// What a private key file may ask of this computer before it is handed to SSH.NET. SSH.NET reads a file whole and does what the file says: a key file of a gigabyte is read into memory, and a
/// key that names the cost of its own key derivation is derived at that cost, however large (a PuTTY file can ask for terabytes of memory or years of passes, an OpenSSH file for billions of
/// rounds). A file that was damaged or was never a key, or one that somebody else made, then holds a thread, or the whole machine, for as long as it likes. The limits are far above what the
/// tools that write keys choose (PuTTYgen: 8 MiB, 13 passes; <c>ssh-keygen</c>: 16 rounds), and are in <c>docs/KNOWN_LIMITATIONS.md</c>, G14. They bound the formats whose cost the file
/// states and that this guard reads (PuTTY version 3 and OpenSSH); the cost of an encrypted PKCS#8 file (iterations of PBKDF2, the parameters of scrypt) is not looked at.
/// </summary>
internal static class PrivateKeyFileGuard
{
	/// <summary>The most bytes that a key file may have. The largest keys that exist (RSA with 16,384 bits, in any format) take about 14 KiB.</summary>
	internal const int MaxFileBytes = 256 * 1024;

	/// <summary>The most memory that the Argon2 derivation of a PuTTY file may ask for, in KiB (1 GiB). PuTTYgen writes 8 MiB.</summary>
	internal const ulong MaxArgon2Kibibytes = 1024UL * 1024;

	/// <summary>The most lanes that the Argon2 derivation of a PuTTY file may ask for. PuTTYgen writes one.</summary>
	internal const ulong MaxArgon2Lanes = 64;

	/// <summary>
	/// The most work that the Argon2 derivation of a PuTTY file may ask for: its memory times its passes, in KiB (16 GiB). Argon2 touches all of its memory once in a pass, so this is the
	/// number that time follows: a pass over a gibibyte took 1.3 seconds in the one measurement (<c>docs/KNOWN_LIMITATIONS.md</c>, G14).
	/// </summary>
	internal const ulong MaxArgon2WorkKibibytes = 16UL * 1024 * 1024;

	/// <summary>The most rounds of <c>bcrypt_pbkdf</c> that an OpenSSH file may ask for. <c>ssh-keygen -a</c> writes 16 and people who raise it choose 100 or 250; 100 rounds took 0.6 seconds.</summary>
	internal const uint MaxBcryptRounds = 1000;

	private const string PuttyVersion3 = "PuTTY-User-Key-File-3:";
	private const string OpenSshBegin = "-----BEGIN OPENSSH PRIVATE KEY-----";
	private const string OpenSshEnd = "-----END OPENSSH PRIVATE KEY-----";

	/// <summary>Reads a key file, which is refused when it is larger than <see cref="MaxFileBytes"/>.</summary>
	/// <exception cref="SshConnectionFailedException">The file is too large; the reason is <see cref="SshConnectionFailureReason.KeyLoadFailed"/>.</exception>
	/// <exception cref="IOException">The file cannot be read, or is not a file that has a length (a pipe).</exception>
	internal static byte[] ReadFile(string path)
	{
		using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, FileOptions.SequentialScan);

		long length = stream.Length;

		if (length > MaxFileBytes)
		{
			throw new SshConnectionFailedException(
				SshConnectionFailureReason.KeyLoadFailed,
				string.Create(CultureInfo.InvariantCulture, $"The SSH private key '{Path.GetFileName(path)}' is larger than the {MaxFileBytes} bytes that a key file may have, so it is not a key."));
		}

		byte[] content = new byte[length];
		stream.ReadExactly(content);

		return content;
	}

	/// <summary>
	/// Says what in a key file asks for more than <see cref="MaxArgon2Kibibytes"/>, <see cref="MaxArgon2Lanes"/>, <see cref="MaxArgon2WorkKibibytes"/> or <see cref="MaxBcryptRounds"/>, in words
	/// that can follow "asks for more than FilenQ gives to open a key:". Null when it asks for nothing of that kind, or when the file is not one that this guard can read (SSH.NET then says
	/// what is wrong with it). The numbers are looked for wherever they stand and the largest counts, so that a file cannot show one set of numbers to this guard and another to SSH.NET.
	/// </summary>
	internal static string? FindExcessiveCost(ReadOnlySpan<byte> file)
	{
		string text = Encoding.UTF8.GetString(file);

		return FindExcessivePuttyCost(text) ?? FindExcessiveOpenSshCost(text);
	}

	private static string? FindExcessivePuttyCost(string text)
	{
		if (!text.Contains(PuttyVersion3, StringComparison.Ordinal))
			return null;

		ulong memory = Largest(text, "Argon2-Memory:");
		ulong passes = Largest(text, "Argon2-Passes:");
		ulong lanes = Largest(text, "Argon2-Parallelism:");

		if (memory > MaxArgon2Kibibytes)
			return string.Create(CultureInfo.InvariantCulture, $"its key derivation wants {memory} KiB of memory and at most {MaxArgon2Kibibytes} KiB is allowed");

		if (lanes > MaxArgon2Lanes)
			return string.Create(CultureInfo.InvariantCulture, $"its key derivation wants {lanes} lanes and at most {MaxArgon2Lanes} are allowed");

		// The product is not formed: it can overflow, and a division cannot.
		if (memory > 0 && passes > MaxArgon2WorkKibibytes / memory)
			return string.Create(CultureInfo.InvariantCulture, $"its key derivation wants {passes} passes over {memory} KiB, and at most {MaxArgon2WorkKibibytes} KiB passed over in all is allowed");

		return null;
	}

	private static string? FindExcessiveOpenSshCost(string text)
	{
		int from = 0;

		while (text.IndexOf(OpenSshBegin, from, StringComparison.Ordinal) is int begin and >= 0)
		{
			int bodyStart = begin + OpenSshBegin.Length;
			int end = text.IndexOf(OpenSshEnd, bodyStart, StringComparison.Ordinal);
			ReadOnlySpan<char> body = end < 0 ? text.AsSpan(bodyStart) : text.AsSpan(bodyStart, end - bodyStart);

			if (BcryptRoundsOf(body) is uint rounds && rounds > MaxBcryptRounds)
				return string.Create(CultureInfo.InvariantCulture, $"its key derivation wants {rounds} rounds of bcrypt and at most {MaxBcryptRounds} are allowed");

			if (end < 0)
				return null;

			from = end + OpenSshEnd.Length;
		}

		return null;
	}

	/// <summary>The rounds of <c>bcrypt_pbkdf</c> that the container of an OpenSSH key names, or null when it names none or cannot be read here.</summary>
	private static uint? BcryptRoundsOf(ReadOnlySpan<char> body)
	{
		byte[] container;

		try
		{
			// The conversion skips the line breaks and the blanks.
			container = Convert.FromBase64String(body.ToString());
		}
		catch (FormatException)
		{
			return null;
		}

		ReadOnlySpan<byte> magic = "openssh-key-v1\0"u8;

		if (!container.AsSpan().StartsWith(magic))
			return null;

		SshBlobReader reader = new(container.AsSpan(magic.Length));

		if (!reader.TryReadString(out _) || !reader.TryReadString(out ReadOnlySpan<byte> kdfName) || !reader.TryReadString(out ReadOnlySpan<byte> kdfOptions))
			return null;

		if (!kdfName.SequenceEqual("bcrypt"u8))
			return null;

		SshBlobReader options = new(kdfOptions);

		return options.TryReadString(out _) && options.TryReadUInt32(out uint rounds) ? rounds : null;
	}

	/// <summary>The largest number that follows a label in the text, wherever it stands; a number that does not fit in 64 bits counts as the largest there is.</summary>
	private static ulong Largest(string text, string label)
	{
		ulong largest = 0;
		int from = 0;

		while (text.IndexOf(label, from, StringComparison.Ordinal) is int found and >= 0)
		{
			int start = found + label.Length;
			from = start;

			while (start < text.Length && text[start] == ' ')
				start++;

			int end = start;

			while (end < text.Length && char.IsAsciiDigit(text[end]))
				end++;

			if (end == start)
				continue;

			ulong value = ulong.TryParse(text.AsSpan(start, end - start), NumberStyles.None, CultureInfo.InvariantCulture, out ulong parsed) ? parsed : ulong.MaxValue;
			largest = Math.Max(largest, value);
		}

		return largest;
	}
}
