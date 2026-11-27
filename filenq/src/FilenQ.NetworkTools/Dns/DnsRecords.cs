// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FilenQ.NetworkTools.Dns;

/// <summary>
/// One record of an answer. A server chooses every byte of it, so nothing in it is trusted to be text: the name is kept in the form of a zone file (a byte that is not a plain character of a name is
/// written as <c>\DDD</c> and a dot inside a label as <c>\.</c>, so that what a window shows or a file keeps cannot carry a line break or an escape sequence), and the data is kept in fields whose text is written
/// in the same way. <see cref="ToString"/> is a line of a zone file, as <c>dig</c> writes it.
/// </summary>
/// <param name="Name">The name that owns the record, as a message wrote it (the case of a server is kept), with a dot at the end; the root is a single dot.</param>
/// <param name="Type">The type of the record; a type without a name is still a type.</param>
/// <param name="Class">The class of the record: 1 is <c>IN</c>, the Internet, and nearly every record is of it.</param>
/// <param name="Ttl">How many seconds the record may be kept.</param>
/// <param name="Data">What the record says.</param>
public sealed record DnsRecord(string Name, DnsRecordType Type, ushort Class, uint Ttl, DnsRecordData Data)
{
	/// <summary>The class as a zone file writes it: <c>IN</c>, <c>CH</c>, <c>HS</c>, <c>NONE</c>, <c>ANY</c>, or <c>CLASS</c> and the number.</summary>
	public string ClassName => Class switch
	{
		1 => "IN",
		3 => "CH",
		4 => "HS",
		254 => "NONE",
		255 => "ANY",
		_ => "CLASS" + Class.ToString(CultureInfo.InvariantCulture),
	};

	/// <summary>The type as a zone file writes it.</summary>
	public string TypeName => DnsRecordTypes.Name(Type);

	/// <summary>The record as a line of a zone file: the name, the time to live, the class, the type and the data, apart by tabs.</summary>
	public override string ToString()
		=> string.Join('\t', Name, Ttl.ToString(CultureInfo.InvariantCulture), ClassName, TypeName, Data.ToString());
}

/// <summary>What a record says. The data of the types that have a name in <see cref="DnsRecordType"/> and are not marked as kept as bytes is read into fields; the data of every other type is <see cref="DnsUnknownData"/>.</summary>
public abstract record DnsRecordData
{
	/// <summary>The data as a zone file writes it.</summary>
	public abstract override string ToString();
}

/// <summary>The address of an <c>A</c> or an <c>AAAA</c> record.</summary>
/// <param name="Address">The address.</param>
public sealed record DnsAddressData(IPAddress Address) : DnsRecordData
{
	public override string ToString()
		=> DnsPresentation.Address(Address);
}

/// <summary>The name of an <c>NS</c>, <c>CNAME</c> or <c>PTR</c> record.</summary>
/// <param name="Name">The name, in the form of <see cref="DnsRecord.Name"/>.</param>
public sealed record DnsNameData(string Name) : DnsRecordData
{
	public override string ToString()
		=> Name;
}

/// <summary>The data of an <c>MX</c> record.</summary>
/// <param name="Preference">The preference; the exchanger with the lowest number is tried first.</param>
/// <param name="Exchange">The name of the mail exchanger.</param>
public sealed record DnsMxData(ushort Preference, string Exchange) : DnsRecordData
{
	public override string ToString()
		=> $"{Preference.ToString(CultureInfo.InvariantCulture)} {Exchange}";
}

/// <summary>The data of a <c>TXT</c> record: one or more strings of at most 255 bytes each.</summary>
/// <param name="Strings">The strings as the bytes that the server sent; they are not necessarily text.</param>
public sealed record DnsTextData(IReadOnlyList<byte[]> Strings) : DnsRecordData
{
	/// <summary>The most characters of <see cref="Text"/>.</summary>
	public const int MaxTextLength = 4096;

	/// <summary>The strings put together and read as UTF-8, made safe to show (<see cref="ToolText"/>): what a person reads of a record of SPF or DKIM; at most <see cref="MaxTextLength"/> characters.</summary>
	public string Text => ToolText.Sanitize(Encoding.UTF8.GetString([.. Strings.SelectMany(static text => text)]), MaxTextLength);

	public override string ToString()
		=> string.Join(' ', Strings.Select(static text => "\"" + DnsPresentation.Quoted(text) + "\""));
}

/// <summary>The data of an <c>SOA</c> record.</summary>
/// <param name="PrimaryServer">The name of the server that holds the original of the zone.</param>
/// <param name="Mailbox">The mailbox of the person who is responsible for it, written as a name (the first dot stands for the at sign).</param>
/// <param name="Serial">The serial number of the zone.</param>
/// <param name="Refresh">How many seconds a secondary server waits before it asks whether the zone has changed.</param>
/// <param name="Retry">How many seconds it waits before it asks again after a failure.</param>
/// <param name="Expire">How many seconds a secondary server keeps the zone without hearing from the primary.</param>
/// <param name="Minimum">How many seconds a negative answer may be kept.</param>
public sealed record DnsSoaData(string PrimaryServer, string Mailbox, uint Serial, uint Refresh, uint Retry, uint Expire, uint Minimum) : DnsRecordData
{
	public override string ToString()
		=> string.Join(' ', PrimaryServer, Mailbox, Serial.ToString(CultureInfo.InvariantCulture), Refresh.ToString(CultureInfo.InvariantCulture), Retry.ToString(CultureInfo.InvariantCulture), Expire.ToString(CultureInfo.InvariantCulture), Minimum.ToString(CultureInfo.InvariantCulture));
}

/// <summary>The data of an <c>SRV</c> record.</summary>
/// <param name="Priority">The priority; the target with the lowest number is tried first.</param>
/// <param name="Weight">The weight among targets of the same priority.</param>
/// <param name="Port">The port of the service.</param>
/// <param name="Target">The name of the host; a single dot says that the service is not available.</param>
public sealed record DnsSrvData(ushort Priority, ushort Weight, ushort Port, string Target) : DnsRecordData
{
	public override string ToString()
		=> string.Join(' ', Priority.ToString(CultureInfo.InvariantCulture), Weight.ToString(CultureInfo.InvariantCulture), Port.ToString(CultureInfo.InvariantCulture), Target);
}

/// <summary>The data of a <c>CAA</c> record.</summary>
/// <param name="Flags">The flags; the high bit asks a certification authority that does not know the tag to refuse to issue.</param>
/// <param name="Tag">The tag, such as <c>issue</c>, <c>issuewild</c> or <c>iodef</c>: letters and digits.</param>
/// <param name="Value">The value as the bytes that the server sent.</param>
public sealed record DnsCaaData(byte Flags, string Tag, byte[] Value) : DnsRecordData
{
	public override string ToString()
		=> $"{Flags.ToString(CultureInfo.InvariantCulture)} {Tag} \"{DnsPresentation.Quoted(Value)}\"";
}

/// <summary>The data of an <c>SSHFP</c> record.</summary>
/// <param name="Algorithm">The algorithm of the key: 1 is RSA, 2 is DSA, 3 is ECDSA, 4 is Ed25519 and 6 is Ed448.</param>
/// <param name="FingerprintType">The hash of the fingerprint: 1 is SHA-1 and 2 is SHA-256.</param>
/// <param name="Fingerprint">The fingerprint.</param>
public sealed record DnsSshfpData(byte Algorithm, byte FingerprintType, byte[] Fingerprint) : DnsRecordData
{
	public override string ToString()
		=> $"{Algorithm.ToString(CultureInfo.InvariantCulture)} {FingerprintType.ToString(CultureInfo.InvariantCulture)} {Convert.ToHexString(Fingerprint)}";
}

/// <summary>The data of a type that is not read into fields: the bytes that the server sent, which RFC 3597 writes as <c>\# length hexadecimal</c>.</summary>
/// <param name="Bytes">The bytes.</param>
public sealed record DnsUnknownData(byte[] Bytes) : DnsRecordData
{
	public override string ToString()
		=> Bytes.Length is 0 ? "\\# 0" : $"\\# {Bytes.Length.ToString(CultureInfo.InvariantCulture)} {Convert.ToHexString(Bytes)}";
}

/// <summary>The way that names and strings that a server sent are written: as in a zone file, with nothing in them that a window or a file could take for something else.</summary>
internal static class DnsPresentation
{
	/// <summary>
	/// An address as <c>dig</c> writes it, which is how <c>inet_ntop</c> of the C library writes it: no zeros in front of a group, the first of the longest runs of two or more zero groups as <c>::</c>, and the
	/// last two groups as a dotted IPv4 address when the address is <c>::a.b.c.d</c> or <c>::ffff:a.b.c.d</c> (and in no other case). <see cref="IPAddress.ToString()"/> writes the same text except for the
	/// addresses of two kinds that it gives an IPv4 tail as well (<c>::ffff:0:a.b.c.d</c>, <c>::5efe:a.b.c.d</c>) and for <c>::ffff:0.0.0.0</c>.
	/// </summary>
	public static string Address(IPAddress address)
	{
		if (address.AddressFamily is not AddressFamily.InterNetworkV6)
			return address.ToString();

		Span<byte> bytes = stackalloc byte[16];

		_ = address.TryWriteBytes(bytes, out _);

		Span<int> words = stackalloc int[8];

		for (int i = 0; i < words.Length; i++)
			words[i] = (bytes[2 * i] << 8) | bytes[(2 * i) + 1];

		int best = -1;
		int bestLength = 0;
		int current = -1;
		int currentLength = 0;

		for (int i = 0; i < words.Length; i++)
		{
			if (words[i] is 0)
			{
				if (current < 0)
				{
					current = i;
					currentLength = 0;
				}

				currentLength++;
			}
			else
			{
				current = -1;
			}

			if (current >= 0 && currentLength > bestLength)
			{
				best = current;
				bestLength = currentLength;
			}
		}

		if (bestLength < 2)
			best = -1;

		StringBuilder text = new(40);

		for (int i = 0; i < words.Length; i++)
		{
			if (best >= 0 && i >= best && i < best + bestLength)
			{
				if (i == best)
					_ = text.Append(':');

				continue;
			}

			if (i is not 0)
				_ = text.Append(':');

			if (i is 6 && best is 0 && (bestLength is 6 || (bestLength is 5 && words[5] is 0xFFFF)))
			{
				_ = text.Append(bytes[12].ToString(CultureInfo.InvariantCulture)).Append('.').Append(bytes[13].ToString(CultureInfo.InvariantCulture)).Append('.')
					.Append(bytes[14].ToString(CultureInfo.InvariantCulture)).Append('.').Append(bytes[15].ToString(CultureInfo.InvariantCulture));

				break;
			}

			_ = text.Append(words[i].ToString("x", CultureInfo.InvariantCulture));
		}

		if (best >= 0 && best + bestLength == words.Length)
			_ = text.Append(':');

		return text.ToString();
	}

	/// <summary>A label of a name as it is written in a zone file: a dot or one of <c>"();\@$</c> after a backslash, and a byte that is not between the space and the tilde as <c>\DDD</c> (decimal, three digits).</summary>
	public static void AppendLabel(StringBuilder text, ReadOnlySpan<byte> label)
	{
		foreach (byte b in label)
		{
			if (b is (byte)'"' or (byte)'(' or (byte)')' or (byte)'.' or (byte)';' or (byte)'\\' or (byte)'@' or (byte)'$')
				_ = text.Append('\\').Append((char)b);
			else if (b is <= 0x20 or >= 0x7F)
				AppendEscape(text, b);
			else
				_ = text.Append((char)b);
		}
	}

	/// <summary>The bytes of a string that is written in quotation marks: a quotation mark and a backslash after a backslash, and a byte that is not between the space and the tilde as <c>\DDD</c>.</summary>
	public static string Quoted(ReadOnlySpan<byte> value)
	{
		StringBuilder text = new(value.Length);

		foreach (byte b in value)
		{
			if (b is (byte)'"' or (byte)'\\')
				_ = text.Append('\\').Append((char)b);
			else if (b is < 0x20 or >= 0x7F)
				AppendEscape(text, b);
			else
				_ = text.Append((char)b);
		}

		return text.ToString();
	}

	private static void AppendEscape(StringBuilder text, byte value)
	{
		_ = text.Append('\\').Append(value.ToString("D3", CultureInfo.InvariantCulture));
	}
}
