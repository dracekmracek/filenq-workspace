// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Net;

namespace FilenQ.NetworkTools.Workbench;

/// <summary>The words and numbers of the reports, written one way so that every tool says a duration, a count or a date alike. Always the invariant culture: a report is copied and pasted into tickets.</summary>
internal static class ReportFormat
{
	/// <summary>Headers whose values a report does not put on the clipboard. The names are compared without regard to case.</summary>
	private static readonly string[] SecretHeaderNames =
	[
		"authorization",
		"proxy-authorization",
		"cookie",
		"set-cookie",
		"set-cookie2",
		"authentication-info",
		"proxy-authentication-info",
	];

	/// <summary>A header whose name has one of these in it is taken for one that holds a secret (<c>x-api-key</c>, <c>x-auth-token</c>, <c>x-amz-security-token</c>, <c>x-session-id</c>).</summary>
	private static readonly string[] SecretHeaderFragments = ["token", "secret", "password", "passwd", "key", "session", "credential", "signature"];

	/// <summary>The mask that stands for a value that is not copied.</summary>
	public const string Mask = "***";

	/// <summary>A length of time as a person reads it: <c>&lt;1 ms</c>, <c>23 ms</c>, <c>1.5 s</c>, <c>2 min 05 s</c>.</summary>
	public static string Duration(TimeSpan time)
	{
		double milliseconds = Math.Max(0, time.TotalMilliseconds);

		if (milliseconds < 0.5)
			return "<1 ms";

		double whole = Math.Round(milliseconds, MidpointRounding.AwayFromZero);

		if (whole < 1000)
			return whole.ToString("0", CultureInfo.InvariantCulture) + " ms";

		// Rounded to a tenth of a second first, so that 59.96 s is not written as 60.0 s.
		double tenths = Math.Round(milliseconds / 100, MidpointRounding.AwayFromZero);

		if (tenths < 600)
			return (tenths / 10).ToString("0.0", CultureInfo.InvariantCulture) + " s";

		int seconds = (int)Math.Round(milliseconds / 1000, MidpointRounding.AwayFromZero);

		return (seconds / 60).ToString(CultureInfo.InvariantCulture) + " min " + (seconds % 60).ToString("00", CultureInfo.InvariantCulture) + " s";
	}

	/// <summary>A count with its noun in the right number.</summary>
	public static string Count(int count, string one, string many)
		=> count.ToString(CultureInfo.InvariantCulture) + " " + (count == 1 ? one : many);

	/// <summary>A moment in UTC, to the second.</summary>
	public static string Moment(DateTimeOffset moment)
		=> moment.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " UTC";

	/// <summary>How long a certificate has left: <c>12 days</c>, <c>1 day</c>, <c>5 hours</c>, <c>40 minutes</c>, or how long ago it ended.</summary>
	public static string Remaining(TimeSpan remaining)
	{
		bool past = remaining < TimeSpan.Zero;
		TimeSpan span = past ? remaining.Negate() : remaining;
		string amount = span.TotalDays >= 1
			? Count((int)Math.Floor(span.TotalDays), "day", "days")
			: span.TotalHours >= 1
				? Count((int)Math.Floor(span.TotalHours), "hour", "hours")
				: Count((int)Math.Floor(span.TotalMinutes), "minute", "minutes");

		return past ? amount + " ago" : amount + " left";
	}

	public static string Address(IPAddress address)
		=> address.ToString();

	/// <summary>What a lookup of a name came to, as the clause after <c>Name lookup:</c>; <paramref name="addressCount"/> is negative when the result does not say how many addresses the name has.</summary>
	public static string Resolution(NameResolution resolution, int addressCount, TimeSpan? elapsed)
		=> resolution switch
		{
			NameResolution.NotNeeded => "not needed: the target is an address",
			NameResolution.Resolved => (addressCount < 0 ? "resolved" : Count(addressCount, "address", "addresses")) + (elapsed is { } time ? " in " + Duration(time) : string.Empty),
			NameResolution.NotFound => "the name does not exist",
			NameResolution.NoAddresses => "the name exists but has no IPv4 or IPv6 address",
			NameResolution.TemporaryFailure => "the resolver could not answer now; trying again later may work",
			NameResolution.TimedOut => "the resolver did not answer in time",
			NameResolution.Failed => "the lookup failed",
			_ => resolution.ToString(),
		};

	/// <summary>True when the name could not be turned into an address.</summary>
	public static bool ResolutionFailed(NameResolution resolution)
		=> resolution is not (NameResolution.NotNeeded or NameResolution.Resolved);

	/// <summary>How a connection attempt ended, as a clause that follows the address.</summary>
	public static ReportLine Attempt(TcpAttempt attempt)
	{
		string address = Address(attempt.Address);
		string detail = string.IsNullOrEmpty(attempt.Detail) ? string.Empty : " (" + attempt.Detail + ")";

		return attempt.Outcome switch
		{
			TcpAttemptOutcome.Connected => new ReportLine(address, "connected in " + Duration(attempt.Elapsed), ReportSeverity.Good),
			TcpAttemptOutcome.Refused => new ReportLine(address, "refused after " + Duration(attempt.Elapsed) + ": nothing listens on the port, or a firewall rejects it", ReportSeverity.Bad),
			TcpAttemptOutcome.TimedOut => new ReportLine(address, "no answer after " + Duration(attempt.Elapsed) + ": a firewall may drop the packets", ReportSeverity.Bad),
			TcpAttemptOutcome.Unreachable => new ReportLine(address, "unreachable after " + Duration(attempt.Elapsed) + ": there is no route to the address from this computer" + detail, ReportSeverity.Bad),
			TcpAttemptOutcome.Failed => new ReportLine(address, "failed after " + Duration(attempt.Elapsed) + detail, ReportSeverity.Bad),
			TcpAttemptOutcome.NotTried => new ReportLine(address, "not tried" + detail, ReportSeverity.Info),
			_ => new ReportLine(address, attempt.Outcome.ToString() + detail, ReportSeverity.Info),
		};
	}

	/// <summary>True when the value of the header is not put on the clipboard.</summary>
	public static bool IsSecretHeader(string name)
	{
		foreach (string known in SecretHeaderNames)
		{
			if (string.Equals(name, known, StringComparison.OrdinalIgnoreCase))
				return true;
		}

		foreach (string fragment in SecretHeaderFragments)
		{
			if (name.Contains(fragment, StringComparison.OrdinalIgnoreCase))
				return true;
		}

		return false;
	}

	/// <summary>An address of a header (<c>Location</c>) without its query, which is where a token usually is.</summary>
	public static string WithoutQuery(string value)
	{
		int question = value.IndexOf('?', StringComparison.Ordinal);

		return question < 0 ? value : value[..question] + "?" + Mask;
	}

	/// <summary>The lines of a text, split at line feeds and carriage returns (an empty text has none).</summary>
	public static IEnumerable<string> Lines(string text)
	{
		if (text.Length == 0)
			yield break;

		string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

		foreach (string line in normalized.TrimEnd('\n').Split('\n'))
			yield return line;
	}
}
