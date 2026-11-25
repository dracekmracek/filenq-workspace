// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Connections.HostKeys;
using FilenQ.Profiles;
using FilenQ.Profiles.Import;

namespace FilenQ.Remote;

/// <summary>Where the hosts to import are read from.</summary>
public enum HostImportKind
{
	/// <summary>The client configuration of OpenSSH; without a path, the file <c>.ssh/config</c> of the home folder.</summary>
	OpenSshConfig = 0,

	/// <summary>The saved sessions of PuTTY in the registry of this computer (Windows).</summary>
	PuttyRegistry = 1,

	/// <summary>A <c>.reg</c> file that was exported from the saved sessions of PuTTY.</summary>
	PuttyRegFile = 2,

	/// <summary>The <c>WinSCP.ini</c> file of WinSCP.</summary>
	WinScpIni = 3,

	/// <summary>The saved sites of WinSCP in the registry of this computer (Windows).</summary>
	WinScpRegistry = 4,

	/// <summary>A <c>.reg</c> file that was exported from the saved sites of WinSCP.</summary>
	WinScpRegFile = 5,
}

/// <summary>What <see cref="HostImports.ApplyAsync"/> did.</summary>
/// <param name="Added">The profiles that were written, as the store holds them, in the order of the plan.</param>
/// <param name="Failure">
/// Why it stopped before the end of the plan: the store's own exception, or an <see cref="OperationCanceledException"/>. <see langword="null"/> when the whole plan was written. What was written before the
/// failure stays: every profile is valid by itself, and a later import finds it again as a duplicate.
/// </param>
public sealed record HostImportResult(ImmutableArray<HostProfile> Added, Exception? Failure)
{
	/// <summary>Whether every profile of the plan was written.</summary>
	public bool IsComplete => Failure is null;
}

/// <summary>
/// A plan was handed to <see cref="HostImports.ApplyAsync"/> without the agreement that it needs (<see cref="ImportPlan.RequiredConsent"/>). Nothing was written, not even the hosts of the plan that
/// need no agreement: the person agreed to a plan as a whole.
/// </summary>
public sealed class ImportConsentMissingException(ImportConsent missing)
	: InvalidOperationException($"The import needs an agreement that was not given ({missing}). Nothing was written.")
{
	/// <summary>What the plan needs and the caller did not give.</summary>
	public ImportConsent Missing { get; } = missing;
}

/// <summary>What the host keys of a <c>known_hosts</c> file would add for the hosts that were imported.</summary>
/// <param name="Plan">What would be trusted and what would not; <see langword="null"/> when the file cannot be read (it is missing, not accessible or too large).</param>
/// <param name="UnreadableLines">How many lines of the file were left out because they are not understood (a blank line and a comment are not counted).</param>
public sealed record HostKeyImportPreview(KnownHostsImportPlan? Plan, int UnreadableLines);
