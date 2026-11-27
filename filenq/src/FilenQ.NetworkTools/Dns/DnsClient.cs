// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.ObjectModel;
using System.Net;
using System.Security.Cryptography;

namespace FilenQ.NetworkTools.Dns;

/// <summary>
/// Asks a name server a question and shows what it answered, in the way that <c>dig</c> does: the response code, the flags, every record of every section, and what the exchange cost. It speaks the
/// protocol itself (UDP, and TCP when the server says that the answer did not fit) and uses nothing of the resolver of the system, so it shows what a server says, not what the system makes of it.
/// <para>
/// <b>Who is asked.</b> The server of <see cref="DnsQueryOptions.Server"/> when there is one; otherwise the servers of the system, in order. A server that answers is the answer, whatever the response code: a
/// name that does not exist, a refusal and a failure are shown as they are and the next server is not asked (this is a tool for looking at what a server says, not a resolver that wants an address). Only a server
/// that gives nothing usable (silence, a closed port, a message that cannot be read) is followed by the next one.
/// </para>
/// <para>
/// <b>What a message must be to count.</b> Every exchange has a fresh random ID and, over UDP, a socket of its own that is connected to the server. A datagram counts only when it carries the ID and echoes the
/// question; any other is thrown away and waited past (so a stranger who does not know both cannot answer for the server), within a limit. What is not checked: the signatures of DNSSEC (the AD bit is the
/// server's word and is shown as such), and whether the server may answer for the name.
/// </para>
/// <para>
/// <b>Time.</b> A UDP exchange waits <see cref="DnsQueryOptions.AttemptTimeout"/> and is sent again after silence up to <see cref="DnsQueryOptions.Attempts"/> times; TCP gets
/// <see cref="DnsQueryOptions.TcpTimeout"/>; the whole query ends at <see cref="DnsQueryOptions.TotalTimeout"/>. A time that runs out is a result (<see cref="DnsOutcome.TimedOut"/>); only the cancellation of
/// the token is thrown.
/// </para>
/// </summary>
public sealed class DnsClient
{
	private readonly IDnsTransport _transport;
	private readonly Func<IReadOnlyList<IPAddress>> _systemServers;
	private readonly TimeProvider _time;
	private readonly Func<ushort> _nextId;

	/// <summary>A client that uses the sockets and the servers of the system.</summary>
	public DnsClient()
		: this(new SocketDnsTransport(), SystemDnsServers.Current, TimeProvider.System, RandomId)
	{
	}

	internal DnsClient(IDnsTransport transport, Func<IReadOnlyList<IPAddress>> systemServers, TimeProvider time, Func<ushort> nextId)
	{
		_transport = transport;
		_systemServers = systemServers;
		_time = time;
		_nextId = nextId;
	}

	/// <summary>Asks the question.</summary>
	/// <param name="question">What to ask.</param>
	/// <param name="options">What the query may do; <see langword="null"/> for the defaults.</param>
	/// <param name="cancellationToken">Ends the query; the only way that this method throws is <see cref="OperationCanceledException"/>, after a request for it, and an <see cref="ArgumentException"/> for options that are not valid.</param>
	public async Task<DnsQueryResult> QueryAsync(DnsQuestion question, DnsQueryOptions? options = null, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(question);

		options ??= new DnsQueryOptions();
		options.Validate();
		cancellationToken.ThrowIfCancellationRequested();

		long started = _time.GetTimestamp();
		List<DnsAttempt> attempts = [];
		IReadOnlyList<IPEndPoint> servers = options.Server is { } chosen ? [chosen] : SystemServers(options);

		if (servers.Count is 0)
			return Finish(question, DnsOutcome.NoServers, null, null, attempts, started);

		using CancellationTokenSource total = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

		total.CancelAfter(options.TotalTimeout);

		DnsOutcome failure = DnsOutcome.Failed;

		try
		{
			foreach (IPEndPoint server in servers)
			{
				ServerResult result = await AskAsync(server, question, options, attempts, total.Token).ConfigureAwait(false);

				if (result.Response is not null)
					return Finish(question, result.Outcome, result, server, attempts, started);

				failure = result.Outcome;
			}
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
		{
			failure = DnsOutcome.TimedOut;
		}

		return Finish(question, failure, null, null, attempts, started);
	}

	private static ushort RandomId()
		=> (ushort)RandomNumberGenerator.GetInt32(ushort.MaxValue + 1);

	private static bool NeedsPlainQuestion(DnsResponse response)
		=> response.Edns is null && response.Code is DnsResponseCode.FormatError or DnsResponseCode.NotImplemented;

	private static DnsOutcome ToOutcome(DnsAttemptOutcome outcome)
		=> outcome switch
		{
			DnsAttemptOutcome.TimedOut => DnsOutcome.TimedOut,
			DnsAttemptOutcome.Unreachable => DnsOutcome.Unreachable,
			DnsAttemptOutcome.Malformed => DnsOutcome.Malformed,
			_ => DnsOutcome.Failed,
		};

	private DnsQueryResult Finish(DnsQuestion question, DnsOutcome outcome, ServerResult? result, IPEndPoint? server, List<DnsAttempt> attempts, long started)
		=> new(
			question,
			outcome,
			result?.Response,
			server,
			result?.Transport,
			new ReadOnlyCollection<DnsAttempt>(attempts),
			_time.GetElapsedTime(started));

	private IReadOnlyList<IPEndPoint> SystemServers(DnsQueryOptions options)
		=> [.. SystemDnsServers.Select(_systemServers()).Take(options.MaxServers).Select(static address => new IPEndPoint(address, DnsQueryOptions.DefaultPort))];

	/// <summary>Asks one server: UDP with the retries after silence, then TCP when the answer was cut short (and the mode allows it).</summary>
	private async Task<ServerResult> AskAsync(IPEndPoint server, DnsQuestion question, DnsQueryOptions options, List<DnsAttempt> attempts, CancellationToken token)
	{
		bool edns = options.UseEdns;
		DnsResponse? cut = null;

		if (options.Mode is not DnsTransportMode.TcpOnly)
		{
			int timeouts = 0;

			while (true)
			{
				Step step = await ExchangeAsync(DnsTransportKind.Udp, server, question, options, edns, attempts, token).ConfigureAwait(false);

				if (step.Response is { } response)
				{
					if (edns && NeedsPlainQuestion(response))
					{
						edns = false;

						continue;
					}

					if (!response.IsTruncated || options.Mode is DnsTransportMode.UdpOnly)
						return ServerResult.Of(response, DnsTransportKind.Udp);

					cut = response;

					break;
				}

				if (step.Outcome is DnsAttemptOutcome.TimedOut && ++timeouts < options.Attempts)
					continue;

				return ServerResult.None(step.Outcome);
			}
		}

		while (true)
		{
			Step step = await ExchangeAsync(DnsTransportKind.Tcp, server, question, options, edns, attempts, token).ConfigureAwait(false);

			if (step.Response is { } response)
			{
				if (edns && NeedsPlainQuestion(response))
				{
					edns = false;

					continue;
				}

				return ServerResult.Of(response, DnsTransportKind.Tcp);
			}

			// The answer that came over UDP is cut short but it is what the server said; it is shown as such.
			return cut is not null ? ServerResult.Of(cut, DnsTransportKind.Udp) : ServerResult.None(step.Outcome);
		}
	}

	/// <summary>One exchange with a new ID: the question goes out, the message that comes back is checked against the question and read, and the exchange is recorded.</summary>
	private async Task<Step> ExchangeAsync(DnsTransportKind kind, IPEndPoint server, DnsQuestion question, DnsQueryOptions options, bool edns, List<DnsAttempt> attempts, CancellationToken token)
	{
		ushort id = _nextId();
		byte[] query = DnsQueryWriter.Build(id, question, options, edns);
		long started = _time.GetTimestamp();
		DnsExchange exchange;

		try
		{
			exchange = kind is DnsTransportKind.Udp
				? await _transport.ExchangeUdpAsync(server, query, datagram => DnsResponseParser.IsAnswerTo(datagram, id, question), options.AttemptTimeout, token).ConfigureAwait(false)
				: await _transport.ExchangeTcpAsync(server, query, options.TcpTimeout, token).ConfigureAwait(false);
		}
		catch (OperationCanceledException)
		{
			attempts.Add(new DnsAttempt(server, kind, edns, DnsAttemptOutcome.TimedOut, _time.GetElapsedTime(started), 0, "The query ended before this exchange did."));

			throw;
		}

		DnsAttemptOutcome outcome = exchange.Outcome;
		string? detail = exchange.Detail;
		DnsResponse? response = null;

		if (exchange.Message is { } message)
		{
			if (!DnsResponseParser.IsAnswerTo(message, id, question))
			{
				outcome = DnsAttemptOutcome.Malformed;
				detail = "The message is not an answer to the question.";
			}
			else if (!DnsResponseParser.TryParse(message, out response, out string? problem))
			{
				outcome = DnsAttemptOutcome.Malformed;
				detail = problem;
			}
		}

		attempts.Add(new DnsAttempt(server, kind, edns, outcome, _time.GetElapsedTime(started), exchange.IgnoredPackets, detail));

		return new Step(outcome, response);
	}

	private readonly record struct Step(DnsAttemptOutcome Outcome, DnsResponse? Response);

	/// <summary>What one server gave: a response (a cut-short one is still one), or nothing and why.</summary>
	private sealed record ServerResult(DnsOutcome Outcome, DnsResponse? Response, DnsTransportKind? Transport)
	{
		public static ServerResult Of(DnsResponse response, DnsTransportKind transport)
			=> new(response.IsTruncated ? DnsOutcome.Truncated : DnsOutcome.Answered, response, transport);

		public static ServerResult None(DnsAttemptOutcome outcome)
			=> new(ToOutcome(outcome), null, null);
	}
}
