// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using FilenQ.NetworkTools.Tls;

namespace FilenQ.NetworkTools.Workbench;

public static partial class ToolReports
{
	/// <summary>Writes what an inspection of a TLS server found.</summary>
	public static ToolReport Describe(TlsInspection inspection)
	{
		ArgumentNullException.ThrowIfNull(inspection);

		(ReportSeverity severity, string headline) = TlsHeadline(inspection);
		List<ReportSection> sections = [new("Target", TlsTarget(inspection))];

		if (inspection.Outcome is TlsInspectionOutcome.ConnectFailed && inspection.Attempts.Count > 0)
			sections.Add(new ReportSection("Connections", [.. inspection.Attempts.Select(ReportFormat.Attempt)]));

		if (inspection.Outcome is TlsInspectionOutcome.Completed or TlsInspectionOutcome.HandshakeFailed or TlsInspectionOutcome.TimedOut)
			sections.Add(new ReportSection("Connection", TlsConnection(inspection)));

		if (inspection.Outcome is TlsInspectionOutcome.Completed)
		{
			List<ReportLine> verdict = [new("FilenQ's rules", inspection.Accepted ? "the certificate is accepted" : "the certificate is not accepted", inspection.Accepted ? ReportSeverity.Good : ReportSeverity.Bad)];

			verdict.AddRange(ProblemLines(inspection.Problems, inspection.ServerName, inspection.Chain.Count > 0 ? inspection.Chain[0] : null, inspection.InspectedAt));
			sections.Add(new ReportSection("Verdict", verdict));

			for (int index = 0; index < inspection.Chain.Count; index++)
			{
				sections.Add(index == 0
					? new ReportSection("Certificate of the server", CertificateLines(inspection.Chain[0], inspection.InspectedAt, checkExpiry: true))
					: new ReportSection("Chain, certificate " + (index + 1).ToString(CultureInfo.InvariantCulture), IssuerLines(inspection.Chain[index], inspection.InspectedAt)));
			}
		}

		return new ToolReport(NetworkTool.Tls, severity, headline, sections);
	}

	private static (ReportSeverity Severity, string Headline) TlsHeadline(TlsInspection inspection)
	{
		string target = inspection.Target.ToString();

		switch (inspection.Outcome)
		{
			case TlsInspectionOutcome.ResolveFailed:
				return (ReportSeverity.Bad, $"{target} cannot be reached: the name was not resolved ({ReportFormat.Resolution(inspection.Resolution, -1, null)}).");

			case TlsInspectionOutcome.ConnectFailed:
				return (ReportSeverity.Bad, $"{target} cannot be reached: {ConnectFailureClause(inspection.Attempts)}.");

			case TlsInspectionOutcome.TimedOut:
				return (ReportSeverity.Bad, $"The TLS handshake with {target} did not complete in the time that was given.");

			case TlsInspectionOutcome.HandshakeFailed:
				string detail = string.IsNullOrEmpty(inspection.FailureDetail)
					? "the server does not speak TLS, offers no version or cipher that was offered to it, or hung up"
					: inspection.FailureDetail;

				return (ReportSeverity.Bad, $"The TLS handshake with {target} failed: {detail}.");

			default:
				return CompletedHeadline(inspection, target);
		}
	}

	private static (ReportSeverity Severity, string Headline) CompletedHeadline(TlsInspection inspection, string target)
	{
		if (!inspection.Accepted)
		{
			string why = inspection.Problems.HasFlag(TlsCertificateProblems.NotPresented)
				? "the server presented no certificate"
				: string.Join("; ", ProblemLines(inspection.Problems, inspection.ServerName, inspection.Chain.Count > 0 ? inspection.Chain[0] : null, inspection.InspectedAt).Select(static line => line.Text));

			return (ReportSeverity.Bad, $"{target}: FilenQ would not accept this certificate: {why}.");
		}

		string protocol = ProtocolName(inspection.Protocol);

		if (inspection.RemainingValidity is { } remaining && remaining < ExpiryWarning)
			return (ReportSeverity.Warning, $"{target} is accepted over {protocol}, but its certificate expires soon ({ReportFormat.Remaining(remaining)}).");

		string valid = inspection.RemainingValidity is { } left ? $"; the certificate has {ReportFormat.Remaining(left)}" : string.Empty;

		return (ReportSeverity.Good, $"{target} is accepted over {protocol}{valid}.");
	}

	private static List<ReportLine> TlsTarget(TlsInspection inspection)
	{
		List<ReportLine> lines =
		[
			new("Target", inspection.Target.ToString()),
			new("Server name", inspection.ServerName),
		];

		if (inspection.Resolution is not NameResolution.NotNeeded)
		{
			lines.Add(new ReportLine(
				"Name lookup",
				ReportFormat.Resolution(inspection.Resolution, -1, null),
				ReportFormat.ResolutionFailed(inspection.Resolution) ? ReportSeverity.Bad : ReportSeverity.Info));
		}

		return lines;
	}

	private static List<ReportLine> TlsConnection(TlsInspection inspection)
	{
		List<ReportLine> lines = [];

		if (inspection.Address is not null)
			lines.Add(new ReportLine("Address", ReportFormat.Address(inspection.Address)));

		lines.Add(new ReportLine("Connect", ReportFormat.Duration(inspection.ConnectElapsed)));

		if (inspection.Outcome is TlsInspectionOutcome.Completed)
		{
			lines.Add(new ReportLine("Handshake", ReportFormat.Duration(inspection.HandshakeElapsed)));
			lines.Add(new ReportLine("Protocol", ProtocolName(inspection.Protocol)));
			lines.Add(new ReportLine("Cipher suite", inspection.CipherSuite ?? "not reported"));
			lines.Add(new ReportLine("Application protocol", inspection.ApplicationProtocol ?? "none chosen"));
		}
		else if (!string.IsNullOrEmpty(inspection.FailureDetail))
		{
			lines.Add(new ReportLine("Failure", inspection.FailureDetail, ReportSeverity.Bad));
		}

		return lines;
	}
}
