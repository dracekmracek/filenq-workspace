// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace FilenQ.Profiles;

/// <summary>
/// Turns what a user typed as a server address into one canonical text, or says why it cannot. The canonical form is lower case, without
/// a trailing dot, with internationalized names in their ASCII (<c>xn--</c>) form, and with IPv6 literals written the way
/// <see cref="IPAddress.ToString()"/> writes them, without brackets.
/// </summary>
/// <remarks>
/// The rules are deliberately stricter than the platform's address parser, which accepts <c>1.2.3</c> as <c>1.2.0.3</c> and <c>010.1.1.1</c>
/// as <c>8.1.1.1</c>: an address that a person reads as one host and a resolver reads as another is a spoofing risk. A name whose last
/// label is all digits must therefore be a complete dotted-decimal IPv4 address with no leading zeros. IPv6 literals with a zone
/// (<c>%eth0</c>) are not supported. <c>FilenQ.Connections</c> identifies a host by its lower-cased text only, so the canonical form is what must
/// be handed to it: <c>[2001:DB8:0:0:0:0:0:1]</c> and <c>2001:db8::1</c> are one server and must not become two trusted identities.
/// A canonical address passes through its host identity unchanged (checked by a test).
/// </remarks>
public static class HostAddress
{
	private const int MaxNameLength = 253;
	private const int MaxLabelLength = 63;

	/// <summary>Returns the canonical form or throws <see cref="FormatException"/> with the reason.</summary>
	public static string Normalize(string? input)
		=> TryNormalize(input, out string? normalized, out string? problem)
			? normalized
			: throw new FormatException(problem);

	public static bool TryNormalize(string? input, [NotNullWhen(true)] out string? normalized, [NotNullWhen(false)] out string? problem)
	{
		normalized = null;
		problem = null;

		if (string.IsNullOrWhiteSpace(input))
		{
			problem = "The address is empty.";
			return false;
		}

		string text = input.Trim();
		if (text.Length > MaxNameLength + 2)
		{
			problem = "The address is too long.";
			return false;
		}

		foreach (char c in text)
		{
			if (char.IsWhiteSpace(c) || char.IsControl(c))
			{
				problem = "The address contains a space or a control character.";
				return false;
			}
		}

		bool bracketed = text.Length > 2 && text[0] == '[' && text[^1] == ']';
		if (bracketed)
			text = text[1..^1];

		if (bracketed || text.Contains(':', StringComparison.Ordinal))
			return TryNormalizeIPv6(text, out normalized, out problem);

		return TryNormalizeName(text, out normalized, out problem);
	}

	private static bool TryNormalizeIPv6(string text, [NotNullWhen(true)] out string? normalized, [NotNullWhen(false)] out string? problem)
	{
		normalized = null;

		if (text.Contains('%', StringComparison.Ordinal))
		{
			problem = "An IPv6 address with a zone (%) is not supported.";
			return false;
		}

		if (!IPAddress.TryParse(text, out IPAddress? address) || address.AddressFamily != AddressFamily.InterNetworkV6)
		{
			problem = "The text with a colon is not a valid IPv6 address. A port does not belong in the address.";
			return false;
		}

		normalized = address.ToString().ToLowerInvariant();
		problem = null;
		return true;
	}

	private static bool TryNormalizeName(string text, [NotNullWhen(true)] out string? normalized, [NotNullWhen(false)] out string? problem)
	{
		normalized = null;

		string name = text.TrimEnd('.');
		if (name.Length is 0)
		{
			problem = "The address is empty.";
			return false;
		}

		if (!IsAscii(name))
		{
			try
			{
				name = new IdnMapping().GetAscii(name);
			}
			catch (ArgumentException)
			{
				problem = "The name is not a valid internationalized domain name.";
				return false;
			}
		}

		name = name.ToLowerInvariant();
		if (name.Length > MaxNameLength)
		{
			problem = "The name is longer than 253 characters.";
			return false;
		}

		string[] labels = name.Split('.');
		foreach (string label in labels)
		{
			if (label.Length is 0)
			{
				problem = "The name contains an empty part (two dots in a row, or a leading dot).";
				return false;
			}

			if (label.Length > MaxLabelLength)
			{
				problem = "A part of the name is longer than 63 characters.";
				return false;
			}

			if (label[0] == '-' || label[^1] == '-')
			{
				problem = "A part of the name starts or ends with a hyphen.";
				return false;
			}

			foreach (char c in label)
			{
				if (c is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_'))
				{
					problem = "The name contains a character that a host name cannot contain.";
					return false;
				}
			}
		}

		if (IsAllDigits(labels[^1]))
			return TryNormalizeIPv4(name, out normalized, out problem);

		normalized = name;
		problem = null;
		return true;
	}

	private static bool TryNormalizeIPv4(string name, [NotNullWhen(true)] out string? normalized, [NotNullWhen(false)] out string? problem)
	{
		normalized = null;

		string[] parts = name.Split('.');
		if (parts.Length != 4)
		{
			problem = "A name that ends in a number must be a complete IPv4 address (four numbers).";
			return false;
		}

		foreach (string part in parts)
		{
			bool leadingZero = part.Length > 1 && part[0] == '0';
			if (part.Length > 3 || leadingZero || !IsAllDigits(part) || int.Parse(part, NumberStyles.None, CultureInfo.InvariantCulture) > 255)
			{
				problem = "The IPv4 address is not valid (each number is 0 to 255 without leading zeros).";
				return false;
			}
		}

		normalized = name;
		problem = null;
		return true;
	}

	private static bool IsAscii(string text)
	{
		foreach (char c in text)
		{
			if (c > 0x7F)
				return false;
		}

		return true;
	}

	private static bool IsAllDigits(string text)
	{
		if (text.Length is 0)
			return false;

		foreach (char c in text)
		{
			if (c is < '0' or > '9')
				return false;
		}

		return true;
	}
}
