// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers;
using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;

namespace FilenQ.Terminal.Bridge;

/// <summary>
/// Reads one message from the page, and nothing that does not fit the protocol exactly. The page is code that runs in a browser control and shows what servers print,
/// so a message from it is untrusted: it is one JSON object of one level (<c>t</c> says which message it is), every property has one kind of value and one
/// meaning, a property appears once, each kind of message has exactly its properties, numbers are integers inside their limits, and texts are as long as the
/// message allows and valid UTF-16. Anything else is refused as a whole, with a reason that never contains a part of the message.
/// </summary>
internal static class PageMessageReader
{
	private const int MaxBase64Chars = 4 * ((BridgeLimits.MaxBinaryBytes + 2) / 3);

	[Flags]
	private enum Property
	{
		None = 0,
		Type = 1,
		Version = 2,
		Columns = 4,
		Rows = 8,
		Data = 16,
		Sequence = 32,
		Url = 64,
		Bracketed = 128,
	}

	/// <summary>Reads a message.</summary>
	/// <returns>False, with the reason, when the text is not a message that the page may send.</returns>
	public static bool TryRead(string text, [NotNullWhen(true)] out PageMessage? message, out MessageProblem problem)
	{
		ArgumentNullException.ThrowIfNull(text);

		message = null;

		if (text.Length > BridgeLimits.MaxMessageChars)
		{
			problem = MessageProblem.TooLong;

			return false;
		}

		// The text of a paste or of typing can be a password: the copy that is parsed is cleared when it is done.
		byte[] rented = ArrayPool<byte>.Shared.Rent(Encoding.UTF8.GetMaxByteCount(text.Length));

		try
		{
			int length = Encoding.UTF8.GetBytes(text, rented);

			return TryReadUtf8(rented.AsSpan(0, length), out message, out problem);
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(rented, clearArray: true);
		}
	}

	private static bool TryReadUtf8(ReadOnlySpan<byte> json, [NotNullWhen(true)] out PageMessage? message, out MessageProblem problem)
	{
		message = null;

		Fields fields = default;

		try
		{
			if (!TryReadFields(json, ref fields, out problem))
				return false;
		}
		catch (JsonException)
		{
			problem = MessageProblem.NotJson;

			return false;
		}
		catch (InvalidOperationException)
		{
			// The reader refuses to turn an unpaired surrogate escape (\ud800) into a string.
			problem = MessageProblem.InvalidText;

			return false;
		}

		return TryBuild(in fields, out message, out problem);
	}

	private static bool TryReadFields(ReadOnlySpan<byte> json, ref Fields fields, out MessageProblem problem)
	{
		Utf8JsonReader reader = new(json, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Disallow, AllowTrailingCommas = false, MaxDepth = 1 });

		if (!reader.Read())
		{
			problem = MessageProblem.NotJson;

			return false;
		}

		if (reader.TokenType is not JsonTokenType.StartObject)
		{
			problem = MessageProblem.NotAnObject;

			return false;
		}

		while (reader.Read() && reader.TokenType is not JsonTokenType.EndObject)
		{
			Property property = Identify(ref reader);

			if (property is Property.None)
			{
				problem = MessageProblem.UnknownProperty;

				return false;
			}

			if ((fields.Seen & property) != 0)
			{
				problem = MessageProblem.DuplicateProperty;

				return false;
			}

			fields.Seen |= property;

			if (!reader.Read() || !TryReadValue(ref reader, property, ref fields))
			{
				problem = MessageProblem.WrongType;

				return false;
			}
		}

		// Nothing but white space may follow the object: anything else makes the reader throw.
		if (reader.TokenType is not JsonTokenType.EndObject || reader.Read())
		{
			problem = MessageProblem.NotJson;

			return false;
		}

		problem = default;

		return true;
	}

	private static Property Identify(ref Utf8JsonReader reader)
	{
		if (reader.ValueTextEquals("t"u8))
			return Property.Type;

		if (reader.ValueTextEquals("v"u8))
			return Property.Version;

		if (reader.ValueTextEquals("cols"u8))
			return Property.Columns;

		if (reader.ValueTextEquals("rows"u8))
			return Property.Rows;

		if (reader.ValueTextEquals("d"u8))
			return Property.Data;

		if (reader.ValueTextEquals("s"u8))
			return Property.Sequence;

		if (reader.ValueTextEquals("u"u8))
			return Property.Url;

		if (reader.ValueTextEquals("b"u8))
			return Property.Bracketed;

		return Property.None;
	}

	/// <summary>Reads the value of a property, which must be of the kind that the property has.</summary>
	private static bool TryReadValue(ref Utf8JsonReader reader, Property property, ref Fields fields)
	{
		switch (property)
		{
			case Property.Type:
			case Property.Data:
			case Property.Url:
				if (reader.TokenType is not JsonTokenType.String)
					return false;

				string text = reader.GetString()!;

				if (property is Property.Type)
					fields.Type = text;
				else if (property is Property.Data)
					fields.Data = text;
				else
					fields.Url = text;

				return true;

			case Property.Bracketed:
				if (reader.TokenType is not (JsonTokenType.True or JsonTokenType.False))
					return false;

				fields.Bracketed = reader.TokenType is JsonTokenType.True;

				return true;

			default:
				// An integer: no fraction, no exponent, nothing that does not fit 64 bits.
				if (reader.TokenType is not JsonTokenType.Number || !reader.TryGetInt64(out long number))
					return false;

				if (property is Property.Version)
					fields.Version = number;
				else if (property is Property.Columns)
					fields.Columns = number;
				else if (property is Property.Rows)
					fields.Rows = number;
				else
					fields.Sequence = number;

				return true;
		}
	}

	private static bool TryBuild(in Fields fields, [NotNullWhen(true)] out PageMessage? message, out MessageProblem problem)
	{
		message = null;

		if (fields.Type is null)
		{
			problem = MessageProblem.MissingType;

			return false;
		}

		switch (fields.Type)
		{
			case "ready":
				return TryBuildReady(in fields, out message, out problem);

			case "input":
				return TryBuildText(in fields, BridgeLimits.MaxInputChars, allowEmpty: false, static text => new InputMessage(text), out message, out problem);

			case "binary":
				return TryBuildBinary(in fields, out message, out problem);

			case "ack":
				return TryBuildAck(in fields, out message, out problem);

			case "size":
				return TryBuildSize(in fields, out message, out problem);

			case "title":
				return TryBuildText(in fields, BridgeLimits.MaxTitleChars, allowEmpty: true, static text => new TitleMessage(text), out message, out problem);

			case "link":
				return TryBuildLink(in fields, out message, out problem);

			case "paste":
				return TryBuildPaste(in fields, out message, out problem);

			default:
				problem = MessageProblem.UnknownType;

				return false;
		}
	}

	private static bool TryBuildReady(in Fields fields, [NotNullWhen(true)] out PageMessage? message, out MessageProblem problem)
	{
		message = null;

		if (!HasExactly(in fields, Property.Type | Property.Version | Property.Columns | Property.Rows, out problem))
			return false;

		if (fields.Version is < 0 or > 1000 || !TryMakeSize(fields.Columns, fields.Rows, out TerminalSize size))
		{
			problem = MessageProblem.OutOfRange;

			return false;
		}

		message = new ReadyMessage((int)fields.Version!.Value, size);

		return true;
	}

	private static bool TryBuildSize(in Fields fields, [NotNullWhen(true)] out PageMessage? message, out MessageProblem problem)
	{
		message = null;

		if (!HasExactly(in fields, Property.Type | Property.Columns | Property.Rows, out problem))
			return false;

		if (!TryMakeSize(fields.Columns, fields.Rows, out TerminalSize size))
		{
			problem = MessageProblem.OutOfRange;

			return false;
		}

		message = new SizeMessage(size);

		return true;
	}

	private static bool TryBuildAck(in Fields fields, [NotNullWhen(true)] out PageMessage? message, out MessageProblem problem)
	{
		message = null;

		if (!HasExactly(in fields, Property.Type | Property.Sequence, out problem))
			return false;

		if (fields.Sequence is < 1)
		{
			problem = MessageProblem.OutOfRange;

			return false;
		}

		message = new AckMessage(fields.Sequence!.Value);

		return true;
	}

	private static bool TryBuildLink(in Fields fields, [NotNullWhen(true)] out PageMessage? message, out MessageProblem problem)
	{
		message = null;

		if (!HasExactly(in fields, Property.Type | Property.Url, out problem))
			return false;

		string url = fields.Url!;

		if (url.Length is 0 || url.Length > BridgeLimits.MaxLinkChars)
		{
			problem = MessageProblem.OutOfRange;

			return false;
		}

		message = new LinkMessage(url);

		return true;
	}

	private static bool TryBuildPaste(in Fields fields, [NotNullWhen(true)] out PageMessage? message, out MessageProblem problem)
	{
		message = null;

		if (!HasExactly(in fields, Property.Type | Property.Data | Property.Bracketed, out problem))
			return false;

		// The length is not limited here beyond the message: a paste that is too large for a program is the person's to be told about.
		string text = fields.Data!;

		if (text.Length is 0)
		{
			problem = MessageProblem.OutOfRange;

			return false;
		}

		message = new PasteMessage(text, fields.Bracketed!.Value);

		return true;
	}

	private static bool TryBuildBinary(in Fields fields, [NotNullWhen(true)] out PageMessage? message, out MessageProblem problem)
	{
		message = null;

		if (!HasExactly(in fields, Property.Type | Property.Data, out problem))
			return false;

		string text = fields.Data!;

		if (text.Length is 0 || text.Length > MaxBase64Chars)
		{
			problem = MessageProblem.OutOfRange;

			return false;
		}

		byte[] encoded = new byte[text.Length];

		for (int i = 0; i < text.Length; i++)
		{
			// Nothing but the alphabet and the padding goes on to the decoder, so that what it would skip (white space) is never relied on.
			if (!char.IsAsciiLetterOrDigit(text[i]) && text[i] is not ('+' or '/' or '='))
			{
				problem = MessageProblem.InvalidText;

				return false;
			}

			encoded[i] = (byte)text[i];
		}

		byte[] decoded = new byte[Base64.GetMaxDecodedFromUtf8Length(encoded.Length)];

		// Strict: padding as the standard has it, no white space, nothing that is not in the alphabet.
		if (Base64.DecodeFromUtf8(encoded, decoded, out int consumed, out int written) is not OperationStatus.Done || consumed != encoded.Length || written is 0)
		{
			problem = MessageProblem.InvalidText;

			return false;
		}

		// The length of the text cannot tell 4,096 bytes from 4,098: both are 5,464 characters with their padding.
		if (written > BridgeLimits.MaxBinaryBytes)
		{
			problem = MessageProblem.OutOfRange;

			return false;
		}

		message = new BinaryInputMessage(decoded[..written]);

		return true;
	}

	private static bool TryBuildText(in Fields fields, int maxChars, bool allowEmpty, Func<string, PageMessage> create, [NotNullWhen(true)] out PageMessage? message, out MessageProblem problem)
	{
		message = null;

		if (!HasExactly(in fields, Property.Type | Property.Data, out problem))
			return false;

		string text = fields.Data!;

		if ((text.Length is 0 && !allowEmpty) || text.Length > maxChars)
		{
			problem = MessageProblem.OutOfRange;

			return false;
		}

		message = create(text);

		return true;
	}

	/// <summary>The message has the properties of its kind and no others.</summary>
	private static bool HasExactly(in Fields fields, Property required, out MessageProblem problem)
	{
		if ((fields.Seen & ~required) != 0)
		{
			problem = MessageProblem.UnexpectedProperty;

			return false;
		}

		if ((required & ~fields.Seen) != 0)
		{
			problem = MessageProblem.MissingProperty;

			return false;
		}

		problem = default;

		return true;
	}

	private static bool TryMakeSize(long? columns, long? rows, out TerminalSize size)
	{
		size = default;

		return columns is >= int.MinValue and <= int.MaxValue
			&& rows is >= int.MinValue and <= int.MaxValue
			&& TerminalSize.TryCreate((int)columns.Value, (int)rows.Value, out size);
	}

	private struct Fields
	{
		public Property Seen;
		public string? Type;
		public string? Data;
		public string? Url;
		public long? Version;
		public long? Columns;
		public long? Rows;
		public long? Sequence;
		public bool? Bracketed;
	}
}
