// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace FilenQ.NetworkTools;

/// <summary>
/// A host and a port that a tool is asked to reach, checked and written in one form, so that the tools, the dialogs and the logs all mean the same server by the same text.
/// A host is a DNS name or an IP address that is written in full: the shorthand forms that the system's resolver would still read as an address (<c>127.1</c>, <c>0x7f.1</c>,
/// <c>2130706433</c>, <c>010.1.1.1</c>) are refused, because a person who reads <c>127.1</c> as something else than the resolver does is the beginning of most surprises
/// about which machine was reached. A name is kept in lower case without the dot of a fully qualified name; an international name is converted to its ASCII form.
/// </summary>
public sealed record NetworkTarget
{
	/// <summary>The longest name that DNS allows, without the final dot.</summary>
	public const int MaxHostLength = 253;

	/// <summary>The longest label (the text between two dots) that DNS allows.</summary>
	public const int MaxLabelLength = 63;

	/// <param name="host">A DNS name, an IPv4 address in the form <c>a.b.c.d</c>, or an IPv6 address (with or without brackets, and without a zone).</param>
	/// <param name="port">The TCP port, from 1 to 65535.</param>
	/// <exception cref="ArgumentException"><paramref name="host"/> is not a name or an address that is written in full.</exception>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="port"/> is not from 1 to 65535.</exception>
	public NetworkTarget(string host, int port)
	{
		ArgumentNullException.ThrowIfNull(host);

		if (port is < 1 or > 65535)
			throw new ArgumentOutOfRangeException(nameof(port), port, "The port must be a number from 1 to 65535.");

		(string normalized, IPAddress? address) = Normalize(host);

		Host = normalized;
		Address = address;
		Port = port;
	}

	/// <summary>The host in its one form: an address as <see cref="IPAddress.ToString()"/> writes it (an IPv6 address without brackets), a name in lower case, in ASCII and without a final dot.</summary>
	public string Host { get; }

	public int Port { get; }

	/// <summary>The address when <see cref="Host"/> is one, and <see langword="null"/> when it is a name that has to be resolved.</summary>
	public IPAddress? Address { get; }

	/// <summary>Reads <c>host</c>, <c>host:port</c>, <c>[ipv6]</c>, <c>[ipv6]:port</c> and a bare IPv6 address (which cannot carry a port).</summary>
	/// <param name="text">What a person typed.</param>
	/// <param name="defaultPort">The port when the text has none.</param>
	/// <returns>False for text that is not a target; nothing in it is guessed.</returns>
	public static bool TryParse(string? text, int defaultPort, [NotNullWhen(true)] out NetworkTarget? target)
	{
		target = null;

		if (string.IsNullOrWhiteSpace(text))
			return false;

		string value = text.Trim();
		string host;
		int port = defaultPort;

		if (value[0] is '[')
		{
			int close = value.IndexOf(']', StringComparison.Ordinal);

			if (close < 0)
				return false;

			host = value[..(close + 1)];

			if (close + 1 < value.Length && (value[close + 1] is not ':' || !TryParsePort(value.AsSpan(close + 2), out port)))
				return false;
		}
		else
		{
			int first = value.IndexOf(':', StringComparison.Ordinal);

			if (first < 0 || first != value.LastIndexOf(':'))
			{
				// No colon is a name or an IPv4 address, and several colons are an IPv6 address that has no room for a port.
				host = value;
			}
			else
			{
				host = value[..first];

				if (!TryParsePort(value.AsSpan(first + 1), out port))
					return false;
			}
		}

		try
		{
			target = new NetworkTarget(host, port);

			return true;
		}
		catch (ArgumentException)
		{
			return false;
		}
	}

	/// <summary>The target as a person writes it: an IPv6 address in brackets, then a colon and the port.</summary>
	public override string ToString()
		=> Address is { AddressFamily: AddressFamily.InterNetworkV6 } ? $"[{Host}]:{Port.ToString(CultureInfo.InvariantCulture)}" : $"{Host}:{Port.ToString(CultureInfo.InvariantCulture)}";

	private static bool TryParsePort(ReadOnlySpan<char> text, out int port)
	{
		port = 0;

		if (text.Length is 0 or > 5)
			return false;

		foreach (char c in text)
		{
			if (!char.IsAsciiDigit(c))
				return false;
		}

		return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out port) && port is >= 1 and <= 65535;
	}

	private static (string Host, IPAddress? Address) Normalize(string host)
	{
		string value = host.Trim();

		if (value.Length is 0)
			throw new ArgumentException("The host is empty.", nameof(host));

		bool bracketed = value.Length > 2 && value[0] is '[' && value[^1] is ']';

		if (bracketed)
			value = value[1..^1];

		if (bracketed || value.Contains(':', StringComparison.Ordinal))
		{
			if (value.Contains('%', StringComparison.Ordinal) || !IPAddress.TryParse(value, out IPAddress? v6) || v6.AddressFamily is not AddressFamily.InterNetworkV6)
				throw new ArgumentException("The host is not an IPv6 address (a zone, as in fe80::1%en0, is not supported).", nameof(host));

			return (v6.ToString(), v6);
		}

		if (value.All(static c => char.IsAsciiDigit(c) || c is '.'))
		{
			if (!TryParseIPv4(value, out IPAddress? v4))
				throw new ArgumentException("The host looks like an IPv4 address but is not one: write four numbers from 0 to 255 separated by dots, without leading zeros.", nameof(host));

			return (v4.ToString(), v4);
		}

		string name = value.EndsWith('.') ? value[..^1] : value;

		if (name.Any(static c => !char.IsAscii(c)))
			name = ToAscii(name, nameof(host));

		name = name.ToLowerInvariant();
		ValidateName(name, nameof(host));

		return (name, null);
	}

	private static string ToAscii(string name, string parameter)
	{
		try
		{
			return new IdnMapping { UseStd3AsciiRules = true }.GetAscii(name);
		}
		catch (ArgumentException ex)
		{
			throw new ArgumentException("The host is an international name that cannot be written in ASCII.", parameter, ex);
		}
	}

	private static void ValidateName(string name, string parameter)
	{
		if (name.Length is 0)
			throw new ArgumentException("The host is empty.", parameter);

		if (name.Length > MaxHostLength)
			throw new ArgumentException($"A host name is at most {MaxHostLength.ToString(CultureInfo.InvariantCulture)} characters long.", parameter);

		string[] labels = name.Split('.');

		foreach (string label in labels)
		{
			if (label.Length is 0)
				throw new ArgumentException("A host name has no empty parts: it does not begin with a dot and has no two dots in a row.", parameter);

			if (label.Length > MaxLabelLength)
				throw new ArgumentException($"A part of a host name is at most {MaxLabelLength.ToString(CultureInfo.InvariantCulture)} characters long.", parameter);

			if (label[0] is '-' || label[^1] is '-')
				throw new ArgumentException("A part of a host name does not begin or end with a hyphen.", parameter);

			foreach (char c in label)
			{
				if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_'))
					throw new ArgumentException("A host name has only letters, digits, hyphens and underscores (and dots between its parts).", parameter);
			}
		}

		if (IsNumeric(labels[^1]))
			throw new ArgumentException("A host name does not end in a number (written in decimal or as 0x and hexadecimal digits): no such name exists, and the system reads such a name as an address.", parameter);
	}

	/// <summary>A label that the resolver of the system reads as a number (<c>inet_aton</c>): decimal digits (octal is a form of them), or <c>0x</c> and hexadecimal digits.</summary>
	private static bool IsNumeric(string label)
		=> label.All(char.IsAsciiDigit) || (label.Length >= 2 && label[0] is '0' && (label[1] is 'x' or 'X') && label.Skip(2).All(char.IsAsciiHexDigit));

	private static bool TryParseIPv4(string text, [NotNullWhen(true)] out IPAddress? address)
	{
		address = null;

		string[] parts = text.Split('.');

		if (parts.Length != 4)
			return false;

		byte[] bytes = new byte[4];

		for (int i = 0; i < parts.Length; i++)
		{
			string part = parts[i];

			if (part.Length is 0 or > 3 || (part.Length > 1 && part[0] is '0'))
				return false;

			if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int value) || value > 255)
				return false;

			bytes[i] = (byte)value;
		}

		address = new IPAddress(bytes);

		return true;
	}
}
