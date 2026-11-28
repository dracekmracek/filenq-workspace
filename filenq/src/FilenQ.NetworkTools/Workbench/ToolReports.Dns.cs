// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using FilenQ.NetworkTools.Dns;

namespace FilenQ.NetworkTools.Workbench;

public static partial class ToolReports
{
	/// <summary>Writes what a DNS query found, in the order and with the words of <c>dig</c> where it has them.</summary>
	public static ToolReport Describe(DnsQueryResult result)
	{
		ArgumentNullException.ThrowIfNull(result);

		(ReportSeverity severity, string headline) = DnsHeadline(result);
		List<ReportSection> sections = [new("Question", [new ReportLine("Question", result.Question.ToString())])];

		if (result.Response is { } response)
		{
			sections.Add(new ReportSection("Server", DnsServer(result, response)));
			AddRecords(sections, "Answer", response.Answers);
			AddRecords(sections, "Authority", response.Authority);
			AddRecords(sections, "Additional", response.Additional);
		}

		if (result.Attempts.Count > 0)
			sections.Add(new ReportSection("Exchanges", [.. result.Attempts.Select(DnsAttemptLine)]));

		return new ToolReport(NetworkTool.Dns, severity, headline, sections);
	}

	private static (ReportSeverity Severity, string Headline) DnsHeadline(DnsQueryResult result)
	{
		string question = result.Question.ToString();
		string server = result.Server is null ? "the server" : result.Server.ToString();

		switch (result.Outcome)
		{
			case DnsOutcome.Answered when result.Response is { } response:
				string via = result.Transport is { } transport ? $" over {TransportName(transport)}" : string.Empty;
				string elapsed = ReportFormat.Duration(result.Elapsed);

				return response.Code switch
				{
					DnsResponseCode.NoError when response.Answers.Count > 0
						=> (ReportSeverity.Good, $"{question}: {ReportFormat.Count(response.Answers.Count, "record", "records")} from {server}{via} in {elapsed}."),
					DnsResponseCode.NoError
						=> (ReportSeverity.Warning, $"{question}: the name exists but holds no record of that type (NOERROR with no answer), as {server} says{via}."),
					DnsResponseCode.NameError
						=> (ReportSeverity.Warning, $"{question}: the name does not exist (NXDOMAIN), as {server} says{via}."),
					DnsResponseCode.ServerFailure
						=> (ReportSeverity.Bad, $"{server} could not answer {question} (SERVFAIL): its own lookup failed, or the signatures of the zone did not verify."),
					DnsResponseCode.Refused
						=> (ReportSeverity.Bad, $"{server} refused to answer {question} (REFUSED): it may not serve this computer, or may not look names up for others."),
					_ => (ReportSeverity.Bad, $"{server} answered {question} with {DnsResponseCodes.Name(response.Code)}."),
				};

			case DnsOutcome.Truncated:
				return (ReportSeverity.Warning, $"{question}: the answer did not fit in a UDP datagram and was cut short; asking over TCP gives all of it.");

			case DnsOutcome.TimedOut:
				return (ReportSeverity.Bad, $"{question}: no server answered in time.");

			case DnsOutcome.Unreachable:
				return (ReportSeverity.Bad, $"{question}: no server could be reached; the network is down, there is no route, or nothing listens on the port of the server.");

			case DnsOutcome.Malformed:
				return (ReportSeverity.Bad, $"{question}: a server answered with a message that cannot be read, or that does not answer the question.");

			case DnsOutcome.NoServers:
				return (ReportSeverity.Bad, $"{question}: no server was given and this computer has none.");

			default:
				return (ReportSeverity.Bad, $"{question}: the query failed.");
		}
	}

	private static List<ReportLine> DnsServer(DnsQueryResult result, DnsResponse response)
	{
		List<ReportLine> lines = [];

		if (result.Server is not null)
			lines.Add(new ReportLine("Server", result.Server.ToString()));

		if (result.Transport is { } transport)
			lines.Add(new ReportLine("Transport", TransportName(transport)));

		lines.Add(new ReportLine("Time", ReportFormat.Duration(result.Elapsed)));
		lines.Add(new ReportLine("Status", DnsResponseCodes.Name(response.Code), response.Code is DnsResponseCode.NoError ? ReportSeverity.Good : ReportSeverity.Warning));
		lines.Add(new ReportLine("Flags", FlagsText(response.Flags), response.IsTruncated ? ReportSeverity.Warning : ReportSeverity.Info));
		lines.Add(new ReportLine("Size", ReportFormat.Count(response.Size, "byte", "bytes")));

		if (response.Edns is { } edns)
		{
			string security = edns.DnssecOk ? ", DNSSEC records requested" : string.Empty;

			lines.Add(new ReportLine("EDNS", $"version {edns.Version.ToString(CultureInfo.InvariantCulture)}, payload size {edns.UdpPayloadSize.ToString(CultureInfo.InvariantCulture)}{security}"));
		}

		if (response.Flags.HasFlag(DnsHeaderBits.AuthenticData))
			lines.Add(new ReportLine("Signatures", "the server says that it checked them; this tool does not check them and takes nobody's word for it", ReportSeverity.Info));

		return lines;
	}

	private static void AddRecords(List<ReportSection> sections, string title, IReadOnlyList<DnsRecord> records)
	{
		if (records.Count > 0)
			sections.Add(new ReportSection(title + " (" + records.Count.ToString(CultureInfo.InvariantCulture) + ")", [.. records.Select(static record => new ReportLine(string.Empty, record.ToString()))]));
	}

	private static ReportLine DnsAttemptLine(DnsAttempt attempt)
	{
		string how = TransportName(attempt.Transport) + (attempt.Edns ? " with EDNS" : string.Empty);
		string detail = string.IsNullOrEmpty(attempt.Detail) ? string.Empty : " (" + attempt.Detail + ")";
		string ignored = attempt.IgnoredPackets > 0 ? $"; {ReportFormat.Count(attempt.IgnoredPackets, "datagram", "datagrams")} that did not answer the question {(attempt.IgnoredPackets == 1 ? "was" : "were")} thrown away" : string.Empty;
		string time = ReportFormat.Duration(attempt.Elapsed);

		(string text, ReportSeverity severity) = attempt.Outcome switch
		{
			DnsAttemptOutcome.Answered => ($"{how}: answered in {time}{ignored}", ReportSeverity.Good),
			DnsAttemptOutcome.TimedOut => ($"{how}: no answer after {time}", ReportSeverity.Bad),
			DnsAttemptOutcome.Unreachable => ($"{how}: unreachable after {time}{detail}", ReportSeverity.Bad),
			DnsAttemptOutcome.Malformed => ($"{how}: a message that cannot be used came after {time}{detail}", ReportSeverity.Bad),
			_ => ($"{how}: failed after {time}{detail}", ReportSeverity.Bad),
		};

		return new ReportLine(attempt.Server.ToString(), text, severity);
	}

	private static string TransportName(DnsTransportKind transport)
		=> transport is DnsTransportKind.Tcp ? "TCP" : "UDP";

	private static string FlagsText(DnsHeaderBits flags)
	{
		List<string> names = [];

		if (flags.HasFlag(DnsHeaderBits.Response))
			names.Add("qr");

		if (flags.HasFlag(DnsHeaderBits.Authoritative))
			names.Add("aa");

		if (flags.HasFlag(DnsHeaderBits.Truncated))
			names.Add("tc");

		if (flags.HasFlag(DnsHeaderBits.RecursionDesired))
			names.Add("rd");

		if (flags.HasFlag(DnsHeaderBits.RecursionAvailable))
			names.Add("ra");

		if (flags.HasFlag(DnsHeaderBits.AuthenticData))
			names.Add("ad");

		if (flags.HasFlag(DnsHeaderBits.CheckingDisabled))
			names.Add("cd");

		return names.Count == 0 ? "none" : string.Join(' ', names);
	}
}
