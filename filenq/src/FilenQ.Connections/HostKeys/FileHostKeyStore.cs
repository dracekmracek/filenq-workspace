// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Text.Json;
using FilenQ.Shared;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilenQ.Connections.HostKeys;

/// <summary>
/// The keys the user decided to trust, kept between runs in one JSON file. The rules of <see cref="IHostKeyStore"/> hold exactly as in
/// <see cref="InMemoryHostKeyStore"/>; this class adds what a file needs:
/// <list type="bullet">
/// <item>A change is written to a temporary file, flushed to disk and moved over the old file, so a reader or a crash sees the old list or the new one, never half of one.
/// The list before the last change is kept next to the file as <c>.bak</c>.</item>
/// <item>A change is read, applied and written under a lock on <c>.lock</c> next to the file, so several processes (two windows, a background service) cannot lose each other's keys.</item>
/// <item>A file that cannot be read is an error and is never replaced: see <see cref="HostKeyStoreException"/>. A file of a newer version is left alone.</item>
/// <item>On Unix the file and the folders it creates belong to the user alone. On Windows the folder's inherited permissions apply, so keep the file in the user's profile.</item>
/// </list>
/// All file work runs on the thread pool; the caller never waits on the disk.
/// </summary>
public sealed class FileHostKeyStore : IHostKeyStore
{
	/// <summary>The newest layout of the file this version reads and writes.</summary>
	public const int FormatVersion = 1;

	private const int MaxFileBytes = 16 * 1024 * 1024;
	private const int MaxHosts = 100_000;
	private const int MaxKeysPerHost = 32;
	private const int ReadAttempts = 6;
	private const int ReplaceAttempts = 9;
	private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
	private const UnixFileMode PrivateDirectory = PrivateFile | UnixFileMode.UserExecute;

	private readonly string _lockPath;
	private readonly string _backupPath;
	private readonly ILogger _logger;
	private readonly Lock _writers = new();

	/// <param name="filePath">The file; it and its folder are created by the first change.</param>
	/// <param name="logger">Receives counts and failure types, never host names or the path.</param>
	public FileHostKeyStore(string filePath, ILogger? logger = null)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

		if (Path.EndsInDirectorySeparator(filePath))
			throw new ArgumentException("The path must name a file.", nameof(filePath));

		FilePath = Path.GetFullPath(filePath);
		_lockPath = FilePath + ".lock";
		_backupPath = FilePath + ".bak";
		_logger = logger ?? NullLogger.Instance;
	}

	/// <summary>The full path of the file.</summary>
	public string FilePath { get; }

	/// <summary>How long a change waits for another process that holds the file.</summary>
	internal TimeSpan LockTimeout { get; set; } = TimeSpan.FromSeconds(10);

	/// <summary>Called when the new file is complete and before it replaces the old one; a test throws here to make a crash.</summary>
	internal Action? BeforeReplace { get; set; }

	public ValueTask<IReadOnlyList<HostPublicKey>> GetKeysAsync(HostEndpoint host, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(host);
		cancellationToken.ThrowIfCancellationRequested();

		return new ValueTask<IReadOnlyList<HostPublicKey>>(Task.Run(Lookup, cancellationToken));

		IReadOnlyList<HostPublicKey> Lookup()
			=> Read(cancellationToken).TryGetValue(host, out List<TrustedHostKey>? keys)
				? [.. keys.Select(trusted => trusted.Key)]
				: [];
	}

	/// <summary>Every trusted key with the time it was trusted, ordered by host, port and key type: what a list of known hosts shows.</summary>
	public ValueTask<IReadOnlyList<TrustedHostKey>> ListAsync(CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();

		return new ValueTask<IReadOnlyList<TrustedHostKey>>(Task.Run(ListAll, cancellationToken));

		IReadOnlyList<TrustedHostKey> ListAll()
			=> [.. Read(cancellationToken).Values
				.SelectMany(keys => keys)
				.OrderBy(trusted => trusted.Host.Host, StringComparer.Ordinal)
				.ThenBy(trusted => trusted.Host.Port)
				.ThenBy(trusted => trusted.Key.KeyType, StringComparer.Ordinal)];
	}

	public ValueTask AddAsync(TrustedHostKey key, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(key);
		cancellationToken.ThrowIfCancellationRequested();

		return new ValueTask(Task.Run(AddKey, cancellationToken));

		void AddKey()
			=> Change(
				state =>
				{
					if (!state.TryGetValue(key.Host, out List<TrustedHostKey>? trusted))
						state[key.Host] = trusted = [];

					if (trusted.Exists(existing => existing.Key.Equals(key.Key)))
						return false;

					// Replacing a trusted key is a deliberate act (RemoveHostAsync), never a side effect of approving a prompt.
					TrustedHostKey? sameType = trusted.Find(existing => string.Equals(existing.Key.KeyType, key.Key.KeyType, StringComparison.Ordinal));

					if (sameType is not null)
						throw new HostKeyConflictException(key.Host, sameType.Key, key.Key);

					trusted.Add(key with { AddedAtUtc = key.AddedAtUtc.ToUniversalTime() });

					return true;
				},
				cancellationToken);
	}

	public ValueTask<int> RemoveHostAsync(HostEndpoint host, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(host);
		cancellationToken.ThrowIfCancellationRequested();

		return new ValueTask<int>(Task.Run(RemoveKeys, cancellationToken));

		int RemoveKeys()
		{
			int removed = 0;

			Change(
				state =>
				{
					if (!state.Remove(host, out List<TrustedHostKey>? trusted))
						return false;

					removed = trusted.Count;

					return true;
				},
				cancellationToken);

			return removed;
		}
	}

	/// <summary>Reads, changes and writes the list under both locks. <paramref name="change"/> returns false when it changed nothing, and then nothing is written.</summary>
	private void Change(Func<Dictionary<HostEndpoint, List<TrustedHostKey>>, bool> change, CancellationToken cancellationToken)
	{
		lock (_writers)
		{
			using FileStream fileLock = AcquireLock(cancellationToken);

			Dictionary<HostEndpoint, List<TrustedHostKey>> state = Read(cancellationToken);

			if (!change(state))
				return;

			cancellationToken.ThrowIfCancellationRequested();
			Write(state, cancellationToken);
		}
	}

	private FileStream AcquireLock(CancellationToken cancellationToken)
	{
		string directory = Path.GetDirectoryName(FilePath)!;

		if (OperatingSystem.IsWindows())
			_ = Directory.CreateDirectory(directory);
		else
			_ = Directory.CreateDirectory(directory, PrivateDirectory);

		long start = Stopwatch.GetTimestamp();
		int delay = 5;

		while (true)
		{
			cancellationToken.ThrowIfCancellationRequested();

			try
			{
				// Another process holding the lock is an IOException (a sharing violation on Windows, a refused flock elsewhere): wait for it.
				return new FileStream(_lockPath, PrivateOptions(FileMode.OpenOrCreate, FileAccess.ReadWrite, FileOptions.None));
			}
			catch (Exception ex) when (ex is IOException and not (FileNotFoundException or DirectoryNotFoundException or PathTooLongException or DriveNotFoundException))
			{
				if (Stopwatch.GetElapsedTime(start) >= LockTimeout)
					throw new HostKeyStoreLockedException(FilePath, ex);
			}

			_ = cancellationToken.WaitHandle.WaitOne(delay);
			delay = Math.Min(delay * 2, 100);
		}
	}

	/// <summary>The list in the file; an empty one when there is no file yet. Every other failure is an exception, never an empty list.</summary>
	private Dictionary<HostEndpoint, List<TrustedHostKey>> Read(CancellationToken cancellationToken)
	{
		byte[]? bytes = ReadFile(cancellationToken);

		if (bytes is null)
			return [];

		try
		{
			return Parse(bytes);
		}
		catch (HostKeyStoreException ex)
		{
			Type errorType = ex.GetType();
			FileHostKeyStoreLog.Unusable(_logger, errorType);

			throw;
		}
	}

	private byte[]? ReadFile(CancellationToken cancellationToken)
	{
		for (int attempt = 1; ; attempt++)
		{
			cancellationToken.ThrowIfCancellationRequested();

			try
			{
				// Others may replace the file while it is read (Delete) and may read it (Read); the old file stays complete until this stream is closed.
				using FileStream stream = new(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan);

				if (stream.Length > MaxFileBytes)
					throw Corrupt("it is larger than 16 MiB");

				byte[] bytes = new byte[(int)stream.Length];
				stream.ReadExactly(bytes);

				return bytes;
			}
			catch (FileNotFoundException)
			{
				return null;
			}
			catch (DirectoryNotFoundException)
			{
				return null;
			}
			catch (HostKeyStoreException)
			{
				throw;
			}
			catch (IOException ex) when (attempt < ReadAttempts)
			{
				// A scanner or another process has the file open without sharing, or the file was shortened under the read.
				Type errorType = ex.GetType();
				FileHostKeyStoreLog.ReadRetried(_logger, attempt, errorType);
				_ = cancellationToken.WaitHandle.WaitOne(20 * attempt);
			}
		}
	}

	private Dictionary<HostEndpoint, List<TrustedHostKey>> Parse(byte[] bytes)
	{
		if (StoredFileBytes.IsUtf16(bytes))
			throw Corrupt("it is saved as UTF-16 text and must be UTF-8");

		ReadOnlyMemory<byte> text = StoredFileBytes.WithoutUtf8Mark(bytes);
		int version = ReadVersion(text);

		if (version > FormatVersion)
			throw new HostKeyStoreTooNewException(FilePath, version, FormatVersion);

		if (version < 1)
			throw Corrupt("the version is not valid");

		StoredHostKeyFile? file;

		try
		{
			file = JsonSerializer.Deserialize(text.Span, HostKeyFileJsonContext.Strict.StoredHostKeyFile);
		}
		catch (JsonException ex)
		{
			throw Corrupt($"it cannot be read ({ex.Message})", ex);
		}

		if (file is null)
			throw Corrupt("it holds no list of hosts");

		if (file.Hosts.Count > MaxHosts)
			throw Corrupt("it lists too many hosts");

		Dictionary<HostEndpoint, List<TrustedHostKey>> state = [];
		HashSet<HostEndpoint> seen = [];

		foreach (StoredHost host in file.Hosts)
		{
			HostEndpoint endpoint = ReadEndpoint(host);

			if (!seen.Add(endpoint))
				throw Corrupt("a host is listed twice");

			if (host.Keys.Count > MaxKeysPerHost)
				throw Corrupt("a host has too many keys");

			List<TrustedHostKey> keys = new(host.Keys.Count);

			foreach (StoredKey stored in host.Keys)
			{
				HostPublicKey key = ReadKey(stored);

				if (keys.Exists(existing => string.Equals(existing.Key.KeyType, key.KeyType, StringComparison.Ordinal)))
					throw Corrupt("a host has two keys of one type");

				keys.Add(new TrustedHostKey(endpoint, key, stored.AddedUtc.ToUniversalTime()));
			}

			if (keys.Count > 0)
				state[endpoint] = keys;
		}

		return state;
	}

	/// <summary>The version is read first and apart from the rest, so that a file of a newer layout is recognized as that and not as damaged.</summary>
	private int ReadVersion(ReadOnlyMemory<byte> text)
	{
		try
		{
			using JsonDocument document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 16 });
			JsonElement root = document.RootElement;

			if (root.ValueKind is JsonValueKind.Object
				&& root.TryGetProperty("version", out JsonElement version)
				&& version.ValueKind is JsonValueKind.Number
				&& version.TryGetInt32(out int number))
			{
				return number;
			}
		}
		catch (JsonException ex)
		{
			throw Corrupt($"it is not valid JSON ({ex.Message})", ex);
		}

		throw Corrupt("it has no version");
	}

	private HostEndpoint ReadEndpoint(StoredHost host)
	{
		try
		{
			return new HostEndpoint(host.Host, host.Port);
		}
		catch (ArgumentException ex)
		{
			throw Corrupt("a host has an invalid name or port", ex);
		}
	}

	private HostPublicKey ReadKey(StoredKey stored)
	{
		byte[] blob;

		try
		{
			blob = Convert.FromBase64String(stored.Key);
		}
		catch (FormatException ex)
		{
			throw Corrupt("a key is not valid base64", ex);
		}

		HostPublicKey key;

		try
		{
			key = new HostPublicKey(blob);
		}
		catch (ArgumentException ex)
		{
			throw Corrupt("a key is not a well-formed SSH public key", ex);
		}

		if (!string.Equals(stored.Type, key.KeyType, StringComparison.Ordinal))
			throw Corrupt("the type of a key does not match the key");

		if (!string.Equals(stored.Fingerprint, key.FingerprintSha256, StringComparison.Ordinal))
			throw Corrupt("the fingerprint of a key does not match the key");

		return key;
	}

	private void Write(Dictionary<HostEndpoint, List<TrustedHostKey>> state, CancellationToken cancellationToken)
	{
		List<StoredHost> hosts =
		[
			.. state
				.Where(entry => entry.Value.Count > 0)
				.OrderBy(entry => entry.Key.Host, StringComparer.Ordinal)
				.ThenBy(entry => entry.Key.Port)
				.Select(entry => new StoredHost
				{
					Host = entry.Key.Host,
					Port = entry.Key.Port,
					Keys =
					[
						.. entry.Value
							.OrderBy(trusted => trusted.Key.KeyType, StringComparer.Ordinal)
							.Select(trusted => new StoredKey
							{
								Type = trusted.Key.KeyType,
								Key = Convert.ToBase64String(trusted.Key.AsSpan()),
								Fingerprint = trusted.Key.FingerprintSha256,
								AddedUtc = trusted.AddedAtUtc,
							}),
					],
				}),
		];

		byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(
			new StoredHostKeyFile { Version = FormatVersion, Hosts = hosts },
			HostKeyFileJsonContext.Strict.StoredHostKeyFile);

		string directory = Path.GetDirectoryName(FilePath)!;
		string temporary = Path.Combine(directory, $".{Path.GetFileName(FilePath)}.{Guid.NewGuid():N}.tmp");

		try
		{
			using (FileStream stream = new(temporary, PrivateOptions(FileMode.CreateNew, FileAccess.Write, FileOptions.WriteThrough)))
			{
				stream.Write(bytes);
				stream.Flush(flushToDisk: true);
			}

			BeforeReplace?.Invoke();
			KeepBackup();
			Replace(temporary, cancellationToken);
		}
		catch
		{
			DeleteQuietly(temporary);

			throw;
		}

		int keyCount = hosts.Sum(host => host.Keys.Count);
		FileHostKeyStoreLog.Written(_logger, hosts.Count, keyCount);
	}

	/// <summary>The backup is a convenience: not being able to make it must not stop the user from trusting a server.</summary>
	private void KeepBackup()
	{
		if (!File.Exists(FilePath))
			return;

		try
		{
			File.Copy(FilePath, _backupPath, overwrite: true);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			Type errorType = ex.GetType();
			FileHostKeyStoreLog.BackupFailed(_logger, errorType);
		}
	}

	private void Replace(string temporary, CancellationToken cancellationToken)
	{
		for (int attempt = 1; ; attempt++)
		{
			try
			{
				AtomicFile.Replace(temporary, FilePath);

				return;
			}
			catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < ReplaceAttempts)
			{
				// Windows: a scanner or an indexer may hold the old file for a moment without letting it be replaced.
				Type errorType = ex.GetType();
				FileHostKeyStoreLog.ReplaceRetried(_logger, attempt, errorType);
				_ = cancellationToken.WaitHandle.WaitOne(25 * attempt);
			}
		}
	}

	/// <summary>Options for a file only this process has open, and that only the user may read on Unix.</summary>
	private static FileStreamOptions PrivateOptions(FileMode mode, FileAccess access, FileOptions options)
	{
		FileStreamOptions result = new() { Mode = mode, Access = access, Share = FileShare.None, Options = options, BufferSize = 1 };

		if (!OperatingSystem.IsWindows())
			result.UnixCreateMode = PrivateFile;

		return result;
	}

	private static void DeleteQuietly(string path)
	{
		try
		{
			File.Delete(path);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			// A leftover temporary file does no harm: nothing reads it, and its name cannot collide.
		}
	}

	private HostKeyStoreCorruptException Corrupt(string reason, Exception? innerException = null)
		=> new(FilePath, reason, innerException);
}
