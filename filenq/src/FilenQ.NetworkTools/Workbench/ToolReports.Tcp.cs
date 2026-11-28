// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;

namespace FilenQ.NetworkTools.Workbench;

public static partial class ToolReports
{
	/// <summary>Writes what a check of a TCP port found.</summary>
	public static ToolReport Describe(TcpCheckResult result)
	{
		ArgumentNullException.ThrowIfNull(result);

		(ReportSeverity severity, string headline) = TcpHeadline(result);
		List<ReportSection> sections =
		[
			new("Target", TcpTarget(result)),
		];

		if (result.Attempts.Count > 0)
			sections.Add(new ReportSection("Connections", [.. result.Attempts.Select(ReportFormat.Attempt)]));

		if (result.Banner.Outcome is not TcpBannerOutcome.NotRequested)
			sections.Add(new ReportSection("Banner", TcpBanner(result.Banner)));

		return new ToolReport(NetworkTool.Tcp, severity, headline, sections);
	}

	private static (ReportSeverity Severity, string Headline) TcpHeadline(TcpCheckResult result)
	{
		string target = result.Target.ToString();

		if (ReportFormat.ResolutionFailed(result.Resolution))
			return (ReportSeverity.Bad, $"{target} cannot be reached: the name was not resolved ({ReportFormat.Resolution(result.Resolution, result.Addresses.Count, null)}).");

		int connected = result.Attempts.Count(static attempt => attempt.Outcome is TcpAttemptOutcome.Connected);

		if (connected > 0)
		{
			TcpAttempt first = result.Attempts.First(static attempt => attempt.Outcome is TcpAttemptOutcome.Connected);

			if (connected == result.Attempts.Count)
			{
				return (ReportSeverity.Good, result.Attempts.Count == 1
					? $"{target} accepted a connection in {ReportFormat.Duration(first.Elapsed)}."
					: $"{target} accepted a connection at all {result.Attempts.Count.ToString(CultureInfo.InvariantCulture)} addresses.");
			}

			return (ReportSeverity.Warning, $"{target} accepted a connection at {connected.ToString(CultureInfo.InvariantCulture)} of {result.Attempts.Count.ToString(CultureInfo.InvariantCulture)} addresses.");
		}

		return (ReportSeverity.Bad, $"{target} cannot be reached: {ConnectFailureClause(result.Attempts)}.");
	}

	private static List<ReportLine> TcpTarget(TcpCheckResult result)
	{
		List<ReportLine> lines = [new("Target", result.Target.ToString())];

		lines.Add(new ReportLine(
			"Name lookup",
			ReportFormat.Resolution(result.Resolution, result.Addresses.Count, result.Resolution is NameResolution.Resolved ? result.ResolveElapsed : null),
			ReportFormat.ResolutionFailed(result.Resolution) ? ReportSeverity.Bad : ReportSeverity.Info));

		return lines;
	}

	private static List<ReportLine> TcpBanner(TcpBanner banner)
	{
		switch (banner.Outcome)
		{
			case TcpBannerOutcome.Received:
				string from = banner.Address is null ? string.Empty : " from " + ReportFormat.Address(banner.Address);
				List<ReportLine> lines = [new("Received", ReportFormat.Count(banner.Lines.Count, "line", "lines") + from)];

				for (int index = 0; index < banner.Lines.Count; index++)
					lines.Add(new ReportLine("Line " + (index + 1).ToString(CultureInfo.InvariantCulture), banner.Lines[index]));

				if (banner.Truncated)
					lines.Add(new ReportLine("More", "the server sent more; the rest was not read"));

				return lines;

			case TcpBannerOutcome.NotSent:
				return [new ReportLine("Received", "nothing in the time that was given: the server may wait for the client to speak first, as web servers do")];

			case TcpBannerOutcome.ClosedByServer:
				return [new ReportLine("Received", "nothing: the server closed the connection without sending anything", ReportSeverity.Warning)];

			default:
				return [new ReportLine("Received", banner.Outcome.ToString())];
		}
	}
}
