// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using FilenQ.NetworkTools.Dns;
using FilenQ.NetworkTools.Http;
using FilenQ.NetworkTools.Tls;
using FilenQ.NetworkTools.Workbench;

namespace FilenQ.NetworkTools.Tests;

/// <summary>Results of the tools, built by hand, for the tests of the reports: every outcome can be made without a network.</summary>
internal static class ReportSamples
{
	/// <summary>The moment that the samples were "inspected" at.</summary>
	public static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

	public static readonly IPAddress V4 = IPAddress.Parse("192.0.2.10");
	public static readonly IPAddress V4Other = IPAddress.Parse("192.0.2.11");
	public static readonly IPAddress V6 = IPAddress.Parse("2001:db8::10");

	public static TimeSpan Ms(double milliseconds)
		=> TimeSpan.FromMilliseconds(milliseconds);

	public static TcpAttempt Attempt(IPAddress address, TcpAttemptOutcome outcome, double milliseconds = 10, string? detail = null)
		=> new(address, outcome, Ms(milliseconds), detail);

	public static TcpCheckResult Tcp(NetworkTarget target, params TcpAttempt[] attempts)
		=> new(target, NameResolution.Resolved, Ms(12), [.. attempts.Select(static a => a.Address)], attempts, new TcpBanner(TcpBannerOutcome.NotRequested, [], false, null));

	public static TlsCertificateInfo Certificate(
		string subject = "CN=example.com",
		string issuer = "CN=Example CA",
		TimeSpan? validFrom = null,
		TimeSpan? validFor = null,
		IReadOnlyList<string>? names = null,
		int? nameCount = null,
		string keyAlgorithm = "RSA",
		int? keyBits = 2048,
		string? curve = null,
		bool authority = false,
		bool selfIssued = false)
	{
		DateTimeOffset notBefore = Now + (validFrom ?? TimeSpan.FromDays(-100));
		DateTimeOffset notAfter = Now + (validFor ?? TimeSpan.FromDays(200));
		IReadOnlyList<string> listed = names ?? ["example.com", "www.example.com"];

		return new TlsCertificateInfo(
			subject,
			issuer,
			"0A1B2C",
			notBefore,
			notAfter,
			"SHA256:" + new string('A', 43),
			"AA:BB:CC",
			"sha256WithRSAEncryption",
			keyAlgorithm,
			keyBits,
			curve,
			listed,
			nameCount ?? listed.Count,
			authority,
			selfIssued,
			["digitalSignature", "keyEncipherment"],
			["serverAuth"]);
	}

	public static TlsInspection Inspection(
		TlsInspectionOutcome outcome = TlsInspectionOutcome.Completed,
		bool accepted = true,
		TlsCertificateProblems problems = TlsCertificateProblems.None,
		IReadOnlyList<TlsCertificateInfo>? chain = null,
		TlsProtocolVersion protocol = TlsProtocolVersion.Tls13,
		string? failureDetail = null,
		NameResolution resolution = NameResolution.Resolved,
		IReadOnlyList<TcpAttempt>? attempts = null)
		=> new(new NetworkTarget("example.com", 443), "example.com", outcome)
		{
			Resolution = resolution,
			Attempts = attempts ?? [Attempt(V4, TcpAttemptOutcome.Connected, 20)],
			Address = outcome is TlsInspectionOutcome.ResolveFailed or TlsInspectionOutcome.ConnectFailed ? null : V4,
			ConnectElapsed = Ms(20),
			HandshakeElapsed = outcome is TlsInspectionOutcome.Completed ? Ms(45) : TimeSpan.Zero,
			Protocol = outcome is TlsInspectionOutcome.Completed ? protocol : TlsProtocolVersion.Unknown,
			CipherSuite = outcome is TlsInspectionOutcome.Completed ? "TLS_AES_256_GCM_SHA384" : null,
			ApplicationProtocol = outcome is TlsInspectionOutcome.Completed ? "h2" : null,
			Chain = chain ?? (outcome is TlsInspectionOutcome.Completed ? [Certificate()] : []),
			Problems = problems,
			Accepted = accepted,
			InspectedAt = Now,
			FailureDetail = failureDetail,
		};

	public static HttpProbeRequest Request(string url = "https://example.com/health", string? method = null, IEnumerable<HttpHeader>? headers = null, string? body = null)
		=> HttpProbeRequest.Create(url, method, headers, body is null ? default : System.Text.Encoding.UTF8.GetBytes(body));

	public static HttpResponse Response(int status = 200, string reason = "OK", IReadOnlyList<HttpHeader>? headers = null, HttpBody? body = null, bool headersCut = false)
		=> new(status, reason, "HTTP/1.1", headers ?? [new HttpHeader("Content-Type", "text/plain")], headersCut, body ?? TextBody("hello"));

	public static HttpBody TextBody(string text, HttpBodyEnd end = HttpBodyEnd.Complete, HttpBodyFraming framing = HttpBodyFraming.ContentLength)
		=> new(framing, System.Text.Encoding.UTF8.GetByteCount(text), System.Text.Encoding.UTF8.GetByteCount(text), end, true, text, null);

	public static HttpBody BinaryBody(string hex)
		=> new(HttpBodyFraming.ContentLength, 4, 4, HttpBodyEnd.Complete, false, null, hex);

	public static HttpBody EmptyBody()
		=> new(HttpBodyFraming.None, 0, 0, HttpBodyEnd.Complete, true, string.Empty, null);

	public static HttpTimings Timings()
		=> new(TimeSpan.Zero, Ms(20), TimeSpan.Zero, Ms(1), Ms(100), Ms(5), Ms(126));

	public static HttpHop Hop(
		string url = "https://example.com/health",
		string method = "GET",
		HttpProbeOutcome outcome = HttpProbeOutcome.Completed,
		HttpResponse? response = null,
		HttpTlsInfo? tls = null,
		HttpRedirect? redirect = null,
		HttpPhase? phase = null,
		string? failureDetail = null,
		string? received = null,
		NameResolution resolution = NameResolution.NotNeeded,
		IReadOnlyList<TcpAttempt>? attempts = null,
		IReadOnlyList<string>? withheld = null)
		=> new(url, method, outcome)
		{
			Phase = phase,
			FailureDetail = failureDetail,
			Received = received,
			Resolution = resolution,
			Attempts = attempts ?? [Attempt(V4, TcpAttemptOutcome.Connected, 20)],
			Address = V4,
			Tls = tls,
			Response = response,
			Redirect = redirect,
			WithheldHeaders = withheld ?? [],
			Timings = Timings(),
		};

	public static HttpProbeResult Probe(HttpProbeOutcome outcome, params HttpHop[] hops)
		=> new(outcome, hops, Ms(130 * hops.Length));

	public static HttpTlsInfo HttpTls(bool accepted = true, TlsCertificateProblems problems = TlsCertificateProblems.None, TlsProtocolVersion protocol = TlsProtocolVersion.Tls13, IReadOnlyList<TlsCertificateInfo>? chain = null)
		=> new(protocol, protocol is TlsProtocolVersion.Unknown ? null : "TLS_AES_256_GCM_SHA384", protocol is TlsProtocolVersion.Unknown ? null : "http/1.1", chain ?? [Certificate()], problems, accepted);

	public static DnsRecord A(string name, string address, uint ttl = 300)
		=> new(name, DnsRecordType.A, DnsQuestion.InternetClass, ttl, new DnsAddressData(IPAddress.Parse(address)));

	public static DnsQuestion Question(string name = "example.com", DnsRecordType type = DnsRecordType.A)
		=> new(DnsName.Parse(name), type);

	public static DnsAttempt Exchange(string server = "192.0.2.53:53", DnsTransportKind transport = DnsTransportKind.Udp, DnsAttemptOutcome outcome = DnsAttemptOutcome.Answered, double milliseconds = 23, string? detail = null, int ignored = 0)
		=> new(IPEndPoint.Parse(server), transport, true, outcome, Ms(milliseconds), ignored, detail);

	public static DnsResponse DnsAnswer(
		DnsResponseCode code = DnsResponseCode.NoError,
		DnsHeaderBits flags = DnsHeaderBits.Response | DnsHeaderBits.RecursionDesired | DnsHeaderBits.RecursionAvailable,
		IReadOnlyList<DnsRecord>? answers = null,
		IReadOnlyList<DnsRecord>? authority = null,
		IReadOnlyList<DnsRecord>? additional = null,
		DnsEdns? edns = null)
		=> new(1, 0, flags, code, null, answers ?? [], authority ?? [], additional ?? [], edns, 64);

	public static DnsQueryResult DnsResult(
		DnsOutcome outcome = DnsOutcome.Answered,
		DnsResponse? response = null,
		DnsTransportKind? transport = DnsTransportKind.Udp,
		IReadOnlyList<DnsAttempt>? attempts = null,
		DnsQuestion? question = null)
		=> new(
			question ?? Question(),
			outcome,
			response,
			response is null ? null : IPEndPoint.Parse("192.0.2.53:53"),
			response is null ? null : transport,
			attempts ?? [Exchange()],
			Ms(25));

	/// <summary>The report as a list of its lines, with the sections' titles, for a test that looks for one line.</summary>
	public static IEnumerable<ReportLine> Lines(this ToolReport report)
		=> report.Sections.SelectMany(static section => section.Lines);

	public static ReportSection Section(this ToolReport report, string title)
		=> report.Sections.Single(section => section.Title == title);

	public static ReportLine Line(this ToolReport report, string label)
		=> report.Lines().First(line => line.Label == label);

	public static ReportLine Line(this ReportSection section, string label)
		=> section.Lines.First(line => line.Label == label);
}
