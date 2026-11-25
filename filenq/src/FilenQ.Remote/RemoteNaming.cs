// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Text;
using FilenQ.Ftp;
using FilenQ.RemoteFiles;
using FilenQ.Sftp;

namespace FilenQ.Remote;

/// <summary>What happens when the name that a new item is to get is taken already; the options of a file manager's storage API.</summary>
public enum RemoteCollision
{
	/// <summary>The item gets another name: <c>name (1)</c>, <c>name (2)</c>, and so on (<see cref="RemoteNaming.WithCounter"/>).</summary>
	GenerateUniqueName,

	/// <summary>The name stays; the caller replaces what is there.</summary>
	ReplaceExisting,

	/// <summary>The name stays and nothing may be there: when something is, the operation fails with <see cref="RemoteFailureReason.AlreadyExists"/>.</summary>
	FailIfExists,

	/// <summary>The name stays; when something is there, the caller uses that.</summary>
	OpenIfExists,
}

/// <summary>The name an item gets, and whether something has that name on the server already.</summary>
/// <param name="Name">The name to use.</param>
/// <param name="Exists">
/// True when something is there under <paramref name="Name"/>. It can only be true when the collision option keeps the name and does not refuse it
/// (<see cref="RemoteCollision.ReplaceExisting"/> and <see cref="RemoteCollision.OpenIfExists"/>): the generated names are free and the name is refused otherwise.
/// </param>
public readonly record struct RemoteNameDecision(string Name, bool Exists);

/// <summary>Naming of new items in a remote folder, with the collision rules that a file manager asks for.</summary>
public static class RemoteNaming
{
	/// <summary>How many generated names are tried before the attempt is given up (<c>name (1)</c> to <c>name (1023)</c>).</summary>
	public const int MaxUniqueNameAttempts = 1023;

	/// <summary>The longest label that <see cref="WithLabel"/> accepts, in bytes: what is left of a name after it must still hold a stem.</summary>
	public const int MaxLabelBytes = 64;

	/// <summary>
	/// Whether <paramref name="name"/> can be the name of an item on a server of <paramref name="protocol"/>: what <see cref="IRemoteFileSession.IsValidName"/> answers, for a caller that has no session
	/// yet and does not want to connect to find out. An FTP server takes fewer names than an SFTP server: its command lines cannot carry a control character, and the client library would change a backslash
	/// and white space at the end of a name.
	/// </summary>
	public static bool IsValidName(RemoteProtocol protocol, string? name)
		=> protocol switch
		{
			RemoteProtocol.Sftp => SftpPath.IsValidName(name),
			RemoteProtocol.Ftp => FtpPath.IsValidName(name),
			_ => false,
		};

	/// <summary>
	/// The name with a counter in front of its extension: <c>a.txt</c> becomes <c>a (1).txt</c>, <c>archive.tar.gz</c> becomes <c>archive.tar (1).gz</c>, and a name
	/// without an extension (also <c>.bashrc</c>, whose dot starts the name) gets the counter at its end. A name that would grow beyond
	/// <see cref="RemotePaths.MaxNameBytes"/> loses characters from its stem (never half of a surrogate pair) so that the result is a name the server accepts.
	/// </summary>
	/// <exception cref="ArgumentException"><paramref name="name"/> is not a valid file name (<see cref="RemotePaths.IsValidName"/>).</exception>
	public static string WithCounter(string name, int counter)
	{
		if (!RemotePaths.IsValidName(name))
			throw new ArgumentException("The name is not a valid file name on a server.", nameof(name));

		ArgumentOutOfRangeException.ThrowIfLessThan(counter, 1);

		return WithSuffix(name, $" ({counter.ToString(CultureInfo.InvariantCulture)})");
	}

	/// <summary>
	/// The name with words in brackets in front of its extension, placed and kept within the limit as <see cref="WithCounter"/> does it: <c>report.txt</c> and
	/// <c>my changes</c> give <c>report (my changes).txt</c>. From <paramref name="attempt"/> 2 on the words are followed by the number, <c>report (my changes 2).txt</c>, for
	/// the name that is tried when the first is taken.
	/// </summary>
	/// <exception cref="ArgumentException"><paramref name="name"/> or <paramref name="label"/> is not a valid file name (<see cref="RemotePaths.IsValidName"/>).</exception>
	public static string WithLabel(string name, string label, int attempt = 1)
	{
		if (!RemotePaths.IsValidName(name))
			throw new ArgumentException("The name is not a valid file name on a server.", nameof(name));

		if (!RemotePaths.IsValidName(label) || label.Trim().Length == 0 || Encoding.UTF8.GetByteCount(label) > MaxLabelBytes)
			throw new ArgumentException($"The label is not usable inside a file name on a server: it must be a valid name of at most {MaxLabelBytes} bytes.", nameof(label));

		ArgumentOutOfRangeException.ThrowIfLessThan(attempt, 1);

		return WithSuffix(name, attempt == 1 ? $" ({label})" : $" ({label} {attempt.ToString(CultureInfo.InvariantCulture)})");
	}

	private static string WithSuffix(string name, string suffix)
	{
		int dot = name.LastIndexOf('.');
		bool hasExtension = dot > 0 && dot < name.Length - 1;
		string stem = hasExtension ? name[..dot] : name;
		string extension = hasExtension ? name[dot..] : string.Empty;

		int room = RemotePaths.MaxNameBytes - Encoding.UTF8.GetByteCount(suffix) - Encoding.UTF8.GetByteCount(extension);

		if (room < 1)
		{
			// An extension that takes all the room is no extension.
			stem = name;
			extension = string.Empty;
			room = RemotePaths.MaxNameBytes - Encoding.UTF8.GetByteCount(suffix);
		}

		return Truncate(stem, room) + suffix + extension;
	}

	/// <summary>
	/// Decides the name of a new item in <paramref name="folder"/> from the one that was asked for. Nothing is created: the caller creates (or opens, or replaces)
	/// the item under the name that is returned. What exists is found out with <see cref="IRemoteFileSession.ExistsAsync"/>, so a symbolic link that points nowhere does not
	/// count; the creation itself is what refuses a name that is taken after all.
	/// </summary>
	/// <exception cref="RemoteFileException"><see cref="RemoteFailureReason.AlreadyExists"/>: the name is taken and <see cref="RemoteCollision.FailIfExists"/> was asked for, or no
	/// free name was found in <see cref="MaxUniqueNameAttempts"/> tries. Other reasons: the server could not be asked.</exception>
	public static async ValueTask<RemoteNameDecision> ResolveAsync(IRemoteFileSession session, string folder, string desiredName, RemoteCollision collision, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(session);
		ArgumentException.ThrowIfNullOrEmpty(folder);

		if (!RemotePaths.IsValidName(desiredName))
			throw new ArgumentException("The name is not a valid file name on a server.", nameof(desiredName));

		if (!Enum.IsDefined(collision))
			throw new ArgumentOutOfRangeException(nameof(collision));

		string desiredPath = RemotePaths.Combine(folder, desiredName);
		bool exists = await session.ExistsAsync(desiredPath, cancellationToken).ConfigureAwait(false);

		switch (collision)
		{
			case RemoteCollision.FailIfExists when exists:
				throw new RemoteFileException(RemoteFailureReason.AlreadyExists, "Something with this name exists already.", desiredPath);

			case RemoteCollision.GenerateUniqueName when exists:
				for (int counter = 1; counter <= MaxUniqueNameAttempts; counter++)
				{
					string candidate = WithCounter(desiredName, counter);

					if (!await session.ExistsAsync(RemotePaths.Combine(folder, candidate), cancellationToken).ConfigureAwait(false))
						return new RemoteNameDecision(candidate, Exists: false);
				}

				throw new RemoteFileException(RemoteFailureReason.AlreadyExists, $"No free name was found after {MaxUniqueNameAttempts} tries.", desiredPath);

			case RemoteCollision.ReplaceExisting:
			case RemoteCollision.OpenIfExists:
				return new RemoteNameDecision(desiredName, exists);

			default:
				return new RemoteNameDecision(desiredName, Exists: false);
		}
	}

	private static string Truncate(string text, int maxBytes)
	{
		if (Encoding.UTF8.GetByteCount(text) <= maxBytes)
			return text;

		int bytes = 0;
		int length = 0;

		while (length < text.Length)
		{
			int units = char.IsHighSurrogate(text[length]) && length + 1 < text.Length && char.IsLowSurrogate(text[length + 1]) ? 2 : 1;
			int size = Encoding.UTF8.GetByteCount(text.AsSpan(length, units));

			if (bytes + size > maxBytes)
				break;

			bytes += size;
			length += units;
		}

		return text[..length];
	}
}
