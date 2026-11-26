// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;

namespace FilenQ.NetworkTools.Http;

/// <summary>A header field of a request or of a response: its name (as it was written) and its value.</summary>
/// <param name="Name">The name of the field.</param>
/// <param name="Value">The value of the field. For a response it is made safe to show (<see cref="ToolText"/>) and cut at <see cref="HttpProbe.MaxHeaderValueLength"/> characters.</param>
public sealed record HttpHeader(string Name, string Value);

/// <summary>The rules for header fields that the request and the redirects share.</summary>
internal static class HttpFields
{
	/// <summary>The longest name of a request header.</summary>
	public const int MaxNameLength = 128;

	/// <summary>The longest value of a request header.</summary>
	public const int MaxValueLength = 8192;

	/// <summary>The most headers that a request may carry.</summary>
	public const int MaxRequestHeaders = 64;

	/// <summary>The most bytes that the headers of a request may take on the wire.</summary>
	public const int MaxRequestHeaderBytes = 32 * 1024;

	/// <summary>Fields that the probe writes itself, because a request that sets them can be framed in a way that the probe does not read back, or that keeps the connection open.</summary>
	private static readonly FrozenSet<string> Managed = new[]
	{
		"content-length", "transfer-encoding", "connection", "upgrade", "expect", "te", "trailer", "keep-alive", "proxy-connection", "http2-settings",
	}.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

	/// <summary>
	/// The request headers that may go to another origin when a redirect leads there: they describe what the client accepts and not who it is. Everything else (a token, a cookie, a key
	/// in a header that has a name of its own) stays with the origin that it was given for.
	/// </summary>
	private static readonly FrozenSet<string> CrossOrigin = new[]
	{
		"accept", "accept-charset", "accept-encoding", "accept-language", "cache-control", "pragma", "user-agent", "content-type",
	}.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

	/// <summary>True when <paramref name="text"/> is a field name as HTTP writes it: letters, digits and the characters that HTTP allows in a token.</summary>
	public static bool IsToken(ReadOnlySpan<char> text)
	{
		if (text.IsEmpty)
			return false;

		foreach (char c in text)
		{
			if (!char.IsAsciiLetterOrDigit(c) && !"!#$%&'*+-.^_`|~".Contains(c, StringComparison.Ordinal))
				return false;
		}

		return true;
	}

	/// <summary>True when <paramref name="value"/> has nothing in it that could end the field or the line: printable ASCII, spaces and tabs.</summary>
	public static bool IsPlainValue(ReadOnlySpan<char> value)
	{
		foreach (char c in value)
		{
			if (c is not '\t' and (< ' ' or > '~'))
				return false;
		}

		return true;
	}

	public static bool IsManaged(string name)
		=> Managed.Contains(name);

	public static bool MayCrossOrigin(string name)
		=> CrossOrigin.Contains(name);

	/// <summary>
	/// Checks and normalizes the headers of a request: names are tokens, values are plain text without the spaces at its ends, no field that the probe writes itself is given, and the numbers are
	/// within the limits. The order is kept.
	/// </summary>
	public static bool TryNormalize(IEnumerable<HttpHeader>? headers, out IReadOnlyList<HttpHeader> normalized, [NotNullWhen(false)] out string? problem)
	{
		List<HttpHeader> list = [];
		int bytes = 0;

		normalized = list;
		problem = null;

		bool hostGiven = false;

		foreach (HttpHeader header in headers ?? [])
		{
			if (header is null || header.Name is null || header.Value is null)
			{
				problem = "A header has no name or no value.";

				return false;
			}

			string name = header.Name;
			string value = header.Value.Trim(' ', '\t');

			if (name.Length > MaxNameLength || !IsToken(name))
			{
				problem = "A header name is 1 to 128 letters, digits and the characters ! # $ % & ' * + - . ^ _ ` | ~ (no spaces and no colon).";

				return false;
			}

			if (IsManaged(name))
			{
				problem = $"The header {name} is set by the probe and cannot be given.";

				return false;
			}

			if (value.Length > MaxValueLength || !IsPlainValue(value))
			{
				problem = $"The value of the header {name} is at most 8192 characters of plain text: printable ASCII, spaces and tabs, no line break.";

				return false;
			}

			if (string.Equals(name, "Host", StringComparison.OrdinalIgnoreCase))
			{
				if (hostGiven || !IsHostValue(value))
				{
					problem = "The Host header is given once, and is a host name or an address, with a port if there is one.";

					return false;
				}

				hostGiven = true;
			}

			bytes += name.Length + value.Length + 4;

			if (list.Count >= MaxRequestHeaders || bytes > MaxRequestHeaderBytes)
			{
				problem = "A request carries at most 64 headers of 32 KiB in all.";

				return false;
			}

			list.Add(new HttpHeader(name, value));
		}

		return true;
	}

	/// <summary>True for what a Host header may hold: a target in the form of <see cref="NetworkTarget.TryParse"/>, which has no path, no query and no user information.</summary>
	private static bool IsHostValue(string value)
		=> NetworkTarget.TryParse(value, 80, out _);
}
