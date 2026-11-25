// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using FilenQ.Profiles.Endpoints;

namespace FilenQ.Profiles.Import;

/// <summary>A profile that an import would add, with the candidate that it comes from.</summary>
/// <param name="Candidate">The host as the other program has it.</param>
/// <param name="Profile">The profile, ready for <see cref="Storage.ProfileStore.AddAsync"/>: valid on its own, with its own new identity.</param>
/// <param name="PulledIn"><see langword="true"/> when the person did not choose this host and it is added because a chosen host goes through it (ProxyJump).</param>
public sealed record PlannedProfile(ImportCandidate Candidate, HostProfile Profile, bool PulledIn);

/// <summary>A candidate that an import does not add, and why.</summary>
public sealed record ImportSkip(ImportCandidate Candidate, string Reason);

/// <summary>What an import would do. Nothing has been written when a plan exists.</summary>
/// <param name="Profiles">The profiles to add, in the order to add them: a host that others go through comes before them.</param>
/// <param name="Skipped">The chosen hosts that are not added, with the reason.</param>
/// <param name="Problems">What would keep the profiles from being written together (the set would break a rule of the store); empty when they can be added.</param>
public sealed record ImportPlan(ImmutableArray<PlannedProfile> Profiles, ImmutableArray<ImportSkip> Skipped, ImmutableArray<ProfileProblem> Problems)
{
	public static ImportPlan Empty { get; } = new([], [], []);

	/// <summary>The profiles of the plan that have an FTP login without encryption: its password and every file would cross the network as they are.</summary>
	public ImmutableArray<PlannedProfile> PlainFtpProfiles
		=> Profiles.IsDefaultOrEmpty
			? []
			: [.. Profiles.Where(static planned => planned.Profile.Endpoints.OfType<FtpEndpoint>().Any(static login => login.Security == FtpSecurity.None))];

	/// <summary>What a person has to agree to before this plan is written. A caller that writes it without that agreement is refused.</summary>
	public ImportConsent RequiredConsent
		=> PlainFtpProfiles.IsEmpty ? ImportConsent.None : ImportConsent.PlainFtp;
}

/// <summary>
/// Decides what importing hosts from another program adds: which of the chosen hosts are new, what each profile is called, in which order they are written and what the jump hosts refer to.
/// It writes nothing and asks nothing; <see cref="Storage.ProfileStore"/> checks every profile again when it is added.
/// </summary>
public static class ImportPlanner
{
	/// <summary>The label that every imported host gets, so that they can be looked at together and put in order.</summary>
	public const string ImportedLabel = "imported";

	/// <summary>The names that the other program shows are used as the names of the profiles; a name that is taken gets a number, as in <c>web (2)</c>.</summary>
	/// <param name="chosen">The candidates that the person wants.</param>
	/// <param name="available">Every candidate that the source offered; the hosts that a chosen host goes through are looked for here.</param>
	/// <param name="existing">The profiles that the store holds.</param>
	/// <param name="importedFrom">Where the hosts come from, for the notes of the profiles (a path or the name of a program).</param>
	public static ImportPlan Plan(IReadOnlyList<ImportCandidate> chosen, IReadOnlyList<ImportCandidate> available, ImmutableArray<HostProfile> existing, string importedFrom)
	{
		ArgumentNullException.ThrowIfNull(chosen);
		ArgumentNullException.ThrowIfNull(available);
		ArgumentException.ThrowIfNullOrEmpty(importedFrom);

		if (chosen.Count == 0)
			return ImportPlan.Empty;

		// The name that a candidate goes through is a name in the list of its own source: two sources may both have a "web".
		Dictionary<(ImportSource Source, string Name), ImportCandidate> byName = [];

		foreach (ImportCandidate candidate in available)
			_ = byName.TryAdd((candidate.Source, candidate.Name), candidate);

		foreach (ImportCandidate candidate in chosen)
			_ = byName.TryAdd((candidate.Source, candidate.Name), candidate);

		HashSet<ImportCandidate> chosenSet = [.. chosen];
		List<ImportCandidate> ordered = OrderByJumpHosts(chosen, byName);

		HashSet<string> takenNames = new(existing.Select(static profile => profile.Name), StringComparer.OrdinalIgnoreCase);
		List<HostProfile> all = [.. existing];
		Dictionary<(ImportSource Source, string Name), EndpointRef> endpointOf = [];
		ImmutableArray<PlannedProfile>.Builder planned = ImmutableArray.CreateBuilder<PlannedProfile>();
		ImmutableArray<ImportSkip>.Builder skipped = ImmutableArray.CreateBuilder<ImportSkip>();

		foreach (ImportCandidate candidate in ordered)
		{
			if (!HostAddress.TryNormalize(candidate.Address, out string? address, out string? addressProblem))
			{
				skipped.Add(new ImportSkip(candidate, $"The address \"{candidate.Address}\" is not valid: {addressProblem}"));
				continue;
			}

			int port = candidate.Port ?? DefaultPort(candidate);
			string? userName = string.IsNullOrWhiteSpace(candidate.UserName) ? null : candidate.UserName.Trim();

			if (FindSameLogin(all, address, candidate.Protocol, port, userName) is { } duplicate)
			{
				if (candidate.Protocol == ImportProtocol.Ssh && duplicate.Endpoints.OfType<SshEndpoint>().FirstOrDefault(endpoint => endpoint.Port == port && endpoint.Host is null && SameUser(endpoint.UserName, userName)) is { } sameEndpoint)
					endpointOf.TryAdd((candidate.Source, candidate.Name), new EndpointRef(duplicate.Id, sameEndpoint.Id));

				skipped.Add(new ImportSkip(candidate, $"The same login is already in the list as \"{duplicate.Name}\"."));
				continue;
			}

			List<ImportNote> notes = [.. candidate.Notes];
			EndpointRef? jump = null;

			if (candidate.JumpHostName is { } jumpName && candidate.Protocol == ImportProtocol.Ssh)
			{
				if (endpointOf.TryGetValue((candidate.Source, jumpName), out EndpointRef reference))
					jump = reference;
				else
					notes.Add(new ImportNote(ImportNoteKind.Warning, $"It goes through \"{jumpName}\" in the other program, which is not in this import: it was not set here, so the host will be reached directly."));
			}

			Guid profileId = HostProfile.NewId();
			ProfileEndpoint endpoint = BuildEndpoint(candidate, port, userName, jump);
			HostProfile profile = ProfileValidator.Normalize(new HostProfile
			{
				Id = profileId,
				Name = UniqueName(candidate.Name, address, takenNames),
				Address = address,
				Labels = [ImportedLabel],
				Notes = BuildNotes(importedFrom, candidate.Source, notes),
				Endpoints = [endpoint],
			});

			ImmutableArray<ProfileProblem> problems = ProfileValidator.Validate(profile);

			if (problems.Length > 0)
			{
				skipped.Add(new ImportSkip(candidate, $"It cannot be saved: {problems[0].Message}"));
				continue;
			}

			_ = takenNames.Add(profile.Name);
			all.Add(profile);

			if (candidate.Protocol == ImportProtocol.Ssh)
				_ = endpointOf.TryAdd((candidate.Source, candidate.Name), new EndpointRef(profileId, endpoint.Id));

			planned.Add(new PlannedProfile(candidate, profile, PulledIn: !chosenSet.Contains(candidate)));
		}

		ImmutableArray<ProfileProblem> setProblems = planned.Count == 0 ? [] : ProfileValidator.ValidateSet(all);

		return new ImportPlan(planned.ToImmutable(), skipped.ToImmutable(), setProblems);
	}

	/// <summary>The chosen candidates with the ones that they go through added, each after the host it goes through. A loop is not followed: its candidates stay in the order they came.</summary>
	private static List<ImportCandidate> OrderByJumpHosts(IReadOnlyList<ImportCandidate> chosen, Dictionary<(ImportSource Source, string Name), ImportCandidate> byName)
	{
		List<ImportCandidate> ordered = [];
		HashSet<ImportCandidate> done = [];
		HashSet<ImportCandidate> visiting = [];

		foreach (ImportCandidate candidate in chosen)
			Visit(candidate);

		return ordered;

		void Visit(ImportCandidate candidate)
		{
			if (done.Contains(candidate) || !visiting.Add(candidate))
				return;

			if (candidate.Protocol == ImportProtocol.Ssh && candidate.JumpHostName is { } jumpName && byName.TryGetValue((candidate.Source, jumpName), out ImportCandidate? jumpHost))
				Visit(jumpHost);

			_ = visiting.Remove(candidate);

			if (done.Add(candidate))
				ordered.Add(candidate);
		}
	}

	private static int DefaultPort(ImportCandidate candidate)
		=> candidate.Protocol == ImportProtocol.Ssh ? 22 : candidate.FtpSecurity == FtpSecurity.ImplicitTls ? 990 : 21;

	private static ProfileEndpoint BuildEndpoint(ImportCandidate candidate, int port, string? userName, EndpointRef? jump)
		=> candidate.Protocol == ImportProtocol.Ssh
			? new SshEndpoint
			{
				Id = HostProfile.NewId(),
				Port = port,
				UserName = userName,
				Authentication = candidate.Authentication,
				PrivateKeyPath = candidate.Authentication == SshAuthMethod.PrivateKey ? candidate.PrivateKeyPath : null,
				DefaultRemoteFolder = candidate.RemoteFolder,
				JumpHost = jump,
			}
			: new FtpEndpoint
			{
				Id = HostProfile.NewId(),
				Port = port,
				UserName = userName,
				Security = candidate.FtpSecurity,
				DefaultRemoteFolder = candidate.RemoteFolder,
			};

	/// <summary>The profile that already has this login: the same address, a login of the same kind on the same port with the same user name.</summary>
	private static HostProfile? FindSameLogin(IReadOnlyList<HostProfile> profiles, string address, ImportProtocol protocol, int port, string? userName)
	{
		foreach (HostProfile profile in profiles)
		{
			if (!string.Equals(profile.Address, address, StringComparison.Ordinal) || profile.Endpoints.IsDefault)
				continue;

			foreach (ProfileEndpoint endpoint in profile.Endpoints)
			{
				bool sameKind = protocol == ImportProtocol.Ssh ? endpoint is SshEndpoint : endpoint is FtpEndpoint;

				if (sameKind && endpoint.Port == port && endpoint.Host is null && SameUser(endpoint.UserName, userName))
					return profile;
			}
		}

		return null;
	}

	private static bool SameUser(string? left, string? right)
		=> string.Equals(string.IsNullOrWhiteSpace(left) ? null : left.Trim(), right, StringComparison.Ordinal);

	/// <summary>The name as the other program shows it, shortened to what a profile takes, and numbered when it is taken (the comparison ignores case, as the store does).</summary>
	private static string UniqueName(string name, string address, HashSet<string> taken)
	{
		string baseName = string.IsNullOrWhiteSpace(name) ? address : name.Trim();

		baseName = string.Concat(baseName.Where(static c => !char.IsControl(c))).Trim();

		if (baseName.Length == 0)
			baseName = address;

		if (baseName.Length > ProfileLimits.MaxNameLength)
			baseName = baseName[..ProfileLimits.MaxNameLength].TrimEnd();

		if (!taken.Contains(baseName))
			return baseName;

		for (int number = 2; ; number++)
		{
			string suffix = string.Create(CultureInfo.InvariantCulture, $" ({number})");
			string room = baseName.Length + suffix.Length > ProfileLimits.MaxNameLength ? baseName[..(ProfileLimits.MaxNameLength - suffix.Length)].TrimEnd() : baseName;
			string candidate = room + suffix;

			if (!taken.Contains(candidate))
				return candidate;
		}
	}

	private static string BuildNotes(string importedFrom, ImportSource source, List<ImportNote> notes)
	{
		StringBuilder text = new();
		_ = text.Append(CultureInfo.InvariantCulture, $"Imported from {SourceName(source)}: {Printable(importedFrom)}.");

		foreach (ImportNote note in notes.Where(static note => note.Kind == ImportNoteKind.Warning))
		{
			string message = Printable(note.Message);

			if (text.Length + message.Length + 4 > ProfileLimits.MaxNotesLength)
			{
				_ = text.Append("\n- …");
				break;
			}

			_ = text.Append("\n- ").Append(message);
		}

		return text.ToString();
	}

	/// <summary>The text of a file that someone else wrote is not trusted to hold only what a note may: a control character becomes a question mark.</summary>
	private static string Printable(string text)
		=> string.Concat(text.Select(static c => char.IsControl(c) ? '?' : c));

	private static string SourceName(ImportSource source)
		=> source switch
		{
			ImportSource.OpenSshConfig => "the OpenSSH configuration",
			ImportSource.PuTTY => "PuTTY",
			ImportSource.WinScp => "WinSCP",
			_ => "another program",
		};
}
