// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using FilenQ.NetworkTools.Tls;

namespace FilenQ.NetworkTools.Http;

/// <summary>
/// Makes one HTTP request, and the requests that its redirects lead to, and shows what came back and where the time went: the name lookup, the connection, the TLS handshake, the wait for the
/// server and the download. It is what a person uses to find out what a web server answers and why it is slow, without a browser that hides it.
/// </summary>
/// <remarks>
/// <para>
/// <b>TLS is never relaxed.</b> A request to an https address is sent only when the certificate passes FilenQ's rules (<see cref="TlsCertificateValidator"/>: a chain to a trusted authority, the
/// name, the dates, or a pinned fingerprint). Nothing in <see cref="HttpProbeOptions"/> accepts a certificate that fails them; the TLS inspector shows what such a server presents and its
/// fingerprint to pin. A request that carries a token is therefore not given to a server that has not proved who it is.
/// </para>
/// <para>
/// <b>Redirects are the server's choice, so the probe follows them under rules.</b> Only http and https are followed; an https address is never left for an http one; an address that was
/// requested before is not requested again; at most <see cref="HttpProbeOptions.MaxRedirects"/> are followed; a redirect from an address on the internet to this computer or its local network
/// is not followed unless the caller allows it; and the headers that identify the caller (<c>Authorization</c>, cookies, keys) are not sent to another origin. The addresses that a hop
/// connects to are the ones that were looked at, so a name cannot be one address when it is checked and another when it is used.
/// </para>
/// <para>What a server sends is bounded (the status line and the headers, the body, the number of redirects, every time) and made safe to show. Every failure that a person uses the tool to find is in the result and not thrown; only a canceled token is an exception.</para>
/// <para>It speaks HTTP/1.1 only, closes the connection after the answer, sends no cookies and uses no proxy.</para>
/// </remarks>
public sealed class HttpProbe
{
	/// <summary>The one protocol that is offered through ALPN.</summary>
	public const string ApplicationProtocol = "http/1.1";

	/// <summary>The most bytes of a body that is not text that are shown.</summary>
	public const int MaxHexBytes = 64;

	/// <summary>The most headers of an answer that are shown.</summary>
	public const int MaxResponseHeaders = 100;

	/// <summary>The longest value of a header of an answer that is shown.</summary>
	public const int MaxHeaderValueLength = 1024;

	/// <summary>The longest reason phrase that is shown.</summary>
	public const int MaxReasonLength = 128;

	/// <summary>The longest sentence that says why a request failed.</summary>
	public const int MaxDetailLength = 300;

	/// <summary>The longest address of a redirect that is shown.</summary>
	public const int MaxTargetLength = 512;

	private readonly IHostResolver _resolver;
	private readonly ITcpConnector _connector;
	private readonly TimeProvider _time;

	public HttpProbe()
		: this(SystemHostResolver.Instance, SocketTcpConnector.Instance, TimeProvider.System)
	{
	}

	internal HttpProbe(IHostResolver resolver, ITcpConnector connector, TimeProvider time)
	{
		_resolver = resolver;
		_connector = connector;
		_time = time;
	}

	/// <summary>Makes the request and follows its redirects as far as the rules and <paramref name="options"/> allow.</summary>
	/// <exception cref="ArgumentException">An option is outside what is allowed.</exception>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled; every connection is closed.</exception>
	public async Task<HttpProbeResult> ProbeAsync(HttpProbeRequest request, HttpProbeOptions? options = null, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);

		HttpProbeOptions settings = options ?? new HttpProbeOptions();
		settings.Validate();

		using CancellationTokenSource total = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		total.CancelAfter(settings.TotalTimeout);

		long started = _time.GetTimestamp();
		List<HttpHop> hops = [];
		HttpUrl first = request.Parsed;
		HttpUrl url = first;
		string method = request.Method;
		IReadOnlyList<HttpHeader> headers = request.Headers;
		byte[] body = request.BodyBytes;
		IReadOnlyList<string> withheld = [];
		HashSet<string> seen = [Key(method, url)];
		bool previousWasPublic = false;
		int followed = 0;

		while (true)
		{
			cancellationToken.ThrowIfCancellationRequested();

			long hopStarted = _time.GetTimestamp();
			(Resolution resolution, TimeSpan resolveElapsed) = await Addressing.ResolveAsync(_resolver, _time, url.Target, settings.ResolveTimeout, total.Token, cancellationToken).ConfigureAwait(false);

			// The addresses that are looked at here are the ones that are connected to: a name cannot be a public address now and a private one a moment later.
			if (hops.Count > 0 && previousWasPublic && !settings.AllowRedirectsToLocalNetwork && resolution.Addresses.Any(static address => !IpClassification.IsPublic(address)))
			{
				hops[^1] = hops[^1] with { Redirect = new HttpRedirect(HttpRedirectDecision.RefusedLocalNetwork, Shown(url.Text)) };

				break;
			}

			HopPlan plan = new(url, method, headers, body, withheld, resolution, resolveElapsed, hopStarted, url.Target == first.Target ? settings.ServerName : null);
			HopRun run = await RunHopAsync(plan, settings, total, cancellationToken).ConfigureAwait(false);
			HttpHop hop = run.Hop;

			if (hop.Outcome is HttpProbeOutcome.Completed && hop.Response is not null)
			{
				previousWasPublic = hop.Address is not null && IpClassification.IsPublic(hop.Address);

				(HttpRedirect? redirect, HttpUrl? next, string nextMethod, bool keepBody) = Decide(run, url, method, settings, seen, followed);

				hop = hop with { Redirect = redirect };
				hops.Add(hop);

				if (redirect is not { Decision: HttpRedirectDecision.Followed } || next is null)
					break;

				(headers, withheld) = Shape(headers, url.SameOrigin(next), keepBody);
				body = keepBody ? body : [];
				method = nextMethod;
				url = next;
				followed++;

				continue;
			}

			hops.Add(hop);

			break;
		}

		return new HttpProbeResult(OutcomeOf(hops[^1]), hops, _time.GetElapsedTime(started));
	}

	private static HttpProbeOutcome OutcomeOf(HttpHop last)
		=> last.Redirect?.Decision switch
		{
			HttpRedirectDecision.TooMany => HttpProbeOutcome.TooManyRedirects,
			HttpRedirectDecision.RefusedLocation or HttpRedirectDecision.RefusedScheme or HttpRedirectDecision.RefusedDowngrade or HttpRedirectDecision.RefusedLoop or HttpRedirectDecision.RefusedLocalNetwork => HttpProbeOutcome.RedirectRefused,
			_ => last.Outcome,
		};

	private static string Key(string method, HttpUrl url)
		=> $"{method} {url.Text}";

	private static string Shown(string text)
		=> ToolText.Sanitize(text, MaxTargetLength);

	/// <summary>What a redirect that an answer asks for becomes: the decision, the address, and the method and the body of the next request.</summary>
	private static (HttpRedirect? Redirect, HttpUrl? Next, string Method, bool KeepBody) Decide(HopRun run, HttpUrl current, string method, HttpProbeOptions settings, HashSet<string> seen, int followed)
	{
		int status = run.Hop.Response!.StatusCode;

		if (status is not (301 or 302 or 303 or 307 or 308))
			return (null, null, method, true);

		HttpUrl? next = null;
		HttpLocationProblem problem = run.Locations.Count is 1 ? current.TryResolve(run.Locations[0], out next) : HttpLocationProblem.Invalid;

		if (settings.MaxRedirects is 0)
			return (new HttpRedirect(HttpRedirectDecision.NotFollowed, problem is HttpLocationProblem.None ? Shown(next!.Text) : null), null, method, true);

		if (problem is HttpLocationProblem.Scheme)
			return (new HttpRedirect(HttpRedirectDecision.RefusedScheme, Shown(run.Locations[0].Trim())), null, method, true);

		if (problem is not HttpLocationProblem.None)
			return (new HttpRedirect(HttpRedirectDecision.RefusedLocation, null), null, method, true);

		string target = Shown(next!.Text);

		if (followed >= settings.MaxRedirects)
			return (new HttpRedirect(HttpRedirectDecision.TooMany, target), null, method, true);

		if (current.IsHttps && !next.IsHttps)
			return (new HttpRedirect(HttpRedirectDecision.RefusedDowngrade, target), null, method, true);

		(string nextMethod, bool keepBody) = Rewrite(method, status);

		if (!seen.Add(Key(nextMethod, next)))
			return (new HttpRedirect(HttpRedirectDecision.RefusedLoop, target), null, method, true);

		return (new HttpRedirect(HttpRedirectDecision.Followed, target), next, nextMethod, keepBody);
	}

	/// <summary>The method of the request that a redirect leads to: 303 asks for a GET (a HEAD stays a HEAD), 301 and 302 turn a POST into a GET as every client does, 307 and 308 repeat the request.</summary>
	private static (string Method, bool KeepBody) Rewrite(string method, int status)
		=> status switch
		{
			303 when method is not ("GET" or "HEAD") => ("GET", false),
			301 or 302 when method is "POST" => ("GET", false),
			_ => (method, true),
		};

	/// <summary>The headers of the next request: all of them for the same origin, and for another origin only those that say what the client accepts. A <c>Content-Type</c> goes with the body.</summary>
	private static (IReadOnlyList<HttpHeader> Headers, IReadOnlyList<string> Withheld) Shape(IReadOnlyList<HttpHeader> headers, bool sameOrigin, bool keepBody)
	{
		List<HttpHeader> kept = [];
		List<string> withheld = [];

		foreach (HttpHeader header in headers)
		{
			if (!sameOrigin && !HttpFields.MayCrossOrigin(header.Name))
				withheld.Add(header.Name);
			else if (keepBody || !string.Equals(header.Name, "Content-Type", StringComparison.OrdinalIgnoreCase))
				kept.Add(header);
		}

		return (kept, withheld);
	}

	private async Task<HopRun> RunHopAsync(HopPlan plan, HttpProbeOptions settings, CancellationTokenSource total, CancellationToken caller)
	{
		HttpHop hop = new(plan.Url.Text, plan.Method, HttpProbeOutcome.Completed) { Resolution = plan.Resolution.Outcome, WithheldHeaders = plan.Withheld };
		HopClock clock = new() { Resolve = plan.ResolveElapsed };

		if (plan.Resolution.Outcome is not (NameResolution.Resolved or NameResolution.NotNeeded))
			return Ended(hop, plan, clock, plan.Resolution.Outcome is NameResolution.TimedOut ? HttpProbeOutcome.TimedOut : HttpProbeOutcome.ResolveFailed, HttpPhase.Resolve, plan.Resolution.Detail);

		long connectStarted = _time.GetTimestamp();
		DialResult dial = await HttpDialer.DialAsync(_connector, _time, plan.Resolution.Addresses, plan.Url.Target.Port, settings.MaxAddresses, settings.ConnectTimeout, total, caller).ConfigureAwait(false);

		clock.Connect = _time.GetElapsedTime(connectStarted);
		hop = hop with { Attempts = dial.Attempts, Address = dial.Address };

		if (dial.Stream is null)
			return Ended(hop, plan, clock, total.IsCancellationRequested ? HttpProbeOutcome.TimedOut : HttpProbeOutcome.ConnectFailed, HttpPhase.Connect, null);

		await using (dial.Stream.ConfigureAwait(false))
			return await ExchangeAsync(hop, plan, dial.Stream, settings, clock, total.Token, caller).ConfigureAwait(false);
	}

	private async Task<HopRun> ExchangeAsync(HttpHop hop, HopPlan plan, Stream stream, HttpProbeOptions settings, HopClock clock, CancellationToken total, CancellationToken caller)
	{
		if (!plan.Url.IsHttps)
			return await RequestAsync(hop, plan, stream, settings, clock, total, caller).ConfigureAwait(false);

		long handshakeStarted = _time.GetTimestamp();
		TlsStep step = await HandshakeAsync(stream, plan, settings, total, caller).ConfigureAwait(false);

		clock.Handshake = _time.GetElapsedTime(handshakeStarted);
		hop = hop with { Tls = step.Info };

		if (step.Stream is null)
			return Ended(hop, plan, clock, step.Outcome, HttpPhase.Handshake, step.Detail);

		await using (step.Stream.ConfigureAwait(false))
		{
			try
			{
				return await RequestAsync(hop, plan, step.Stream, settings, clock, total, caller).ConfigureAwait(false);
			}
			finally
			{
				// The closing message is courtesy; a server that does not take it is not waited for.
				await TlsInspector.CloseAsync(step.Stream.ShutdownAsync, TlsInspector.ShutdownTimeout, caller).ConfigureAwait(false);
			}
		}
	}

	private async Task<TlsStep> HandshakeAsync(Stream stream, HopPlan plan, HttpProbeOptions settings, CancellationToken total, CancellationToken caller)
	{
		TlsInspectionOptions tlsOptions = settings.TlsOptions(plan.ServerName);
		string serverName = tlsOptions.EffectiveServerName(plan.Url.Target);
		TlsInspector.HandshakeRecord record = new();
		TlsCertificateValidator validator = new(serverName, settings.RootCertificates, settings.PinnedFingerprints, _time, settings.RequirePinned);

		// The certificate is recorded and then judged by FilenQ's rules; the handshake fails when they do not accept it, so that nothing is sent to a server that has not proved who it is.
		SslClientAuthenticationOptions authentication = TlsInspector.CreateAuthentication(serverName, tlsOptions, (_, certificate, chain, _) =>
		{
			_ = TlsInspector.Capture(record, validator.Evaluate, certificate, chain);

			return record.Verdict.Accepted;
		});

		SslStream tls = new(stream, leaveInnerStreamOpen: true);
		bool handedOver = false;

		try
		{
			using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(total);
			limit.CancelAfter(settings.HandshakeTimeout);

			try
			{
				await tls.AuthenticateAsClientAsync(authentication, limit.Token).ConfigureAwait(false);
			}
			catch (OperationCanceledException) when (caller.IsCancellationRequested)
			{
				throw;
			}
			catch (OperationCanceledException)
			{
				return new TlsStep(null, Failure(record), HttpProbeOutcome.TimedOut, "The handshake did not complete in time.");
			}
			catch (Exception ex) when (ex is AuthenticationException or IOException)
			{
				return new TlsStep(null, Failure(record), HttpProbeOutcome.TlsFailed, ex.Message);
			}

			HttpTlsInfo info = new(TlsInspector.VersionOf(tls.SslProtocol), tls.NegotiatedCipherSuite.ToString(), TlsInspector.DescribeApplicationProtocol(tls.NegotiatedApplicationProtocol.Protocol.Span), record.Chain, record.Verdict.Problems, true);

			if (info.ApplicationProtocol is not (null or ApplicationProtocol))
				return new TlsStep(null, info, HttpProbeOutcome.ProtocolError, $"The server chose the protocol {info.ApplicationProtocol}, which was not offered.");

			handedOver = true;

			return new TlsStep(tls, info, HttpProbeOutcome.Completed, null);
		}
		finally
		{
			if (!handedOver)
				await tls.DisposeAsync().ConfigureAwait(false);
		}
	}

	private static HttpTlsInfo Failure(TlsInspector.HandshakeRecord record)
		=> new(TlsProtocolVersion.Unknown, null, null, record.Chain, record.Verdict.Problems, false);

	private async Task<HopRun> RequestAsync(HttpHop hop, HopPlan plan, Stream wire, HttpProbeOptions settings, HopClock clock, CancellationToken total, CancellationToken caller)
	{
		byte[] message = HttpWire.BuildRequest(plan.Url, plan.Method, plan.Headers, plan.Body);
		WireReader reader = new(wire, _time);
		string? sendError = null;
		long sendStarted = _time.GetTimestamp();

		try
		{
			await wire.WriteAsync(message, total).ConfigureAwait(false);
			await wire.FlushAsync(total).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (caller.IsCancellationRequested)
		{
			throw;
		}
		catch (OperationCanceledException)
		{
			clock.Send = _time.GetElapsedTime(sendStarted);

			return Ended(hop, plan, clock, HttpProbeOutcome.TimedOut, HttpPhase.Request, null);
		}
		catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
		{
			// A server that answers before it has read the whole request (and closes) is still read: its answer is what a person is looking for.
			sendError = ex.Message;
		}

		long sent = _time.GetTimestamp();

		clock.Send = _time.GetElapsedTime(sendStarted, sent);

		WireHead head;

		try
		{
			head = await HttpWire.ReadHeadAsync(reader, total).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (caller.IsCancellationRequested)
		{
			throw;
		}
		catch (OperationCanceledException)
		{
			return Ended(hop, plan, clock, HttpProbeOutcome.TimedOut, HttpPhase.ResponseHeaders, null);
		}
		catch (WireException ex)
		{
			return Ended(hop with { Received = ex.Received }, plan, clock, HttpProbeOutcome.ProtocolError, HttpPhase.ResponseHeaders, ex.Message);
		}
		catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
		{
			return sendError is null
				? Ended(hop, plan, clock, HttpProbeOutcome.ConnectionLost, HttpPhase.ResponseHeaders, ex.Message)
				: Ended(hop, plan, clock, HttpProbeOutcome.ConnectionLost, HttpPhase.Request, sendError);
		}

		WireBody body = await HttpWire.ReadBodyAsync(reader, plan.Method, head, settings.MaxResponseBodyBytes, total, caller).ConfigureAwait(false);
		long finished = _time.GetTimestamp();

		if (reader.FirstByteAt is { } firstByte)
		{
			clock.FirstByte = firstByte > sent ? _time.GetElapsedTime(sent, firstByte) : TimeSpan.Zero;
			clock.Download = _time.GetElapsedTime(firstByte, finished);
		}

		HttpResponse response = new(
			head.Status,
			ToolText.Sanitize(head.Reason, MaxReasonLength),
			head.Version,
			[.. head.Headers.Take(MaxResponseHeaders).Select(static header => new HttpHeader(header.Name, ToolText.Sanitize(header.Value, MaxHeaderValueLength)))],
			head.Headers.Count > MaxResponseHeaders,
			Present(body));

		hop = hop with { Response = response };

		(HttpProbeOutcome outcome, string? detail) = body.End switch
		{
			HttpBodyEnd.ConnectionLost => (HttpProbeOutcome.ConnectionLost, "The connection ended before the whole body had come."),
			HttpBodyEnd.TimedOut => (HttpProbeOutcome.TimedOut, "The body did not come in time."),
			HttpBodyEnd.Malformed => (HttpProbeOutcome.ProtocolError, body.Detail),
			_ => (HttpProbeOutcome.Completed, null),
		};

		IReadOnlyList<string> locations = response.StatusCode is 301 or 302 or 303 or 307 or 308
			? [.. head.Headers.Where(static header => string.Equals(header.Name, "Location", StringComparison.OrdinalIgnoreCase)).Select(static header => header.Value)]
			: [];

		HopRun done = Ended(hop, plan, clock, outcome, outcome is HttpProbeOutcome.Completed ? null : HttpPhase.ResponseBody, detail);

		return done with { Locations = locations };
	}

	private static HttpBody Present(WireBody body)
	{
		bool mayBeCut = body.End is not HttpBodyEnd.Complete;

		return BodyText.TryDecode(body.Bytes, mayBeCut, out string? text)
			? new HttpBody(body.Framing, body.Bytes.Length, body.Length, body.End, true, text, null)
			: new HttpBody(body.Framing, body.Bytes.Length, body.Length, body.End, false, null, BodyText.Hex(body.Bytes, MaxHexBytes));
	}

	/// <summary>Ends a hop: with the outcome, where it stopped, a sentence that is made safe to show, and the timings.</summary>
	private HopRun Ended(HttpHop hop, HopPlan plan, HopClock clock, HttpProbeOutcome outcome, HttpPhase? phase, string? detail)
		=> new(
			hop with
			{
				Outcome = outcome,
				Phase = phase,
				FailureDetail = detail is null ? null : ToolText.Sanitize(detail, MaxDetailLength),
				Timings = clock.Build(_time.GetElapsedTime(plan.Started)),
			},
			[]);

	/// <summary>What one request needs, decided before it is made.</summary>
	private sealed record HopPlan(HttpUrl Url, string Method, IReadOnlyList<HttpHeader> Headers, byte[] Body, IReadOnlyList<string> Withheld, Resolution Resolution, TimeSpan ResolveElapsed, long Started, string? ServerName);

	/// <summary>A finished request, and the <c>Location</c> headers of its answer as they were sent (the shown ones are cut and made safe, which an address must not be).</summary>
	private sealed record HopRun(HttpHop Hop, IReadOnlyList<string> Locations);

	/// <summary>The handshake: the stream when it completed (and the outcome is <see cref="HttpProbeOutcome.Completed"/>), otherwise how it failed.</summary>
	private sealed record TlsStep(SslStream? Stream, HttpTlsInfo Info, HttpProbeOutcome Outcome, string? Detail);

	private sealed class HopClock
	{
		public TimeSpan Resolve { get; set; }

		public TimeSpan Connect { get; set; }

		public TimeSpan Handshake { get; set; }

		public TimeSpan Send { get; set; }

		public TimeSpan FirstByte { get; set; }

		public TimeSpan Download { get; set; }

		public HttpTimings Build(TimeSpan total)
			=> new(Resolve, Connect, Handshake, Send, FirstByte, Download, total);
	}
}
