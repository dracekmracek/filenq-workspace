// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text.Json;
using System.Text.Json.Serialization;
using FilenQ.NetworkTools.Tls;

namespace FilenQ.NetworkTools.Http;

/// <summary>
/// What may be written down about a probe: a history, a log, a report. It is built from a request and its result and has <b>no field for what a person or a server could have put a secret in</b>: no
/// header value (of the request or of the answer), no body, no reason phrase, no failure text, no text that a server said. The addresses are redacted (<see cref="HttpProbeRedactor"/>); the headers are
/// named and counted; a body is a number of bytes. The only way to turn a probe into text that is kept is this type, so that an unredacted value cannot be kept by a caller that forgot to.
/// </summary>
/// <param name="At">When the probe was made.</param>
/// <param name="Method">The method of the first request.</param>
/// <param name="Url">The address of the first request, redacted.</param>
/// <param name="Outcome">How the probe ended.</param>
/// <param name="Status">The status of the last answer, when there was one.</param>
/// <param name="TotalMilliseconds">How long the probe took, with every redirect.</param>
/// <param name="RequestBodyBytes">The size of the body that was sent; the body itself is never kept.</param>
/// <param name="RequestHeaderNames">The names of the headers that the caller gave; their values are never kept.</param>
/// <param name="Hops">Every request that was made.</param>
public sealed record HttpProbeLogEntry(
	DateTimeOffset At,
	string Method,
	string Url,
	HttpProbeOutcome Outcome,
	int? Status,
	double TotalMilliseconds,
	int RequestBodyBytes,
	IReadOnlyList<string> RequestHeaderNames,
	IReadOnlyList<HttpProbeLogHop> Hops)
{
	/// <summary>The most hops of a probe that an entry holds; a probe cannot have more (the limit of redirects is lower).</summary>
	public const int MaxHops = HttpProbeOptions.MaxRedirectsLimit + 1;

	/// <summary>Builds the entry for a probe that was made.</summary>
	/// <param name="request">The request that was made.</param>
	/// <param name="result">What the probe returned.</param>
	/// <param name="at">When the probe was made.</param>
	public static HttpProbeLogEntry From(HttpProbeRequest request, HttpProbeResult result, DateTimeOffset at)
	{
		ArgumentNullException.ThrowIfNull(request);
		ArgumentNullException.ThrowIfNull(result);

		return new HttpProbeLogEntry(
			at,
			request.Method,
			HttpProbeRedactor.RedactUrl(request.Parsed.Text),
			result.Outcome,
			result.Final.Response?.StatusCode,
			Milliseconds(result.Total),
			request.BodyBytes.Length,
			[.. request.Headers.Select(static header => header.Name)],
			[.. result.Hops.Take(MaxHops).Select(HttpProbeLogHop.From)]);
	}

	/// <summary>The entry as one line of JSON (no line break in it, ASCII only), for a file that holds one entry on each line.</summary>
	public string ToJsonLine()
		=> JsonSerializer.Serialize(this, HttpProbeLogJson.Default.HttpProbeLogEntry);

	internal static double Milliseconds(TimeSpan time)
		=> Math.Round(time.TotalMilliseconds, 1, MidpointRounding.AwayFromZero);
}

/// <summary>One request of a probe, as it is kept.</summary>
/// <param name="Method">The method of the request.</param>
/// <param name="Url">The address of the request, redacted.</param>
/// <param name="Outcome">How the request ended.</param>
/// <param name="Phase">Where it stopped, when it did not complete.</param>
/// <param name="Status">The status of its answer.</param>
/// <param name="Redirect">What was done with a redirect that the answer asked for.</param>
/// <param name="RedirectTarget">The address that the redirect named, redacted.</param>
/// <param name="Address">The address that was connected to.</param>
/// <param name="TlsProtocol">The version of TLS, for an https request.</param>
/// <param name="TlsProblems">What FilenQ's rules found wrong with the certificate (a list of names), for an https request.</param>
/// <param name="CertificateFingerprint">The fingerprint of the certificate that the server presented first (a public value that a person pins).</param>
/// <param name="ResponseBodyBytes">How many bytes of the body were read; the body itself is never kept.</param>
/// <param name="ResponseHeaderNames">The names of the headers of the answer; their values are never kept.</param>
/// <param name="WithheldHeaders">The names of the headers that were not sent to another origin.</param>
/// <param name="Timings">Where the time went, in milliseconds.</param>
public sealed record HttpProbeLogHop(
	string Method,
	string Url,
	HttpProbeOutcome Outcome,
	HttpPhase? Phase,
	int? Status,
	HttpRedirectDecision? Redirect,
	string? RedirectTarget,
	string? Address,
	string? TlsProtocol,
	string? TlsProblems,
	string? CertificateFingerprint,
	int ResponseBodyBytes,
	IReadOnlyList<string> ResponseHeaderNames,
	IReadOnlyList<string> WithheldHeaders,
	HttpProbeLogTimings Timings)
{
	internal static HttpProbeLogHop From(HttpHop hop)
		=> new(
			hop.Method,
			HttpProbeRedactor.RedactUrl(hop.Url),
			hop.Outcome,
			hop.Phase,
			hop.Response?.StatusCode,
			hop.Redirect?.Decision,
			hop.Redirect?.Target is { } target ? HttpProbeRedactor.RedactUrl(target) : null,
			hop.Address?.ToString(),
			hop.Tls is { Accepted: true } accepted ? accepted.Protocol.ToString() : null,
			hop.Tls is { } tls ? tls.Problems.ToString() : null,
			hop.Tls?.Chain.Count > 0 ? hop.Tls.Chain[0].FingerprintSha256 : null,
			hop.Response?.Body.BytesRead ?? 0,
			[.. (hop.Response?.Headers ?? []).Select(static header => header.Name)],
			[.. hop.WithheldHeaders],
			HttpProbeLogTimings.From(hop.Timings));
}

/// <summary>Where the time of a request went, in milliseconds.</summary>
public sealed record HttpProbeLogTimings(double Resolve, double Connect, double Handshake, double Send, double FirstByte, double Download, double Total)
{
	internal static HttpProbeLogTimings From(HttpTimings timings)
		=> new(
			HttpProbeLogEntry.Milliseconds(timings.Resolve),
			HttpProbeLogEntry.Milliseconds(timings.Connect),
			HttpProbeLogEntry.Milliseconds(timings.Handshake),
			HttpProbeLogEntry.Milliseconds(timings.Send),
			HttpProbeLogEntry.Milliseconds(timings.FirstByte),
			HttpProbeLogEntry.Milliseconds(timings.Download),
			HttpProbeLogEntry.Milliseconds(timings.Total));
}

[JsonSourceGenerationOptions(WriteIndented = false, UseStringEnumConverter = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(HttpProbeLogEntry))]
internal sealed partial class HttpProbeLogJson : JsonSerializerContext
{
}
