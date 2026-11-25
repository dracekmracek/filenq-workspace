// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Runtime.CompilerServices;
using System.Threading.Channels;
using FilenQ.RemoteFiles;
using Renci.SshNet;
using Renci.SshNet.Sftp;

namespace FilenQ.Sftp;

public sealed partial class SftpSession
{
	/// <summary>
	/// Lists a folder, entry by entry as the server delivers them, so a folder with a million entries is neither held in memory nor waited for.
	/// <c>.</c> and <c>..</c> are not returned, and neither is an entry whose name is not a valid file name (<see cref="SftpPath.IsValidName"/>):
	/// such a name could point out of the folder, and a server is not trusted to name things sanely. A symbolic link is described as a link, not
	/// as what it points to (like <c>lstat</c>).
	/// </summary>
	/// <exception cref="SftpOperationException">The folder does not exist, is not readable, or the connection failed.</exception>
	public async IAsyncEnumerable<SftpEntry> ListAsync(string path, [EnumeratorCancellation] CancellationToken cancellationToken = default)
	{
		SftpPath.ThrowIfInvalid(path, nameof(path));

		string directory = SftpPath.Normalize(path);

		await foreach (ISftpFile file in EnumerateAsync(directory, cancellationToken).ConfigureAwait(false))
			yield return CreateEntry(file, file.Name, SftpPath.Combine(directory, file.Name));
	}

	/// <summary>
	/// Describes what is at <paramref name="path"/>, following symbolic links to what they point to (like <c>stat</c>): a link to a folder is a folder here.
	/// The entries of <see cref="ListAsync"/> are the other way round and describe a link as a link (like <c>lstat</c>), which is what a folder view and a
	/// recursive delete need.
	/// </summary>
	/// <exception cref="SftpOperationException"><see cref="SftpFailureReason.NotFound"/> when there is nothing at the path, or the path is a link that points nowhere.</exception>
	public async Task<SftpEntry> StatAsync(string path, CancellationToken cancellationToken = default)
	{
		SftpPath.ThrowIfInvalid(path, nameof(path));

		return (await StatResolvedAsync(SftpPath.Normalize(path), cancellationToken).ConfigureAwait(false)).Entry;
	}

	/// <summary>True when something is at <paramref name="path"/>. Symbolic links are followed, so a link that points nowhere is not something.</summary>
	public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default)
	{
		SftpPath.ThrowIfInvalid(path, nameof(path));

		string normalized = SftpPath.Normalize(path);

		return InvokeAsync(normalized, client => client.ExistsAsync(normalized, cancellationToken), cancellationToken);
	}

	/// <summary>An entry together with the real path the server resolved the requested path to (links and <c>..</c> followed).</summary>
	private readonly record struct ResolvedEntry(SftpEntry Entry, string ResolvedPath);

	/// <summary>How many entries of a listing are read ahead of the reader: a folder with a million entries is never held in memory, only this much of it.</summary>
	private const int ListingReadAhead = 256;

	/// <summary>
	/// Streams the handles of a folder's entries (what SSH.NET returns from a listing; it acts on an entry itself, see <see cref="ResolveEntryAsync"/>).
	/// Skips <c>.</c>, <c>..</c> and invalid names. Ends at once when canceled or when the session ends. The library is read on the pool, a bounded number of
	/// entries ahead of the reader (<see cref="ProduceListingAsync"/>): its requests are sent from inside its steps, under a lock that a stalled transfer of the
	/// session can hold for long, and no caller, a view listing on its UI thread for one, may wait for that. A reader that stops leaves the producer to finish
	/// its step and close the folder on the server in the background.
	/// </summary>
	private async IAsyncEnumerable<ISftpFile> EnumerateAsync(string directory, [EnumeratorCancellation] CancellationToken cancellationToken)
	{
		SftpClient client = BeginOperation(cancellationToken);

		using CancellationTokenSource ending = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);

		// The library gets no token: a listing that is canceled inside it does not close its folder handle on the server, which then stays open until the
		// session ends (SSH.NET 2026.0.0 skips the close request when its token is canceled). A cancellation is done here, by not waiting any more.
		IAsyncEnumerable<ISftpFile> source = ListingSource?.Invoke(directory, CancellationToken.None) ?? client.ListDirectoryAsync(directory, CancellationToken.None);

		Channel<ISftpFile> channel = Channel.CreateBounded<ISftpFile>(new BoundedChannelOptions(ListingReadAhead)
		{
			SingleReader = true,
			SingleWriter = true,
			FullMode = BoundedChannelFullMode.Wait,
		});

		// Not disposed, and not needed to be: it holds no resource, and the producer may outlive this method by a step of the library.
		CancellationTokenSource readerLeft = new();

		_ = Task.Run(() => ProduceListingAsync(source, channel.Writer, readerLeft.Token), CancellationToken.None);

		try
		{
			while (true)
			{
				ISftpFile? file;

				try
				{
					if (!channel.Reader.TryRead(out file))
					{
						// Throws what ended the listing, but only after the entries that were read before it have been handed out.
						if (!await channel.Reader.WaitToReadAsync(ending.Token).ConfigureAwait(false))
							break;

						continue;
					}
				}
				catch (Exception ex) when (IsFailureOfServerOrConnection(ex))
				{
					throw Translate(ex, directory);
				}
				catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && _lifetime.IsCancellationRequested)
				{
					throw SessionEnded();
				}

				yield return file;
			}
		}
		finally
		{
			await readerLeft.CancelAsync().ConfigureAwait(false);
		}
	}

	/// <summary>
	/// Reads a listing into <paramref name="writer"/>, ahead of its reader by no more than the channel holds. It owns the enumerator and ends it however it
	/// stops (the listing ended, a step failed, the reader left, the session ended), which closes the folder on the server. Never throws: a failure is
	/// handed to the reader, and when nobody reads there is nobody to tell.
	/// </summary>
	private async Task ProduceListingAsync(IAsyncEnumerable<ISftpFile> source, ChannelWriter<ISftpFile> writer, CancellationToken readerLeft)
	{
		using CancellationTokenSource halt = CancellationTokenSource.CreateLinkedTokenSource(readerLeft, _lifetime.Token);
		IAsyncEnumerator<ISftpFile>? enumerator = null;
		Exception? failure = null;
		int skipped = 0;

		try
		{
			enumerator = source.GetAsyncEnumerator(CancellationToken.None);

			while (!halt.IsCancellationRequested && await enumerator.MoveNextAsync().ConfigureAwait(false))
			{
				ISftpFile file = enumerator.Current;

				if (file.Name is "." or "..")
					continue;

				if (!SftpPath.IsValidName(file.Name))
				{
					skipped++;
					continue;
				}

				await writer.WriteAsync(file, halt.Token).ConfigureAwait(false);
			}
		}
		catch (OperationCanceledException) when (halt.IsCancellationRequested)
		{
			// The reader left or the session ended: nobody waits for more.
		}
#pragma warning disable CA1031 // Handed to the reader, which throws it from its own step.
		catch (Exception ex)
#pragma warning restore CA1031
		{
			failure = ex;
		}

		if (skipped > 0)
			SftpLog.SkippedInvalidNames(_logger, _endpoint, skipped);

		// The reader learns how the listing ended before the folder is closed on the server, which can wait for the server for as long as a request may.
		_ = writer.TryComplete(failure);

		if (enumerator is not null)
			await DisposeEnumeratorAsync(enumerator).ConfigureAwait(false);
	}

	/// <summary>Ends a listing: a finished one has closed itself, an unfinished one closes its folder on the server here.</summary>
	private async Task DisposeEnumeratorAsync(IAsyncEnumerator<ISftpFile> enumerator)
	{
#pragma warning disable CA1031 // Cleanup of a listing that nobody reads: whatever fails here is not news for anybody.
		try
		{
			await enumerator.DisposeAsync().ConfigureAwait(false);
		}
		catch (Exception ex)
		{
			Type errorType = ex.GetType();

			SftpLog.CleanupFailed(_logger, _endpoint, CleanupStep.Listing, errorType);
		}
#pragma warning restore CA1031
	}

	private async Task<ResolvedEntry> StatResolvedAsync(string normalizedPath, CancellationToken cancellationToken)
	{
		ISftpFile file = await InvokeAsync(normalizedPath, client => client.GetAsync(normalizedPath, cancellationToken), cancellationToken).ConfigureAwait(false);

		return new ResolvedEntry(
			CreateEntry(file, SftpPath.GetName(normalizedPath), normalizedPath),
			SftpPath.IsAbsolute(file.FullName) ? file.FullName : normalizedPath);
	}

	/// <summary>Like <see cref="StatResolvedAsync"/>, but <see langword="null"/> for a path with nothing at it.</summary>
	private async Task<ResolvedEntry?> TryStatResolvedAsync(string normalizedPath, CancellationToken cancellationToken)
	{
		try
		{
			return await StatResolvedAsync(normalizedPath, cancellationToken).ConfigureAwait(false);
		}
		catch (SftpOperationException ex) when (ex.Reason is SftpFailureReason.NotFound)
		{
			return null;
		}
	}

	/// <summary>What the handle describes: a link is a link (the handle of a listing does not follow it), and anything that is neither a link, a folder nor a regular file is <see cref="SftpEntryKind.Other"/>.</summary>
	internal static SftpEntryKind KindOf(ISftpFile file)
		=> file.IsSymbolicLink ? SftpEntryKind.SymbolicLink :
			file.IsDirectory ? SftpEntryKind.Directory :
			file.IsRegularFile ? SftpEntryKind.File :
			SftpEntryKind.Other;

	internal static SftpEntry CreateEntry(ISftpFile file, string name, string fullPath)
	{
		return new SftpEntry
		{
			Name = name,
			FullPath = fullPath,
			Kind = KindOf(file),
			Size = file.Length,
			Modified = new DateTimeOffset(DateTime.SpecifyKind(file.LastWriteTimeUtc, DateTimeKind.Utc)),
			Accessed = new DateTimeOffset(DateTime.SpecifyKind(file.LastAccessTimeUtc, DateTimeKind.Utc)),
			Mode = ModeOf(file),
			OwnerId = file.UserId,
			GroupId = file.GroupId,
		};
	}

	/// <summary>The permission bits that SSH.NET exposes one by one, as the number a <c>chmod</c> takes.</summary>
	internal static int ModeOf(ISftpFile file)
	{
		int mode = 0;

		mode |= file.OwnerCanRead ? 0x100 : 0;
		mode |= file.OwnerCanWrite ? 0x080 : 0;
		mode |= file.OwnerCanExecute ? 0x040 : 0;
		mode |= file.GroupCanRead ? 0x020 : 0;
		mode |= file.GroupCanWrite ? 0x010 : 0;
		mode |= file.GroupCanExecute ? 0x008 : 0;
		mode |= file.OthersCanRead ? 0x004 : 0;
		mode |= file.OthersCanWrite ? 0x002 : 0;
		mode |= file.OthersCanExecute ? 0x001 : 0;

		// The special bits are only on the attributes object, not on the file.
		SftpFileAttributes attributes = file.Attributes;
		mode |= attributes.IsUIDBitSet ? UnixPermissions.SetUserId : 0;
		mode |= attributes.IsGroupIDBitSet ? UnixPermissions.SetGroupId : 0;
		mode |= attributes.IsStickyBitSet ? UnixPermissions.Sticky : 0;

		return mode;
	}

	/// <summary>The inverse of <see cref="ModeOf"/>: sets all twelve permission bits of <paramref name="file"/> (not sent until <c>UpdateStatus</c>).</summary>
	internal static void SetMode(ISftpFile file, int mode)
	{
		file.OwnerCanRead = (mode & 0x100) != 0;
		file.OwnerCanWrite = (mode & 0x080) != 0;
		file.OwnerCanExecute = (mode & 0x040) != 0;
		file.GroupCanRead = (mode & 0x020) != 0;
		file.GroupCanWrite = (mode & 0x010) != 0;
		file.GroupCanExecute = (mode & 0x008) != 0;
		file.OthersCanRead = (mode & 0x004) != 0;
		file.OthersCanWrite = (mode & 0x002) != 0;
		file.OthersCanExecute = (mode & 0x001) != 0;

		SftpFileAttributes attributes = file.Attributes;
		attributes.IsUIDBitSet = (mode & UnixPermissions.SetUserId) != 0;
		attributes.IsGroupIDBitSet = (mode & UnixPermissions.SetGroupId) != 0;
		attributes.IsStickyBitSet = (mode & UnixPermissions.Sticky) != 0;
	}
}
