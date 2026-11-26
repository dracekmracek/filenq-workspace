// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;

namespace FilenQ.NetworkTools.Http;

/// <summary>
/// Removes what an address may carry in secret before it is written down. A query is the usual place of a token (<c>?access_token=…</c>), so <b>every value of a query is replaced</b> and only the names
/// stay. A path and a host name can carry one too (<c>/reset/9f8e…</c>, <c>https://3fa9….example</c>, <c>;jsessionid=…</c>), and there is no rule that tells a token from a word with certainty: a path
/// segment, the first label of a host name and the name of a query parameter are replaced when they <i>look like</i> a token (long, made of letters and digits in the way that tokens are). A short secret
/// in a path is therefore not recognized, which is why the log of a probe says nothing else about an address than this and why a person is told that a path is not safe to share.
/// </summary>
public static class HttpProbeRedactor
{
	/// <summary>What replaces a value that is not kept.</summary>
	public const string Mask = "***";

	/// <summary>What stands for an address that is not an address of the probe (it could be anything, a password included).</summary>
	public const string NotShown = "(address not shown)";

	/// <summary>A word of this length or more that looks like a token is replaced.</summary>
	internal const int MinTokenLength = 20;

	/// <summary>A hexadecimal number of this length or more is replaced.</summary>
	internal const int MinHexLength = 16;

	/// <summary>Redacts an address of the probe; anything else is not shown at all.</summary>
	/// <param name="url">An address of the form <c>http(s)://host[:port]/path?query</c>; a fragment is dropped.</param>
	public static string RedactUrl(string? url)
	{
		if (!HttpUrl.TryParse(url, out HttpUrl? parsed, out _))
			return NotShown;

		string pathAndQuery = parsed.PathAndQuery;
		int question = pathAndQuery.IndexOf('?', StringComparison.Ordinal);
		string path = question < 0 ? pathAndQuery : pathAndQuery[..question];
		StringBuilder text = new();

		_ = text.Append(parsed.Scheme).Append("://").Append(RedactHost(parsed)).Append(RedactPath(path));

		if (question >= 0)
			_ = text.Append('?').Append(RedactQuery(pathAndQuery[(question + 1)..]));

		return ToolText.Sanitize(text.ToString(), HttpProbe.MaxTargetLength);
	}

	/// <summary>True when the text looks like a token: long enough, made of the characters that tokens are made of, and neither a plain lower-case or upper-case word.</summary>
	internal static bool LooksLikeSecret(ReadOnlySpan<char> text)
	{
		if (text.Length < MinHexLength)
			return false;

		bool hex = true;
		bool digit = false;
		bool lower = false;
		bool upper = false;

		foreach (char c in text)
		{
			if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.' or '~' or '%' or '+' or '='))
				return false;

			hex &= char.IsAsciiHexDigit(c);
			digit |= char.IsAsciiDigit(c);
			lower |= char.IsAsciiLetterLower(c);
			upper |= char.IsAsciiLetterUpper(c);
		}

		if (hex)
			return true;

		return text.Length >= MinTokenLength && (digit || (lower && upper));
	}

	private static string RedactHost(HttpUrl url)
	{
		string authority = url.Authority;

		if (url.Target.Address is not null)
			return authority;

		int dot = authority.IndexOf('.', StringComparison.Ordinal);

		return dot > 0 && LooksLikeSecret(authority.AsSpan(0, dot)) ? Mask + authority[dot..] : authority;
	}

	private static string RedactPath(string path)
	{
		StringBuilder text = new(path.Length);
		bool first = true;

		foreach (string segment in path.Split('/'))
		{
			if (!first)
				_ = text.Append('/');

			first = false;

			// A path parameter (";jsessionid=…") is a value like a query value: the name stays and the value does not.
			string[] parts = segment.Split(';');

			_ = text.Append(LooksLikeSecret(parts[0]) ? Mask : parts[0]);

			foreach (string parameter in parts.Skip(1))
				_ = text.Append(';').Append(RedactPair(parameter));
		}

		return text.ToString();
	}

	private static string RedactQuery(string query)
		=> string.Join('&', query.Split('&').Select(RedactPair));

	/// <summary>A <c>name=value</c> pair: the name stays (unless it looks like a token) and the value does not; a word without a value stays unless it looks like a token.</summary>
	private static string RedactPair(string pair)
	{
		int equals = pair.IndexOf('=', StringComparison.Ordinal);

		if (equals < 0)
			return LooksLikeSecret(pair) ? Mask : pair;

		string name = pair[..equals];

		return (LooksLikeSecret(name) ? Mask : name) + "=" + Mask;
	}
}
