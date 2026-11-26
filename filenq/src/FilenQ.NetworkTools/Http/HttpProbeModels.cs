// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using FilenQ.NetworkTools.Tls;

namespace FilenQ.NetworkTools.Http;

/// <summary>How a probe, or one request of it, ended.</summary>
public enum HttpProbeOutcome
{
	/// <summary>A complete answer arrived (any status), and nothing is left to follow.</summary>
	Completed = 0,

	/// <summary>The name of the host could not be turned into an address.</summary>
	ResolveFailed,

	/// <summary>No connection could be made to any address.</summary>
	ConnectFailed,

	/// <summary>The handshake failed, or FilenQ's rules would not accept the certificate: nothing was sent.</summary>
	TlsFailed,

	/// <summary>The time that was given ran out; <see cref="HttpHop.Phase"/> says where.</summary>
	TimedOut,

	/// <summary>The server answered in a way that is not HTTP or that the probe does not accept; <see cref="HttpHop.FailureDetail"/> says how.</summary>
	ProtocolError,

	/// <summary>The connection ended or was reset before the answer was complete.</summary>
	ConnectionLost,

	/// <summary>The server asked for a redirect that the rules of the probe do not allow (a missing or invalid address, another scheme, a downgrade from https to http, a loop, a way into this computer's network); <see cref="HttpRedirect.Decision"/> says which.</summary>
	RedirectRefused,

	/// <summary>The redirects went on longer than <see cref="HttpProbeOptions.MaxRedirects"/> allows.</summary>
	TooManyRedirects,
}

/// <summary>Where in a request something stopped.</summary>
public enum HttpPhase
{
	Resolve = 0,

	Connect,

	/// <summary>The TLS handshake.</summary>
	Handshake,

	/// <summary>Sending the request.</summary>
	Request,

	/// <summary>Waiting for the status line and the headers.</summary>
	ResponseHeaders,

	/// <summary>Reading the body.</summary>
	ResponseBody,
}

/// <summary>What the probe did with a redirect that a server asked for.</summary>
public enum HttpRedirectDecision
{
	/// <summary>The next request was made (it is the next hop).</summary>
	Followed = 0,

	/// <summary>Following was switched off (<see cref="HttpProbeOptions.MaxRedirects"/> is zero).</summary>
	NotFollowed,

	/// <summary>The limit of <see cref="HttpProbeOptions.MaxRedirects"/> was reached.</summary>
	TooMany,

	/// <summary>The <c>Location</c> is missing twice over, or is not an address that the probe accepts.</summary>
	RefusedLocation,

	/// <summary>The address has a scheme other than http and https.</summary>
	RefusedScheme,

	/// <summary>The redirect leads from https to http.</summary>
	RefusedDowngrade,

	/// <summary>The same method and address were requested before.</summary>
	RefusedLoop,

	/// <summary>The request came from the internet and the redirect leads to this computer or its local network (<see cref="HttpProbeOptions.AllowRedirectsToLocalNetwork"/> allows it).</summary>
	RefusedLocalNetwork,
}

/// <summary>A redirect that a response asked for, and what the probe did with it.</summary>
/// <param name="Decision">What was done.</param>
/// <param name="Target">The address that the server named, written as the probe requests it; <see langword="null"/> when the <c>Location</c> was not an address that could be read.</param>
public sealed record HttpRedirect(HttpRedirectDecision Decision, string? Target);

/// <summary>How the end of a body was found.</summary>
public enum HttpBodyFraming
{
	/// <summary>No body goes with this answer (a HEAD request, a 1xx, 204 or 304 status).</summary>
	None = 0,

	/// <summary>The headers gave the length.</summary>
	ContentLength,

	/// <summary>Chunks, each with its length.</summary>
	Chunked,

	/// <summary>The server ends the connection when the body ends.</summary>
	UntilClose,
}

/// <summary>How the reading of a body ended.</summary>
public enum HttpBodyEnd
{
	/// <summary>The end of the body was reached: it was read in full.</summary>
	Complete = 0,

	/// <summary>The limit of <see cref="HttpProbeOptions.MaxResponseBodyBytes"/> stopped the reading while the body went on; the rest was not read.</summary>
	LimitReached,

	/// <summary>The connection ended or was reset before the end of the body.</summary>
	ConnectionLost,

	/// <summary>The time ran out.</summary>
	TimedOut,

	/// <summary>The server framed the body in a way that is not valid (a chunk that is not a number, a missing line break).</summary>
	Malformed,
}

/// <summary>What was read of a body.</summary>
/// <param name="Framing">How the end of the body is known.</param>
/// <param name="BytesRead">How many bytes of the body were read: at most <see cref="HttpProbeOptions.MaxResponseBodyBytes"/>.</param>
/// <param name="Length">The length of the whole body when it is known (a <c>Content-Length</c>, or the end of the chunks that were all read); <see langword="null"/> otherwise.</param>
/// <param name="End">How the reading ended.</param>
/// <param name="IsText">True when what was read is UTF-8 text without a NUL.</param>
/// <param name="Text">What was read as text made safe to show (line breaks and tabs stay; other control characters become <c>?</c>), or <see langword="null"/> when the body is not text.</param>
/// <param name="FirstBytes">The first bytes of a body that is not text, as hexadecimal (at most <see cref="HttpProbe.MaxHexBytes"/> bytes), or <see langword="null"/> for text.</param>
public sealed record HttpBody(HttpBodyFraming Framing, int BytesRead, long? Length, HttpBodyEnd End, bool IsText, string? Text, string? FirstBytes)
{
	/// <summary>True when the body was read in full.</summary>
	public bool Complete => End is HttpBodyEnd.Complete;

	/// <summary>True when the limit stopped the reading while the body went on.</summary>
	public bool Truncated => End is HttpBodyEnd.LimitReached;
}

/// <summary>An answer: the status line, the headers and what was read of the body.</summary>
/// <param name="StatusCode">The status code.</param>
/// <param name="ReasonPhrase">The words after the code, made safe to show; empty when the server sent none.</param>
/// <param name="Version">The version in the status line (<c>HTTP/1.1</c> or <c>HTTP/1.0</c>).</param>
/// <param name="Headers">The headers in the order of the answer, made safe to show; at most <see cref="HttpProbe.MaxResponseHeaders"/>.</param>
/// <param name="HeadersCut">True when the answer had more headers than were kept.</param>
/// <param name="Body">The body.</param>
public sealed record HttpResponse(int StatusCode, string ReasonPhrase, string Version, IReadOnlyList<HttpHeader> Headers, bool HeadersCut, HttpBody Body);

/// <summary>What the TLS handshake of a request showed.</summary>
/// <param name="Protocol">The version that was negotiated, or <see cref="TlsProtocolVersion.Unknown"/> when the handshake did not complete.</param>
/// <param name="CipherSuite">The cipher suite, or <see langword="null"/>.</param>
/// <param name="ApplicationProtocol">The protocol that the server chose through ALPN (<c>http/1.1</c> is the only one offered), or <see langword="null"/>.</param>
/// <param name="Chain">The certificates as the platform built the chain, the server's first.</param>
/// <param name="Problems">Why FilenQ's rules would not accept the certificate; <see cref="TlsCertificateProblems.None"/> when they accept it.</param>
/// <param name="Accepted">True when FilenQ's rules accepted the certificate: only then was anything sent.</param>
public sealed record HttpTlsInfo(TlsProtocolVersion Protocol, string? CipherSuite, string? ApplicationProtocol, IReadOnlyList<TlsCertificateInfo> Chain, TlsCertificateProblems Problems, bool Accepted);

/// <summary>Where the time of a request went. A part that did not happen is zero.</summary>
/// <param name="Resolve">Finding the addresses of the name.</param>
/// <param name="Connect">Connecting, with the attempts that failed before the one that worked.</param>
/// <param name="Handshake">The TLS handshake.</param>
/// <param name="Send">Writing the request.</param>
/// <param name="FirstByte">From the end of writing the request to the first byte of the answer: the time the server took.</param>
/// <param name="Download">From the first byte of the answer to the end of what was read of it.</param>
/// <param name="Total">The whole request.</param>
public readonly record struct HttpTimings(TimeSpan Resolve, TimeSpan Connect, TimeSpan Handshake, TimeSpan Send, TimeSpan FirstByte, TimeSpan Download, TimeSpan Total);

/// <summary>One request and its answer. A probe is one hop, or several when redirects were followed.</summary>
/// <param name="Url">The address that was requested.</param>
/// <param name="Method">The method that was used (a redirect may change it).</param>
/// <param name="Outcome">How this request ended.</param>
public sealed record HttpHop(string Url, string Method, HttpProbeOutcome Outcome)
{
	/// <summary>Where it stopped, for an outcome other than <see cref="HttpProbeOutcome.Completed"/>.</summary>
	public HttpPhase? Phase { get; init; }

	/// <summary>Words for a failure (made safe to show), or <see langword="null"/>.</summary>
	public string? FailureDetail { get; init; }

	/// <summary>What a server that does not speak HTTP sent instead, made safe to show and cut; <see langword="null"/> when it was not that.</summary>
	public string? Received { get; init; }

	public NameResolution Resolution { get; init; }

	/// <summary>The connections that were tried, in order, until one was made (or all had failed).</summary>
	public IReadOnlyList<TcpAttempt> Attempts { get; init; } = [];

	/// <summary>The address that was connected to.</summary>
	public IPAddress? Address { get; init; }

	/// <summary>The TLS of an https request; <see langword="null"/> for http, and for an https request that did not get as far as the handshake.</summary>
	public HttpTlsInfo? Tls { get; init; }

	/// <summary>The answer, when the status line and the headers were read (a body that failed to arrive in full is in it as far as it came).</summary>
	public HttpResponse? Response { get; init; }

	/// <summary>The redirect that the answer asked for, and what was done with it; <see langword="null"/> when it asked for none.</summary>
	public HttpRedirect? Redirect { get; init; }

	/// <summary>The names of the request headers that were not sent in this request because it went to another origin than the request before it.</summary>
	public IReadOnlyList<string> WithheldHeaders { get; init; } = [];

	public HttpTimings Timings { get; init; }
}

/// <summary>What a probe found.</summary>
/// <param name="Outcome">How it ended: <see cref="HttpProbeOutcome.Completed"/>, or what stopped the last request or the redirects.</param>
/// <param name="Hops">The requests that were made, in order; at least one.</param>
/// <param name="Total">The time from the start to the end of the probe.</param>
public sealed record HttpProbeResult(HttpProbeOutcome Outcome, IReadOnlyList<HttpHop> Hops, TimeSpan Total)
{
	/// <summary>The last request.</summary>
	public HttpHop Final => Hops[^1];
}
