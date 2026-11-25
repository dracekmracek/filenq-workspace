// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FilenQ.RemoteFiles;

/// <summary>
/// The layout of the journal of a working folder, version 1: what the folder remembers about its edit, so that a crash does not lose it. Every member is required and an
/// unknown member is an error: a file that is not exactly what this version wrote is not trusted, and the folder it is in is kept as it is. A change of the layout gets a
/// new version.
/// </summary>
internal sealed class StoredEditJournal
{
	public required int Version { get; init; }

	public required string RemotePath { get; init; }

	/// <summary>The name of the working copy inside the folder (a name, never a path).</summary>
	public required string LocalName { get; init; }

	/// <summary>Whatever the caller wants to find again with the edit (the address of the login, for one). The library does not read it and it holds no secret.</summary>
	public required string Context { get; init; }

	public required long RemoteSize { get; init; }

	public required long RemoteModifiedUnixSeconds { get; init; }

	/// <summary>SHA-256 of the working copy as it was downloaded or saved last, in hexadecimal.</summary>
	public required string ContentSha256 { get; init; }

	public required long LocalLength { get; init; }

	public required DateTimeOffset LocalModifiedUtc { get; init; }

	public required DateTimeOffset OpenedUtc { get; init; }
}

/// <summary>Reads strictly and writes readably; the naming of the members is fixed when the code is generated, the rest when the context is made.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(StoredEditJournal))]
internal sealed partial class EditJournalJsonContext : JsonSerializerContext
{
	public static EditJournalJsonContext Strict { get; } = new(new JsonSerializerOptions
	{
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		WriteIndented = true,
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
		UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
		RespectNullableAnnotations = true,
	});
}

/// <summary>What the journal of a working folder says, checked.</summary>
/// <param name="RemotePath">The file on the server, normalized.</param>
/// <param name="LocalName">The name of the working copy; it passed <see cref="LocalFileName.IsSafe"/>.</param>
/// <param name="Context">What the caller put there (see <see cref="StoredEditJournal.Context"/>).</param>
/// <param name="Remote">The version of the server's file that the working copy was taken from, or that it was saved as.</param>
/// <param name="ContentSha256">The hash (32 bytes) of the working copy at that moment.</param>
/// <param name="LocalLength">The length of the working copy at that moment.</param>
/// <param name="LocalModifiedUtc">The time of the working copy at that moment.</param>
/// <param name="OpenedUtc">When the file was opened.</param>
internal sealed record EditJournal(
	string RemotePath,
	string LocalName,
	string Context,
	RemoteFileVersion Remote,
	byte[] ContentSha256,
	long LocalLength,
	DateTime LocalModifiedUtc,
	DateTimeOffset OpenedUtc);

internal enum EditJournalStatus
{
	/// <summary>There is no journal in the folder.</summary>
	Missing,

	/// <summary>There is a file, and it is not a journal this version can trust (<see cref="EditJournalReading.Problem"/> says why).</summary>
	Damaged,

	Valid,
}

internal readonly record struct EditJournalReading(EditJournalStatus Status, EditJournal? Journal, string? Problem);

/// <summary>
/// The journal and the lock of a working folder. The journal is replaced as a whole (written to a file of its own and moved over the old one, with the data on the disk
/// first), so a crash leaves the journal as it was or as it is meant to be, never half of either.
/// </summary>
internal static class EditJournalFile
{
	public const string FileName = ".filenq-edit.json";

	public const string LockFileName = ".filenq-edit.lock";

	/// <summary>The longest context that is written and read.</summary>
	public const int MaxContextLength = 2048;

	/// <summary>What the names of the folder's own files (the journal, its temporary file, the lock) start with.</summary>
	private const string NamePrefix = ".filenq-edit.";

	private const string TemporaryFileName = ".filenq-edit.json.tmp";

	private const int Version = 1;

	/// <summary>A journal is a few hundred bytes; a file larger than this is not one.</summary>
	private const int MaxBytes = 64 * 1024;

	public static async Task WriteAsync(string folder, EditJournal journal, CancellationToken cancellationToken)
	{
		StoredEditJournal stored = new()
		{
			Version = Version,
			RemotePath = journal.RemotePath,
			LocalName = journal.LocalName,
			Context = journal.Context,
			RemoteSize = journal.Remote.Size,
			RemoteModifiedUnixSeconds = journal.Remote.Modified.ToUnixTimeSeconds(),
			ContentSha256 = Convert.ToHexStringLower(journal.ContentSha256),
			LocalLength = journal.LocalLength,
			LocalModifiedUtc = new DateTimeOffset(DateTime.SpecifyKind(journal.LocalModifiedUtc, DateTimeKind.Utc)),
			OpenedUtc = journal.OpenedUtc,
		};

		byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(stored, EditJournalJsonContext.Strict.StoredEditJournal);
		string temporary = Path.Combine(folder, TemporaryFileName);
		string target = Path.Combine(folder, FileName);

		try
		{
			await using (FileStream stream = new(temporary, PrivateFile(FileMode.Create, FileAccess.Write, FileOptions.Asynchronous | FileOptions.WriteThrough)))
			{
				await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
			}

			File.Move(temporary, target, overwrite: true);
		}
		catch
		{
			TryDelete(temporary);

			throw;
		}
	}

	public static async Task<EditJournalReading> ReadAsync(string folder, CancellationToken cancellationToken)
	{
		string path = Path.Combine(folder, FileName);
		byte[] bytes;

		try
		{
			FileInfo info = new(path);

			if (!info.Exists)
				return new EditJournalReading(EditJournalStatus.Missing, null, null);

			if (info.Length > MaxBytes)
				return Damaged("The journal is too large to be one.");

			bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
		}
		catch (FileNotFoundException)
		{
			return new EditJournalReading(EditJournalStatus.Missing, null, null);
		}

		StoredEditJournal? stored;

		try
		{
			stored = JsonSerializer.Deserialize(bytes, EditJournalJsonContext.Strict.StoredEditJournal);
		}
		catch (JsonException)
		{
			return Damaged("The journal is not what this program writes.");
		}

		if (stored is null)
			return Damaged("The journal is empty.");

		return Check(stored);
	}

	/// <summary>Whether what was read is something to act on: whatever is used later as a path, a size or a time is looked at here, once.</summary>
	private static EditJournalReading Check(StoredEditJournal stored)
	{
		if (stored.Version != Version)
			return Damaged(string.Create(CultureInfo.InvariantCulture, $"The journal is of version {stored.Version}, which this program does not know."));

		if (!IsUsablePath(stored.RemotePath))
			return Damaged("The path of the file on the server is not valid.");

		if (!LocalFileName.IsSafe(stored.LocalName) || IsOwnName(stored.LocalName))
			return Damaged("The name of the working copy is not a safe name.");

		if (stored.Context.Length > MaxContextLength || stored.Context.Any(char.IsControl))
			return Damaged("The note about the login is not valid.");

		if (stored.RemoteSize < 0 || stored.LocalLength < 0)
			return Damaged("A size is negative.");

		DateTimeOffset remoteModified;

		try
		{
			remoteModified = DateTimeOffset.FromUnixTimeSeconds(stored.RemoteModifiedUnixSeconds);
		}
		catch (ArgumentOutOfRangeException)
		{
			return Damaged("The time of the file on the server is not valid.");
		}

		if (stored.ContentSha256.Length != 64 || !stored.ContentSha256.All(Uri.IsHexDigit))
			return Damaged("The hash of the working copy is not valid.");

		return new EditJournalReading(
			EditJournalStatus.Valid,
			new EditJournal(
				stored.RemotePath,
				stored.LocalName,
				stored.Context,
				new RemoteFileVersion(stored.RemoteSize, remoteModified, IsExact: true),
				Convert.FromHexString(stored.ContentSha256),
				stored.LocalLength,
				stored.LocalModifiedUtc.UtcDateTime,
				stored.OpenedUtc),
			Problem: null);
	}

	/// <summary>An absolute, normalized path that names an entry: what the session wrote.</summary>
	private static bool IsUsablePath(string path)
	{
		try
		{
			RemotePaths.ThrowIfInvalid(path, nameof(path));
			RemotePaths.ThrowIfNamesNoEntry(path, nameof(path));
		}
		catch (ArgumentException)
		{
			return false;
		}

		return RemotePaths.IsAbsolute(path) && string.Equals(RemotePaths.Normalize(path), path, StringComparison.Ordinal);
	}

	/// <summary>
	/// True for a name that the folder keeps for itself. A file on the server can be called anything, so the working copy of one that is called like that gets another name
	/// (<see cref="AvoidOwnNames"/>): it would otherwise be the lock, or be replaced by the journal. The comparison ignores case, because most file systems of
	/// the desktop do.
	/// </summary>
	public static bool IsOwnName(string name)
		=> name.StartsWith(NamePrefix, StringComparison.OrdinalIgnoreCase);

	/// <summary>A name for the working copy that is none of the folder's own.</summary>
	public static string AvoidOwnNames(string name)
		=> IsOwnName(name) ? "_" + name : name;

	/// <summary>A file that nobody else opens, and that is private to the user where the file system has modes (on Windows the folder of the application's data is private already).</summary>
	internal static FileStreamOptions PrivateFile(FileMode mode, FileAccess access, FileOptions options = FileOptions.None)
	{
		FileStreamOptions result = new() { Mode = mode, Access = access, Share = FileShare.None, Options = options };

		if (!OperatingSystem.IsWindows() && mode is FileMode.Create or FileMode.CreateNew)
			result.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

		return result;
	}

	private static EditJournalReading Damaged(string problem)
		=> new(EditJournalStatus.Damaged, null, problem);

	private static void TryDelete(string path)
	{
		try
		{
			File.Delete(path);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			// A file of the folder's own; it goes with the folder, and the next write replaces it.
		}
	}
}

/// <summary>
/// Held by whoever uses a working folder, for as long as it does. The system lets go of it when the process ends, however it ends, so a lock that nobody holds belongs
/// to a folder that nobody uses.
/// </summary>
internal sealed class EditFolderLock : IDisposable
{
	private FileStream? _stream;

	private EditFolderLock(FileStream stream)
	{
		_stream = stream;
	}

	/// <summary>Makes the lock of a new folder and takes it.</summary>
	public static EditFolderLock Create(string folder)
		=> new(Open(folder, FileMode.CreateNew));

	/// <summary>
	/// Takes the lock of a folder that has one, or says that somebody else holds it.
	/// </summary>
	/// <returns><see langword="null"/> when it is held.</returns>
	/// <exception cref="FileNotFoundException">The folder has no lock file.</exception>
	public static EditFolderLock? TryTake(string folder)
	{
		try
		{
			return new EditFolderLock(Open(folder, FileMode.Open));
		}
		catch (IOException ex) when (ex is not FileNotFoundException and not DirectoryNotFoundException && File.Exists(Path.Combine(folder, EditJournalFile.LockFileName)))
		{
			return null;
		}
	}

	public void Dispose()
		=> Interlocked.Exchange(ref _stream, null)?.Dispose();

	private static FileStream Open(string folder, FileMode mode)
		=> new(Path.Combine(folder, EditJournalFile.LockFileName), EditJournalFile.PrivateFile(mode, FileAccess.ReadWrite));
}
