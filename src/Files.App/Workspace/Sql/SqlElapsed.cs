// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;

namespace Files.App.Workspace.Sql
{
	/// <summary>How long something took, in the words of the window: milliseconds under a second, seconds under a minute, minutes and seconds after that.</summary>
	internal static class SqlElapsed
	{
		public static string Format(TimeSpan elapsed)
			=> elapsed.TotalSeconds < 1
				? string.Format(CultureInfo.CurrentCulture, SqlTabText.Milliseconds, elapsed.TotalMilliseconds)
				: elapsed.TotalMinutes < 1
					? string.Format(CultureInfo.CurrentCulture, SqlTabText.Seconds, elapsed.TotalSeconds)
					: string.Format(CultureInfo.CurrentCulture, SqlTabText.Minutes, Math.Floor(elapsed.TotalMinutes), elapsed.Seconds);
	}
}
