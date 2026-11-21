// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Frozen;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace FilenQ.Connections.Keys;

/// <summary>What is wrong with the name that a user typed for a key file.</summary>
public enum SshKeyFileNameProblem
{
	/// <summary>Nothing, or only spaces.</summary>
	Empty,

	/// <summary>A path or a folder reference instead of a plain name: the folder is chosen separately.</summary>
	NotAPlainName,

	/// <summary>A character that a file name cannot hold, such as <c>:</c> or <c>*</c> on Windows, or a control character.</summary>
	InvalidCharacter,

	/// <summary>The name of a device on Windows (<c>CON</c>, <c>NUL</c>, <c>COM1</c> and so on), which opens the device instead of making a file.</summary>
	ReservedName,

	/// <summary>The name ends with <c>.pub</c>, which is how the file of the public key is named; the private key would be taken for a public one.</summary>
	LooksLikePublicKey,

	/// <summary>Too long for the name and the <c>.pub</c> of the public key to fit into the limit of 255 characters.</summary>
	TooLong,
}

/// <summary>The two files that <see cref="SshKeyFiles.SaveAsync"/> made.</summary>
/// <param name="PrivateKeyPath">The file of the private key.</param>
/// <param name="PublicKeyPath">The file of the public key: the path of the private one and <c>.pub</c>.</param>
public sealed record SavedSshKey(string PrivateKeyPath, string PublicKeyPath);

/// <summary>A file for a key exists already. A key file is never replaced: the private key may be the only copy of the key that opens a server.</summary>
public sealed class SshKeyFileExistsException(string path)
	: IOException($"The file '{path}' exists already. A key file is never replaced; choose another name.")
{
	/// <summary>The file that is in the way: the private key file or its <c>.pub</c> file.</summary>
	public string Path { get; } = path;
}

/// <summary>Saves a generated key in two files, in the way <c>ssh-keygen</c> does and as securely as the operating system allows.</summary>
public static class SshKeyFiles
{
	private const int MaxNameLength = 251;
	private const string PublicKeySuffix = ".pub";

	private const string CharactersWindowsRejects = ":*?\"<>|";

	private static readonly FrozenSet<string> ReservedDeviceNames = new[]
	{
		"CON", "PRN", "AUX", "NUL",
		"COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
		"LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
	}.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

	/// <summary>Tells what is wrong with a file name for a private key, or <see langword="null"/> when it will do. A user interface asks this while the name is typed.</summary>
	public static SshKeyFileNameProblem? CheckFileName(string? name)
	{
		if (string.IsNullOrWhiteSpace(name))
			return SshKeyFileNameProblem.Empty;

		if (name.Length > MaxNameLength)
			return SshKeyFileNameProblem.TooLong;

		if (name is "." or ".." || name.AsSpan().IndexOfAny('/', '\\') >= 0)
			return SshKeyFileNameProblem.NotAPlainName;

		foreach (char c in name)
		{
			if (char.IsControl(c) || CharactersWindowsRejects.Contains(c, StringComparison.Ordinal))
				return SshKeyFileNameProblem.InvalidCharacter;
		}

		// Windows drops a trailing space or dot without saying so, and the file would get another name than the one that was asked for.
		if (name[^1] is ' ' or '.')
			return SshKeyFileNameProblem.InvalidCharacter;

		if (name.EndsWith(PublicKeySuffix, StringComparison.OrdinalIgnoreCase))
			return SshKeyFileNameProblem.LooksLikePublicKey;

		// Windows finds a device by the part before the first dot ("nul.txt" is the device NUL).
		int dot = name.IndexOf('.', StringComparison.Ordinal);
		string stem = dot < 0 ? name : name[..dot];

		return ReservedDeviceNames.Contains(stem.TrimEnd()) ? SshKeyFileNameProblem.ReservedName : null;
	}

	/// <summary>
	/// Writes the private key to <paramref name="fileName"/> in <paramref name="directory"/> and the public key to the same name with <c>.pub</c>. Neither file is ever replaced
	/// (<see cref="SshKeyFileExistsException"/>), the folder is made if it is missing, and a file that this call made is removed again when the call fails, so that a failure leaves
	/// nothing half written behind. The private key file is private from its first byte: <c>0600</c> on Unix, and on Windows a protected access list that gives access to its
	/// owner alone, which is also what OpenSSH for Windows insists on.
	/// </summary>
	/// <param name="key">The key.</param>
	/// <param name="directory">The folder, as a full path.</param>
	/// <param name="fileName">The name of the private key file, checked with <see cref="CheckFileName"/>.</param>
	/// <param name="passphrase"><see langword="null"/> or empty to save the private key without encryption; otherwise see <see cref="GeneratedSshKey.ExportPrivateKey"/>.</param>
	/// <param name="kdfRounds">See <see cref="GeneratedSshKey.ExportPrivateKey"/>.</param>
	/// <param name="cancellationToken">Cancels the call; what was written is removed.</param>
	/// <exception cref="ArgumentException">The folder is not a full path, the name is not acceptable or the passphrase is too short.</exception>
	/// <exception cref="SshKeyFileExistsException">One of the two files exists already.</exception>
	/// <exception cref="IOException">The files could not be written (a full disk, a folder that cannot be made).</exception>
	/// <exception cref="UnauthorizedAccessException">The folder does not allow the user to write.</exception>
	public static Task<SavedSshKey> SaveAsync(
		GeneratedSshKey key,
		string directory,
		string fileName,
		string? passphrase = null,
		int kdfRounds = GeneratedSshKey.DefaultKdfRounds,
		CancellationToken cancellationToken = default)
		=> SaveAsync(key, directory, fileName, passphrase, kdfRounds, OpenNew, cancellationToken);

	/// <summary>The same with the creation of a file in the caller's hands, which is how a test makes a disk that fills up between the two files.</summary>
	/// <param name="open">Makes a file that must not exist yet and opens it for writing; the flag says that the content is a private key.</param>
	internal static async Task<SavedSshKey> SaveAsync(
		GeneratedSshKey key,
		string directory,
		string fileName,
		string? passphrase,
		int kdfRounds,
		Func<string, bool, FileStream> open,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(key);
		ArgumentException.ThrowIfNullOrWhiteSpace(directory);

		if (!Path.IsPathFullyQualified(directory))
			throw new ArgumentException("The folder must be a full path.", nameof(directory));

		if (CheckFileName(fileName) is { } problem)
			throw new ArgumentException($"The file name is not acceptable: {problem}.", nameof(fileName));

		string privatePath = Path.Combine(directory, fileName);
		string publicPath = privatePath + PublicKeySuffix;

		cancellationToken.ThrowIfCancellationRequested();
		ThrowIfExists(privatePath);
		ThrowIfExists(publicPath);

		// The key derivation of a passphrase takes a noticeable moment; the caller may be an interface that must not freeze.
		byte[] privateBytes = await Task.Run(() => key.ExportPrivateKey(passphrase, kdfRounds), CancellationToken.None).ConfigureAwait(false);
		byte[] publicBytes = Encoding.UTF8.GetBytes(key.PublicKeyLine + "\n");
		List<string> made = [];

		try
		{
			cancellationToken.ThrowIfCancellationRequested();
			EnsureDirectory(directory);

			await WriteNewAsync(privatePath, privateBytes, secret: true, open, made, cancellationToken).ConfigureAwait(false);
			await WriteNewAsync(publicPath, publicBytes, secret: false, open, made, cancellationToken).ConfigureAwait(false);

			return new SavedSshKey(privatePath, publicPath);
		}
		catch
		{
			foreach (string path in made)
			{
				try
				{
					File.Delete(path);
				}
				catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
				{
					// Nothing more can be done for a file that cannot be removed; the original failure is what the caller needs to know.
				}
			}

			throw;
		}
		finally
		{
			CryptographicOperations.ZeroMemory(privateBytes);
		}
	}

	private static void ThrowIfExists(string path)
	{
		// The creation below is exclusive anyway; this is for a clear message first.
		if (IsOccupied(path))
			throw new SshKeyFileExistsException(path);
	}

	/// <summary>Whether anything is at the path: a file, a folder, or a link, which may lead nowhere (and is never followed: that is how a key would be written over another file).</summary>
	private static bool IsOccupied(string path)
		=> File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget is not null;

	private static void EnsureDirectory(string directory)
	{
		if (Directory.Exists(directory))
			return;

		// The folder for keys is for the user alone, as ssh-keygen makes ~/.ssh.
		if (OperatingSystem.IsWindows())
			_ = Directory.CreateDirectory(directory);
		else
			_ = Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
	}

	private static async Task WriteNewAsync(string path, byte[] content, bool secret, Func<string, bool, FileStream> open, List<string> made, CancellationToken cancellationToken)
	{
		FileStream stream;

		try
		{
			stream = open(path, secret);
		}
		catch (IOException) when (IsOccupied(path))
		{
			// Somebody made it between the check and now.
			throw new SshKeyFileExistsException(path);
		}

		made.Add(path);

		await using (stream.ConfigureAwait(false))
		{
			await stream.WriteAsync(content, cancellationToken).ConfigureAwait(false);
			await stream.FlushAsync(cancellationToken).ConfigureAwait(false);

			// To the disk, not only to the cache of the system: a key that is lost with a power failure would lock its owner out of every server it opens.
			stream.Flush(flushToDisk: true);
		}
	}

	internal static FileStream OpenNew(string path, bool secret)
	{
		if (secret && OperatingSystem.IsWindows())
			return OpenOwnerOnly(path);

		FileStreamOptions options = new()
		{
			Mode = FileMode.CreateNew,
			Access = FileAccess.Write,
			Share = FileShare.None,
			Options = FileOptions.Asynchronous | FileOptions.WriteThrough,
		};

		if (secret && !OperatingSystem.IsWindows())
			options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

		return new FileStream(path, options);
	}

	[SupportedOSPlatform("windows")]
	private static FileStream OpenOwnerOnly(string path)
	{
		using WindowsIdentity identity = WindowsIdentity.GetCurrent();
		SecurityIdentifier owner = identity.User ?? throw new InvalidOperationException("The identity of the current user is not known.");

		// Protected: the entries of the folder are not inherited, so nobody else has access, not even through the folder.
		FileSecurity security = new();
		security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
		security.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.FullControl, AccessControlType.Allow));

		return new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Write, FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough, security);
	}
}
