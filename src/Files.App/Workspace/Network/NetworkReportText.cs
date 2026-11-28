// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.NetworkTools.Workbench;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using System.Text;

namespace Files.App.Workspace.Network
{
	/// <summary>
	/// Draws the sections of a <see cref="ToolReport"/> into a text block, in the order and with the words of <see cref="ToolReport.ToText"/>, with the lines that say good, bad or worth a look in
	/// the colors that the rest of the program uses for them. The headline is not drawn here: the page shows it in an info bar above the text.
	/// </summary>
	internal static class NetworkReportText
	{
		/// <summary>The colors of a report: what a line that says good, worth a look or bad is drawn in, and what a label and a hint are drawn in. A line that says nothing takes the color of the text block.</summary>
		/// <param name="Good">A line that says that something works.</param>
		/// <param name="Warning">A line that is worth a look.</param>
		/// <param name="Bad">A line that says that something does not work.</param>
		/// <param name="Hint">A label, and the sentence that is shown when there is no report.</param>
		internal sealed record Brushes(Brush Good, Brush Warning, Brush Bad, Brush Hint);

		/// <summary>Replaces what the text block shows with the sections of <paramref name="report"/>.</summary>
		public static void Fill(TextBlock target, ToolReport report, Brushes brushes)
		{
			var inlines = target.Inlines;
			inlines.Clear();

			var firstSection = true;

			foreach (var section in report.Sections)
			{
				if (!firstSection)
					inlines.Add(new LineBreak());

				firstSection = false;
				inlines.Add(new Run { Text = section.Title, FontWeight = FontWeights.SemiBold });

				if (section.NotCopied)
				{
					// What the body of an answer holds can be long and is not a list of facts: one run, so that it is laid out and selected as one text.
					var text = new StringBuilder();

					foreach (var line in section.Lines)
						text.Append("\n  ").Append(line.Text);

					inlines.Add(new Run { Text = text.ToString() });
					continue;
				}

				foreach (var line in section.Lines)
				{
					inlines.Add(new LineBreak());
					AddLine(inlines, line, brushes);
				}
			}
		}

		/// <summary>Replaces what the text block shows with <paramref name="text"/>, in the color of a hint.</summary>
		public static void FillWithHint(TextBlock target, string text, Brushes brushes)
		{
			target.Inlines.Clear();
			target.Inlines.Add(Of(text, brushes.Hint));
		}

		/// <summary>Takes everything out of the text block.</summary>
		public static void Clear(TextBlock target)
			=> target.Inlines.Clear();

		private static void AddLine(InlineCollection inlines, ReportLine line, Brushes brushes)
		{
			if (line.Label.Length > 0)
				inlines.Add(Of("  " + line.Label + ": ", brushes.Hint));
			else
				inlines.Add(Of("  ", null));

			inlines.Add(Of(line.Text, SeverityBrush(line.Severity, brushes)));
		}

		private static Run Of(string text, Brush? foreground)
		{
			var run = new Run { Text = text };

			// A run without a brush of its own takes the color of the text block; a null brush would draw nothing.
			if (foreground is not null)
				run.Foreground = foreground;

			return run;
		}

		private static Brush? SeverityBrush(ReportSeverity severity, Brushes brushes)
			=> severity switch
			{
				ReportSeverity.Good => brushes.Good,
				ReportSeverity.Warning => brushes.Warning,
				ReportSeverity.Bad => brushes.Bad,
				_ => null,
			};
	}
}
