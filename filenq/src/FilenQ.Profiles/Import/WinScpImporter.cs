// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Runtime.Versioning;
using FilenQ.Profiles.Endpoints;

namespace FilenQ.Profiles.Import;

/// <summary>
/// The saved sites of WinSCP as hosts to import: SFTP and SCP sites become SSH logins, FTP sites become FTP logins with the protection that the site has. WinSCP keeps its sites in a file
/// (<c>WinSCP.ini</c>) or in the registry (<c>HKEY_CURRENT_USER\Software\Martin Prikryl\WinSCP 2\Sessions</c>); both can be read, as can an export of that registry key. A password is never
/// read (WinSCP stores it only obscured, and FilenQ asks for it when it is needed); the file of a key is only named. The numbers of the protocol and of the encryption are those that the
/// documentation of WinSCP gives; the mapping has been checked against samples that follow it, not against exports of every version of WinSCP.
/// </summary>
public sealed class WinScpImporter(IImportFileSystem files)
{
	/// <summary>The registry path of the saved sites, below <c>HKEY_CURRENT_USER</c>.</summary>
	public const string RegistryPath = @"Software\Martin Prikryl\WinSCP 2\Sessions";

	private const string DefaultSettings = "Default Settings";
	private const string IniSectionPrefix = @"Sessions\";

	// FSProtocol: 0 SCP, 1 SFTP with a fallback to SCP, 2 SFTP, 5 FTP, 6 WebDAV, 7 Amazon S3. Ftps: 0 none, 1 implicit, 2 explicit with SSL, 3 explicit with TLS.
	private const int Scp = 0;
	private const int Sftp = 1;
	private const int SftpOnly = 2;
	private const int Ftp = 5;
	private const int WebDav = 6;
	private const int S3 = 7;

	/// <summary>Reads the sites of a <c>WinSCP.ini</c>.</summary>
	public ImportScan ScanIniFile(string path)
	{
		ArgumentException.ThrowIfNullOrEmpty(path);

		return files.ReadFile(path) is { } bytes ? ScanIniText(ImportText.Decode(bytes)) : Unreadable(path);
	}

	/// <summary>Reads the sites from the text of a <c>WinSCP.ini</c>.</summary>
	public static ImportScan ScanIniText(string text)
	{
		ArgumentNullException.ThrowIfNull(text);

		List<ImportSection> sessions = ReadIni(text);

		return sessions.Count == 0 ? NoSites() : ScanSessions(sessions);
	}

	/// <summary>Reads a <c>.reg</c> file that was exported from the key of the saved sites.</summary>
	public ImportScan ScanRegFile(string path)
	{
		ArgumentException.ThrowIfNullOrEmpty(path);

		if (files.ReadFile(path) is not { } bytes)
			return Unreadable(path);

		IReadOnlyList<ImportSection> sessions = RegFileReader.ReadSections(ImportText.Decode(bytes), RegistryPath);

		return sessions.Count == 0 ? NoSites() : ScanSessions(sessions);
	}

	/// <summary>Reads the saved sites of WinSCP from the registry of this computer.</summary>
	[SupportedOSPlatform("windows")]
	public static ImportScan ScanRegistry()
		=> FromRegistry(WindowsRegistrySections.Read(RegistryPath));

	/// <summary>What the sites that were read from the registry offer; the part of <see cref="ScanRegistry"/> that does not need a registry.</summary>
	internal static ImportScan FromRegistry(IReadOnlyList<ImportSection> sessions)
		=> sessions.Count == 0 ? new ImportScan([], [new ImportNote(ImportNoteKind.Information, "WinSCP has no saved sites in the registry of this computer.")]) : ScanSessions(sessions);

	internal static ImportScan ScanSessions(IReadOnlyList<ImportSection> sessions)
	{
		ImmutableArray<ImportCandidate>.Builder candidates = ImmutableArray.CreateBuilder<ImportCandidate>();
		List<ImportNote> notes = [];

		foreach (ImportSection session in sessions)
		{
			if (TryMap(session, out ImportCandidate? candidate, notes))
				candidates.Add(candidate);
		}

		if (candidates.Count > 0)
			notes.Add(new ImportNote(ImportNoteKind.Information, "Saved passwords are not imported: WinSCP stores them only obscured. FilenQ asks for the password when it connects."));

		return new ImportScan(candidates.ToImmutable(), [.. notes]);
	}

	/// <summary>
	/// The sites of a <c>WinSCP.ini</c>: the sections named <c>Sessions\name</c>, with the settings below them. Names and values are percent coded in that file, and a value that holds a secret
	/// is not taken.
	/// </summary>
	private static List<ImportSection> ReadIni(string text)
	{
		List<ImportSection> sections = [];
		Dictionary<string, string>? current = null;
		string? currentName = null;

		foreach (string rawLine in text.Split('\n'))
		{
			string line = rawLine.Trim();

			if (line.Length == 0 || line[0] is ';' or '#')
				continue;

			if (line[0] is '[')
			{
				if (currentName is not null && current is not null)
					sections.Add(new ImportSection(currentName, current));

				currentName = null;
				current = null;

				if (sections.Count >= ImportRules.MaxSections)
					break;

				int end = line.LastIndexOf(']');

				if (end > 1 && line.AsSpan(1, end - 1).StartsWith(IniSectionPrefix, StringComparison.OrdinalIgnoreCase) && end - 1 > IniSectionPrefix.Length)
				{
					currentName = line[(1 + IniSectionPrefix.Length)..end];
					current = ImportRules.NewValues();
				}

				continue;
			}

			int equals = line.IndexOf('=', StringComparison.Ordinal);

			if (current is null || equals <= 0 || current.Count >= ImportRules.MaxValuesPerSection)
				continue;

			string key = line[..equals].Trim();

			if (!ImportRules.IsSecretSetting(key))
				current[key] = ImportRules.PercentDecode(line[(equals + 1)..].Trim());
		}

		if (currentName is not null && current is not null)
			sections.Add(new ImportSection(currentName, current));

		return sections;
	}

	private static ImportScan Unreadable(string path)
		=> new([], [new ImportNote(ImportNoteKind.Warning, $"The file \"{ImportRules.Display(path)}\" could not be read: it is missing, not accessible, or larger than a file of settings is.")]);

	private static ImportScan NoSites()
		=> new([], [new ImportNote(ImportNoteKind.Information, "The file has no saved sites of WinSCP.")]);

	private static bool TryMap(ImportSection session, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ImportCandidate? candidate, List<ImportNote> scanNotes)
	{
		candidate = null;

		string name = ImportRules.PercentDecode(session.Name).Trim();

		if (name.Equals(DefaultSettings, StringComparison.Ordinal))
			return false;

		string shown = ImportRules.Display(name);
		int protocolNumber = session.GetInt("FSProtocol") ?? Sftp;

		if (protocolNumber is not (Scp or Sftp or SftpOnly or Ftp))
		{
			string kind = protocolNumber switch { WebDav => "WebDAV", S3 => "Amazon S3", _ => "a protocol that is not known here" };

			scanNotes.Add(new ImportNote(ImportNoteKind.Information, $"\"{shown}\" uses {kind}; FilenQ imports the SFTP, SCP and FTP sites of WinSCP only."));

			return false;
		}

		bool isFtp = protocolNumber is Ftp;
		string host = (session.Get("HostName") ?? string.Empty).Trim();

		if (host.Length == 0)
		{
			scanNotes.Add(new ImportNote(ImportNoteKind.Warning, $"\"{shown}\" has no host name and was left out."));

			return false;
		}

		if (!HostAddress.TryNormalize(host, out string? address, out string? addressProblem))
		{
			scanNotes.Add(new ImportNote(ImportNoteKind.Warning, $"\"{shown}\": \"{ImportRules.Display(host)}\" is not an address that FilenQ can use ({addressProblem}), so the site was left out."));

			return false;
		}

		List<ImportNote> notes = [];
		int? port = ReadPort(session, notes);
		string? user = ReadUser(session, notes);
		string? remoteFolder = ReadRemoteFolder(session);
		AddNotesAboutWhatIsNotImported(session, notes);

		if (isFtp)
		{
			FtpSecurity security = ReadFtpSecurity(session, notes);

			candidate = new ImportCandidate
			{
				Source = ImportSource.WinScp,
				Name = name.Length == 0 ? address : name,
				Address = address,
				Protocol = ImportProtocol.Ftp,
				Port = port,
				UserName = user,
				FtpSecurity = security,
				RemoteFolder = remoteFolder,
				Notes = [.. notes],
			};

			return true;
		}

		if (protocolNumber is Scp)
			notes.Add(new ImportNote(ImportNoteKind.Warning, "The site uses SCP. FilenQ moves files with SFTP over the same login, which the server must offer."));

		(SshAuthMethod authentication, string? keyPath) = ReadAuthentication(session, notes);

		candidate = new ImportCandidate
		{
			Source = ImportSource.WinScp,
			Name = name.Length == 0 ? address : name,
			Address = address,
			Protocol = ImportProtocol.Ssh,
			Port = port,
			UserName = user,
			Authentication = authentication,
			PrivateKeyPath = keyPath,
			RemoteFolder = remoteFolder,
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

		notes.Add(new ImportNote(ImportNoteKind.Warning, $"The port \"{ImportRules.Display(text, 20)}\" is not a number from 1 to 65535 and was not used; the usual port stands."));

		return null;
	}

	private static string? ReadUser(ImportSection session, List<ImportNote> notes)
	{
		string? user = session.Get("UserName")?.Trim();

		if (user is { Length: > ProfileLimits.MaxUserNameLength })
		{
			notes.Add(new ImportNote(ImportNoteKind.Warning, "The user name is longer than FilenQ takes and was not used."));

			return null;
		}

		return string.IsNullOrEmpty(user) ? null : user;
	}

	/// <summary>The folder that WinSCP opens on the server; only a folder from the root is taken, because what is relative to the home folder of the account cannot be told here.</summary>
	private static string? ReadRemoteFolder(ImportSection session)
	{
		string? folder = session.Get("RemoteDirectory")?.Trim();

		return folder is { Length: > 0 and <= ProfileLimits.MaxPathLength } && folder[0] is '/' && !folder.Contains('\0', StringComparison.Ordinal) ? folder : null;
	}

	private static (SshAuthMethod Authentication, string? KeyPath) ReadAuthentication(ImportSection session, List<ImportNote> notes)
	{
		string? keyFile = session.Get("PublicKeyFile")?.Trim();

		if (string.IsNullOrEmpty(keyFile))
			return (SshAuthMethod.Password, null);

		if (ImportRules.IsAbsolutePath(keyFile) && keyFile.Length <= ProfileLimits.MaxPathLength && !keyFile.Contains('%', StringComparison.Ordinal) && !keyFile.Contains('\0', StringComparison.Ordinal))
			return (SshAuthMethod.PrivateKey, keyFile);

		notes.Add(new ImportNote(ImportNoteKind.Warning, $"The key file \"{ImportRules.Display(keyFile)}\" was not used: its path is not a full path, has a % sequence that cannot be filled in here, or is too long."));

		return (SshAuthMethod.Password, null);
	}

	private static FtpSecurity ReadFtpSecurity(ImportSection session, List<ImportNote> notes)
	{
		switch (session.GetInt("Ftps") ?? 0)
		{
			case 1:
				return FtpSecurity.ImplicitTls;

			case 2 or 3:
				return FtpSecurity.ExplicitTls;

			case 0:
				notes.Add(new ImportNote(ImportNoteKind.Warning, "The site uses FTP without encryption: the password and every file cross the network in the clear. FilenQ keeps it that way for this host only because the site was set up so; consider switching the host to explicit TLS."));

				return FtpSecurity.None;

			default:
				notes.Add(new ImportNote(ImportNoteKind.Warning, "The encryption of the site is not one that is known here; the host was set to explicit TLS, which the server must offer."));

				return FtpSecurity.ExplicitTls;
		}
	}

	private static void AddNotesAboutWhatIsNotImported(ImportSection session, List<ImportNote> notes)
	{
		if (session.GetInt("ProxyMethod") is > 0)
			notes.Add(new ImportNote(ImportNoteKind.Warning, "WinSCP reaches this site through a proxy; FilenQ does not use it and connects directly, which may not work."));

		if (session.GetInt("Tunnel") is 1)
			notes.Add(new ImportNote(ImportNoteKind.Warning, "WinSCP reaches this site through an SSH tunnel; FilenQ does not use it. Make the host of the tunnel a jump host of this one instead."));
	}
}
