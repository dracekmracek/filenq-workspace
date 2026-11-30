// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Secrets;
using FilenQ.Shared;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilenQ.Profiles.Storage;

/// <summary>
/// The user's host profiles in one JSON file. Every change is validated as a whole, then written to a temporary file, flushed, and moved
/// over the real file, so a crash leaves either the old or the new file complete and never a half-written one. The previous version of the
/// file is kept as a backup. A file that cannot be read, or that a newer version of the application wrote, is never overwritten.
/// </summary>
/// <remarks>
/// <para>
/// Several processes (two windows) may use one file: a change takes an exclusive lock on a sidecar file, reads the file again, applies the
/// change to what it finds and writes. A change that was made from an older copy of a profile is refused (<see cref="ProfileConflictException"/>),
/// not merged. Reading takes no lock.
/// </para>
/// <para>
/// The file contains secret references and never secrets. Deleting or changing a profile deletes the secrets that no profile refers to any more,
/// when a secret store was given; a failure to do so is logged and counted, and does not undo the change.
/// </para>
/// </remarks>
public sealed class ProfileStore : IDisposable
{
	/// <summary>A suggested file name for the caller's application data folder.</summary>
	public const string DefaultFileName = "profiles.json";

	private static readonly TimeSpan LockRetryDelay = TimeSpan.FromMilliseconds(20);
	private static readonly JsonDocumentOptions ParseOptions = new() { MaxDepth = 32, AllowDuplicateProperties = false };

	private static ReadOnlySpan<byte> Utf16LittleEndianMark => [0xFF, 0xFE];

	private static ReadOnlySpan<byte> Utf16BigEndianMark => [0xFE, 0xFF];

	private readonly string _path;
	private readonly string _backupPath;
	private readonly string _tempPath;
	private readonly string _lockPath;
	private readonly ISecretStore? _secrets;
	private readonly TimeProvider _time;
	private readonly ILogger _logger;
	private readonly int _currentVersion;
	private readonly IReadOnlyList<IProfileMigration> _migrations;
	private readonly SemaphoreSlim _gate = new(1, 1);

	/// <param name="filePath">Full path of the profile file. Its folder is created on the first write.</param>
	/// <param name="secrets">Where the secrets that profiles refer to live. Without it, removing a profile leaves its secrets alone.</param>
	public ProfileStore(string filePath, ISecretStore? secrets = null, TimeProvider? timeProvider = null, ILogger? logger = null)
		: this(filePath, secrets, timeProvider, logger, ProfileDocument.CurrentSchemaVersion, ProfileMigrations.Current)
	{
	}

	internal ProfileStore(string filePath, ISecretStore? secrets, TimeProvider? timeProvider, ILogger? logger, int currentSchemaVersion, IReadOnlyList<IProfileMigration> migrations)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
		if (!Path.IsPathFullyQualified(filePath))
			throw new ArgumentException("The profile file path must be a full path.", nameof(filePath));

		_path = Path.GetFullPath(filePath);
		_backupPath = _path + ".bak";
		_tempPath = _path + ".tmp";
		_lockPath = _path + ".lock";
		_secrets = secrets;
		_time = timeProvider ?? TimeProvider.System;
		_logger = logger ?? NullLogger.Instance;
		_currentVersion = currentSchemaVersion;
		_migrations = migrations;
	}

	/// <summary>Releases the store's internal lock. Call it when the application shuts down; the file needs no closing.</summary>
	public void Dispose()
		=> _gate.Dispose();

	/// <summary>How long a change waits for another process that holds the file lock before it fails with <see cref="ProfileStoreBusyException"/>.</summary>
	internal TimeSpan LockTimeout { get; init; } = TimeSpan.FromSeconds(10);

	/// <summary>
	/// Raised after this instance wrote a change, with the new state. It is raised on the thread that made the change, after all locks are
	/// released; a handler that needs the UI thread must switch to it. An exception in a handler is logged and does not fail the change.
	/// </summary>
	public event EventHandler<ProfilesChangedEventArgs>? Changed;

	/// <summary>Reads the file. Never throws for a missing, unreadable or newer file: the status says so. I/O errors such as a denied access still throw.</summary>
	public async ValueTask<ProfileStoreSnapshot> LoadAsync(CancellationToken cancellationToken)
	{
		LoadResult result = await ReadFileAsync(_path, cancellationToken).ConfigureAwait(false);
		ProfileStoreLog.Read(_logger, result.Status, result.Document.Revision, result.Document.Profiles.Length);
		return ToSnapshot(result);
	}

	/// <summary>Adds a profile. Its identity must be new. The store sets the version, the creation time and the modification time.</summary>
	/// <exception cref="ProfileValidationException">The profile, or the set with it, breaks a rule. Nothing was written.</exception>
	/// <exception cref="ProfileConflictException">A profile with this identity exists.</exception>
	/// <exception cref="ProfileStoreUnavailableException">The file is unreadable or newer than this version.</exception>
	public async ValueTask<HostProfile> AddAsync(HostProfile profile, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(profile);

		DateTimeOffset now = _time.GetUtcNow();
		HostProfile prepared = ProfileValidator.Normalize(profile) with { Version = 1, CreatedUtc = now, ModifiedUtc = now };
		ProfileValidator.ThrowIfInvalid(prepared);

		(HostProfile Result, ProfileStoreSnapshot? Written) commit = await CommitAsync(
			profiles =>
			{
				HostProfile? existing = profiles.FirstOrDefault(p => p.Id == prepared.Id);
				if (existing is not null)
					throw new ProfileConflictException(prepared.Id, existing.Version, 0);

				return (profiles.Add(prepared), prepared);
			},
			cancellationToken).ConfigureAwait(false);

		RaiseChanged(commit.Written);
		return commit.Result;
	}

	/// <summary>
	/// Replaces a profile. <paramref name="profile"/> must carry the <see cref="HostProfile.Version"/> that it was loaded with; if the stored
	/// profile has moved on, nothing is written. Secrets that the new version no longer refers to are deleted.
	/// </summary>
	/// <exception cref="ProfileNotFoundException">There is no profile with this identity.</exception>
	/// <exception cref="ProfileConflictException">The stored profile has a different version.</exception>
	public async ValueTask<HostProfile> UpdateAsync(HostProfile profile, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(profile);

		HostProfile normalized = ProfileValidator.Normalize(profile);
		ProfileValidator.ThrowIfInvalid(normalized);
		DateTimeOffset now = _time.GetUtcNow();
		HostProfile? previous = null;

		(HostProfile Result, ProfileStoreSnapshot? Written) commit = await CommitAsync(
			profiles =>
			{
				int index = IndexOf(profiles, normalized.Id);
				if (index < 0)
					throw new ProfileNotFoundException(normalized.Id);

				HostProfile existing = profiles[index];
				if (existing.Version != normalized.Version)
					throw new ProfileConflictException(normalized.Id, existing.Version, normalized.Version);

				previous = existing;
				HostProfile updated = normalized with { Version = existing.Version + 1, CreatedUtc = existing.CreatedUtc, ModifiedUtc = now };
				return (profiles.SetItem(index, updated), updated);
			},
			cancellationToken).ConfigureAwait(false);

		RaiseChanged(commit.Written);

		if (previous is not null)
		{
			HashSet<SecretRef> kept = [.. commit.Result.Endpoints.SelectMany(e => e.GetSecretReferences())];
			await DeleteSecretsAsync(previous.Endpoints.SelectMany(e => e.GetSecretReferences()).Where(r => !kept.Contains(r))).ConfigureAwait(false);
		}

		return commit.Result;
	}

	/// <summary>Removes a profile and the secrets it referred to. Removing one that does not exist is not an error.</summary>
	/// <exception cref="ProfileInUseException">Another profile uses one of its SSH endpoints as a jump host or tunnel.</exception>
	public async ValueTask<ProfileRemoval> RemoveAsync(Guid profileId, CancellationToken cancellationToken)
	{
		HostProfile? removed = null;

		(bool Result, ProfileStoreSnapshot? Written) commit = await CommitAsync(
			profiles =>
			{
				int index = IndexOf(profiles, profileId);
				if (index < 0)
					return (default, false);

				ImmutableArray<string> dependents =
				[
					.. profiles
						.Where(p => p.Id != profileId && p.Endpoints.Any(e => ReferencesProfile(e, profileId)))
						.Select(p => p.Name),
				];
				if (!dependents.IsEmpty)
					throw new ProfileInUseException(profileId, dependents);

				removed = profiles[index];
				return (profiles.RemoveAt(index), true);
			},
			cancellationToken).ConfigureAwait(false);

		if (!commit.Result || removed is null)
			return new ProfileRemoval(false, 0, 0);

		RaiseChanged(commit.Written);

		(int deleted, int failed) = await DeleteSecretsAsync(removed.Endpoints.SelectMany(e => e.GetSecretReferences())).ConfigureAwait(false);
		return new ProfileRemoval(true, deleted, failed);
	}

	/// <summary>
	/// Moves an unreadable or newer file aside (it is renamed, never deleted) so that the store starts empty. This is the user's decision:
	/// it is the only way to use the store again when the file cannot be read.
	/// </summary>
	/// <exception cref="InvalidOperationException">The file is readable; nothing is moved.</exception>
	public async ValueTask<ProfileStoreSnapshot> StartFreshAsync(CancellationToken cancellationToken)
	{
		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			EnsureFolder();
			await using FileStream fileLock = await AcquireFileLockAsync(cancellationToken).ConfigureAwait(false);

			LoadResult current = await ReadFileAsync(_path, cancellationToken).ConfigureAwait(false);
			if (current.Status is not (ProfileStoreStatus.Unreadable or ProfileStoreStatus.NewerVersion))
				throw new InvalidOperationException("The profile file is readable; only an unreadable or newer file is moved aside.");

			MoveAside(_path, current.Status == ProfileStoreStatus.NewerVersion ? "newer" : "unreadable");
			ProfileStoreLog.MovedAside(_logger, current.Status);

			return ToSnapshot(new LoadResult(ProfileStoreStatus.Missing, EmptyDocument(), _currentVersion, null));
		}
		finally
		{
			_gate.Release();
		}
	}

	/// <summary>
	/// Replaces the current file with the backup (the version before the last write). The current file is moved aside, not deleted.
	/// </summary>
	/// <exception cref="InvalidOperationException">There is no backup.</exception>
	/// <exception cref="ProfileStoreUnavailableException">The backup cannot be used either.</exception>
	public async ValueTask<ProfileStoreSnapshot> RestoreBackupAsync(CancellationToken cancellationToken)
	{
		ProfileStoreSnapshot snapshot;

		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			EnsureFolder();
			await using FileStream fileLock = await AcquireFileLockAsync(cancellationToken).ConfigureAwait(false);

			if (!File.Exists(_backupPath))
				throw new InvalidOperationException("There is no backup of the profile file.");

			LoadResult backup = await ReadFileAsync(_backupPath, cancellationToken).ConfigureAwait(false);
			if (backup.Status != ProfileStoreStatus.Ok)
				throw new ProfileStoreUnavailableException(backup.Status == ProfileStoreStatus.Missing ? ProfileStoreStatus.Unreadable : backup.Status, "The backup cannot be used.");

			// The revision must go up even though the content goes back: another window that compares revisions has to notice the change.
			LoadResult main = await ReadFileAsync(_path, cancellationToken).ConfigureAwait(false);
			long revision = Math.Max(backup.Document.Revision, main.Document.Revision) + 1;

			if (File.Exists(_path))
				MoveAside(_path, "replaced");

			ProfileDocument document = backup.Document with { SchemaVersion = _currentVersion, Revision = revision, SavedUtc = _time.GetUtcNow() };
			await WriteDocumentAsync(document, _currentVersion, cancellationToken).ConfigureAwait(false);

			ProfileStoreLog.Restored(_logger, document.Revision, document.Profiles.Length);
			snapshot = ToSnapshot(new LoadResult(ProfileStoreStatus.Ok, document, _currentVersion, null));
		}
		finally
		{
			_gate.Release();
		}

		RaiseChanged(snapshot);
		return snapshot;
	}

	private async ValueTask<(TResult Result, ProfileStoreSnapshot? Written)> CommitAsync<TResult>(
		Func<ImmutableArray<HostProfile>, (ImmutableArray<HostProfile> Next, TResult Result)> change,
		CancellationToken cancellationToken)
	{
		await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			EnsureFolder();
			await using FileStream fileLock = await AcquireFileLockAsync(cancellationToken).ConfigureAwait(false);

			LoadResult current = await ReadFileAsync(_path, cancellationToken).ConfigureAwait(false);
			if (current.Status is ProfileStoreStatus.Unreadable or ProfileStoreStatus.NewerVersion)
			{
				ProfileStoreLog.Refused(_logger, current.Status);
				throw new ProfileStoreUnavailableException(current.Status, current.Problem);
			}

			(ImmutableArray<HostProfile> next, TResult result) = change(current.Document.Profiles);
			if (next.IsDefault)
				return (result, null);

			ImmutableArray<ProfileProblem> problems = ProfileValidator.ValidateSet(next);
			if (!problems.IsEmpty)
				throw new ProfileValidationException(problems);

			ProfileDocument document = new()
			{
				SchemaVersion = _currentVersion,
				Revision = current.Document.Revision + 1,
				SavedUtc = _time.GetUtcNow(),
				Profiles = next,
			};

			await WriteDocumentAsync(document, current.OriginalVersion, cancellationToken).ConfigureAwait(false);
			ProfileStoreLog.Written(_logger, document.Revision, document.Profiles.Length);

			return (result, ToSnapshot(new LoadResult(ProfileStoreStatus.Ok, document, _currentVersion, null)));
		}
		finally
		{
			_gate.Release();
		}
	}

	private async Task WriteDocumentAsync(ProfileDocument document, int originalVersion, CancellationToken cancellationToken)
	{
		byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(document, ProfileJson.Default.ProfileDocument);
		if (bytes.LongLength > ProfileLimits.MaxFileBytes)
			throw new ProfileValidationException([new ProfileProblem("Profiles", "The profile file would be larger than the limit.")]);

		// An earlier attempt may have died after creating the temporary file; it is never trusted, only replaced.
		await using (FileStream temp = new(_tempPath, PrivateFile(FileMode.Create, FileAccess.Write, FileOptions.WriteThrough | FileOptions.Asynchronous)))
		{
			await temp.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
			await temp.FlushAsync(cancellationToken).ConfigureAwait(false);
			temp.Flush(flushToDisk: true);
		}

		if (File.Exists(_path))
		{
			// The first write after a migration keeps the file as the older version wrote it, once, next to the rolling backup.
			if (originalVersion < _currentVersion)
			{
				string preMigration = string.Create(CultureInfo.InvariantCulture, $"{_path}.v{originalVersion}");
				if (!File.Exists(preMigration))
					await RetryAsync(() => File.Copy(_path, preMigration, overwrite: false), cancellationToken).ConfigureAwait(false);
			}

			await RetryAsync(() => File.Copy(_path, _backupPath, overwrite: true), cancellationToken).ConfigureAwait(false);
		}

		// A rename over the old file is atomic on the same volume: the file is the old one or the new one, never both and never neither, and a window that is reading it does not stop it.
		await RetryAsync(() => AtomicFile.Replace(_tempPath, _path), cancellationToken).ConfigureAwait(false);
	}

	private async Task<LoadResult> ReadFileAsync(string path, CancellationToken cancellationToken)
	{
		byte[] bytes;

		try
		{
			// Share delete and write, so that a writer in another process can move a new file into place while this read is open.
			await using FileStream stream = new(path, new FileStreamOptions
			{
				Mode = FileMode.Open,
				Access = FileAccess.Read,
				Share = FileShare.ReadWrite | FileShare.Delete,
				Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
			});

			if (stream.Length > ProfileLimits.MaxFileBytes)
				return Unusable(ProfileStoreStatus.Unreadable, "The file is larger than the limit.");

			bytes = new byte[(int)stream.Length];
			await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
		}
		catch (FileNotFoundException)
		{
			return new LoadResult(ProfileStoreStatus.Missing, EmptyDocument(), _currentVersion, null);
		}
		catch (DirectoryNotFoundException)
		{
			return new LoadResult(ProfileStoreStatus.Missing, EmptyDocument(), _currentVersion, null);
		}

		// A program that saves with a byte order mark (an editor, or a script of Windows PowerShell 5.1) has not damaged the file; the mark is skipped, and the next write has none.
		// Text in UTF-16 is not read, and the reason is named, because the message of the reader of JSON does not say it.
		if (bytes.AsSpan().StartsWith(Utf16LittleEndianMark) || bytes.AsSpan().StartsWith(Utf16BigEndianMark))
			return Unusable(ProfileStoreStatus.Unreadable, "The file is saved as UTF-16 text; it must be UTF-8.");

		ReadOnlyMemory<byte> text = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? bytes.AsMemory(Encoding.UTF8.Preamble.Length) : bytes;

		JsonNode? node;
		try
		{
			node = JsonNode.Parse(text.Span, documentOptions: ParseOptions);
		}
		catch (JsonException ex)
		{
			return Unusable(ProfileStoreStatus.Unreadable, $"The file is not valid JSON (line {(ex.LineNumber ?? 0) + 1}).");
		}
		catch (InvalidOperationException)
		{
			// A name that is written as half of a surrogate pair is no text; the reader reports that with an exception of its own, not a JSON one.
			return Unusable(ProfileStoreStatus.Unreadable, "The file is not valid JSON (a name in it is not text).");
		}

		if (node is not JsonObject root)
			return Unusable(ProfileStoreStatus.Unreadable, "The file does not contain a JSON object.");

		if (root["schemaVersion"] is not JsonValue versionValue || !versionValue.TryGetValue(out int version) || version < 1)
			return Unusable(ProfileStoreStatus.Unreadable, "The file has no valid schema version.");

		if (version > _currentVersion)
			return Unusable(ProfileStoreStatus.NewerVersion, $"The file uses schema version {version}; this version of the application understands {_currentVersion}.");

		for (int from = version; from < _currentVersion; from++)
		{
			IProfileMigration? migration = _migrations.FirstOrDefault(m => m.FromVersion == from);
			if (migration is null)
				return Unusable(ProfileStoreStatus.Unreadable, $"There is no migration from schema version {from}.");

			try
			{
				migration.Apply(root);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				return Unusable(ProfileStoreStatus.Unreadable, $"The migration from schema version {from} failed ({ex.GetType().Name}).");
			}

			root["schemaVersion"] = from + 1;
		}

		if (version < _currentVersion)
			ProfileStoreLog.Migrated(_logger, version, _currentVersion);

		ProfileDocument? document;
		try
		{
			document = root.Deserialize(ProfileJson.Default.ProfileDocument);
		}
		catch (JsonException ex)
		{
			return Unusable(ProfileStoreStatus.Unreadable, $"A value at {ex.Path ?? "$"} does not match the file format.");
		}
		catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or ArgumentException or FormatException)
		{
			// The serializer reports some shapes it cannot map (an endpoint without its kind, for one) with exceptions other than JsonException.
			return Unusable(ProfileStoreStatus.Unreadable, $"The content does not match the file format ({ex.GetType().Name}).");
		}

		if (document is null)
			return Unusable(ProfileStoreStatus.Unreadable, "The file is empty.");

		ImmutableArray<HostProfile> source = document.Profiles.IsDefault ? [] : document.Profiles;
		ImmutableArray<HostProfile> profiles = [.. source.Select(p => ProfileValidator.Normalize(p))];

		ImmutableArray<ProfileProblem> problems = ProfileValidator.ValidateSet(profiles);
		if (!problems.IsEmpty)
			return Unusable(ProfileStoreStatus.Unreadable, $"{problems.Length} rule violation(s); first: {problems[0]}");

		return new LoadResult(ProfileStoreStatus.Ok, document with { Profiles = profiles }, version, null);

		LoadResult Unusable(ProfileStoreStatus status, string problem)
			=> new(status, EmptyDocument(), _currentVersion, problem);
	}

	private async Task<FileStream> AcquireFileLockAsync(CancellationToken cancellationToken)
	{
		long started = Stopwatch.GetTimestamp();

		while (true)
		{
			cancellationToken.ThrowIfCancellationRequested();

			try
			{
				return new FileStream(_lockPath, PrivateFile(FileMode.OpenOrCreate, FileAccess.ReadWrite, FileOptions.None));
			}
			catch (IOException) when (Stopwatch.GetElapsedTime(started) < LockTimeout)
			{
				await Task.Delay(LockRetryDelay, cancellationToken).ConfigureAwait(false);
			}
			catch (IOException)
			{
				throw new ProfileStoreBusyException();
			}
		}
	}

	/// <summary>Options for a file that only its owner may use. On Windows the file inherits the permissions of the user's data folder.</summary>
	private static FileStreamOptions PrivateFile(FileMode mode, FileAccess access, FileOptions options)
	{
		FileStreamOptions result = new() { Mode = mode, Access = access, Share = FileShare.None, Options = options };

		if (!OperatingSystem.IsWindows())
			result.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

		return result;
	}

	private static async Task RetryAsync(Action action, CancellationToken cancellationToken)
	{
		// A virus scanner or an indexer can hold a file for a moment right after it was written; that is not an error worth reporting.
		for (int attempt = 1; ; attempt++)
		{
			try
			{
				action();
				return;
			}
			catch (Exception ex) when (attempt < 5 && IsTransient(ex))
			{
				await Task.Delay(TimeSpan.FromMilliseconds(40 * attempt), cancellationToken).ConfigureAwait(false);
			}
		}
	}

	/// <summary>An error that a moment can cure. On Windows, "access denied" is also what a file that another program holds without sharing it for deletion gives to a rename or a copy; on Unix it is a permission.</summary>
	private static bool IsTransient(Exception ex)
		=> ex is IOException || (ex is UnauthorizedAccessException && OperatingSystem.IsWindows());

	private void MoveAside(string path, string reason)
	{
		string stamp = _time.GetUtcNow().ToString("yyyyMMdd'T'HHmmssfff", CultureInfo.InvariantCulture);
		string target = $"{_path}.{reason}-{stamp}";

		for (int counter = 1; File.Exists(target); counter++)
			target = $"{_path}.{reason}-{stamp}-{counter}";

		File.Move(path, target);
	}

	private void EnsureFolder()
	{
		string? folder = Path.GetDirectoryName(_path);
		if (!string.IsNullOrEmpty(folder))
			Directory.CreateDirectory(folder);
	}

	private ProfileDocument EmptyDocument()
		=> new() { SchemaVersion = _currentVersion };

	private ProfileStoreSnapshot ToSnapshot(LoadResult result)
		=> new(result.Document.Profiles.IsDefault ? [] : result.Document.Profiles, result.Document.Revision, result.Status, result.Problem, File.Exists(_backupPath));

	private async ValueTask<(int Deleted, int Failed)> DeleteSecretsAsync(IEnumerable<SecretRef> references)
	{
		if (_secrets is null)
			return (0, 0);

		int deleted = 0;
		int failed = 0;

		foreach (SecretRef reference in references)
		{
			try
			{
				// The change is already written; a canceled caller must not leave secrets behind half way, so this does not observe the caller's token.
				if (await _secrets.DeleteAsync(reference, CancellationToken.None).ConfigureAwait(false))
					deleted++;
			}
#pragma warning disable CA1031 // A secret store may fail in any way; the profile change stands and the failure is counted and logged.
			catch (Exception ex)
#pragma warning restore CA1031
			{
				failed++;
				ProfileStoreLog.SecretNotDeleted(_logger, ex);
			}
		}

		return (deleted, failed);
	}

	private void RaiseChanged(ProfileStoreSnapshot? snapshot)
	{
		if (snapshot is null || Changed is not { } handlers)
			return;

		foreach (EventHandler<ProfilesChangedEventArgs> handler in handlers.GetInvocationList().Cast<EventHandler<ProfilesChangedEventArgs>>())
		{
			try
			{
				handler(this, new ProfilesChangedEventArgs(snapshot));
			}
#pragma warning disable CA1031 // The change is written; a failing listener must not turn it into an error for the caller.
			catch (Exception ex)
#pragma warning restore CA1031
			{
				ProfileStoreLog.ChangedHandlerFailed(_logger, ex);
			}
		}
	}

	private static int IndexOf(ImmutableArray<HostProfile> profiles, Guid profileId)
	{
		for (int index = 0; index < profiles.Length; index++)
		{
			if (profiles[index].Id == profileId)
				return index;
		}

		return -1;
	}

	private static bool ReferencesProfile(ProfileEndpoint endpoint, Guid profileId)
		=> endpoint switch
		{
			SshEndpoint { JumpHost: { } jump } => jump.ProfileId == profileId,
			PostgreSqlEndpoint { Tunnel: { } tunnel } => tunnel.ProfileId == profileId,
			SqlServerEndpoint { Tunnel: { } tunnel } => tunnel.ProfileId == profileId,
			TunnelEndpoint { Via: var via } => via.ProfileId == profileId,
			_ => false,
		};

	private sealed record LoadResult(ProfileStoreStatus Status, ProfileDocument Document, int OriginalVersion, string? Problem);
}
