// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net.Sockets;
using System.Text;

namespace FilenQ.NetworkTools.Http;

/// <summary>Why a location that a server named could not become an address that the probe follows.</summary>
internal enum HttpLocationProblem
{
	None = 0,

	/// <summary>It is not an address (or has something in it that the probe does not accept: user information, a backslash, a control character).</summary>
	Invalid,

	/// <summary>It names a scheme other than http and https.</summary>
	Scheme,
}

/// <summary>
/// An address that the probe may request: http or https, a host and a port that <see cref="NetworkTarget"/> accepts, and the path and query in the form that goes on the wire. It is written
/// by the probe and not by a platform parser, so that the host that is connected to, the host that is named in the request and the host that a certificate is checked for are one text.
/// </summary>
/// <remarks>
/// A fragment is dropped (it is never sent). User information (<c>user:password@</c>) is refused, because a credential in an address is kept in histories, in referrer headers and in logs by every
/// program that handles the address; it goes in a header. The path and the query are sent as they were written, except that a character that the address grammar does not allow is
/// percent-encoded (as UTF-8) and that a path that is empty becomes <c>/</c>; dot segments are not removed.
/// </remarks>
internal sealed record HttpUrl(bool IsHttps, NetworkTarget Target, string PathAndQuery)
{
	/// <summary>The longest address that is accepted.</summary>
	public const int MaxLength = 8192;

	private const string AllowedMarks = "-._~!$&'()*+,;=:@/?%";

	public string Scheme => IsHttps ? "https" : "http";

	public int DefaultPort => IsHttps ? 443 : 80;

	/// <summary>The host as an address is written: an IPv6 address in brackets.</summary>
	public string HostText => Target.Address is { AddressFamily: AddressFamily.InterNetworkV6 } ? $"[{Target.Host}]" : Target.Host;

	/// <summary>The host and the port as a Host header and an address write them: the port only when it is not the default of the scheme.</summary>
	public string Authority => Target.Port == DefaultPort ? HostText : $"{HostText}:{Target.Port.ToString(CultureInfo.InvariantCulture)}";

	/// <summary>The address as text, in the form that the probe requests.</summary>
	public string Text => $"{Scheme}://{Authority}{PathAndQuery}";

	/// <summary>True when the other address has the same scheme, host and port: what a credential is given to.</summary>
	public bool SameOrigin(HttpUrl other)
		=> IsHttps == other.IsHttps && Target == other.Target;

	/// <summary>Reads an address that a person typed.</summary>
	/// <returns>False, with a sentence that says what is wrong, for text that is not an address that the probe requests.</returns>
	public static bool TryParse(string? text, [NotNullWhen(true)] out HttpUrl? url, [NotNullWhen(false)] out string? problem)
	{
		url = null;
		problem = null;

		if (string.IsNullOrWhiteSpace(text))
		{
			problem = "The address is empty.";

			return false;
		}

		string value = text.Trim();

		if (value.Length > MaxLength)
		{
			problem = "The address is longer than 8192 characters.";

			return false;
		}

		if (value.Any(static c => c < ' ' || c is '\u007f' or '\\'))
		{
			problem = "The address has a control character or a backslash in it.";

			return false;
		}

		bool https;

		if (value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
		{
			https = true;
			value = value[8..];
		}
		else if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
		{
			https = false;
			value = value[7..];
		}
		else
		{
			problem = "The address must start with http:// or https://.";

			return false;
		}

		int fragment = value.IndexOf('#', StringComparison.Ordinal);

		if (fragment >= 0)
			value = value[..fragment];

		int end = value.AsSpan().IndexOfAny('/', '?');
		string authority = end < 0 ? value : value[..end];
		string rest = end < 0 ? string.Empty : value[end..];

		if (authority.Contains('@', StringComparison.Ordinal))
		{
			problem = "An address with a user name or a password is not accepted: give the credentials in a header.";

			return false;
		}

		// An IPv6 address in an address has its brackets: without them the colons cannot be told from the one before a port.
		if (authority.Count(static c => c is ':') > 1 && authority[0] is not '[' || !NetworkTarget.TryParse(authority, https ? 443 : 80, out NetworkTarget? target))
		{
			problem = "The host or the port of the address is not valid (a name, or an address written in full, and a port from 1 to 65535).";

			return false;
		}

		if (!TryEscape(rest.Length is 0 ? "/" : rest[0] is '?' ? "/" + rest : rest, out string? escaped))
		{
			problem = "The path or the query of the address is not valid text.";

			return false;
		}

		if (escaped.Length > MaxLength)
		{
			problem = "The path and the query are longer than 8192 characters once their special characters are encoded.";

			return false;
		}

		url = new HttpUrl(https, target, escaped);

		return true;
	}

	/// <summary>
	/// Resolves a <c>Location</c> that a server sent against this address: an absolute address, a reference that starts with <c>//</c>, an absolute path or a relative path, as a browser does.
	/// </summary>
	public HttpLocationProblem TryResolve(string? location, out HttpUrl? next)
	{
		next = null;

		if (string.IsNullOrWhiteSpace(location))
			return HttpLocationProblem.Invalid;

		string text = location.Trim();

		if (text.StartsWith("//", StringComparison.Ordinal))
			text = Scheme + ":" + text;

		if (StartsWithScheme(text, out bool web))
		{
			if (!web)
				return HttpLocationProblem.Scheme;

			return TryParse(text, out next, out _) ? HttpLocationProblem.None : HttpLocationProblem.Invalid;
		}

		if (text.Any(static c => c < ' ' || c is '\u007f' or '\\'))
			return HttpLocationProblem.Invalid;

		try
		{
			Uri baseUri = new($"{Scheme}://example.invalid{PathAndQuery}", UriKind.Absolute);
			Uri combined = new(baseUri, text);

			return TryParse($"{Scheme}://{Authority}{combined.GetComponents(UriComponents.PathAndQuery, UriFormat.UriEscaped)}", out next, out _) ? HttpLocationProblem.None : HttpLocationProblem.Invalid;
		}
		catch (UriFormatException)
		{
			return HttpLocationProblem.Invalid;
		}
	}

	/// <summary>True when the text starts with <c>scheme:</c> before any path, query or fragment; <paramref name="web"/> says whether the scheme is http or https.</summary>
	private static bool StartsWithScheme(string text, out bool web)
	{
		web = false;

		int colon = text.IndexOf(':', StringComparison.Ordinal);

		if (colon < 1 || !char.IsAsciiLetter(text[0]))
			return false;

		for (int i = 1; i < colon; i++)
		{
			if (!char.IsAsciiLetterOrDigit(text[i]) && text[i] is not ('+' or '-' or '.'))
				return false;
		}

		web = text.AsSpan(0, colon).Equals("http", StringComparison.OrdinalIgnoreCase) || text.AsSpan(0, colon).Equals("https", StringComparison.OrdinalIgnoreCase);

		return true;
	}

	/// <summary>Percent-encodes (as UTF-8) every character that the grammar of a path and a query does not allow; a <c>%</c> stays as it is.</summary>
	private static bool TryEscape(string text, [NotNullWhen(true)] out string? escaped)
	{
		StringBuilder builder = new(text.Length);
		ReadOnlySpan<char> rest = text;
		Span<byte> bytes = stackalloc byte[4];

		escaped = null;

		while (!rest.IsEmpty)
		{
			// Half of a pair of surrogates is not text, and encoding it would give the server bytes that mean something else than what was typed.
			if (Rune.DecodeFromUtf16(rest, out Rune rune, out int consumed) is not OperationStatus.Done)
				return false;

			rest = rest[consumed..];

			if (rune.IsAscii && (char.IsAsciiLetterOrDigit((char)rune.Value) || AllowedMarks.Contains((char)rune.Value, StringComparison.Ordinal)))
			{
				_ = builder.Append((char)rune.Value);

				continue;
			}

			int length = rune.EncodeToUtf8(bytes);

			foreach (byte b in bytes[..length])
				_ = builder.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
		}

		escaped = builder.ToString();

		return true;
	}
}
