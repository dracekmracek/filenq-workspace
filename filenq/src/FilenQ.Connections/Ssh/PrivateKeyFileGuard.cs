// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Formats.Asn1;
using System.Globalization;
using System.Security.Cryptography;
using FilenQ.Connections.Keys;

namespace FilenQ.Connections.Ssh;

/// <summary>
/// What a private key file may ask of this computer before it is handed to SSH.NET. SSH.NET reads a file whole and does what the file says: a key file of a gigabyte is read into memory, and a
/// key that names the cost of its own key derivation is derived at that cost, however large (a PuTTY file can ask for terabytes of memory or years of passes, an OpenSSH file for billions of
/// rounds). A file that was damaged or was never a key, or one that somebody else made, then holds a thread, or the whole machine, for as long as it likes. The limits are far above what
/// <c>ssh-keygen</c> chooses (16 rounds) and are in <c>docs/KNOWN_LIMITATIONS.md</c>, G14. They bound the formats whose cost the file states and that this guard reads (PuTTY version 3
/// and OpenSSH); the cost of an encrypted PKCS#8 file (iterations of PBKDF2, the parameters of scrypt) is not looked at.
/// <para>
/// The guard must see what SSH.NET sees, in the form in which SSH.NET sees it: it reads the text as SSH.NET does (a byte order mark makes a file UTF-16 or UTF-32 text), and for OpenSSH it
/// does not follow the rules of the armor, which SSH.NET keeps loose (any number of dashes and blanks, a comment line, another opening in front of the real one, lines of any length). A guard
/// that learned those rules would miss the form that it did not learn, so it looks for the start of the container itself, wherever it stands.
/// </para>
/// <para>
/// The same text tells, after SSH.NET has failed to open a file, whether the failure may be a passphrase that SSH.NET could not tell from damage (<see cref="PassphraseMayBeTheCause"/>).
/// </para>
/// </summary>
internal static class PrivateKeyFileGuard
{
	/// <summary>The most bytes that a key file may have. The largest keys that exist (RSA with 16,384 bits, in any format) take about 14 KiB.</summary>
	internal const int MaxFileBytes = 256 * 1024;

	/// <summary>The most memory that the Argon2 derivation of a PuTTY file may ask for, in KiB (1 GiB; the files of the tests ask for 8 MiB).</summary>
	internal const ulong MaxArgon2Kibibytes = 1024UL * 1024;

	/// <summary>The most lanes that the Argon2 derivation of a PuTTY file may ask for (the files of the tests use one).</summary>
	internal const ulong MaxArgon2Lanes = 64;

	/// <summary>
	/// The most work that the Argon2 derivation of a PuTTY file may ask for: its memory times its passes, in KiB (16 GiB). Argon2 touches all of its memory once in a pass, so this is the
	/// number that time follows: a pass over a gibibyte took 1.3 seconds in the one measurement (<c>docs/KNOWN_LIMITATIONS.md</c>, G14).
	/// </summary>
	internal const ulong MaxArgon2WorkKibibytes = 16UL * 1024 * 1024;

	/// <summary>The most rounds of <c>bcrypt_pbkdf</c> that an OpenSSH file may ask for. <c>ssh-keygen -a</c> writes 16 and people who raise it choose 100 or 250; 100 rounds took 0.6 seconds.</summary>
	internal const uint MaxBcryptRounds = 1000;

	private const string PuttyVersion3 = "PuTTY-User-Key-File-3:";

	private const string EncryptedPkcs8Marker = "BEGIN ENCRYPTED PRIVATE KEY";

	private const string EncryptedPemMarker = "Proc-Type: 4,ENCRYPTED";

	private const string EcPemMarker = "BEGIN EC PRIVATE KEY";

	/// <summary>The base 64 of <c>openssh-key-v1\0</c>, with which the container of every OpenSSH key begins (15 bytes, so these 20 characters do not depend on what follows).</summary>
	private const string OpenSshContainerStart = "b3BlbnNzaC1rZXktdjEA";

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
		string text = ReadText(file);

		return FindExcessivePuttyCost(text) ?? FindExcessiveOpenSshCost(text);
	}

	/// <summary>
	/// Whether the failure to open a file may be a passphrase that is missing or wrong, which SSH.NET does not tell from damage: the file is an encrypted PKCS#8 file or a PEM file that says it is
	/// encrypted. The key of such a file is made from the passphrase and nothing checks it, so a wrong one decrypts to bytes whose padding is right about once in 256 times, and then whatever
	/// reads those bytes throws whatever it throws (8,000 wrong passphrases for each format: an <see cref="ArgumentException"/> 38 times for PKCS#8, an <see cref="AsnContentException"/> 32 times
	/// for PEM; the rest ended in the exceptions that <c>PrivateKeyAuthentication</c> knows). The same goes for a file that is opened with no passphrase at all, every time for that file. An
	/// <see cref="AsnContentException"/> is also what SSH.NET says of an ECDSA key, with the right passphrase too (<c>docs/KNOWN_LIMITATIONS.md</c>, G13), and a PKCS#8 file does not say what
	/// key it holds: for a PKCS#8 file and for a PEM file that is named <c>EC PRIVATE KEY</c> it is not taken as a sign of the passphrase, because asking again would not help.
	/// </summary>
	internal static bool PassphraseMayBeTheCause(ReadOnlySpan<byte> file, Exception failure)
	{
		ArgumentNullException.ThrowIfNull(failure);

		string text = ReadText(file);
		bool pkcs8 = text.Contains(EncryptedPkcs8Marker, StringComparison.Ordinal);

		if (!pkcs8 && !text.Contains(EncryptedPemMarker, StringComparison.Ordinal))
			return false;

		return failure is not AsnContentException || (!pkcs8 && !text.Contains(EcPemMarker, StringComparison.Ordinal));
	}

	/// <summary>The text of a file as SSH.NET reads it, with the same reader: a byte order mark makes the file UTF-8, UTF-16 or UTF-32 text, and anything else is UTF-8.</summary>
	private static string ReadText(ReadOnlySpan<byte> file)
	{
		byte[] copy = file.ToArray();

		try
		{
			using MemoryStream stream = new(copy, writable: false);
			using StreamReader reader = new(stream);

			return reader.ReadToEnd();
		}
		finally
		{
			CryptographicOperations.ZeroMemory(copy);
		}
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
		// The line breaks are taken out so that a container whose first characters are on two lines is found as well.
		char[] squeezed = new char[text.Length];
		int length = 0;

		foreach (char character in text)
		{
			if (character is not ('\r' or '\n'))
				squeezed[length++] = character;
		}

		try
		{
			ReadOnlySpan<char> all = squeezed.AsSpan(0, length);
			int from = 0;

			while (all[from..].IndexOf(OpenSshContainerStart, StringComparison.Ordinal) is int found and >= 0)
			{
				int start = from + found;
				int end = start;

				while (end < all.Length && IsBase64(all[end]))
					end++;

				if (BcryptRoundsOf(all[start..end]) is uint rounds && rounds > MaxBcryptRounds)
					return string.Create(CultureInfo.InvariantCulture, $"its key derivation wants {rounds} rounds of bcrypt and at most {MaxBcryptRounds} are allowed");

				from = end;
			}

			return null;
		}
		finally
		{
			Array.Clear(squeezed);
		}
	}

	private static bool IsBase64(char character)
		=> char.IsAsciiLetterOrDigit(character) || character is '+' or '/' or '=';

	/// <summary>The rounds of <c>bcrypt_pbkdf</c> that the container of an OpenSSH key names, or null when it names none or cannot be read here.</summary>
	private static uint? BcryptRoundsOf(ReadOnlySpan<char> base64)
	{
		byte[] container = new byte[(base64.Length / 4 * 3) + 3];

		try
		{
			return Convert.TryFromBase64Chars(base64, container, out int written) ? BcryptRoundsOf(container.AsSpan(0, written)) : null;
		}
		finally
		{
			CryptographicOperations.ZeroMemory(container);
		}
	}

	private static uint? BcryptRoundsOf(ReadOnlySpan<byte> container)
	{
		// The text that was found is the base 64 of the magic, so the container begins with those 15 bytes, which hold nothing else.
		SshBlobReader reader = new(container["openssh-key-v1\0"u8.Length..]);

		if (!reader.TryReadString(out _) || !reader.TryReadString(out ReadOnlySpan<byte> kdfName) || !reader.TryReadUInt32(out uint optionsLength))
			return null;

		if (!kdfName.SequenceEqual("bcrypt"u8))
			return null;

		// SSH.NET does not cut the options out by their length: it reads the salt and the rounds from the container that follows, whenever the length, as a signed number, is above zero.
		if (unchecked((int)optionsLength) <= 0 || !reader.TryReadString(out _) || !reader.TryReadUInt32(out uint rounds))
			return null;

		return rounds;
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
