// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.NetworkTools.Dns;
using FilenQ.NetworkTools.Http;
using FilenQ.NetworkTools.Tls;

namespace FilenQ.NetworkTools.Workbench;

/// <summary>
/// Runs a request that a form made with the tool that it is for and writes the result as a report. It holds the four tools and nothing else: no state, no history, nothing that is kept. A request that is
/// cancelled throws <see cref="OperationCanceledException"/>; every other end is a report, a failure included.
/// </summary>
public sealed class NetworkToolbox
{
	private readonly TcpChecker _tcp;
	private readonly TlsInspector _tls;
	private readonly HttpProbe _http;
	private readonly DnsClient _dns;
	private readonly TimeProvider _time;

	/// <summary>The toolbox of the application: the tools as they are, and the clock of the system.</summary>
	public NetworkToolbox()
		: this(new TcpChecker(), new TlsInspector(), new HttpProbe(), new DnsClient(), TimeProvider.System)
	{
	}

	/// <param name="tcp">The TCP check.</param>
	/// <param name="tls">The TLS inspector.</param>
	/// <param name="http">The HTTP probe.</param>
	/// <param name="dns">The DNS client.</param>
	/// <param name="time">The clock that the validity of a certificate is compared with; tests move it.</param>
	public NetworkToolbox(TcpChecker tcp, TlsInspector tls, HttpProbe http, DnsClient dns, TimeProvider time)
	{
		ArgumentNullException.ThrowIfNull(tcp);
		ArgumentNullException.ThrowIfNull(tls);
		ArgumentNullException.ThrowIfNull(http);
		ArgumentNullException.ThrowIfNull(dns);
		ArgumentNullException.ThrowIfNull(time);

		_tcp = tcp;
		_tls = tls;
		_http = http;
		_dns = dns;
		_time = time;
	}

	/// <summary>Checks the port and writes the report.</summary>
	public async Task<ToolReport> RunAsync(TcpToolRequest request, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);

		TcpCheckResult result = await _tcp.CheckAsync(request.Target, request.Options, cancellationToken).ConfigureAwait(false);

		return ToolReports.Describe(result);
	}

	/// <summary>Inspects the server and writes the report.</summary>
	public async Task<ToolReport> RunAsync(TlsToolRequest request, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);

		TlsInspection result = await _tls.InspectAsync(request.Target, request.Options, cancellationToken).ConfigureAwait(false);

		return ToolReports.Describe(result);
	}

	/// <summary>Sends the request and writes the report.</summary>
	public async Task<ToolReport> RunAsync(HttpToolRequest request, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);

		HttpProbeResult result = await _http.ProbeAsync(request.Request, request.Options, cancellationToken).ConfigureAwait(false);

		return ToolReports.Describe(request.Request, result, _time.GetUtcNow());
	}

	/// <summary>Asks the question and writes the report.</summary>
	public async Task<ToolReport> RunAsync(DnsToolRequest request, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);

		DnsQueryResult result = await _dns.QueryAsync(request.Question, request.Options, cancellationToken).ConfigureAwait(false);

		return ToolReports.Describe(result);
	}
}
