// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using FilenQ.NetworkTools.Dns;

namespace FilenQ.NetworkTools.Tests;

/// <summary>One exchange that the client asked the transport to make.</summary>
/// <param name="Kind">UDP or TCP.</param>
/// <param name="Server">The server.</param>
/// <param name="Query">The bytes of the question, as the client wrote them.</param>
/// <param name="Timeout">The time limit that the client gave the exchange.</param>
/// <param name="Accept">The filter that the client gave for datagrams (over UDP only).</param>
internal sealed record DnsTransportCall(DnsTransportKind Kind, IPEndPoint Server, byte[] Query, TimeSpan Timeout, DnsDatagramFilter? Accept)
{
	public DnsQueryInfo Info
		=> DnsQueryInfo.Read(Query);
}

/// <summary>
/// A transport that does what a test says for each exchange, in order, and records every call. A script that is asked for more exchanges than it has fails the test, so that a retry that was not meant
/// to happen is found.
/// </summary>
internal sealed class ScriptedDnsTransport(IReadOnlyList<Func<DnsTransportCall, CancellationToken, Task<DnsExchange>>> steps) : IDnsTransport
{
	private readonly Lock _gate = new();
	private readonly List<DnsTransportCall> _calls = [];

	public IReadOnlyList<DnsTransportCall> Calls
	{
		get
		{
			lock (_gate)
				return [.. _calls];
		}
	}

	public static ScriptedDnsTransport Of(params Func<DnsTransportCall, DnsExchange>[] steps)
		=> new([.. steps.Select(static step => (Func<DnsTransportCall, CancellationToken, Task<DnsExchange>>)((call, _) => Task.FromResult(step(call))))]);

	/// <summary>An exchange that answers: the bytes that a script makes from the question.</summary>
	public static Func<DnsTransportCall, DnsExchange> Answers(Func<DnsQueryInfo, byte[]> answer, int ignoredPackets = 0)
		=> call => DnsExchange.Answered(answer(call.Info), ignoredPackets);

	public static Func<DnsTransportCall, DnsExchange> Fails(DnsAttemptOutcome outcome, string? detail = null)
		=> _ => DnsExchange.Failed(outcome, 0, detail);

	public Task<DnsExchange> ExchangeUdpAsync(IPEndPoint server, byte[] query, DnsDatagramFilter accept, TimeSpan timeout, CancellationToken cancellationToken)
		=> Run(new DnsTransportCall(DnsTransportKind.Udp, server, query, timeout, accept), cancellationToken);

	public Task<DnsExchange> ExchangeTcpAsync(IPEndPoint server, byte[] query, TimeSpan timeout, CancellationToken cancellationToken)
		=> Run(new DnsTransportCall(DnsTransportKind.Tcp, server, query, timeout, null), cancellationToken);

	private Task<DnsExchange> Run(DnsTransportCall call, CancellationToken cancellationToken)
	{
		int index;

		lock (_gate)
		{
			index = _calls.Count;
			_calls.Add(call);
		}

		if (index >= steps.Count)
			Assert.Fail($"The client made exchange {index + 1} ({call.Kind} to {call.Server}) but the script has {steps.Count}.");

		return steps[index](call, cancellationToken);
	}
}
