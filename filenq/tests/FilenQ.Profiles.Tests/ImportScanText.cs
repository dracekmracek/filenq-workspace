// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles.Import;

namespace FilenQ.Profiles.Tests;

internal static class ImportScanText
{
	/// <summary>Every text that a scan holds, joined: what a person would see of it, and what could carry a secret if one were read.</summary>
	public static string Of(ImportScan scan)
		=> string.Join(
			'\n',
			scan.Notes.Select(static n => n.Message)
				.Concat(scan.Candidates.SelectMany(static c => new[] { c.Name, c.Address, c.UserName, c.PrivateKeyPath, c.RemoteFolder, c.JumpHostName }
					.Concat(c.Notes.Select(static n => n.Message)))
				.Where(static text => text is not null)
				.Select(static text => text!)));
}
