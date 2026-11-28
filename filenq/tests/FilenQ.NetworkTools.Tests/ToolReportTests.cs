// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.NetworkTools.Workbench;

namespace FilenQ.NetworkTools.Tests;

/// <summary>How a report is written as text, on the screen and for the clipboard.</summary>
[TestClass]
public sealed class ToolReportTests
{
	private static ToolReport Report(params ReportSection[] sections)
		=> new(NetworkTool.Tcp, ReportSeverity.Good, "It works.", sections);

	[TestMethod]
	public void A_report_is_its_headline_and_then_every_section_with_its_lines()
	{
		ToolReport report = Report(
			new ReportSection("First", [new ReportLine("Label", "text"), new ReportLine(string.Empty, "continued")]),
			new ReportSection("Second", [new ReportLine("X", "y")]));

		Assert.AreEqual("It works.\n\nFirst\n  Label: text\n  continued\n\nSecond\n  X: y\n", report.ToText());
	}

	[TestMethod]
	public void A_report_without_sections_is_its_headline()
		=> Assert.AreEqual("It works.\n", Report().ToText());

	[TestMethod]
	public void The_text_of_a_report_has_line_feeds_and_no_carriage_returns()
	{
		ToolReport report = Report(new ReportSection("S", [new ReportLine("A", "b")]));

		Assert.IsFalse(report.ToText().Contains('\r'));
		Assert.IsFalse(report.ToCopyText().Contains('\r'));
	}

	[TestMethod]
	public void The_copy_has_the_replacement_of_a_line_and_the_screen_has_the_line()
	{
		ToolReport report = Report(new ReportSection("S", [new ReportLine("Cookie", "session=abc", ReportSeverity.Info, "***")]));

		Assert.AreEqual("It works.\n\nS\n  Cookie: session=abc\n", report.ToText());
		Assert.AreEqual("It works.\n\nS\n  Cookie: ***\n", report.ToCopyText());
	}

	[TestMethod]
	public void A_line_that_has_no_copy_text_is_the_same_in_the_copy()
	{
		ToolReport report = Report(new ReportSection("S", [new ReportLine("A", "b")]));

		Assert.AreEqual(report.ToText(), report.ToCopyText());
	}

	[TestMethod]
	public void An_empty_replacement_leaves_the_line_out_of_the_copy_and_not_off_the_screen()
	{
		ToolReport report = Report(new ReportSection("S", [new ReportLine("Keep", "1"), new ReportLine("Drop", "2", ReportSeverity.Info, string.Empty), new ReportLine("Also", "3")]));

		Assert.AreEqual("It works.\n\nS\n  Keep: 1\n  Drop: 2\n  Also: 3\n", report.ToText());
		Assert.AreEqual("It works.\n\nS\n  Keep: 1\n  Also: 3\n", report.ToCopyText());
	}

	[TestMethod]
	public void A_section_that_is_not_copied_is_in_full_on_the_screen_and_a_note_in_the_copy()
	{
		ToolReport report = Report(
			new ReportSection("Open", [new ReportLine("A", "b")]),
			new ReportSection("Body", [new ReportLine(string.Empty, "{\"token\":\"hunter2\"}")], NotCopied: true));

		Assert.AreEqual("It works.\n\nOpen\n  A: b\n\nBody\n  {\"token\":\"hunter2\"}\n", report.ToText());
		Assert.AreEqual("It works.\n\nOpen\n  A: b\n\nBody\n  " + ToolReport.NotCopiedNote + "\n", report.ToCopyText());
		Assert.DoesNotContain("hunter2", report.ToCopyText());
	}

	[TestMethod]
	public void The_note_in_the_place_of_a_section_says_how_to_copy_it_anyway()
	{
		Assert.Contains("Select the text", ToolReport.NotCopiedNote);
		Assert.Contains("secrets", ToolReport.NotCopiedNote);
	}
}
