// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Databases.Export;

/// <summary>A failure to prepare, write or put in place the file of an export, with what kind of failure it is.</summary>
internal sealed class ExportFileException(ExportFailureKind kind, Exception? innerException = null) : Exception(kind.ToString(), innerException)
{
	/// <summary>What kind of failure it is.</summary>
	public ExportFailureKind Kind { get; } = kind;
}

/// <summary>
/// The file of an export while it is written. The rows go to a file of its own beside the target, which nobody else can open while it is written, and a file that is complete takes the place of the
/// target in one step, so that a person never finds a half-written file under the name they chose, and a file that was there is never lost to a failure or a cancellation. A file that is not
/// committed is deleted when this is disposed.
/// </summary>
internal sealed class ExportFile : IAsyncDisposable
{
	private const string PartSuffix = ".filenq-part";

	private readonly string _target;
	private readonly string _part;
	private readonly bool _overwrite;
	private bool _committed;

	private ExportFile(string target, string part, bool overwrite, FileStream stream)
	{
		_target = target;
		_part = part;
		_overwrite = overwrite;
		Stream = stream;
	}

	/// <summary>The stream the rows are written to.</summary>
	public FileStream Stream { get; }

	/// <summary>
	/// Checks the path and opens the file the rows are written to. Nothing is created at the target. The temporary file is made beside the target, on the same volume, because that is the only
	/// place from which a file can be put in place in one step, and it is readable by its owner alone on systems that have such modes, because an export holds what the database holds. A target
	/// that is to be replaced is tried before anything is read, so that a file that is open in another program or cannot be written is found out at once and not when the export is over.
	/// </summary>
	/// <exception cref="ExportFileException">The path cannot be used, or the file cannot be made; <see cref="ExportFileException.Kind"/> says which.</exception>
	public static ExportFile Create(string path, bool overwrite)
	{
		string target = Resolve(path);
		string directory = Path.GetDirectoryName(target)!;

		try
		{
			if (Directory.Exists(target))
				throw new ExportFileException(ExportFailureKind.TargetIsFolder);

			if (!Directory.Exists(directory))
				throw new ExportFileException(ExportFailureKind.FolderMissing);

			if (File.Exists(target))
			{
				if (!overwrite)
					throw new ExportFileException(ExportFailureKind.TargetExists);

				using FileStream probe = new(target, FileMode.Open, FileAccess.Write, FileShare.None);
			}

			string part = Path.Combine(directory, $"{Guid.NewGuid():N}{PartSuffix}");
			FileStreamOptions options = new()
			{
				Mode = FileMode.CreateNew,
				Access = FileAccess.Write,
				Share = FileShare.None,
				BufferSize = 0,
				Options = FileOptions.Asynchronous,
			};

			// Windows gives the file the permissions of the folder; the systems that have modes give it the owner's alone.
			if (!OperatingSystem.IsWindows())
				options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

			return new ExportFile(target, part, overwrite, new FileStream(part, options));
		}
		catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
		{
			throw new ExportFileException(ExportFailureKind.InvalidPath, ex);
		}
		catch (Exception ex) when (ex is not ExportFileException && ExportFileErrors.Classify(ex) is { } kind)
		{
			throw new ExportFileException(kind, ex);
		}
	}

	/// <summary>
	/// Makes the file whole and puts it in place of the target. The data are on the disk before the name is, so that a crash does not leave the name on a file that is not whole.
	/// </summary>
	/// <exception cref="ExportFileException">The file could not be written out or put in place.</exception>
	public async Task CommitAsync(CancellationToken cancellationToken)
	{
		try
		{
			await Stream.FlushAsync(cancellationToken).ConfigureAwait(false);
			Stream.Flush(flushToDisk: true);
			await Stream.DisposeAsync().ConfigureAwait(false);

			cancellationToken.ThrowIfCancellationRequested();

			try
			{
				File.Move(_part, _target, _overwrite);
			}
			catch (IOException) when (!_overwrite && File.Exists(_target))
			{
				// Someone made the file after the export was asked for; it is not replaced unless the person said so.
				throw new ExportFileException(ExportFailureKind.TargetExists);
			}

			_committed = true;
		}
		catch (Exception ex) when (ex is not ExportFileException and not OperationCanceledException && ExportFileErrors.Classify(ex) is { } kind)
		{
			throw new ExportFileException(kind, ex);
		}
	}

	/// <summary>Closes the file, and deletes the temporary file unless it was committed.</summary>
	public async ValueTask DisposeAsync()
	{
		try
		{
			await Stream.DisposeAsync().ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
		{
			// A file that cannot be closed cannot be written either; what matters here is that it is gone.
		}

		if (_committed)
			return;

		try
		{
			File.Delete(_part);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			// Left behind, under a name that says what it is; a later export does not use it.
		}
	}

	private static string Resolve(string path)
	{
		string full;

		try
		{
			if (!Path.IsPathFullyQualified(path))
				throw new ExportFileException(ExportFailureKind.InvalidPath);

			full = Path.GetFullPath(path);
		}
		catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
		{
			throw new ExportFileException(ExportFailureKind.InvalidPath, ex);
		}

		// A name that ends in a separator, or the root of a volume, names a folder, not a file.
		if (Path.GetFileName(full).Length is 0 || Path.GetDirectoryName(full) is null)
			throw new ExportFileException(ExportFailureKind.InvalidPath);

		return full;
	}
}
