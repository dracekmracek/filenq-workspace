// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;

namespace FilenQ.Connections.Keys;

/// <summary>What a file that should hold a public key held: the key, or the reason that the file is not one. Exactly one of the two is set.</summary>
/// <param name="Key">The key, when the file holds one.</param>
/// <param name="Problem">What is wrong with the file, in words for a person, when it does not.</param>
public readonly record struct SshPublicKeyFileContent(SshPublicKey? Key, string? Problem);

/// <summary>
/// Reads a public key file, such as the <c>id_ed25519.pub</c> that <c>ssh-keygen</c> and <see cref="SshKeyFiles"/> write. The file is a line of a few hundred bytes; no more of it
/// than <see cref="SshPublicKey.MaxTextLength"/> is ever read, so a file that is not a key but something large is refused without being read.
/// </summary>
public static class SshPublicKeyFile
{
	private const string Utf16Problem = "The file is saved as UTF-16 (Windows PowerShell does that when its output is redirected into a file). Save the key as UTF-8 or ASCII text.";

	private static ReadOnlySpan<byte> Utf16LittleEndianMark => [0xFF, 0xFE];

	private static ReadOnlySpan<byte> Utf16BigEndianMark => [0xFE, 0xFF];

	private static ReadOnlySpan<byte> Utf8Mark => [0xEF, 0xBB, 0xBF];

	/// <summary>
	/// Reads the key of a file. A file that holds a key with a UTF-8 byte order mark is read, and the line that is made from it has none: the line is written out of the key itself,
	/// never copied from the file.
	/// </summary>
	/// <param name="path">The file.</param>
	/// <param name="cancellationToken">Cancels the read.</param>
	/// <exception cref="ArgumentException">The path is empty.</exception>
	/// <exception cref="IOException">The file cannot be read (it is missing, locked or is a folder).</exception>
	/// <exception cref="UnauthorizedAccessException">The user may not read the file.</exception>
	public static async Task<SshPublicKeyFileContent> ReadAsync(string path, CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(path);

		// One byte more than the limit is what tells a file that is too long from one that is just long enough.
		byte[] buffer = new byte[SshPublicKey.MaxTextLength + 1];
		int length;

		FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, useAsync: true);

		await using (stream.ConfigureAwait(false))
		{
			// A file system may answer a read in pieces (a network share does); this goes on until the buffer is full or the file ends.
			length = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
		}

		return Parse(buffer.AsSpan(0, length));
	}

	private static SshPublicKeyFileContent Parse(ReadOnlySpan<byte> bytes)
	{
		if (bytes.Length > SshPublicKey.MaxTextLength)
			return new SshPublicKeyFileContent(null, SshPublicKey.TooLongProblem);

		if (bytes.StartsWith(Utf16LittleEndianMark) || bytes.StartsWith(Utf16BigEndianMark))
			return new SshPublicKeyFileContent(null, Utf16Problem);

		if (bytes.StartsWith(Utf8Mark))
			bytes = bytes[Utf8Mark.Length..];

		return SshPublicKey.TryParse(Encoding.UTF8.GetString(bytes), out SshPublicKey? key, out string? problem)
			? new SshPublicKeyFileContent(key, null)
			: new SshPublicKeyFileContent(null, problem);
	}
}
