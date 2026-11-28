// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using FilenQ.NetworkTools.Http;
using FilenQ.NetworkTools.Tls;

namespace FilenQ.NetworkTools.Workbench;

public static partial class ToolReports
{
	/// <summary>
	/// Writes what a probe found. The addresses and the values of headers that may be secrets are shown as they are, and replaced in the copy (<see cref="ToolReport.ToCopyText"/>); the body is
	/// shown, and left out of the copy.
	/// </summary>
	/// <param name="request">The request that was made.</param>
	/// <param name="result">What the probe returned.</param>
	/// <param name="at">When the probe was made: the validity of a certificate is compared with it.</param>
	public static ToolReport Describe(HttpProbeRequest request, HttpProbeResult result, DateTimeOffset at)
	{
		ArgumentNullException.ThrowIfNull(request);
		ArgumentNullException.ThrowIfNull(result);

		(ReportSeverity severity, string headline) = HttpHeadline(result, at);
		List<ReportSection> sections = [];

		for (int index = 0; index < result.Hops.Count; index++)
		{
			HttpHop hop = result.Hops[index];
			string number = result.Hops.Count == 1 ? string.Empty : $" {(index + 1).ToString(CultureInfo.InvariantCulture)} of {result.Hops.Count.ToString(CultureInfo.InvariantCulture)}";
			List<ReportLine> lines = HttpRequestLines(request, hop, first: index == 0, at);

			if (index == result.Hops.Count - 1 && result.Hops.Count > 1)
				lines.Add(new ReportLine("Total", ReportFormat.Duration(result.Total) + " for all requests"));

			sections.Add(new ReportSection("Request" + number, lines));

			if (hop.Response is { } response)
				sections.Add(new ReportSection("Response" + number, HttpResponseLines(response)));
		}

		if (result.Final.Response?.Body is { } body && HttpBodyLines(body) is { Count: > 0 } bodyLines)
			sections.Add(new ReportSection("Body", bodyLines, NotCopied: true));

		return new ToolReport(NetworkTool.Http, severity, headline, sections);
	}

	private static (ReportSeverity Severity, string Headline) HttpHeadline(HttpProbeResult result, DateTimeOffset at)
	{
		HttpHop hop = result.Final;
		string host = HttpUrl.TryParse(hop.Url, out HttpUrl? parsed, out _) ? parsed.Target.Host : "The server";

		switch (result.Outcome)
		{
			case HttpProbeOutcome.Completed when hop.Response is { } response:
				return CompletedHeadline(host, response, result);

			case HttpProbeOutcome.ResolveFailed:
				return (ReportSeverity.Bad, $"{host} cannot be reached: the name was not resolved ({ReportFormat.Resolution(hop.Resolution, -1, null)}).");

			case HttpProbeOutcome.ConnectFailed:
				return (ReportSeverity.Bad, $"{host} cannot be reached: {ConnectFailureClause(hop.Attempts)}.");

			case HttpProbeOutcome.TlsFailed:
				return (ReportSeverity.Bad, $"The TLS connection to {host} failed: {TlsFailureClause(hop, at)}. Nothing was sent.");

			case HttpProbeOutcome.TimedOut:
				return (ReportSeverity.Bad, $"{host} timed out while {PhaseClause(hop.Phase)}.");

			case HttpProbeOutcome.ProtocolError:
				return (ReportSeverity.Bad, $"{host} did not answer in HTTP{DetailClause(hop.FailureDetail)}.");

			case HttpProbeOutcome.ConnectionLost:
				return (ReportSeverity.Bad, $"The connection to {host} was lost while {PhaseClause(hop.Phase)}.");

			case HttpProbeOutcome.RedirectRefused:
				return (ReportSeverity.Bad, $"A redirect from {host} was refused: {RedirectClause(hop.Redirect?.Decision)}.");

			case HttpProbeOutcome.TooManyRedirects:
				return (ReportSeverity.Bad, $"{host} redirected more often than the limit allows.");

			default:
				return (ReportSeverity.Bad, $"{host}: the request ended with {result.Outcome}.");
		}
	}

	private static (ReportSeverity Severity, string Headline) CompletedHeadline(string host, HttpResponse response, HttpProbeResult result)
	{
		string status = response.StatusCode.ToString(CultureInfo.InvariantCulture) + (response.ReasonPhrase.Length > 0 ? " " + response.ReasonPhrase : string.Empty);
		string redirects = result.Hops.Count > 1 ? $", after {ReportFormat.Count(result.Hops.Count - 1, "redirect", "redirects")}" : string.Empty;
		string time = ReportFormat.Duration(result.Total);

		return response.StatusCode switch
		{
			< 200 => (ReportSeverity.Info, $"{host} answered {status} in {time}{redirects}."),
			< 300 => (ReportSeverity.Good, $"{host} answered {status} in {time}{redirects}."),
			< 400 => (ReportSeverity.Warning, $"{host} answered {status} in {time}{redirects}: a redirect that was not followed."),
			< 500 => (ReportSeverity.Warning, $"{host} answered {status} in {time}{redirects}: the server refused the request."),
			_ => (ReportSeverity.Bad, $"{host} answered {status} in {time}{redirects}: the server failed."),
		};
	}

	private static string TlsFailureClause(HttpHop hop, DateTimeOffset at)
	{
		if (hop.Tls is { Accepted: false, Problems: not TlsCertificateProblems.None } tls)
		{
			string server = HttpUrl.TryParse(hop.Url, out HttpUrl? parsed, out _) ? parsed.Target.Host : string.Empty;

			return "FilenQ would not accept the certificate: " + string.Join("; ", ProblemLines(tls.Problems, server, tls.Chain.Count > 0 ? tls.Chain[0] : null, at).Select(static line => line.Text));
		}

		return string.IsNullOrEmpty(hop.FailureDetail) ? "the handshake did not complete" : hop.FailureDetail;
	}

	private static string DetailClause(string? detail)
		=> string.IsNullOrEmpty(detail) ? string.Empty : ": " + detail;

	private static string PhaseClause(HttpPhase? phase)
		=> phase switch
		{
			HttpPhase.Resolve => "finding the address",
			HttpPhase.Connect => "connecting",
			HttpPhase.Handshake => "making the TLS handshake",
			HttpPhase.Request => "sending the request",
			HttpPhase.ResponseHeaders => "waiting for the answer",
			HttpPhase.ResponseBody => "reading the body",
			_ => "working",
		};

	private static string RedirectClause(HttpRedirectDecision? decision)
		=> decision switch
		{
			HttpRedirectDecision.Followed => "it was followed",
			HttpRedirectDecision.NotFollowed => "following redirects is switched off",
			HttpRedirectDecision.TooMany => "the limit of redirects was reached",
			HttpRedirectDecision.RefusedLocation => "the Location is missing or is not an address that the probe accepts",
			HttpRedirectDecision.RefusedScheme => "the address has a scheme other than http and https",
			HttpRedirectDecision.RefusedDowngrade => "it leads from https to http",
			HttpRedirectDecision.RefusedLoop => "the same method and address were requested before",
			HttpRedirectDecision.RefusedLocalNetwork => "it leads from the internet into this computer or its local network",
			_ => "the rules of the probe do not allow it",
		};

	private static List<ReportLine> HttpRequestLines(HttpProbeRequest request, HttpHop hop, bool first, DateTimeOffset at)
	{
		List<ReportLine> lines =
		[
			new("Sent", hop.Method + " " + hop.Url, ReportSeverity.Info, hop.Method + " " + HttpProbeRedactor.RedactUrl(hop.Url)),
		];

		if (first)
		{
			lines.Add(new ReportLine("Headers sent", request.Headers.Count == 0 ? "none besides those the probe writes itself" : string.Join(", ", request.Headers.Select(static header => header.Name))));

			if (request.Body.Length > 0)
				lines.Add(new ReportLine("Body sent", ReportFormat.Count(request.Body.Length, "byte", "bytes")));
		}

		if (hop.WithheldHeaders.Count > 0)
			lines.Add(new ReportLine("Not sent", string.Join(", ", hop.WithheldHeaders) + ": this request went to another origin than the one before it", ReportSeverity.Info));

		if (hop.Resolution is not NameResolution.NotNeeded)
		{
			lines.Add(new ReportLine(
				"Name lookup",
				ReportFormat.Resolution(hop.Resolution, -1, hop.Timings.Resolve > TimeSpan.Zero ? hop.Timings.Resolve : null),
				ReportFormat.ResolutionFailed(hop.Resolution) ? ReportSeverity.Bad : ReportSeverity.Info));
		}

		if (hop.Address is not null)
			lines.Add(new ReportLine("Address", ReportFormat.Address(hop.Address)));

		if (hop.Outcome is HttpProbeOutcome.ConnectFailed)
		{
			foreach (TcpAttempt attempt in hop.Attempts)
				lines.Add(ReportFormat.Attempt(attempt) with { Label = "Connection " + ReportFormat.Address(attempt.Address) });
		}

		if (hop.Tls is { } tls)
			lines.AddRange(HttpTlsLines(hop, tls, at));

		if (hop.Outcome is not HttpProbeOutcome.Completed)
		{
			string stopped = hop.Phase is { } phase ? "while " + PhaseClause(phase) + DetailClause(hop.FailureDetail) : hop.Outcome.ToString() + DetailClause(hop.FailureDetail);

			lines.Add(new ReportLine("Stopped", stopped, ReportSeverity.Bad));
		}

		if (!string.IsNullOrEmpty(hop.Received))
			lines.Add(new ReportLine("Received instead", hop.Received, ReportSeverity.Warning));

		if (hop.Redirect is { } redirect)
		{
			string target = redirect.Target is null ? "no usable address" : redirect.Target;
			string copy = redirect.Target is null ? target : HttpProbeRedactor.RedactUrl(redirect.Target);
			ReportSeverity severity = redirect.Decision is HttpRedirectDecision.Followed ? ReportSeverity.Info : ReportSeverity.Warning;

			lines.Add(new ReportLine("Redirect", $"{RedirectClause(redirect.Decision)}: {target}", severity, $"{RedirectClause(redirect.Decision)}: {copy}"));
		}

		string timing = TimingText(hop.Timings);

		if (timing.Length > 0)
			lines.Add(new ReportLine("Time", timing));

		return lines;
	}

	private static List<ReportLine> HttpTlsLines(HttpHop hop, HttpTlsInfo tls, DateTimeOffset at)
	{
		List<ReportLine> lines = [];

		if (tls.Protocol is not TlsProtocolVersion.Unknown)
		{
			string cipher = string.IsNullOrEmpty(tls.CipherSuite) ? string.Empty : ", " + tls.CipherSuite;
			string alpn = string.IsNullOrEmpty(tls.ApplicationProtocol) ? string.Empty : ", application protocol " + tls.ApplicationProtocol;

			lines.Add(new ReportLine("TLS", ProtocolName(tls.Protocol) + cipher + alpn));
		}

		if (tls.Chain.Count > 0)
		{
			TlsCertificateInfo leaf = tls.Chain[0];

			lines.Add(new ReportLine("Certificate", leaf.Subject + ", issued by " + leaf.Issuer));
			lines.Add(CertificateLines(leaf, at, checkExpiry: true).First(static line => line.Label == "Valid"));
			lines.Add(new ReportLine("Fingerprint (pin)", leaf.FingerprintSha256));
		}

		string server = HttpUrl.TryParse(hop.Url, out HttpUrl? parsed, out _) ? parsed.Target.Host : string.Empty;

		lines.AddRange(ProblemLines(tls.Problems, server, tls.Chain.Count > 0 ? tls.Chain[0] : null, at));

		return lines;
	}

	private static string TimingText(HttpTimings timings)
	{
		List<string> parts = [];

		Add(parts, "name lookup", timings.Resolve);
		Add(parts, "connect", timings.Connect);
		Add(parts, "TLS handshake", timings.Handshake);
		Add(parts, "send", timings.Send);
		Add(parts, "wait for the first byte", timings.FirstByte);
		Add(parts, "download", timings.Download);

		if (timings.Total > TimeSpan.Zero)
			parts.Add("total " + ReportFormat.Duration(timings.Total));

		return string.Join(", ", parts);

		static void Add(List<string> parts, string name, TimeSpan time)
		{
			if (time > TimeSpan.Zero)
				parts.Add(name + " " + ReportFormat.Duration(time));
		}
	}

	private static List<ReportLine> HttpResponseLines(HttpResponse response)
	{
		ReportSeverity severity = response.StatusCode switch
		{
			< 200 => ReportSeverity.Info,
			< 300 => ReportSeverity.Good,
			< 500 => ReportSeverity.Warning,
			_ => ReportSeverity.Bad,
		};
		string reason = response.ReasonPhrase.Length > 0 ? " " + response.ReasonPhrase : string.Empty;
		List<ReportLine> lines = [new("Status", response.Version + " " + response.StatusCode.ToString(CultureInfo.InvariantCulture) + reason, severity)];

		foreach (HttpHeader header in response.Headers)
			lines.Add(new ReportLine(header.Name, header.Value, ReportSeverity.Info, HeaderCopy(header)));

		if (response.HeadersCut)
			lines.Add(new ReportLine("More", "the answer had more headers than are kept"));

		lines.Add(BodySummary(response.Body));

		return lines;
	}

	private static string? HeaderCopy(HttpHeader header)
	{
		if (ReportFormat.IsSecretHeader(header.Name))
			return ReportFormat.Mask;

		if (header.Name.Equals("location", StringComparison.OrdinalIgnoreCase) || header.Name.Equals("content-location", StringComparison.OrdinalIgnoreCase))
			return ReportFormat.WithoutQuery(header.Value);

		return null;
	}

	private static ReportLine BodySummary(HttpBody body)
	{
		string read = ReportFormat.Count(body.BytesRead, "byte", "bytes") + " read" + (body.Length is { } length ? " of " + length.ToString(CultureInfo.InvariantCulture) : string.Empty);
		string framing = body.Framing switch
		{
			HttpBodyFraming.None => "no body goes with this answer",
			HttpBodyFraming.ContentLength => "the headers gave the length",
			HttpBodyFraming.Chunked => "in chunks",
			HttpBodyFraming.UntilClose => "until the server closed the connection",
			_ => body.Framing.ToString(),
		};
		(string end, ReportSeverity severity) = body.End switch
		{
			HttpBodyEnd.Complete => ("complete", ReportSeverity.Info),
			HttpBodyEnd.LimitReached => ("stopped at the limit: the rest was not read", ReportSeverity.Warning),
			HttpBodyEnd.ConnectionLost => ("the connection was lost before the end", ReportSeverity.Bad),
			HttpBodyEnd.TimedOut => ("timed out before the end", ReportSeverity.Bad),
			HttpBodyEnd.Malformed => ("the server framed the body in a way that is not valid", ReportSeverity.Bad),
			_ => (body.End.ToString(), ReportSeverity.Info),
		};

		return body.Framing is HttpBodyFraming.None
			? new ReportLine("Body", framing)
			: new ReportLine("Body", $"{read}; {framing}; {end}", severity);
	}

	private static List<ReportLine> HttpBodyLines(HttpBody body)
	{
		if (body.IsText && !string.IsNullOrEmpty(body.Text))
			return [.. ReportFormat.Lines(body.Text).Select(static line => new ReportLine(string.Empty, line))];

		if (!string.IsNullOrEmpty(body.FirstBytes))
			return [new ReportLine("First bytes (hex)", body.FirstBytes)];

		return [];
	}
}
