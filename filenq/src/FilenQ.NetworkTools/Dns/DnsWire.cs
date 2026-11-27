// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;

namespace FilenQ.NetworkTools.Dns;

/// <summary>A message that cannot be read. It is thrown inside the reader and caught at its edge: a message that a server sends is never allowed to throw anything else.</summary>
internal sealed class DnsFormatException(string message) : Exception(message);

/// <summary>Writes the one message that this tool sends: a question, with the EDNS record when the options ask for it.</summary>
internal static class DnsQueryWriter
{
	private const ushort RecursionDesiredBit = 0x0100;
	private const ushort CheckingDisabledBit = 0x0010;
	private const ushort DnssecOkBit = 0x8000;

	/// <summary>The size of the EDNS record without options: the root name, the type, the size of datagram, the extended code, the version and the flags, and the length of its data.</summary>
	private const int OptRecordLength = 11;

	/// <summary>The message of a question.</summary>
	/// <param name="id">The ID that the answer must carry.</param>
	/// <param name="question">What is asked.</param>
	/// <param name="options">What the options say about the header and the EDNS record.</param>
	/// <param name="edns">Whether the EDNS record is sent (the options may ask for it and a retry leaves it out).</param>
	public static byte[] Build(ushort id, DnsQuestion question, DnsQueryOptions options, bool edns)
	{
		byte[] message = new byte[DnsResponseParser.HeaderLength + question.Name.WireLength + 4 + (edns ? OptRecordLength : 0)];
		Span<byte> span = message;
		ushort flags = (ushort)((options.RecursionDesired ? RecursionDesiredBit : 0) | (options.CheckingDisabled ? CheckingDisabledBit : 0));

		BinaryPrimitives.WriteUInt16BigEndian(span, id);
		BinaryPrimitives.WriteUInt16BigEndian(span[2..], flags);
		BinaryPrimitives.WriteUInt16BigEndian(span[4..], 1);
		BinaryPrimitives.WriteUInt16BigEndian(span[10..], (ushort)(edns ? 1 : 0));

		int offset = DnsResponseParser.HeaderLength;

		offset += question.Name.WriteTo(span[offset..]);
		BinaryPrimitives.WriteUInt16BigEndian(span[offset..], (ushort)question.Type);
		BinaryPrimitives.WriteUInt16BigEndian(span[(offset + 2)..], DnsQuestion.InternetClass);
		offset += 4;

		if (edns)
		{
			// The root name (a zero), the type OPT, the size of datagram in the place of the class, then the extended code and the version (both zero), the flags and an empty set of options.
			BinaryPrimitives.WriteUInt16BigEndian(span[(offset + 1)..], DnsRecordTypes.Opt);
			BinaryPrimitives.WriteUInt16BigEndian(span[(offset + 3)..], (ushort)options.UdpPayloadSize);
			BinaryPrimitives.WriteUInt16BigEndian(span[(offset + 7)..], options.DnssecOk ? DnssecOkBit : (ushort)0);
		}

		return message;
	}
}

/// <summary>
/// Reads a message that a server sent. It is strict about the structure and says what is wrong when it is not sound: a count that is larger than the message can hold, a name that runs past its data or
/// loops, a record that is cut short, bytes after the last record. It never allocates in proportion to a number that the message claims, only to what the message holds, and a pointer in a name must point
/// back, at most <see cref="MaxPointerHops"/> times, so that no message can make it run for long. The data of a record whose type it knows but whose data does not have that type's form is kept as bytes, so that
/// a server that is wrong about one record does not hide the others.
/// </summary>
internal static class DnsResponseParser
{
	/// <summary>The size of the header of a message.</summary>
	public const int HeaderLength = 12;

	/// <summary>The most pointers that one name may follow.</summary>
	public const int MaxPointerHops = 16;

	private const int MinQuestionLength = 5;
	private const int MinRecordLength = 11;
	private const int RecordFixedLength = 10;
	private const ushort ResponseBit = 0x8000;
	private const ushort KnownFlagBits = 0x87B0;
	private const ushort DnssecOkBit = 0x8000;

	/// <summary>Reads a message.</summary>
	/// <param name="message">The bytes of the message, without the length that a stream puts before it.</param>
	/// <param name="response">What the message says; its <see cref="DnsResponse.Size"/> is the length of <paramref name="message"/>.</param>
	/// <param name="problem">What is wrong with the message, in words for a person; never text that the message held.</param>
	public static bool TryParse(ReadOnlySpan<byte> message, [NotNullWhen(true)] out DnsResponse? response, [NotNullWhen(false)] out string? problem)
	{
		try
		{
			response = Parse(message);
			problem = null;

			return true;
		}
		catch (DnsFormatException ex)
		{
			response = null;
			problem = ex.Message;

			return false;
		}
	}

	/// <summary>
	/// Whether a message is the answer to a question that was sent with an ID: it is a response to a question (not a question and not a notification), carries the ID, and echoes the question (the name
	/// without regard to case, the type and the class). A message without a question is taken only when it says that the server failed, did not understand or refused, which is when a server may leave the
	/// question out. Nothing else is looked at, so that a datagram that an attacker could send without knowing the ID and the question is not mistaken for an answer.
	/// </summary>
	public static bool IsAnswerTo(ReadOnlySpan<byte> message, ushort id, DnsQuestion question)
	{
		if (message.Length < HeaderLength || BinaryPrimitives.ReadUInt16BigEndian(message) != id)
			return false;

		ushort flags = BinaryPrimitives.ReadUInt16BigEndian(message[2..]);

		if ((flags & ResponseBit) is 0 || ((flags >> 11) & 0xF) is not 0)
			return false;

		int questions = BinaryPrimitives.ReadUInt16BigEndian(message[4..]);

		if (questions is 0)
			return (flags & 0xF) is 1 or 2 or 4 or 5;

		if (questions is not 1)
			return false;

		try
		{
			int position = HeaderLength;
			string name = ReadName(message, ref position, message.Length);

			if (position + 4 > message.Length)
				return false;

			return string.Equals(name, question.Name.Text, StringComparison.OrdinalIgnoreCase)
				&& BinaryPrimitives.ReadUInt16BigEndian(message[position..]) == (ushort)question.Type
				&& BinaryPrimitives.ReadUInt16BigEndian(message[(position + 2)..]) == DnsQuestion.InternetClass;
		}
		catch (DnsFormatException)
		{
			return false;
		}
	}

	private static DnsResponse Parse(ReadOnlySpan<byte> message)
	{
		if (message.Length < HeaderLength)
			throw new DnsFormatException("The message is shorter than the 12 bytes of a header.");

		ushort id = BinaryPrimitives.ReadUInt16BigEndian(message);
		ushort word = BinaryPrimitives.ReadUInt16BigEndian(message[2..]);
		int questions = BinaryPrimitives.ReadUInt16BigEndian(message[4..]);
		int answers = BinaryPrimitives.ReadUInt16BigEndian(message[6..]);
		int authority = BinaryPrimitives.ReadUInt16BigEndian(message[8..]);
		int additional = BinaryPrimitives.ReadUInt16BigEndian(message[10..]);

		if (questions > 1)
			throw new DnsFormatException("The message holds more than one question.");

		if (HeaderLength + (long)questions * MinQuestionLength + (long)(answers + authority + additional) * MinRecordLength > message.Length)
			throw new DnsFormatException("The counts in the header are larger than the message can hold.");

		int position = HeaderLength;
		DnsQuestionSection? question = null;

		if (questions is 1)
		{
			string name = ReadName(message, ref position, message.Length);

			if (position + 4 > message.Length)
				throw new DnsFormatException("The question is cut short.");

			question = new DnsQuestionSection(name, (DnsRecordType)BinaryPrimitives.ReadUInt16BigEndian(message[position..]), BinaryPrimitives.ReadUInt16BigEndian(message[(position + 2)..]));
			position += 4;
		}

		DnsEdns? edns = null;
		byte extendedCode = 0;
		List<DnsRecord> answerRecords = ReadSection(message, ref position, answers, optAllowed: false, ref edns, ref extendedCode);
		List<DnsRecord> authorityRecords = ReadSection(message, ref position, authority, optAllowed: false, ref edns, ref extendedCode);
		List<DnsRecord> additionalRecords = ReadSection(message, ref position, additional, optAllowed: true, ref edns, ref extendedCode);

		if (position != message.Length)
			throw new DnsFormatException("The message has bytes after its last record.");

		return new DnsResponse(
			id,
			(byte)((word >> 11) & 0xF),
			(DnsHeaderBits)(word & KnownFlagBits),
			(DnsResponseCode)((extendedCode << 4) | (word & 0xF)),
			question,
			answerRecords,
			authorityRecords,
			additionalRecords,
			edns,
			message.Length);
	}

	private static List<DnsRecord> ReadSection(ReadOnlySpan<byte> message, ref int position, int count, bool optAllowed, ref DnsEdns? edns, ref byte extendedCode)
	{
		List<DnsRecord> records = new(count);

		for (int i = 0; i < count; i++)
		{
			string name = ReadName(message, ref position, message.Length);

			if (position + RecordFixedLength > message.Length)
				throw new DnsFormatException("A record is cut short.");

			ushort type = BinaryPrimitives.ReadUInt16BigEndian(message[position..]);
			ushort recordClass = BinaryPrimitives.ReadUInt16BigEndian(message[(position + 2)..]);
			uint ttl = BinaryPrimitives.ReadUInt32BigEndian(message[(position + 4)..]);
			int length = BinaryPrimitives.ReadUInt16BigEndian(message[(position + 8)..]);
			int start = position + RecordFixedLength;
			int end = start + length;

			if (end > message.Length)
				throw new DnsFormatException("The data of a record runs past the end of the message.");

			position = end;

			if (type == DnsRecordTypes.Opt)
			{
				if (!optAllowed)
					throw new DnsFormatException("An EDNS record is in a section that is not the additional section.");

				if (edns is not null)
					throw new DnsFormatException("The message has more than one EDNS record.");

				if (name is not ".")
					throw new DnsFormatException("An EDNS record is not owned by the root.");

				extendedCode = (byte)(ttl >> 24);
				edns = new DnsEdns(recordClass, (byte)(ttl >> 16), (ttl & DnssecOkBit) is not 0, ReadOptionCodes(message[start..end]));

				continue;
			}

			records.Add(new DnsRecord(name, (DnsRecordType)type, recordClass, ttl, ReadData(message, (DnsRecordType)type, recordClass, start, end)));
		}

		return records;
	}

	private static List<ushort> ReadOptionCodes(ReadOnlySpan<byte> data)
	{
		List<ushort> codes = [];
		int offset = 0;

		while (offset < data.Length)
		{
			if (offset + 4 > data.Length)
				throw new DnsFormatException("An option of the EDNS record is cut short.");

			int length = BinaryPrimitives.ReadUInt16BigEndian(data[(offset + 2)..]);

			if (offset + 4 + length > data.Length)
				throw new DnsFormatException("The data of an option of the EDNS record runs past the end of the record.");

			codes.Add(BinaryPrimitives.ReadUInt16BigEndian(data[offset..]));
			offset += 4 + length;
		}

		return codes;
	}

	private static DnsRecordData ReadData(ReadOnlySpan<byte> message, DnsRecordType type, ushort recordClass, int start, int end)
	{
		if (recordClass == DnsQuestion.InternetClass)
		{
			try
			{
				if (ReadTyped(message, type, start, end) is { } typed)
					return typed;
			}
			catch (DnsFormatException)
			{
				// The data is not of the form of its type: it is shown as the bytes that it is.
			}
		}

		return new DnsUnknownData(message[start..end].ToArray());
	}

	/// <summary>The data of a type that has fields, or <see langword="null"/> when the type has none or the data does not have its form.</summary>
	private static DnsRecordData? ReadTyped(ReadOnlySpan<byte> message, DnsRecordType type, int start, int end)
	{
		int length = end - start;
		int position = start;

		switch (type)
		{
			case DnsRecordType.A when length is 4:
				return new DnsAddressData(new IPAddress(message[start..end]));

			case DnsRecordType.AAAA when length is 16:
				return new DnsAddressData(new IPAddress(message[start..end]));

			case DnsRecordType.NS or DnsRecordType.CNAME or DnsRecordType.PTR:
				return ExactlyNamed(message, ref position, end) is { } name ? new DnsNameData(name) : null;

			case DnsRecordType.MX when length >= 3:
			{
				ushort preference = BinaryPrimitives.ReadUInt16BigEndian(message[start..]);

				position += 2;

				return ExactlyNamed(message, ref position, end) is { } exchange ? new DnsMxData(preference, exchange) : null;
			}

			case DnsRecordType.TXT:
				return ReadText(message[start..end]);

			case DnsRecordType.SOA:
			{
				string primary = ReadName(message, ref position, end);
				string mailbox = ReadName(message, ref position, end);

				if (end - position is not 20)
					return null;

				return new DnsSoaData(
					primary,
					mailbox,
					BinaryPrimitives.ReadUInt32BigEndian(message[position..]),
					BinaryPrimitives.ReadUInt32BigEndian(message[(position + 4)..]),
					BinaryPrimitives.ReadUInt32BigEndian(message[(position + 8)..]),
					BinaryPrimitives.ReadUInt32BigEndian(message[(position + 12)..]),
					BinaryPrimitives.ReadUInt32BigEndian(message[(position + 16)..]));
			}

			case DnsRecordType.SRV when length >= 7:
			{
				ushort priority = BinaryPrimitives.ReadUInt16BigEndian(message[start..]);
				ushort weight = BinaryPrimitives.ReadUInt16BigEndian(message[(start + 2)..]);
				ushort port = BinaryPrimitives.ReadUInt16BigEndian(message[(start + 4)..]);

				position += 6;

				return ExactlyNamed(message, ref position, end) is { } target ? new DnsSrvData(priority, weight, port, target) : null;
			}

			case DnsRecordType.CAA when length >= 3:
				return ReadCaa(message[start..end]);

			case DnsRecordType.SSHFP when length >= 3:
				return new DnsSshfpData(message[start], message[start + 1], message[(start + 2)..end].ToArray());

			default:
				return null;
		}
	}

	/// <summary>A name that fills the data up to its end; <see langword="null"/> when something follows it.</summary>
	private static string? ExactlyNamed(ReadOnlySpan<byte> message, ref int position, int end)
	{
		string name = ReadName(message, ref position, end);

		return position == end ? name : null;
	}

	private static DnsTextData? ReadText(ReadOnlySpan<byte> data)
	{
		List<byte[]> strings = [];
		int offset = 0;

		while (offset < data.Length)
		{
			int length = data[offset];

			if (offset + 1 + length > data.Length)
				return null;

			strings.Add(data.Slice(offset + 1, length).ToArray());
			offset += 1 + length;
		}

		return strings.Count is 0 ? null : new DnsTextData(strings);
	}

	private static DnsCaaData? ReadCaa(ReadOnlySpan<byte> data)
	{
		int tagLength = data[1];

		if (tagLength is 0 or > 15 || 2 + tagLength > data.Length)
			return null;

		ReadOnlySpan<byte> tag = data.Slice(2, tagLength);

		foreach (byte b in tag)
		{
			if (!char.IsAsciiLetterOrDigit((char)b))
				return null;
		}

		return new DnsCaaData(data[0], Encoding.ASCII.GetString(tag), data[(2 + tagLength)..].ToArray());
	}

	/// <summary>
	/// Reads the name that starts at <paramref name="position"/>, which is moved to the byte after it (after the first pointer when the name has one). The labels of the first part must lie before
	/// <paramref name="limit"/>; a pointer must point back to a place after the header and before itself, and a name may follow only a few of them.
	/// </summary>
	private static string ReadName(ReadOnlySpan<byte> message, ref int position, int limit)
	{
		StringBuilder text = new();
		int cursor = position;
		int next = -1;
		int bound = limit;
		int hops = 0;
		int wireLength = 1;

		while (true)
		{
			if (cursor >= bound)
				throw new DnsFormatException("A name runs past the end of its data.");

			byte first = message[cursor];

			if (first is 0)
			{
				cursor++;

				break;
			}

			if ((first & 0xC0) is 0xC0)
			{
				if (cursor + 1 >= bound)
					throw new DnsFormatException("A pointer in a name is cut short.");

				int target = ((first & 0x3F) << 8) | message[cursor + 1];

				if (next < 0)
					next = cursor + 2;

				if (target >= cursor || target < HeaderLength)
					throw new DnsFormatException("A pointer in a name does not point back into the message.");

				if (++hops > MaxPointerHops)
					throw new DnsFormatException("A name follows too many pointers.");

				cursor = target;
				bound = message.Length;

				continue;
			}

			if ((first & 0xC0) is not 0)
				throw new DnsFormatException("A name has a part of a kind that is not supported.");

			if (cursor + 1 + first > bound)
				throw new DnsFormatException("A part of a name runs past the end of its data.");

			wireLength += first + 1;

			if (wireLength > DnsName.MaxWireLength)
				throw new DnsFormatException("A name is longer than 255 bytes.");

			DnsPresentation.AppendLabel(text, message.Slice(cursor + 1, first));
			_ = text.Append('.');
			cursor += 1 + first;
		}

		position = next < 0 ? cursor : next;

		return text.Length is 0 ? "." : text.ToString();
	}
}
