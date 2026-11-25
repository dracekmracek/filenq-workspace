// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Runtime.Versioning;
using FilenQ.Profiles.Endpoints;

namespace FilenQ.Profiles.Import;

/// <summary>
/// The saved sessions of PuTTY as hosts to import. PuTTY keeps them in the registry (<c>HKEY_CURRENT_USER\Software\SimonTatham\PuTTY\Sessions</c>); an export of that key to a <c>.reg</c> file gives
/// the same, and can be read on any computer. Only SSH sessions are taken; a session that uses Telnet, rlogin, a raw connection or a serial line has no login in FilenQ. Nothing that holds a secret
/// is read: PuTTY does not store passwords, and the <c>.ppk</c> file of a key is only named, never opened. The mapping is written from the description of PuTTY's settings and checked against
/// samples that follow them; it has not been checked against exports of every version of PuTTY.
/// </summary>
public sealed class PuttyImporter(IImportFileSystem files)
{
	/// <summary>The registry path of the saved sessions, below <c>HKEY_CURRENT_USER</c>.</summary>
	public const string RegistryPath = @"Software\SimonTatham\PuTTY\Sessions";

	private const string DefaultSettings = "Default Settings";

	/// <summary>Reads a <c>.reg</c> file that was exported from the key of the saved sessions.</summary>
	public ImportScan ScanRegFile(string path)
	{
		ArgumentException.ThrowIfNullOrEmpty(path);

		return files.ReadFile(path) is { } bytes
			? ScanRegText(ImportText.Decode(bytes))
			: new ImportScan([], [new ImportNote(ImportNoteKind.Warning, $"The file \"{ImportRules.Display(path)}\" could not be read: it is missing, not accessible, or larger than an export of settings is.")]);
	}

	/// <summary>Reads the text of a <c>.reg</c> file that was exported from the key of the saved sessions.</summary>
	public static ImportScan ScanRegText(string text)
	{
		ArgumentNullException.ThrowIfNull(text);

		IReadOnlyList<ImportSection> sessions = RegFileReader.ReadSections(text, RegistryPath);

		return sessions.Count == 0
			? new ImportScan([], [new ImportNote(ImportNoteKind.Information, "The file has no saved sessions of PuTTY (the key HKEY_CURRENT_USER\\Software\\SimonTatham\\PuTTY\\Sessions).")])
			: ScanSessions(sessions);
	}

	/// <summary>Reads the saved sessions of PuTTY from the registry of this computer.</summary>
	[SupportedOSPlatform("windows")]
	public static ImportScan ScanRegistry()
		=> FromRegistry(WindowsRegistrySections.Read(RegistryPath));

	/// <summary>What the sessions that were read from the registry offer; the part of <see cref="ScanRegistry"/> that does not need a registry.</summary>
	internal static ImportScan FromRegistry(IReadOnlyList<ImportSection> sessions)
		=> sessions.Count == 0
			? new ImportScan([], [new ImportNote(ImportNoteKind.Information, "PuTTY has no saved sessions on this computer.")])
			: ScanSessions(sessions);

	internal static ImportScan ScanSessions(IReadOnlyList<ImportSection> sessions)
	{
		ImmutableArray<ImportCandidate>.Builder candidates = ImmutableArray.CreateBuilder<ImportCandidate>();
		List<ImportNote> notes = [];

		foreach (ImportSection session in sessions)
		{
			if (TryMap(session, out ImportCandidate? candidate, notes))
				candidates.Add(candidate);
		}

		return new ImportScan(candidates.ToImmutable(), [.. notes]);
	}

	private static bool TryMap(ImportSection session, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ImportCandidate? candidate, List<ImportNote> scanNotes)
	{
		candidate = null;

		string name = ImportRules.PercentDecode(session.Name).Trim();

		// "Default Settings" is what a new session starts from, not a host.
		if (name.Equals(DefaultSettings, StringComparison.Ordinal))
			return false;

		string shown = ImportRules.Display(name);
		string protocol = (session.Get("Protocol") ?? "ssh").Trim();

		if (!protocol.Equals("ssh", StringComparison.OrdinalIgnoreCase))
		{
			scanNotes.Add(new ImportNote(ImportNoteKind.Information, $"\"{shown}\" is a {ImportRules.Display(protocol, 20)} session; FilenQ imports the SSH sessions of PuTTY only."));

			return false;
		}

		string host = (session.Get("HostName") ?? string.Empty).Trim();
		string? userInHost = null;
		int at = host.LastIndexOf('@');

		// PuTTY takes "user@host" in the host name.
		if (at >= 0)
		{
			userInHost = host[..at].Trim();
			host = host[(at + 1)..].Trim();
		}

		if (host.Length == 0)
		{
			scanNotes.Add(new ImportNote(ImportNoteKind.Warning, $"\"{shown}\" has no host name and was left out."));

			return false;
		}

		if (!HostAddress.TryNormalize(host, out string? address, out string? addressProblem))
		{
			scanNotes.Add(new ImportNote(ImportNoteKind.Warning, $"\"{shown}\": \"{ImportRules.Display(host)}\" is not an address that FilenQ can use ({addressProblem}), so the session was left out."));

			return false;
		}

		List<ImportNote> notes = [];
		int? port = ReadPort(session, notes);
		string? user = ReadUser(session, userInHost, notes);
		(SshAuthMethod authentication, string? keyPath) = ReadAuthentication(session, notes);

		AddNotesAboutWhatIsNotImported(session, notes);

		candidate = new ImportCandidate
		{
			Source = ImportSource.PuTTY,
			Name = name.Length == 0 ? address : name,
			Address = address,
			Protocol = ImportProtocol.Ssh,
			Port = port,
			UserName = user,
			Authentication = authentication,
			PrivateKeyPath = keyPath,
			Notes = [.. notes],
		};

		return true;
	}

	private static int? ReadPort(ImportSection session, List<ImportNote> notes)
	{
		if (session.Get("PortNumber") is not { Length: > 0 } text)
			return null;

		if (ImportRules.TryPort(text, out int port))
			return port;

		notes.Add(new ImportNote(ImportNoteKind.Warning, $"The port \"{ImportRules.Display(text, 20)}\" is not a number from 1 to 65535 and was not used; the usual port 22 stands."));

		return null;
	}

	private static string? ReadUser(ImportSection session, string? userInHost, List<ImportNote> notes)
	{
		string? user = session.Get("UserName")?.Trim();

		if (string.IsNullOrEmpty(user))
			user = userInHost;
		else if (!string.IsNullOrEmpty(userInHost) && !string.Equals(user, userInHost, StringComparison.Ordinal))
			notes.Add(new ImportNote(ImportNoteKind.Information, "The host name of the session has a user name in front of it that differs from the one of the session; the one of the session is used."));

		if (user is { Length: > ProfileLimits.MaxUserNameLength })
		{
			notes.Add(new ImportNote(ImportNoteKind.Warning, "The user name is longer than FilenQ takes and was not used."));

			return null;
		}

		return string.IsNullOrEmpty(user) ? null : user;
	}

	private static (SshAuthMethod Authentication, string? KeyPath) ReadAuthentication(ImportSection session, List<ImportNote> notes)
	{
		string? keyFile = session.Get("PublicKeyFile")?.Trim();

		if (!string.IsNullOrEmpty(keyFile))
		{
			if (ImportRules.IsAbsolutePath(keyFile) && keyFile.Length <= ProfileLimits.MaxPathLength && !keyFile.Contains('%', StringComparison.Ordinal) && !keyFile.Contains('\0', StringComparison.Ordinal))
				return (SshAuthMethod.PrivateKey, keyFile);

			notes.Add(new ImportNote(ImportNoteKind.Warning, $"The key file \"{ImportRules.Display(keyFile)}\" was not used: its path is not a full path, has a % sequence that cannot be filled in here, or is too long."));
		}
		else if (session.GetInt("TryAgent") != 0)
		{
			notes.Add(new ImportNote(ImportNoteKind.Information, "PuTTY tries Pageant first. This login asks for the password; to use a key of an agent, change the login of the host to the agent."));
		}

		return (SshAuthMethod.Password, null);
	}

	private static void AddNotesAboutWhatIsNotImported(ImportSection session, List<ImportNote> notes)
	{
		string? proxyType = session.Get("ProxyType")?.Trim();

		if (session.GetInt("ProxyMethod") is > 0 || (!string.IsNullOrEmpty(proxyType) && !proxyType.Equals("none", StringComparison.OrdinalIgnoreCase)))
		{
			string? proxyHost = session.Get("ProxyHost")?.Trim();

			notes.Add(new ImportNote(
				ImportNoteKind.Warning,
				$"PuTTY reaches this host through a proxy{(string.IsNullOrEmpty(proxyHost) ? string.Empty : $" ({ImportRules.Display(proxyHost, 80)})")} or a command; FilenQ does not use it and connects directly, which may not work. If the host is reached through another host, make that host a jump host of this one."));
		}

		if (session.Get("PortForwardings") is { Length: > 0 } forwardings)
		{
			int count = forwardings.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length;

			if (count > 0)
				notes.Add(new ImportNote(ImportNoteKind.Warning, $"{count} port forwarding(s) of the session were not imported; tunnels are set up in FilenQ separately."));
		}

		if (session.GetInt("AgentFwd") is 1)
			notes.Add(new ImportNote(ImportNoteKind.Information, "Agent forwarding of the session is not imported."));

		if (session.GetInt("X11Forward") is 1)
			notes.Add(new ImportNote(ImportNoteKind.Information, "X11 forwarding of the session is not imported."));
	}
}
