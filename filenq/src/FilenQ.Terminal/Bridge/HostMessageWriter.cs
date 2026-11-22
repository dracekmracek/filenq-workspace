// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace FilenQ.Terminal.Bridge;

/// <summary>
/// Writes the messages that go to the page: the output of the program, in numbered pieces, and the end of the session. Written by hand with
/// <see cref="Utf8JsonWriter"/>, which needs no reflection and escapes every quote, backslash and control character, so that what a server prints cannot
/// end a string or add a property.
/// </summary>
internal static class HostMessageWriter
{
	// Relaxed escaping leaves letters of every script as they are instead of six bytes each; a message goes to a script that parses it as JSON, never into HTML.
	private static readonly JsonWriterOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

	/// <summary>A piece of output: <c>{"t":"output","s":sequence,"d":"text"}</c>.</summary>
	/// <param name="sequence">The number of the piece, from 1; the page acknowledges it with the same number.</param>
	/// <param name="text">The decoded output: valid UTF-16 (a decoder with replacement produced it).</param>
	public static string Output(long sequence, ReadOnlySpan<char> text)
	{
		ArrayBufferWriter<byte> buffer = new(text.Length + 64);

		try
		{
			using (Utf8JsonWriter writer = new(buffer, Options))
			{
				writer.WriteStartObject();
				writer.WriteString("t"u8, "output"u8);
				writer.WriteNumber("s"u8, sequence);
				writer.WriteString("d"u8, text);
				writer.WriteEndObject();
			}

			return Encoding.UTF8.GetString(buffer.WrittenSpan);
		}
		finally
		{
			// What a server printed can be a secret (a key); the bytes are cleared, though the string that was made of them cannot be.
			buffer.Clear();
		}
	}

	/// <summary>The end of the session: <c>{"t":"end","r":"closed","c":null}</c>; the exit code only where there is one.</summary>
	public static string End(TerminalEnd end)
	{
		ArgumentNullException.ThrowIfNull(end);

		ArrayBufferWriter<byte> buffer = new(64);

		using (Utf8JsonWriter writer = new(buffer, Options))
		{
			writer.WriteStartObject();
			writer.WriteString("t"u8, "end"u8);
			writer.WriteString("r"u8, Reason(end.Reason));

			if (end.ExitCode is int code)
				writer.WriteNumber("c"u8, code);
			else
				writer.WriteNull("c"u8);

			writer.WriteEndObject();
		}

		return Encoding.UTF8.GetString(buffer.WrittenSpan);
	}

	private static ReadOnlySpan<byte> Reason(TerminalEndReason reason)
	{
		return reason switch
		{
			TerminalEndReason.Exited => "exited"u8,
			TerminalEndReason.Closed => "closed"u8,
			TerminalEndReason.ConnectionLost => "connectionLost"u8,
			TerminalEndReason.Disposed => "disposed"u8,
			TerminalEndReason.Failed => "failed"u8,
			_ => throw new ArgumentOutOfRangeException(nameof(reason)),
		};
	}
}
