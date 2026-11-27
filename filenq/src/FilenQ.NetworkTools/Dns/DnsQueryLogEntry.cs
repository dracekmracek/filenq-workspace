// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FilenQ.NetworkTools.Http;

namespace FilenQ.NetworkTools.Dns;

/// <summary>
/// What may be written down about a query: a history, a log. It has <b>no field for what a server said</b>: no record, no record data, no text from a message; the answer is a response code and a count of
/// records in each section. The name that was asked is redacted (<see cref="HttpProbeRedactor.LooksLikeSecret"/>: a label that looks like a token is replaced, because a name is a place where a token is carried
/// in some schemes). The only way to turn a query into text that is kept is this type, so that an unredacted value cannot be kept by a caller that forgot to.
/// </summary>
/// <param name="At">When the query was made.</param>
/// <param name="Name">The name that was asked, redacted.</param>
/// <param name="Type">The type that was asked.</param>
/// <param name="Outcome">How the query ended.</param>
/// <param name="ResponseCode">The response code as <c>dig</c> writes it (<c>NOERROR</c>, <c>NXDOMAIN</c>); <see langword="null"/> when no server answered.</param>
/// <param name="Transport">The kind of connection that the answer came over.</param>
/// <param name="Server">The address of the server that answered.</param>
/// <param name="TotalMilliseconds">How long the query took.</param>
/// <param name="AnswerRecords">The number of records in the answer section.</param>
/// <param name="AuthorityRecords">The number of records in the authority section.</param>
/// <param name="AdditionalRecords">The number of records in the additional section.</param>
/// <param name="Attempts">The exchanges that were made.</param>
public sealed record DnsQueryLogEntry(
	DateTimeOffset At,
	string Name,
	DnsRecordType Type,
	DnsOutcome Outcome,
	string? ResponseCode,
	DnsTransportKind? Transport,
	string? Server,
	double TotalMilliseconds,
	int AnswerRecords,
	int AuthorityRecords,
	int AdditionalRecords,
	IReadOnlyList<DnsLogAttempt> Attempts)
{
	/// <summary>The most exchanges that an entry holds: more than a query can make (eight servers, five tries over UDP, one without EDNS, two over TCP).</summary>
	public const int MaxAttempts = 64;

	/// <summary>Builds the entry for a query that was made.</summary>
	/// <param name="result">What the query returned.</param>
	/// <param name="at">When the query was made.</param>
	public static DnsQueryLogEntry From(DnsQueryResult result, DateTimeOffset at)
	{
		ArgumentNullException.ThrowIfNull(result);

		DnsResponse? response = result.Response;

		return new DnsQueryLogEntry(
			at,
			RedactName(result.Question.Name),
			result.Question.Type,
			result.Outcome,
			response is null ? null : DnsResponseCodes.Name(response.Code),
			result.Transport,
			result.Server?.Address.ToString(),
			Milliseconds(result.Elapsed),
			response?.Answers.Count ?? 0,
			response?.Authority.Count ?? 0,
			response?.Additional.Count ?? 0,
			[.. result.Attempts.Take(MaxAttempts).Select(DnsLogAttempt.From)]);
	}

	/// <summary>The entry as one line of JSON (no line break in it, ASCII only), for a file that holds one entry on each line.</summary>
	public string ToJsonLine()
		=> JsonSerializer.Serialize(this, DnsQueryLogJson.Default.DnsQueryLogEntry);

	/// <summary>The name with every label that looks like a token replaced by <see cref="HttpProbeRedactor.Mask"/>.</summary>
	internal static string RedactName(DnsName name)
	{
		if (name.IsRoot)
			return name.Text;

		StringBuilder text = new();

		foreach (string label in name.Labels)
			_ = text.Append(HttpProbeRedactor.LooksLikeSecret(label) ? HttpProbeRedactor.Mask : label).Append('.');

		return text.ToString();
	}

	internal static double Milliseconds(TimeSpan time)
		=> Math.Round(time.TotalMilliseconds, 1, MidpointRounding.AwayFromZero);
}

/// <summary>One exchange of a query, as it is kept.</summary>
/// <param name="Server">The address of the server.</param>
/// <param name="Transport">The kind of connection.</param>
/// <param name="Edns">True when the question carried the EDNS record.</param>
/// <param name="Outcome">How the exchange ended.</param>
/// <param name="Milliseconds">How long it took.</param>
/// <param name="IgnoredPackets">How many datagrams were thrown away.</param>
public sealed record DnsLogAttempt(string Server, DnsTransportKind Transport, bool Edns, DnsAttemptOutcome Outcome, double Milliseconds, int IgnoredPackets)
{
	internal static DnsLogAttempt From(DnsAttempt attempt)
		=> new(attempt.Server.Address.ToString(), attempt.Transport, attempt.Edns, attempt.Outcome, DnsQueryLogEntry.Milliseconds(attempt.Elapsed), attempt.IgnoredPackets);
}

[JsonSourceGenerationOptions(WriteIndented = false, UseStringEnumConverter = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(DnsQueryLogEntry))]
internal sealed partial class DnsQueryLogJson : JsonSerializerContext
{
}
