// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Text;
using FilenQ.Connections.HostKeys;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Import;
using FilenQ.Profiles.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilenQ.Remote;

/// <summary>
/// Brings the hosts of other programs into the host list: reads what a source offers, works out what importing the chosen hosts would add, writes them and, when the person agrees, takes over the host
/// keys that a <c>known_hosts</c> file has for the SSH hosts that were written. Reading and planning change nothing and ask nothing; every step that writes is a call of its own, so that the caller can
/// show the plan first. No password, passphrase or key file is read (the importers do not take them), and a host key is trusted only through the plan of <see cref="PlanHostKeysAsync"/> that the caller
/// showed (with its fingerprints) and passed to <see cref="ApplyHostKeysAsync"/>.
/// </summary>
public sealed class HostImports
{
	private readonly ProfileStore _store;
	private readonly IHostKeyStore _hostKeys;
	private readonly IImportFileSystem _files;
	private readonly string _homeFolder;
	private readonly string _localUserName;
	private readonly TimeProvider _time;
	private readonly ILogger _logger;

	/// <param name="store">The host list that the hosts are added to.</param>
	/// <param name="hostKeys">The trusted host keys; the one that connections use.</param>
	/// <param name="files">The files that are read: the configuration, the exports and <c>known_hosts</c>.</param>
	/// <param name="homeFolder">The home folder of this user, where OpenSSH keeps <c>.ssh</c>.</param>
	/// <param name="localUserName">The name of this user, which an OpenSSH configuration without <c>User</c> logs in as.</param>
	public HostImports(ProfileStore store, IHostKeyStore hostKeys, IImportFileSystem files, string homeFolder, string localUserName, TimeProvider? timeProvider = null, ILogger? logger = null)
	{
		ArgumentNullException.ThrowIfNull(store);
		ArgumentNullException.ThrowIfNull(hostKeys);
		ArgumentNullException.ThrowIfNull(files);
		ArgumentException.ThrowIfNullOrWhiteSpace(homeFolder);
		ArgumentException.ThrowIfNullOrWhiteSpace(localUserName);

		_store = store;
		_hostKeys = hostKeys;
		_files = files;
		_homeFolder = homeFolder;
		_localUserName = localUserName;
		_time = timeProvider ?? TimeProvider.System;
		_logger = logger ?? NullLogger.Instance;
	}

	/// <summary>The file that <see cref="HostImportKind.OpenSshConfig"/> reads when no path is given.</summary>
	public string DefaultOpenSshConfigPath => OpenSshConfigImporter.DefaultConfigPath(_homeFolder);

	/// <summary>The <c>known_hosts</c> file of OpenSSH that is offered after an import from an OpenSSH configuration.</summary>
	public string DefaultKnownHostsPath => Path.Combine(_homeFolder, ".ssh", "known_hosts");

	/// <summary>Whether the source cannot be read without the path of a file (the person picks it).</summary>
	public static bool NeedsFile(HostImportKind kind)
		=> kind is HostImportKind.PuttyRegFile or HostImportKind.WinScpIni or HostImportKind.WinScpRegFile;

	/// <summary>Whether the source is the registry of this computer, which exists on Windows only.</summary>
	public static bool ReadsRegistry(HostImportKind kind)
		=> kind is HostImportKind.PuttyRegistry or HostImportKind.WinScpRegistry;

	/// <summary>
	/// Reads the hosts that a source offers. Nothing is written and nothing is asked. A file that cannot be read is not an exception: the scan has no hosts and says why.
	/// </summary>
	/// <param name="path">The file to read; empty for the default file of <see cref="HostImportKind.OpenSshConfig"/> and for the registry sources.</param>
	/// <exception cref="ArgumentException">The source reads a file and no path was given.</exception>
	public async Task<ImportScan> ScanAsync(HostImportKind kind, string? path, CancellationToken cancellationToken)
	{
		string? file = FileOf(kind, path);
		ImportScan scan = await Task.Run(() => Scan(kind, file), cancellationToken).ConfigureAwait(false);

		RemoteLog.ImportScanned(_logger, kind, scan.Candidates.Length, scan.Notes.Length);

		return scan;
	}

	/// <summary>
	/// Works out what importing <paramref name="chosen"/> would add to the host list as it is now: which hosts are new, what they are called, in which order they are written (a host that others go through
	/// comes first) and which are left out and why. Nothing is written.
	/// </summary>
	/// <param name="scan">What <see cref="ScanAsync"/> returned; the hosts that a chosen host goes through are looked for in it.</param>
	/// <param name="chosen">The hosts of the scan that the person wants.</param>
	public async Task<ImportPlan> PlanAsync(HostImportKind kind, string? path, ImportScan scan, IReadOnlyList<ImportCandidate> chosen, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(scan);
		ArgumentNullException.ThrowIfNull(chosen);

		string origin = ReadsRegistry(kind) ? "the registry of this computer" : FileOf(kind, path) ?? DefaultOpenSshConfigPath;
		ProfileStoreSnapshot snapshot = await _store.LoadAsync(cancellationToken).ConfigureAwait(false);

		return ImportPlanner.Plan(chosen, scan.Candidates, snapshot.Profiles, origin);
	}

	/// <summary>
	/// Writes the hosts of a plan, in its order, each as one change of the host list. A plan whose set of profiles is invalid is not written at all, and neither is a plan that needs an agreement
	/// (<see cref="ImportPlan.RequiredConsent"/>) that <paramref name="consent"/> does not hold. It stops at the first change that the list refuses and says so in the result, with what was written before.
	/// </summary>
	/// <param name="consent">What the person agreed to after seeing the plan; the caller passes only what the person did agree to.</param>
	public async Task<HostImportResult> ApplyAsync(ImportPlan plan, ImportConsent consent, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(plan);

		if (!plan.Problems.IsDefaultOrEmpty)
			return new HostImportResult([], new ProfileValidationException(plan.Problems));

		ImportConsent missing = plan.RequiredConsent & ~consent;

		if (missing != ImportConsent.None)
		{
			RemoteLog.ImportRefused(_logger, plan.PlainFtpProfiles.Length);

			return new HostImportResult([], new ImportConsentMissingException(missing));
		}

		ImmutableArray<HostProfile>.Builder added = ImmutableArray.CreateBuilder<HostProfile>(plan.Profiles.Length);

		foreach (PlannedProfile planned in plan.Profiles)
		{
			try
			{
				added.Add(await _store.AddAsync(planned.Profile, cancellationToken).ConfigureAwait(false));
			}
			catch (Exception ex) when (ex is ProfileValidationException or ProfileConflictException or ProfileStoreUnavailableException or IOException or UnauthorizedAccessException or OperationCanceledException)
			{
				RemoteLog.ImportStopped(_logger, added.Count, plan.Profiles.Length, ex.GetType().Name);

				return new HostImportResult(added.ToImmutable(), ex);
			}
		}

		RemoteLog.ImportApplied(_logger, added.Count, plan.Profiles.Length);

		return new HostImportResult(added.ToImmutable(), null);
	}

	/// <summary>
	/// Works out which host keys of a <c>known_hosts</c> file could be trusted for the SSH logins of <paramref name="imported"/>. Nothing is trusted here: the caller shows the plan, with the
	/// fingerprints, and only what the person agrees to goes to <see cref="ApplyHostKeysAsync"/>.
	/// </summary>
	/// <param name="imported">The profiles that were written (<see cref="HostImportResult.Added"/>).</param>
	/// <exception cref="HostKeyStoreException">The store of trusted host keys cannot be read.</exception>
	public async Task<HostKeyImportPreview> PlanHostKeysAsync(IReadOnlyList<HostProfile> imported, string knownHostsPath, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(imported);
		ArgumentException.ThrowIfNullOrWhiteSpace(knownHostsPath);

		KnownHostsFile? file = await Task.Run(() => _files.ReadFile(knownHostsPath) is { } bytes ? KnownHostsFile.Parse(Encoding.UTF8.GetString(bytes)) : null, cancellationToken).ConfigureAwait(false);

		if (file is null)
			return new HostKeyImportPreview(null, 0);

		KnownHostsImportPlan plan = await KnownHostsImport.PlanAsync(file, SshEndpointsOf(imported), _hostKeys, cancellationToken).ConfigureAwait(false);

		return new HostKeyImportPreview(plan, file.ProblemsTotal);
	}

	/// <summary>
	/// Trusts the keys of a plan that the person was shown. Only what the plan says is added, and nothing that the store trusts is replaced or removed.
	/// </summary>
	/// <exception cref="HostKeyStoreException">The store of trusted host keys cannot be changed.</exception>
	public async Task<KnownHostsImportResult> ApplyHostKeysAsync(KnownHostsImportPlan plan, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(plan);

		KnownHostsImportResult result = await KnownHostsImport.ApplyAsync(plan, _hostKeys, _time.GetUtcNow(), cancellationToken).ConfigureAwait(false);

		RemoteLog.HostKeysImported(_logger, result.Added, result.Conflicts.Length);

		return result;
	}

	private static string? FileOf(HostImportKind kind, string? path)
	{
		if (!Enum.IsDefined(kind))
			throw new ArgumentOutOfRangeException(nameof(kind), kind, "The source is not known.");

		if (string.IsNullOrWhiteSpace(path))
		{
			return NeedsFile(kind)
				? throw new ArgumentException("This source reads a file, and no path was given.", nameof(path))
				: null;
		}

		return path.Trim();
	}

	private ImportScan Scan(HostImportKind kind, string? file)
		=> kind switch
		{
			HostImportKind.OpenSshConfig => new OpenSshConfigImporter(_files, _homeFolder, _localUserName).ScanFile(file ?? DefaultOpenSshConfigPath),
			HostImportKind.PuttyRegFile => new PuttyImporter(_files).ScanRegFile(file!),
			HostImportKind.WinScpIni => new WinScpImporter(_files).ScanIniFile(file!),
			HostImportKind.WinScpRegFile => new WinScpImporter(_files).ScanRegFile(file!),
			_ => ScanRegistry(kind),
		};

	private static ImportScan ScanRegistry(HostImportKind kind)
	{
		if (!OperatingSystem.IsWindows())
			return new ImportScan([], [new ImportNote(ImportNoteKind.Warning, "The registry that holds these settings exists on Windows only.")]);

		return kind == HostImportKind.PuttyRegistry ? PuttyImporter.ScanRegistry() : WinScpImporter.ScanRegistry();
	}

	private static List<HostEndpoint> SshEndpointsOf(IReadOnlyList<HostProfile> profiles)
	{
		List<HostEndpoint> endpoints = [];

		// OfType of an immutable array is empty for an array that was never set, as for an empty one.
		foreach (HostProfile profile in profiles)
		{
			foreach (SshEndpoint login in profile.Endpoints.OfType<SshEndpoint>())
				endpoints.Add(RemoteConnector.CreateEndpoint(login.Host ?? profile.Address, login.Port));
		}

		return endpoints;
	}
}
