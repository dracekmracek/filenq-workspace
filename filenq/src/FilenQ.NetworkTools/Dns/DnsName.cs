// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FilenQ.NetworkTools.Dns;

/// <summary>
/// A name that a question asks about, checked and written in one form: lower case, in ASCII (an international name is converted to its ASCII form), with a dot at the end. A name is made of parts
/// (labels) of letters, digits, hyphens and underscores (<c>_sip._tcp</c> and <c>_dmarc</c> are names too); the first part may be a single <c>*</c>, which asks about the record that a zone holds for
/// that very name and not about what a wildcard would answer. DNS itself allows any byte in a label; this type does not, so that a name that a person types cannot be anything but what it looks like.
/// The names in an answer are not of this type: a server may put any byte in them, and they are kept in the form that <see cref="DnsRecord.Name"/> describes.
/// </summary>
public sealed record DnsName
{
	/// <summary>The longest label (the text between two dots) that DNS allows.</summary>
	public const int MaxLabelLength = 63;

	/// <summary>The longest name that DNS allows when it is written in a message: every label with its length, and the byte that ends the name.</summary>
	public const int MaxWireLength = 255;

	private DnsName(string text)
	{
		Text = text;
	}

	/// <summary>The name that holds the top of the tree of names, written as a single dot.</summary>
	public static DnsName Root { get; } = new(".");

	/// <summary>The name in its one form, with a dot at the end; the root is a single dot.</summary>
	public string Text { get; }

	/// <summary>True for the root.</summary>
	public bool IsRoot => Text is ".";

	/// <summary>The parts of the name, from the left; none for the root.</summary>
	public IReadOnlyList<string> Labels => IsRoot ? [] : Text[..^1].Split('.');

	/// <summary>The number of bytes that the name takes in a message.</summary>
	public int WireLength => IsRoot ? 1 : Text.Length + 1;

	/// <summary>Reads a name. A name with a port or a path, a part that is empty or too long, and a character that a host name does not have are refused.</summary>
	/// <param name="text">What a person typed; a dot at the end is allowed, and a single dot is the root.</param>
	/// <param name="name">The name in its one form.</param>
	/// <param name="problem">What is wrong with the text, in words for a person.</param>
	public static bool TryParse(string? text, [NotNullWhen(true)] out DnsName? name, [NotNullWhen(false)] out string? problem)
	{
		name = null;
		problem = null;

		if (string.IsNullOrWhiteSpace(text))
		{
			problem = "The name is empty.";

			return false;
		}

		string value = text.Trim();

		if (value is ".")
		{
			name = Root;

			return true;
		}

		if (value.EndsWith('.'))
			value = value[..^1];

		if (value.Any(static c => !char.IsAscii(c)) && !TryToAscii(value, out value))
		{
			problem = "The name is an international name that cannot be written in ASCII.";

			return false;
		}

		value = value.ToLowerInvariant();

		string[] labels = value.Split('.');

		if ((problem = CheckLabels(labels)) is not null)
			return false;

		if (labels.Sum(static label => label.Length + 1) + 1 > MaxWireLength)
		{
			problem = $"A name is at most {(MaxWireLength - 2).ToString(CultureInfo.InvariantCulture)} characters long, not counting the dot at its end.";

			return false;
		}

		name = new DnsName(value + ".");

		return true;
	}

	/// <summary>Reads a name.</summary>
	/// <exception cref="ArgumentException">The text is not a name (<see cref="TryParse(string?, out DnsName?, out string?)"/> says why).</exception>
	public static DnsName Parse(string text)
		=> TryParse(text, out DnsName? name, out string? problem) ? name : throw new ArgumentException(problem, nameof(text));

	/// <summary>
	/// The name that holds the pointer of an address, for a reverse lookup: the bytes of an IPv4 address backwards below <c>in-addr.arpa</c>, and the 32 digits of an IPv6 address backwards below
	/// <c>ip6.arpa</c>, as <c>dig -x</c> writes them. An IPv6 address that holds an IPv4 address (<c>::ffff:192.0.2.1</c>) is asked about as the IPv6 address it is; <see cref="IPAddress.MapToIPv4"/> gives the
	/// IPv4 name to a caller who wants that. A zone of an address (<c>%en0</c>) is not part of the name.
	/// </summary>
	public static DnsName ForAddress(IPAddress address)
	{
		ArgumentNullException.ThrowIfNull(address);

		byte[] bytes = address.GetAddressBytes();
		StringBuilder text = new();

		if (address.AddressFamily is AddressFamily.InterNetwork)
		{
			for (int i = bytes.Length - 1; i >= 0; i--)
				_ = text.Append(bytes[i].ToString(CultureInfo.InvariantCulture)).Append('.');

			return new DnsName(text.Append("in-addr.arpa.").ToString());
		}

		for (int i = bytes.Length - 1; i >= 0; i--)
			_ = text.Append(Nibble(bytes[i] & 0xF)).Append('.').Append(Nibble(bytes[i] >> 4)).Append('.');

		return new DnsName(text.Append("ip6.arpa.").ToString());
	}

	/// <summary>The name with its dot at the end.</summary>
	public override string ToString()
		=> Text;

	/// <summary>Writes the name as a message holds it: each label after its length, and a zero after the last one.</summary>
	/// <returns>The number of bytes written, which is <see cref="WireLength"/>.</returns>
	internal int WriteTo(Span<byte> destination)
	{
		int offset = 0;

		foreach (string label in Labels)
		{
			destination[offset++] = (byte)label.Length;
			offset += Encoding.ASCII.GetBytes(label, destination[offset..]);
		}

		destination[offset++] = 0;

		return offset;
	}

	private static char Nibble(int value)
		=> "0123456789abcdef"[value];

	/// <summary>
	/// Turns the parts of an international name into ASCII, each by itself: a part that is ASCII is left to the rules for ASCII names (so that the underscore of <c>_dmarc.bücher.example</c> and the <c>*</c> of
	/// <c>*.bücher.example</c> are not taken for part of an international name), and a part that is not is put in lower case (the conversion does not do that when the program runs without the libraries of the system for text) and converted with the strict rules for host names. The three characters that stand for a dot in an
	/// international name (U+3002, U+FF0E and U+FF61) separate parts as the dot does.
	/// </summary>
	private static bool TryToAscii(string value, out string ascii)
	{
		IdnMapping mapping = new() { UseStd3AsciiRules = true };

		try
		{
			ascii = string.Join('.', value.Split('.', '\u3002', '\uFF0E', '\uFF61').Select(part => part.All(char.IsAscii) ? part : mapping.GetAscii(part.ToLowerInvariant())));

			return true;
		}
		catch (ArgumentException)
		{
			ascii = value;

			return false;
		}
	}

	private static string? CheckLabels(string[] labels)
	{
		for (int i = 0; i < labels.Length; i++)
		{
			string label = labels[i];

			if (label.Length is 0)
				return "A name has no empty parts: it does not begin with a dot and has no two dots in a row.";

			if (label.Length > MaxLabelLength)
				return $"A part of a name is at most {MaxLabelLength.ToString(CultureInfo.InvariantCulture)} characters long.";

			if (label is "*" && i is 0)
				continue;

			if (label[0] is '-' || label[^1] is '-')
				return "A part of a name does not begin or end with a hyphen.";

			if (!label.All(static c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
				return "A name has only letters, digits, hyphens and underscores (and dots between its parts).";
		}

		return null;
	}
}
