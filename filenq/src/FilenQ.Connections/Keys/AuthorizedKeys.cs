// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;

namespace FilenQ.Connections.Keys;

/// <summary>What the text of an <c>authorized_keys</c> file says about one key.</summary>
public enum AuthorizedKeyState
{
	/// <summary>No line of the file lets the key in. A commented-out line does not, and neither does a line that makes the key a certificate authority.</summary>
	NotPresent,

	/// <summary>A line lets the key in without options.</summary>
	Present,

	/// <summary>
	/// The key is in the file, but only on lines that have options (<c>command=</c>, <c>from=</c>, <c>no-pty</c>, <c>restrict</c> and the like). They can limit what the key may do, so
	/// the key may not work for a person who expects it to.
	/// </summary>
	PresentWithOptions,
}

/// <summary>
/// The text logic of an <c>authorized_keys</c> file, without a server: whether a key is in it, and the file with a key added. It reads the file the way OpenSSH does (a line is
/// options, a key type, the key and a comment, and a line that cannot be read is ignored), and it never rewrites a line: a key is added at the end, and everything that was there
/// stays as it was, byte by byte.
/// </summary>
public static class AuthorizedKeys
{
	/// <summary>Finds out whether <paramref name="content"/> lets <paramref name="key"/> in. A line that holds the key without options counts before one that holds it with options.</summary>
	/// <param name="content">The bytes of the file.</param>
	public static AuthorizedKeyState Find(ReadOnlySpan<byte> content, SshPublicKey key)
	{
		ArgumentNullException.ThrowIfNull(key);

		byte[] algorithm = Encoding.ASCII.GetBytes(key.Algorithm);
		byte[] data = Encoding.ASCII.GetBytes(Convert.ToBase64String(key.AsSpan()));
		AuthorizedKeyState found = AuthorizedKeyState.NotPresent;

		while (!content.IsEmpty)
		{
			int end = content.IndexOf((byte)'\n');
			ReadOnlySpan<byte> line = end < 0 ? content : content[..end];
			content = end < 0 ? default : content[(end + 1)..];

			switch (Classify(line, algorithm, data))
			{
				case AuthorizedKeyState.Present:
					return AuthorizedKeyState.Present;

				case AuthorizedKeyState.PresentWithOptions:
					found = AuthorizedKeyState.PresentWithOptions;
					break;
			}
		}

		return found;
	}

	/// <summary>
	/// The file with <paramref name="key"/> as a new last line. What is in <paramref name="content"/> is kept as it is; a last line that has no line break gets one first, so that the
	/// new line is a line of its own. It does not look whether the key is in the file already: <see cref="Find"/> does.
	/// </summary>
	public static byte[] Append(ReadOnlySpan<byte> content, SshPublicKey key)
	{
		ArgumentNullException.ThrowIfNull(key);

		int separator = content.Length > 0 && content[^1] != (byte)'\n' ? 1 : 0;
		int lineLength = Encoding.UTF8.GetByteCount(key.PublicKeyLine);
		byte[] result = new byte[content.Length + separator + lineLength + 1];

		content.CopyTo(result);

		if (separator is 1)
			result[content.Length] = (byte)'\n';

		_ = Encoding.UTF8.GetBytes(key.PublicKeyLine, result.AsSpan(content.Length + separator));
		result[^1] = (byte)'\n';

		return result;
	}

	/// <summary>What one line says about the key of the given type and data (the base64 text), by the rules of OpenSSH: options, if any, then the key type, the key and a comment.</summary>
	private static AuthorizedKeyState Classify(ReadOnlySpan<byte> line, ReadOnlySpan<byte> algorithm, ReadOnlySpan<byte> data)
	{
		int position = SkipBlank(line, 0);

		if (position == line.Length || line[position] == (byte)'#')
			return AuthorizedKeyState.NotPresent;

		if (TryReadKey(line, position, out ReadOnlySpan<byte> type, out ReadOnlySpan<byte> text))
			return type.SequenceEqual(algorithm) && text.SequenceEqual(data) ? AuthorizedKeyState.Present : AuthorizedKeyState.NotPresent;

		// What is not a key type is options, which end at the first blank outside quotes.
		int optionsEnd = AdvancePastOptions(line, position);

		if (!TryReadKey(line, SkipBlank(line, optionsEnd), out type, out text) || !type.SequenceEqual(algorithm) || !text.SequenceEqual(data))
			return AuthorizedKeyState.NotPresent;

		// A line with this option makes the key one that signs other keys, which is another thing than letting the key itself in.
		return HasOption(line[position..optionsEnd], "cert-authority"u8) ? AuthorizedKeyState.NotPresent : AuthorizedKeyState.PresentWithOptions;
	}

	/// <summary>
	/// Reads the first two words at <paramref name="position"/>: a key type and the word after it, which is the key data (empty when the line ends). It is a key only when the first
	/// word is a name of a kind of key; whether it is the key that is looked for is for the caller to compare.
	/// </summary>
	private static bool TryReadKey(ReadOnlySpan<byte> line, int position, out ReadOnlySpan<byte> type, out ReadOnlySpan<byte> data)
	{
		type = default;
		data = default;

		int typeEnd = EndOfWord(line, position);

		if (!SshPublicKey.IsKeyTypeName(line[position..typeEnd]))
			return false;

		int dataStart = SkipBlank(line, typeEnd);

		type = line[position..typeEnd];
		data = line[dataStart..EndOfWord(line, dataStart)];

		return true;
	}

	/// <summary>
	/// The position after the options that start at <paramref name="position"/>, as <c>sshkey_advance_past_options</c> of OpenSSH finds it: the first blank that is not inside a quoted string
	/// (a quote inside a quoted string is written <c>\"</c>). A quoted string that is not closed takes the rest of the line, so that no key is left to read after it, which is what OpenSSH
	/// makes of such a line: it ignores it.
	/// </summary>
	private static int AdvancePastOptions(ReadOnlySpan<byte> line, int position)
	{
		bool quoted = false;

		for (; position < line.Length; position++)
		{
			byte c = line[position];

			if (c == (byte)'\\' && position + 1 < line.Length && line[position + 1] == (byte)'"')
			{
				position++;
				continue;
			}

			if (c == (byte)'"')
				quoted = !quoted;
			else if (!quoted && c is (byte)' ' or (byte)'\t')
				break;
		}

		return position;
	}

	/// <summary>True when one of the comma-separated <paramref name="options"/> is <paramref name="wanted"/> (the name only, ignoring case, and with or without a value). A comma in a quoted value separates nothing.</summary>
	private static bool HasOption(ReadOnlySpan<byte> options, ReadOnlySpan<byte> wanted)
	{
		int start = 0;
		bool quoted = false;

		for (int i = 0; i <= options.Length; i++)
		{
			if (i < options.Length)
			{
				byte c = options[i];

				if (c == (byte)'\\' && i + 1 < options.Length && options[i + 1] == (byte)'"')
				{
					i++;
					continue;
				}

				if (c == (byte)'"')
					quoted = !quoted;

				if (quoted || c != (byte)',')
					continue;
			}

			ReadOnlySpan<byte> option = options[start..i];
			int equals = option.IndexOf((byte)'=');

			if (Ascii.EqualsIgnoreCase(equals < 0 ? option : option[..equals], wanted))
				return true;

			start = i + 1;
		}

		return false;
	}

	private static int SkipBlank(ReadOnlySpan<byte> line, int position)
	{
		while (position < line.Length && line[position] is (byte)' ' or (byte)'\t')
			position++;

		return position;
	}

	private static int EndOfWord(ReadOnlySpan<byte> line, int position)
	{
		while (position < line.Length && line[position] is not (byte)' ' and not (byte)'\t')
			position++;

		return position;
	}
}
