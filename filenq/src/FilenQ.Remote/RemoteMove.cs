// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles;

namespace FilenQ.Remote;

/// <summary>
/// Moving and renaming an item on its server with the collision rules of a file manager, and the one rename that needs care: a name that differs from the
/// item's own in letter case only.
/// </summary>
public static class RemoteMove
{
	/// <summary>The beginning of the name an item has for a moment while its case is changed (see <see cref="MoveAsync"/>).</summary>
	public const string TemporaryNamePrefix = "filenq-renaming-";

	/// <summary>
	/// Moves (or renames) the item at <paramref name="sourcePath"/> into <paramref name="targetFolder"/> under <paramref name="targetName"/>, as
	/// <paramref name="collision"/> says when that name is taken, and returns where the item is afterwards. A link is moved itself.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A move to the item's own place does nothing. A name that is taken is refused, replaced (<see cref="IRemoteFileSession.RenameAsync"/> with <c>overwrite</c>; an SFTP server must support <c>posix-rename</c> for it) or avoided as
	/// <see cref="RemoteNaming.ResolveAsync"/> decides; <see cref="RemoteCollision.OpenIfExists"/> has no meaning for a move and keeps the name like a replacement.
	/// </para>
	/// <para>
	/// A name that differs from the item's own in case only (<c>readme.txt</c> to <c>README.txt</c>, in the same folder) never replaces anything, whatever
	/// <paramref name="collision"/> says. On Windows it is the same item and a file manager asks to replace it; on a server whose names are case-sensitive it is
	/// another item, and replacing it would destroy a file the person did not mean to touch. On a server that ignores case, the name <em>is</em> taken (by the
	/// item itself) and a plain rename is refused, so the item is moved to a free temporary name first and from there to the new one; if the second step
	/// fails (another item has the name) the item is put back. The item is never without a name that the person can find: should even the way back fail, the
	/// failure says which temporary name (<see cref="TemporaryNamePrefix"/>) the item has.
	/// </para>
	/// </remarks>
	/// <exception cref="ArgumentException">A name or path is not valid, or <paramref name="sourcePath"/> is the root.</exception>
	/// <exception cref="RemoteFileException"><see cref="RemoteFailureReason.AlreadyExists"/> when the name is taken and the rule refuses it; <see cref="RemoteFailureReason.NotFound"/> when the item is not there; the other reasons of the server.</exception>
	public static async ValueTask<string> MoveAsync(IRemoteFileSession session, string sourcePath, string targetFolder, string targetName, RemoteCollision collision, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(session);
		ArgumentException.ThrowIfNullOrEmpty(sourcePath);
		ArgumentException.ThrowIfNullOrEmpty(targetFolder);

		if (!RemotePaths.IsValidName(targetName))
			throw new ArgumentException("The name is not a valid file name on a server.", nameof(targetName));

		if (!Enum.IsDefined(collision))
			throw new ArgumentOutOfRangeException(nameof(collision));

		string source = RemotePaths.Normalize(sourcePath);
		string folder = RemotePaths.Normalize(targetFolder);
		string? sourceFolder = RemotePaths.GetParent(source);

		if (sourceFolder is null)
			throw new ArgumentException("The root, or a path that names no folder to move out of, cannot be moved.", nameof(sourcePath));

		string sourceName = RemotePaths.GetName(source);
		string requested = RemotePaths.Combine(folder, targetName);

		if (string.Equals(requested, source, StringComparison.Ordinal))
			return source;

		if (string.Equals(folder, sourceFolder, StringComparison.Ordinal)
			&& string.Equals(targetName, sourceName, StringComparison.OrdinalIgnoreCase))
		{
			return await ChangeCaseAsync(session, source, requested, cancellationToken).ConfigureAwait(false);
		}

		RemoteNameDecision decision = await RemoteNaming.ResolveAsync(session, folder, targetName, collision, cancellationToken).ConfigureAwait(false);
		string target = RemotePaths.Combine(folder, decision.Name);

		await session.RenameAsync(source, target, overwrite: decision.Exists, cancellationToken).ConfigureAwait(false);

		return target;
	}

	private static async ValueTask<string> ChangeCaseAsync(IRemoteFileSession session, string source, string target, CancellationToken cancellationToken)
	{
		// A server whose names are case-sensitive and that has nothing under the new name takes the plain rename, which is atomic.
		if (!await session.ExistsAsync(target, cancellationToken).ConfigureAwait(false))
		{
			try
			{
				await session.RenameAsync(source, target, overwrite: false, cancellationToken).ConfigureAwait(false);

				return target;
			}
			catch (RemoteFileException ex) when (ex.Reason is RemoteFailureReason.Failure or RemoteFailureReason.AlreadyExists)
			{
				// Something is there that the check did not see (a link that points nowhere, on a server that ignores case); the two steps below tell whether it is the item itself.
			}
		}

		// Something has the new name: the item itself (a server that ignores case) or another item (one that does not). The item steps aside to a name that
		// is free by construction; whether the new name is free then tells the two apart without ever replacing anything.
		string folder = RemotePaths.GetParent(source) ?? RemotePaths.Root;
		string temporary = RemotePaths.Combine(folder, TemporaryNamePrefix + Guid.NewGuid().ToString("N"));

		await session.RenameAsync(source, temporary, overwrite: false, cancellationToken).ConfigureAwait(false);

		try
		{
			await session.RenameAsync(temporary, target, overwrite: false, cancellationToken).ConfigureAwait(false);

			return target;
		}
		catch (Exception ex)
		{
			await PutBackAsync(session, temporary, source, ex).ConfigureAwait(false);

			throw;
		}
	}

	/// <summary>Gives the item its own name again after a rename that could not be completed. It must not be left to a canceled token: the way back is part of the operation.</summary>
	private static async ValueTask PutBackAsync(IRemoteFileSession session, string temporary, string source, Exception cause)
	{
#pragma warning disable CA1031 // Whatever stops the way back is reported, with the failure that made it necessary.
		try
		{
			await session.RenameAsync(temporary, source, overwrite: false, CancellationToken.None).ConfigureAwait(false);
		}
		catch (Exception back)
		{
			throw new RemoteFileException(
				RemoteFailureReason.Failure,
				$"The item could not be renamed and could not be given its name back; it is named '{RemotePaths.GetName(temporary)}' now.",
				temporary,
				new AggregateException(cause, back));
		}
#pragma warning restore CA1031
	}
}
