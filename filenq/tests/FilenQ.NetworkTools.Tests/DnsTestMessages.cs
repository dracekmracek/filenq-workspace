// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;

namespace FilenQ.NetworkTools.Tests;

/// <summary>
/// Assembles the bytes of a DNS message by hand, with nothing of the library in it, so that a test states exactly what is on the wire. It does not check the rules of the protocol: a test breaks them on
/// purpose (a label that is too long, a pointer that points forward, a length that lies).
/// </summary>
internal sealed class WireBuilder
{
	private readonly List<byte> _bytes = [];

	/// <summary>The number of bytes written so far, which is the offset that the next byte gets.</summary>
	public int Position
		=> _bytes.Count;

	public WireBuilder U8(int value)
	{
		_bytes.Add(checked((byte)value));

		return this;
	}

	public WireBuilder U16(int value)
	{
		_bytes.Add((byte)(value >> 8));
		_bytes.Add((byte)value);

		return this;
	}

	public WireBuilder U32(long value)
	{
		_bytes.Add((byte)(value >> 24));
		_bytes.Add((byte)(value >> 16));
		_bytes.Add((byte)(value >> 8));
		_bytes.Add((byte)value);

		return this;
	}

	public WireBuilder Bytes(params byte[] value)
	{
		_bytes.AddRange(value);

		return this;
	}

	/// <summary>Bytes written as hexadecimal digits; spaces are ignored.</summary>
	public WireBuilder Hex(string hex)
		=> Bytes(Convert.FromHexString(hex.Replace(" ", string.Empty, StringComparison.Ordinal)));

	/// <summary>A label: its length, then its characters as single bytes. The length is not limited to 63.</summary>
	public WireBuilder Label(string text)
		=> U8(text.Length).Bytes(Encoding.Latin1.GetBytes(text));

	/// <summary>A name in full: its labels and the root. <c>"."</c> is the root alone.</summary>
	public WireBuilder Name(string name)
	{
		foreach (string label in name.Split('.', StringSplitOptions.RemoveEmptyEntries))
			_ = Label(label);

		return U8(0);
	}

	/// <summary>A pointer to a place of the message.</summary>
	public WireBuilder Pointer(int target)
		=> U16(0xC000 | target);

	public WireBuilder Header(int id, int flags, int questions, int answers, int authority, int additional)
		=> U16(id).U16(flags).U16(questions).U16(answers).U16(authority).U16(additional);

	public WireBuilder Question(string name, int type, int recordClass = 1)
		=> Name(name).U16(type).U16(recordClass);

	/// <summary>A record whose owner is written by <paramref name="owner"/> and whose data is written by <paramref name="data"/>; the length of the data is filled in.</summary>
	public WireBuilder Record(Action<WireBuilder> owner, int type, int recordClass, long ttl, Action<WireBuilder> data)
	{
		owner(this);
		_ = U16(type).U16(recordClass).U32(ttl);

		int lengthAt = _bytes.Count;

		_ = U16(0);

		int start = _bytes.Count;

		data(this);

		int length = _bytes.Count - start;

		_bytes[lengthAt] = (byte)(length >> 8);
		_bytes[lengthAt + 1] = (byte)length;

		return this;
	}

	public WireBuilder Record(string owner, int type, int recordClass, long ttl, Action<WireBuilder> data)
		=> Record(b => b.Name(owner), type, recordClass, ttl, data);

	/// <summary>A record in the Internet class whose owner is a pointer to the name of the question (offset 12), which is how servers write an answer.</summary>
	public WireBuilder Answer(int type, long ttl, Action<WireBuilder> data)
		=> Record(static b => b.Pointer(12), type, 1, ttl, data);

	/// <summary>The record of EDNS (the root as owner, the size of datagram as class, the extended code, the version and the flags as time to live).</summary>
	public WireBuilder Opt(int payloadSize, int extendedCode = 0, int version = 0, int flags = 0, Action<WireBuilder>? options = null)
		=> Record(static b => b.U8(0), 41, payloadSize, ((long)extendedCode << 24) | ((long)version << 16) | (long)flags, options ?? (static _ => { }));

	public byte[] ToArray()
		=> [.. _bytes];
}

/// <summary>A question as a test reads it from the bytes that were sent: written here and not with the code of the library, so that what the library sends is read by something that is not the library.</summary>
internal sealed record DnsQueryInfo(byte[] Bytes, int Id, int Flags, string Name, int Type, int Class, int QuestionEnd, int AdditionalCount, int? EdnsPayloadSize, bool DnssecOk)
{
	public bool RecursionDesired
		=> (Flags & 0x0100) is not 0;

	public bool CheckingDisabled
		=> (Flags & 0x0010) is not 0;

	public static DnsQueryInfo Read(byte[] bytes)
	{
		int id = (bytes[0] << 8) | bytes[1];
		int flags = (bytes[2] << 8) | bytes[3];
		int additional = (bytes[10] << 8) | bytes[11];
		int position = 12;
		StringBuilder name = new();

		while (bytes[position] is not 0)
		{
			int length = bytes[position];

			_ = name.Append(Encoding.Latin1.GetString(bytes, position + 1, length)).Append('.');
			position += 1 + length;
		}

		position++;

		if (name.Length is 0)
			_ = name.Append('.');

		int type = (bytes[position] << 8) | bytes[position + 1];
		int recordClass = (bytes[position + 2] << 8) | bytes[position + 3];
		int questionEnd = position + 4;
		int? payload = null;
		bool dnssec = false;

		if (additional is 1 && bytes.Length >= questionEnd + 11 && bytes[questionEnd] is 0 && bytes[questionEnd + 1] is 0 && bytes[questionEnd + 2] is 41)
		{
			payload = (bytes[questionEnd + 3] << 8) | bytes[questionEnd + 4];
			dnssec = (bytes[questionEnd + 7] & 0x80) is not 0;
		}

		return new DnsQueryInfo(bytes, id, flags, name.ToString(), type, recordClass, questionEnd, additional, payload, dnssec);
	}

	/// <summary>The start of a response to this question: the header (with the ID of the question and the counts that are given), then the question, as a server echoes it.</summary>
	public WireBuilder Reply(int flags = 0x8180, int answers = 0, int authority = 0, int additional = 0)
		=> new WireBuilder().Header(Id, flags, 1, answers, authority, additional).Bytes(Bytes[12..QuestionEnd]);

	/// <summary>A response with the answers that a script writes, in the usual flags (a response, recursion desired and available).</summary>
	public byte[] ReplyWith(int answers, Action<WireBuilder> write, int flags = 0x8180)
	{
		WireBuilder builder = Reply(flags, answers);

		write(builder);

		return builder.ToArray();
	}

	/// <summary>A response without records and with only the response code that is given.</summary>
	public byte[] ReplyCode(int code, int extraFlags = 0)
		=> Reply(0x8180 | extraFlags | code).ToArray();
}
