// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Text.Json;
using FilenQ.Connections.HostKeys;
using FilenQ.Shared;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilenQ.Connections.Certificates;

/// <summary>
/// The certificates a person decided to trust, kept between runs in one JSON file. The rules of <see cref="ICertificateStore"/> hold exactly as in <see cref="InMemoryCertificateStore"/>;
/// this class adds what a file needs, in the way <see cref="FileHostKeyStore"/> does it for host keys:
/// <list type="bullet">
/// <item>A change is written to a temporary file, flushed to disk and moved over the old file, so a reader or a crash sees the old list or the new one, never half of one.
/// The list before the last change is kept next to the file as <c>.bak</c>.</item>
/// <item>A change is read, applied and written under a lock on <c>.lock</c> next to the file, so several processes (two windows, a background service) cannot lose each other's certificates.</item>
/// <item>A file that cannot be read is an error and is never replaced: see <see cref="CertificateStoreException"/>. A file of a newer version is left alone.</item>
/// <item>On Unix the file and the folders it creates belong to the user alone. On Windows the folder's inherited permissions apply, so keep the file in the user's profile.</item>
/// </list>
/// All file work runs on the thread pool; the caller never waits on the disk.
/// </summary>
public sealed class FileCertificateStore : ICertificateStore
{
	/// <summary>The newest layout of the file this version reads and writes.</summary>
	public const int FormatVersion = 1;

	private const int MaxFileBytes = 16 * 1024 * 1024;
	private const int MaxCertificates = 50_000;
	private const int ReadAttempts = 6;
	private const int ReplaceAttempts = 9;
	private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
	private const UnixFileMode PrivateDirectory = PrivateFile | UnixFileMode.UserExecute;

	private readonly string _lockPath;
	private readonly string _backupPath;
	private readonly ILogger _logger;
	private readonly Lock _writers = new();

	/// <param name="filePath">The file; it and its folder are created by the first change.</param>
	/// <param name="logger">Receives counts and failure types, never host names, subjects or the path.</param>
	public FileCertificateStore(string filePath, ILogger? logger = null)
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

	public ValueTask<TrustedCertificate?> FindAsync(HostEndpoint host, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(host);
		cancellationToken.ThrowIfCancellationRequested();

		return new ValueTask<TrustedCertificate?>(Task.Run(() => Read(cancellationToken).GetValueOrDefault(host), cancellationToken));
	}

	public ValueTask<IReadOnlyList<TrustedCertificate>> ListAsync(CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();

		return new ValueTask<IReadOnlyList<TrustedCertificate>>(Task.Run(() => CertificateOrder.Sorted(Read(cancellationToken).Values), cancellationToken));
	}

	public ValueTask AddAsync(TrustedCertificate certificate, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(certificate);
		cancellationToken.ThrowIfCancellationRequested();

		return new ValueTask(Task.Run(AddCertificate, cancellationToken));

		void AddCertificate()
			=> Change(
				state =>
				{
					if (!state.TryGetValue(certificate.Host, out TrustedCertificate? trusted))
					{
						state[certificate.Host] = certificate;

						return true;
					}

					// Replacing a trusted certificate is a deliberate act (RemoveHostAsync), never a side effect of approving a prompt.
					if (!string.Equals(trusted.FingerprintSha256, certificate.FingerprintSha256, StringComparison.Ordinal))
						throw new CertificateConflictException(certificate.Host, trusted, certificate);

					return false;
				},
				cancellationToken);
	}

	public ValueTask<bool> RemoveHostAsync(HostEndpoint host, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(host);
		cancellationToken.ThrowIfCancellationRequested();

		return new ValueTask<bool>(Task.Run(RemoveCertificate, cancellationToken));

		bool RemoveCertificate()
		{
			bool removed = false;

			Change(state => removed = state.Remove(host), cancellationToken);

			return removed;
		}
	}

	/// <summary>Reads, changes and writes the list under both locks. <paramref name="change"/> returns false when it changed nothing, and then nothing is written.</summary>
	private void Change(Func<Dictionary<HostEndpoint, TrustedCertificate>, bool> change, CancellationToken cancellationToken)
	{
		lock (_writers)
		{
			using FileStream fileLock = AcquireLock(cancellationToken);

			Dictionary<HostEndpoint, TrustedCertificate> state = Read(cancellationToken);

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
					throw new CertificateStoreLockedException(FilePath, ex);
			}

			_ = cancellationToken.WaitHandle.WaitOne(delay);
			delay = Math.Min(delay * 2, 100);
		}
	}

	/// <summary>The list in the file; an empty one when there is no file yet. Every other failure is an exception, never an empty list.</summary>
	private Dictionary<HostEndpoint, TrustedCertificate> Read(CancellationToken cancellationToken)
	{
		byte[]? bytes = ReadFile(cancellationToken);

		if (bytes is null)
			return [];

		try
		{
			return Parse(bytes);
		}
		catch (CertificateStoreException ex)
		{
			Type errorType = ex.GetType();
			FileCertificateStoreLog.Unusable(_logger, errorType);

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
			catch (CertificateStoreException)
			{
				throw;
			}
			catch (IOException ex) when (attempt < ReadAttempts)
			{
				// A scanner or another process has the file open without sharing, or the file was shortened under the read.
				Type errorType = ex.GetType();
				FileCertificateStoreLog.ReadRetried(_logger, attempt, errorType);
				_ = cancellationToken.WaitHandle.WaitOne(20 * attempt);
			}
		}
	}

	private Dictionary<HostEndpoint, TrustedCertificate> Parse(byte[] bytes)
	{
		if (StoredFileBytes.IsUtf16(bytes))
			throw Corrupt("it is saved as UTF-16 text and must be UTF-8");

		ReadOnlyMemory<byte> text = StoredFileBytes.WithoutUtf8Mark(bytes);
		int version = ReadVersion(text);

		if (version > FormatVersion)
			throw new CertificateStoreTooNewException(FilePath, version, FormatVersion);

		if (version < 1)
			throw Corrupt("the version is not valid");

		StoredCertificateFile? file;

		try
		{
			file = JsonSerializer.Deserialize(text.Span, CertificateFileJsonContext.Strict.StoredCertificateFile);
		}
		catch (JsonException ex)
		{
			throw Corrupt($"it cannot be read ({ex.Message})", ex);
		}

		if (file is null)
			throw Corrupt("it holds no list of certificates");

		if (file.Certificates.Count > MaxCertificates)
			throw Corrupt("it lists too many certificates");

		Dictionary<HostEndpoint, TrustedCertificate> state = [];

		foreach (StoredCertificate stored in file.Certificates)
		{
			TrustedCertificate certificate = ReadCertificate(stored);

			if (!state.TryAdd(certificate.Host, certificate))
				throw Corrupt("a host is listed twice");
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

	private TrustedCertificate ReadCertificate(StoredCertificate stored)
	{
		HostEndpoint host;

		try
		{
			host = new HostEndpoint(stored.Host, stored.Port);
		}
		catch (ArgumentException ex)
		{
			throw Corrupt("a certificate has an invalid host name or port", ex);
		}

		try
		{
			return new TrustedCertificate(host, stored.Fingerprint, stored.Subject, stored.NotAfterUtc, stored.AddedUtc);
		}
		catch (ArgumentException ex)
		{
			throw Corrupt("a certificate has an invalid fingerprint or subject", ex);
		}
	}

	private void Write(Dictionary<HostEndpoint, TrustedCertificate> state, CancellationToken cancellationToken)
	{
		List<StoredCertificate> certificates =
		[
			.. CertificateOrder.Sorted(state.Values).Select(certificate => new StoredCertificate
			{
				Host = certificate.Host.Host,
				Port = certificate.Host.Port,
				Fingerprint = certificate.FingerprintSha256,
				Subject = certificate.Subject,
				NotAfterUtc = certificate.NotAfterUtc,
				AddedUtc = certificate.AddedAtUtc,
			}),
		];

		byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(
			new StoredCertificateFile { Version = FormatVersion, Certificates = certificates },
			CertificateFileJsonContext.Strict.StoredCertificateFile);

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

		FileCertificateStoreLog.Written(_logger, certificates.Count);
	}

	/// <summary>The backup is a convenience: not being able to make it must not stop a person from trusting a server.</summary>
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
			FileCertificateStoreLog.BackupFailed(_logger, errorType);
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
				FileCertificateStoreLog.ReplaceRetried(_logger, attempt, errorType);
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

	private CertificateStoreCorruptException Corrupt(string reason, Exception? innerException = null)
		=> new(FilePath, reason, innerException);
}
