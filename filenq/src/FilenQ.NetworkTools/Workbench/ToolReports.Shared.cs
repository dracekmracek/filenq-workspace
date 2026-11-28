// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using FilenQ.NetworkTools.Tls;

namespace FilenQ.NetworkTools.Workbench;

/// <summary>
/// Turns the results of the tools into reports (<see cref="ToolReport"/>). A report says what the result means in words a person who administers servers reads at a glance, and keeps every fact; it
/// does not hide a defect and does not call something good that is not. Every text that a server chose was made safe to show by the tool that read it, and a report adds no such text.
/// </summary>
public static partial class ToolReports
{
	/// <summary>A certificate with less than this left is a warning.</summary>
	internal static readonly TimeSpan ExpiryWarning = TimeSpan.FromDays(30);

	/// <summary>How many names of a certificate a report lists before it says how many more there are.</summary>
	internal const int ListedNames = 12;

	/// <summary>Why no address accepted a connection, as the end of a sentence.</summary>
	internal static string ConnectFailureClause(IReadOnlyList<TcpAttempt> attempts)
	{
		if (attempts.Count == 0)
			return "there was no address to try";

		TcpAttemptOutcome[] outcomes = [.. attempts.Where(static attempt => attempt.Outcome is not TcpAttemptOutcome.NotTried).Select(static attempt => attempt.Outcome).Distinct()];

		return outcomes switch
		{
			[] => "the time for the check was used up before an address was tried",
			[TcpAttemptOutcome.Refused] => "the connection was refused: nothing listens on the port, or a firewall rejects it",
			[TcpAttemptOutcome.TimedOut] => "nothing answered: a firewall may drop the packets, or the host is down",
			[TcpAttemptOutcome.Unreachable] => "there is no route to it from this computer",
			_ => "no address accepted a connection",
		};
	}

	internal static string ProtocolName(TlsProtocolVersion protocol)
		=> protocol switch
		{
			TlsProtocolVersion.Tls12 => "TLS 1.2",
			TlsProtocolVersion.Tls13 => "TLS 1.3",
			TlsProtocolVersion.Other => "a version of TLS that FilenQ does not offer",
			_ => "not negotiated",
		};

	/// <summary>One line for each defect that FilenQ's rules found in a certificate, with what it means.</summary>
	internal static List<ReportLine> ProblemLines(TlsCertificateProblems problems, string serverName, TlsCertificateInfo? leaf, DateTimeOffset inspectedAt)
	{
		List<ReportLine> lines = [];

		if (problems.HasFlag(TlsCertificateProblems.NotPresented))
			lines.Add(new ReportLine("Problem", "the server presented no certificate", ReportSeverity.Bad));

		if (problems.HasFlag(TlsCertificateProblems.UnknownAuthority))
			lines.Add(new ReportLine("Problem", "the certificate does not lead to an authority that this computer trusts: it is self-signed, or signed by an authority that is not known here", ReportSeverity.Bad));

		if (problems.HasFlag(TlsCertificateProblems.NameMismatch))
			lines.Add(new ReportLine("Problem", $"the certificate does not list the name {serverName}; only the names it lists count, not its common name", ReportSeverity.Bad));

		if (problems.HasFlag(TlsCertificateProblems.OutsideValidity))
		{
			string when = leaf is null
				? "the certificate has expired or is not valid yet"
				: leaf.NotAfter < inspectedAt
					? "the certificate expired on " + ReportFormat.Moment(leaf.NotAfter)
					: "the certificate is not valid until " + ReportFormat.Moment(leaf.NotBefore);

			lines.Add(new ReportLine("Problem", when, ReportSeverity.Bad));
		}

		if (problems.HasFlag(TlsCertificateProblems.Untrustworthy))
			lines.Add(new ReportLine("Problem", "another defect of the certificate or its chain: a signature that does not verify, a certificate that may not be used for a server, or a violated name constraint", ReportSeverity.Bad));

		if (problems.HasFlag(TlsCertificateProblems.NotPinned))
			lines.Add(new ReportLine("Problem", "only a pinned certificate is accepted, and this one is not pinned; its chain and names were not looked at", ReportSeverity.Bad));

		return lines;
	}

	/// <summary>The facts about the certificate of the server.</summary>
	internal static List<ReportLine> CertificateLines(TlsCertificateInfo certificate, DateTimeOffset inspectedAt, bool checkExpiry)
	{
		List<ReportLine> lines =
		[
			new("Subject", certificate.Subject),
			new("Issuer", certificate.Issuer),
			ValidityLine(certificate, inspectedAt, checkExpiry),
		];

		if (certificate.Names.Count > 0)
		{
			string[] shown = [.. certificate.Names.Take(ListedNames)];
			int more = certificate.NameCount - shown.Length;

			lines.Add(new ReportLine("Names", string.Join(", ", shown) + (more > 0 ? $" and {more.ToString(CultureInfo.InvariantCulture)} more" : string.Empty)));
		}
		else
		{
			lines.Add(new ReportLine("Names", "the certificate lists none", ReportSeverity.Warning));
		}

		lines.Add(new ReportLine("Key", KeyText(certificate)));
		lines.Add(new ReportLine("Signature", certificate.SignatureAlgorithm));
		lines.Add(new ReportLine("Serial number", certificate.SerialNumber));
		lines.Add(new ReportLine("Fingerprint (pin)", certificate.FingerprintSha256));
		lines.Add(new ReportLine("Fingerprint (hex)", certificate.FingerprintSha256Hex));

		if (certificate.KeyUsages.Count > 0)
			lines.Add(new ReportLine("Key usage", string.Join(", ", certificate.KeyUsages)));

		if (certificate.ExtendedKeyUsages.Count > 0)
			lines.Add(new ReportLine("Extended key usage", string.Join(", ", certificate.ExtendedKeyUsages)));

		lines.Add(new ReportLine("Role", RoleText(certificate)));

		return lines;
	}

	/// <summary>The facts about a certificate above the server's in the chain: who it is, who signed it, how long it is good for and how to tell it from another.</summary>
	internal static List<ReportLine> IssuerLines(TlsCertificateInfo certificate, DateTimeOffset inspectedAt)
		=> [
			new("Subject", certificate.Subject),
			new("Issuer", certificate.Issuer),
			ValidityLine(certificate, inspectedAt, checkExpiry: false),
			new("Key", KeyText(certificate)),
			new("Fingerprint (pin)", certificate.FingerprintSha256),
			new("Role", RoleText(certificate)),
		];

	private static ReportLine ValidityLine(TlsCertificateInfo certificate, DateTimeOffset inspectedAt, bool checkExpiry)
	{
		TimeSpan remaining = certificate.NotAfter - inspectedAt;
		string range = ReportFormat.Moment(certificate.NotBefore) + " to " + ReportFormat.Moment(certificate.NotAfter);

		if (inspectedAt < certificate.NotBefore)
			return new ReportLine("Valid", range + " (not valid yet)", ReportSeverity.Bad);

		if (remaining < TimeSpan.Zero)
			return new ReportLine("Valid", range + " (expired " + ReportFormat.Remaining(remaining) + ")", ReportSeverity.Bad);

		if (checkExpiry && remaining < ExpiryWarning)
			return new ReportLine("Valid", range + " (" + ReportFormat.Remaining(remaining) + ": it expires soon)", ReportSeverity.Warning);

		return new ReportLine("Valid", range + " (" + ReportFormat.Remaining(remaining) + ")");
	}

	private static string KeyText(TlsCertificateInfo certificate)
	{
		string size = certificate.PublicKeyBits is { } bits ? " " + bits.ToString(CultureInfo.InvariantCulture) + " bits" : string.Empty;
		string curve = certificate.Curve is { Length: > 0 } name ? " " + name : string.Empty;

		return certificate.PublicKeyAlgorithm + curve + size;
	}

	private static string RoleText(TlsCertificateInfo certificate)
	{
		string role = certificate.IsCertificateAuthority ? "certificate authority" : "not an authority";

		return certificate.IsSelfIssued ? role + ", self-issued" : role;
	}
}
