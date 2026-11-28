// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;

namespace FilenQ.NetworkTools.Workbench;

/// <summary>The tools that the workbench runs.</summary>
public enum NetworkTool
{
	/// <summary>Whether a port accepts a connection (<see cref="TcpChecker"/>).</summary>
	Tcp = 0,

	/// <summary>The handshake and the certificate of a TLS server (<see cref="Tls.TlsInspector"/>).</summary>
	Tls,

	/// <summary>One HTTP request and its answer, with the redirects (<see cref="Http.HttpProbe"/>).</summary>
	Http,

	/// <summary>One DNS question (<see cref="Dns.DnsClient"/>).</summary>
	Dns,
}

/// <summary>How a person should read a line, or a whole report.</summary>
public enum ReportSeverity
{
	/// <summary>A fact that is neither good nor bad.</summary>
	Info = 0,

	/// <summary>The thing works, or is as it should be.</summary>
	Good,

	/// <summary>The thing works, but something about it deserves a look (a certificate that expires soon, a name that does not exist, a client error).</summary>
	Warning,

	/// <summary>The thing does not work.</summary>
	Bad,
}

/// <summary>One fact of a report: a label and what it is.</summary>
/// <param name="Label">What the line is about (<c>Address</c>, <c>Protocol</c>, <c>93.184.216.34</c>); may be empty for a line that continues the one before it.</param>
/// <param name="Text">What it is, as it is shown.</param>
/// <param name="Severity">How to read it.</param>
/// <param name="CopyText">What stands in the copy of the report instead of <paramref name="Text"/> (a value that may be a secret, replaced); <see langword="null"/> when the copy says the same, and an empty text leaves the line out of the copy.</param>
public sealed record ReportLine(string Label, string Text, ReportSeverity Severity = ReportSeverity.Info, string? CopyText = null);

/// <summary>A group of lines of a report under a title.</summary>
/// <param name="Title">The title.</param>
/// <param name="Lines">The lines, in the order they are shown.</param>
/// <param name="NotCopied">True for a section that may hold what a person would not want on the clipboard (the body of an answer): the copy of the report has its title and a note, not its lines.</param>
public sealed record ReportSection(string Title, IReadOnlyList<ReportLine> Lines, bool NotCopied = false);

/// <summary>
/// What a tool found, written for a person: how to read it as a whole (<see cref="Severity"/> and <see cref="Headline"/>) and the facts in sections. It is built from a result and holds nothing else, so
/// it can be shown, and copied, without the tool that made it.
/// </summary>
/// <param name="Tool">The tool that found it.</param>
/// <param name="Severity">How to read the result as a whole.</param>
/// <param name="Headline">One sentence that says it.</param>
/// <param name="Sections">The facts.</param>
public sealed record ToolReport(NetworkTool Tool, ReportSeverity Severity, string Headline, IReadOnlyList<ReportSection> Sections)
{
	/// <summary>What the copy of a report says in place of a section that is not copied.</summary>
	public const string NotCopiedNote = "Not copied: it may hold secrets. Select the text in the window to copy it.";

	/// <summary>The report as plain text, to be shown: every line as it was found.</summary>
	public string ToText()
		=> Write(copy: false);

	/// <summary>The report as plain text for the clipboard: values that may be secrets are replaced, and a section that is marked is left out.</summary>
	public string ToCopyText()
		=> Write(copy: true);

	private string Write(bool copy)
	{
		StringBuilder text = new();

		_ = text.Append(Headline).Append('\n');

		foreach (ReportSection section in Sections)
		{
			_ = text.Append('\n').Append(section.Title).Append('\n');

			if (copy && section.NotCopied)
			{
				_ = text.Append("  ").Append(NotCopiedNote).Append('\n');

				continue;
			}

			foreach (ReportLine line in section.Lines)
			{
				string value = copy ? line.CopyText ?? line.Text : line.Text;

				if (copy && line.CopyText is { Length: 0 })
					continue;

				_ = text.Append("  ");

				if (line.Label.Length > 0)
					_ = text.Append(line.Label).Append(": ");

				_ = text.Append(value).Append('\n');
			}
		}

		return text.ToString();
	}
}
