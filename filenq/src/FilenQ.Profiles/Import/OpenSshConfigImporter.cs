// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using FilenQ.Profiles.Endpoints;

namespace FilenQ.Profiles.Import;

/// <summary>
/// Reads the client configuration of OpenSSH (<c>~/.ssh/config</c> and the files that it includes) and offers the hosts that it names as hosts to import: the names of its <c>Host</c> lines that have no
/// wildcard, each with what the configuration gives that name (<c>HostName</c>, <c>User</c>, <c>Port</c>, the first <c>IdentityFile</c>, <c>ProxyJump</c> to another of the hosts).
/// </summary>
/// <remarks>
/// <para>
/// What the configuration says is worked out as <c>ssh -G name</c> works it out, and the tests compare the two on the same files. What it does not say is not guessed: a setting that FilenQ does not
/// do (<c>ProxyCommand</c>, port forwards, a <c>Match</c> condition that needs a connection, old algorithms that a server may still need) is left out and said so in the notes of the host, and
/// nothing in the file weakens a connection (a configuration that turns the checking of host keys off is not followed). The file is only read: nothing is written to it, nothing is executed, no
/// connection is made and no key file is opened.
/// </para>
/// </remarks>
/// <param name="files">Where the files are read from.</param>
/// <param name="homeFolder">The home folder of the person: what <c>~</c> stands for, and the folder <c>.ssh</c> that relative <c>Include</c> paths refer to.</param>
/// <param name="localUserName">The name of the account on this computer, which a configuration without <c>User</c> uses for a login (it is not written to the host: FilenQ asks).</param>
public sealed class OpenSshConfigImporter(IImportFileSystem files, string homeFolder, string localUserName)
{
	/// <summary>The most host names that one configuration is taken to offer.</summary>
	public const int MaxAliases = 2_000;

	/// <summary>The usual place of the configuration of a person.</summary>
	public static string DefaultConfigPath(string homeFolder)
		=> Path.Combine(homeFolder, ".ssh", "config");

	/// <summary>Reads the configuration at <paramref name="path"/>. A configuration that is not there is no failure: the scan is empty and says so.</summary>
	public ImportScan ScanFile(string path)
	{
		ArgumentException.ThrowIfNullOrEmpty(path);

		SshConfigParser parser = new(files, homeFolder);
		SshConfigDocument? root = parser.ReadFile(path);

		return root is null
			? new ImportScan([], [new ImportNote(ImportNoteKind.Information, $"{path} does not exist or cannot be read.")])
			: Scan(root, parser.Notes);
	}

	/// <summary>Reads configuration text that was got elsewhere. <paramref name="path"/> is the name that its notes and its relative includes refer to.</summary>
	public ImportScan ScanText(string path, string text)
	{
		ArgumentException.ThrowIfNullOrEmpty(path);
		ArgumentNullException.ThrowIfNull(text);

		SshConfigParser parser = new(files, homeFolder);

		return Scan(parser.Parse(path, text, depth: 0), parser.Notes);
	}

	private ImportScan Scan(SshConfigDocument root, ImmutableArray<ImportNote> readNotes)
	{
		List<ImportNote> scanNotes = [.. readNotes];
		ImmutableArray<string> aliases = SshConfigResolver.LiteralAliases(root);

		if (aliases.Length > MaxAliases)
		{
			scanNotes.Add(new ImportNote(ImportNoteKind.Warning, string.Create(CultureInfo.InvariantCulture, $"The configuration names {aliases.Length} hosts; the first {MaxAliases} are offered.")));
			aliases = aliases[..MaxAliases];
		}

		List<(string Alias, ImportCandidate Candidate, string? ProxyJump)> built = [];
		HashSet<(string Path, int Line)> skippedMatches = [];

		foreach (string alias in aliases)
		{
			ResolvedSshHost resolved = SshConfigResolver.Resolve(root, alias);

			foreach (MatchStatement match in resolved.SkippedMatches)
			{
				if (skippedMatches.Add((match.Path, match.Line)))
					scanNotes.Add(new ImportNote(ImportNoteKind.Warning, string.Create(CultureInfo.InvariantCulture, $"The settings after the Match at line {match.Line} of {match.Path} were not used: only \"Match all\" is understood here, the other conditions need a connection.")));
			}

			if (!resolved.NamedByHostLine)
			{
				scanNotes.Add(new ImportNote(ImportNoteKind.Information, $"\"{alias}\" is named on a line that is never read (it stands in a file that only another host includes), so it is not a host."));
				continue;
			}

			if (TryBuild(resolved, out ImportCandidate? candidate, out string? problem, out string? proxyJump))
				built.Add((alias, candidate, proxyJump));
			else
				scanNotes.Add(new ImportNote(ImportNoteKind.Warning, $"\"{alias}\" was left out: {problem}"));
		}

		return new ImportScan(ResolveJumpHosts(built), [.. scanNotes]);
	}

	private bool TryBuild(ResolvedSshHost host, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ImportCandidate? candidate, [System.Diagnostics.CodeAnalysis.NotNullWhen(false)] out string? problem, out string? proxyJump)
	{
		candidate = null;
		proxyJump = null;
		List<ImportNote> notes = [];

		// The address: HostName, in which %h is the name that was typed, or else that name itself.
		string configuredName = host.First("hostname") ?? host.Alias;

		if (!TryExpand(configuredName, token => token == 'h' ? host.Alias : null, out string? hostName))
		{
			problem = $"HostName \"{configuredName}\" uses a % sequence that OpenSSH does not accept there (only %h and %%).";

			return false;
		}

		if (!HostAddress.TryNormalize(hostName, out string? address, out string? addressProblem))
		{
			problem = $"\"{hostName}\" is not an address that FilenQ can use ({addressProblem}).";

			return false;
		}

		int? port = null;

		if (host.First("port") is { } portText)
		{
			if (int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) && parsed is >= 1 and <= 65535)
				port = parsed;
			else
				notes.Add(new ImportNote(ImportNoteKind.Warning, $"The port \"{portText}\" is not a number from 1 to 65535 and was not used; the usual port 22 stands."));
		}

		string? user = host.First("user");

		if (user is { Length: > ProfileLimits.MaxUserNameLength })
		{
			notes.Add(new ImportNote(ImportNoteKind.Warning, "The user name is longer than FilenQ takes and was not used."));
			user = null;
		}

		(SshAuthMethod authentication, string? keyPath) = ChooseAuthentication(host, address, port ?? 22, user, notes);

		proxyJump = host.First("proxyjump");

		if (proxyJump is not null && proxyJump.Equals("none", StringComparison.OrdinalIgnoreCase))
			proxyJump = null;

		AddNotesAboutWhatIsNotImported(host, notes);

		candidate = new ImportCandidate
		{
			Source = ImportSource.OpenSshConfig,
			Name = host.Alias,
			Address = address,
			Protocol = ImportProtocol.Ssh,
			Port = port,
			UserName = user,
			Authentication = authentication,
			PrivateKeyPath = keyPath,
			Notes = [.. notes],
		};
		problem = null;

		return true;
	}

	private (SshAuthMethod Authentication, string? KeyPath) ChooseAuthentication(ResolvedSshHost host, string address, int port, string? user, List<ImportNote> notes)
	{
		string? remoteUser = user ?? localUserName;
		List<string> keys = [];

		foreach (string identity in host.IdentityFiles)
		{
			if (TryResolveKeyPath(identity, host.Alias, address, port, remoteUser, out string? path))
			{
				keys.Add(path);
			}
			else
			{
				notes.Add(new ImportNote(ImportNoteKind.Warning, $"The key file \"{identity}\" was not used: its path has a ${{variable}}, a % sequence that cannot be filled in here, or no folder."));
			}
		}

		if (keys.Count > 1)
			notes.Add(new ImportNote(ImportNoteKind.Information, $"A host has one key file here; the first of the {keys.Count} that the configuration lists is used and the others are not: {string.Join(", ", keys.Skip(1))}."));

		// The first method that the configuration prefers and that FilenQ has decides; without a preference, a key file that is named is used and, without one, the agent.
		string? preferred = host.First("preferredauthentications")?.Split(',').Select(static name => name.Trim().ToLowerInvariant()).FirstOrDefault(static name => name is "publickey" or "password" or "keyboard-interactive");

		switch (preferred)
		{
			case "password":
				return (SshAuthMethod.Password, null);

			case "keyboard-interactive":
				return (SshAuthMethod.KeyboardInteractive, null);

			default:
				if (keys.Count > 0)
				{
					// A public key file is how ssh names the key that an agent holds (a password manager's agent, for one): the login asks the agent for that key.
					if (keys[0].EndsWith(".pub", StringComparison.OrdinalIgnoreCase))
					{
						notes.Add(new ImportNote(ImportNoteKind.Information, "The key file is a public key, which is how ssh names a key that an agent holds: the login uses the agent and asks it for that key."));

						return (SshAuthMethod.Agent, keys[0]);
					}

					return (SshAuthMethod.PrivateKey, keys[0]);
				}

				notes.Add(new ImportNote(ImportNoteKind.Information, "The configuration names no key file, so the login uses the keys of the agent; change it in the host if it should use a key file or a password."));

				return (SshAuthMethod.Agent, null);
		}
	}

	/// <summary>A key path as OpenSSH reads it: <c>~</c> and the sequences <c>%d %h %n %p %r %u %%</c> are filled in; what cannot be (a variable, another sequence, a path that is not absolute) leaves no path.</summary>
	private bool TryResolveKeyPath(string identity, string alias, string address, int port, string remoteUser, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? path)
	{
		path = null;

		if (identity.Contains("${", StringComparison.Ordinal))
			return false;

		bool expanded = TryExpand(
			identity,
			token => token switch
			{
				'd' => homeFolder,
				'h' => address,
				'n' => alias,
				'p' => port.ToString(CultureInfo.InvariantCulture),
				'r' => remoteUser,
				'u' => localUserName,
				_ => null,
			},
			out string? text);

		if (!expanded || text is null)
			return false;

		text = SshConfigPaths.ExpandHome(text, homeFolder);

		// A path that starts at the home folder (written as ~ or %d, with the slashes of a configuration that was written on another system after it) is written with the separators of the
		// platform all through; any other path stays as the person wrote it.
		if (text.StartsWith(homeFolder, StringComparison.Ordinal))
			text = SshConfigPaths.ToPlatformSeparators(text);

		if (!Path.IsPathRooted(text) || text.Length > ProfileLimits.MaxPathLength)
			return false;

		path = text;

		return true;
	}

	/// <summary>Fills in the <c>%x</c> sequences of a text. <see langword="false"/> when one is unknown or incomplete.</summary>
	private static bool TryExpand(string text, Func<char, string?> value, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? expanded)
	{
		expanded = null;

		if (!text.Contains('%', StringComparison.Ordinal))
		{
			expanded = text;

			return true;
		}

		StringBuilder result = new();

		for (int index = 0; index < text.Length; index++)
		{
			char c = text[index];

			if (c != '%')
			{
				_ = result.Append(c);
				continue;
			}

			if (++index >= text.Length)
				return false;

			if (text[index] == '%')
			{
				_ = result.Append('%');
				continue;
			}

			if (value(text[index]) is not { } replacement)
				return false;

			_ = result.Append(replacement);
		}

		expanded = result.ToString();

		return true;
	}

	private static void AddNotesAboutWhatIsNotImported(ResolvedSshHost host, List<ImportNote> notes)
	{
		if (host.First("proxycommand") is { } command && !command.Equals("none", StringComparison.OrdinalIgnoreCase))
			notes.Add(new ImportNote(ImportNoteKind.Warning, "ProxyCommand is not imported: FilenQ runs no command to reach a host. The host will not be reached the way it is with ssh."));

		if (host.First("identityagent") is { } agent && !agent.Equals("SSH_AUTH_SOCK", StringComparison.Ordinal))
			notes.Add(new ImportNote(ImportNoteKind.Information, "IdentityAgent is not imported: FilenQ asks the agent of the system (the OpenSSH agent of Windows, or the one that SSH_AUTH_SOCK names)."));

		if (host.Has("localforward") || host.Has("remoteforward") || host.Has("dynamicforward"))
			notes.Add(new ImportNote(ImportNoteKind.Information, "Port forwards (LocalForward, RemoteForward, DynamicForward) are not imported."));

		string[] legacy = [.. LegacyAlgorithmKeywords.Where(keyword => HasLegacyAlgorithm(host.First(keyword)))];

		if (legacy.Length > 0)
			notes.Add(new ImportNote(ImportNoteKind.Warning, $"The configuration asks for old algorithms ({string.Join(", ", legacy)}). They are not turned on: a server that needs them is allowed per host in FilenQ, on purpose."));

		if (host.First("stricthostkeychecking") is { } strict && strict.ToLowerInvariant() is "no" or "off" or "false")
			notes.Add(new ImportNote(ImportNoteKind.Information, "The configuration turns the checking of host keys off. FilenQ always checks them, and a host whose key changed is refused."));

		if (host.First("userknownhostsfile") is { } hostsFile && hostsFile.Equals("/dev/null", StringComparison.Ordinal))
			notes.Add(new ImportNote(ImportNoteKind.Information, "The configuration keeps no known hosts. FilenQ always remembers the key of a host."));
	}

	private static readonly string[] s_legacyAlgorithmKeywords = ["ciphers", "macs", "kexalgorithms", "hostkeyalgorithms", "pubkeyacceptedalgorithms"];

	private static string[] LegacyAlgorithmKeywords
		=> s_legacyAlgorithmKeywords;

	/// <summary>Whether a list of algorithms (as <c>Ciphers</c> and its kind take it) names one that is old. A list that only takes algorithms away (<c>-…</c>) names none.</summary>
	private static bool HasLegacyAlgorithm(string? list)
	{
		if (string.IsNullOrEmpty(list) || list.StartsWith('-'))
			return false;

		foreach (string raw in list.TrimStart('+', '^').Split(','))
		{
			string name = raw.Trim().ToLowerInvariant();

			if (name is "ssh-rsa" or "ssh-dss" or "ssh-rsa-cert-v01@openssh.com" or "ssh-dss-cert-v01@openssh.com"
				or "diffie-hellman-group1-sha1" or "diffie-hellman-group14-sha1" or "diffie-hellman-group-exchange-sha1"
				or "3des-cbc" or "hmac-sha1" or "hmac-sha1-etm@openssh.com" or "hmac-md5" or "hmac-md5-etm@openssh.com"
				or "blowfish-cbc" or "cast128-cbc" or "arcfour" or "arcfour128" or "arcfour256"
				|| name.EndsWith("-cbc", StringComparison.Ordinal))
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>
	/// Sets the jump host of every candidate whose <c>ProxyJump</c> names, alone, another candidate. A chain, a jump that names an address, an account or a port, a name that is not among the
	/// candidates and a loop are said in the notes and leave the host without a jump.
	/// </summary>
	private static ImmutableArray<ImportCandidate> ResolveJumpHosts(List<(string Alias, ImportCandidate Candidate, string? ProxyJump)> built)
	{
		Dictionary<string, string?> jumpOf = new(StringComparer.Ordinal);
		Dictionary<string, List<ImportNote>> extra = new(StringComparer.Ordinal);
		HashSet<string> names = new(built.Select(static item => item.Alias), StringComparer.Ordinal);

		foreach ((string alias, _, string? proxyJump) in built)
		{
			if (proxyJump is null)
				continue;

			string? target = null;
			string? why = null;

			if (proxyJump.Contains(',', StringComparison.Ordinal))
				why = "a chain of jump hosts is not imported";
			else if (proxyJump.Contains('@', StringComparison.Ordinal) || proxyJump.Contains(':', StringComparison.Ordinal) || proxyJump.Contains('/', StringComparison.Ordinal))
				why = "a jump host with an account, a port or an address in the form of a link is not imported";
			else if (!names.Contains(proxyJump))
				why = "it is not one of the hosts of the configuration";
			else if (string.Equals(proxyJump, alias, StringComparison.Ordinal))
				why = "a host cannot jump through itself";
			else
				target = proxyJump;

			if (target is null)
			{
				AddExtra(alias, new ImportNote(ImportNoteKind.Warning, $"ProxyJump \"{proxyJump}\" is not imported: {why}. The host will not be reached through it."));
				continue;
			}

			jumpOf[alias] = target;
		}

		// A loop cannot be written (the store refuses it); the hosts of a loop get no jump, and the longest chain that the store takes is five jump hosts.
		foreach (string alias in jumpOf.Keys.ToArray())
		{
			if (!jumpOf.TryGetValue(alias, out string? first) || first is null)
				continue;

			HashSet<string> chain = new(StringComparer.Ordinal) { alias };
			string? next = first;
			int length = 0;
			bool refused = false;

			while (next is not null)
			{
				if (!chain.Add(next) || ++length > ProfileLimits.MaxJumpHostDepth)
				{
					refused = true;
					break;
				}

				next = jumpOf.GetValueOrDefault(next);
			}

			if (refused)
			{
				jumpOf.Remove(alias);
				AddExtra(alias, new ImportNote(ImportNoteKind.Warning, $"ProxyJump \"{first}\" is not imported: the jump hosts lead round in a circle or are more than {ProfileLimits.MaxJumpHostDepth} deep."));
			}
		}

		return [.. built.Select(item => item.Candidate with
		{
			JumpHostName = jumpOf.GetValueOrDefault(item.Alias),
			Notes = extra.TryGetValue(item.Alias, out List<ImportNote>? more) ? [.. item.Candidate.Notes, .. more] : item.Candidate.Notes,
		})];

		void AddExtra(string alias, ImportNote note)
		{
			if (!extra.TryGetValue(alias, out List<ImportNote>? list))
				extra[alias] = list = [];

			list.Add(note);
		}
	}
}
