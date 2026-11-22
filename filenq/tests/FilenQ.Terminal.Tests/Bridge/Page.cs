// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Text.Json;

namespace FilenQ.Terminal.Tests.Bridge;

/// <summary>The messages that the page sends, written the way that the page's script writes them (version 1 of the protocol).</summary>
internal static class Page
{
	public static string Ready(int cols = 80, int rows = 24, int version = 1)
		=> Message("ready", $"\"v\":{Number(version)},\"cols\":{Number(cols)},\"rows\":{Number(rows)}");

	public static string Input(string text)
		=> Message("input", $"\"d\":{Quote(text)}");

	public static string Binary(params byte[] bytes)
		=> Message("binary", $"\"d\":{Quote(Convert.ToBase64String(bytes))}");

	public static string Ack(long sequence)
		=> Message("ack", $"\"s\":{Number(sequence)}");

	public static string Size(int cols, int rows)
		=> Message("size", $"\"cols\":{Number(cols)},\"rows\":{Number(rows)}");

	public static string Title(string text)
		=> Message("title", $"\"d\":{Quote(text)}");

	public static string Link(string url)
		=> Message("link", $"\"u\":{Quote(url)}");

	public static string Paste(string text, bool bracketed = false)
		=> Message("paste", $"\"d\":{Quote(text)},\"b\":{(bracketed ? "true" : "false")}");

	/// <summary>A JSON string literal for a text, escaped as any serializer does.</summary>
	public static string Quote(string text)
		=> JsonSerializer.Serialize(text);

	private static string Number(long value)
		=> value.ToString(CultureInfo.InvariantCulture);

	private static string Message(string type, string properties)
		=> $"{{\"t\":\"{type}\",{properties}}}";
}
