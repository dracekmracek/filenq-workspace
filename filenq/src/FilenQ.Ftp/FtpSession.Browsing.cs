// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Runtime.CompilerServices;
using FluentFTP;
using FluentFTP.Exceptions;

namespace FilenQ.Ftp;

public sealed partial class FtpSession
{
	private readonly record struct FolderListing(List<FtpEntry> Entries, bool Truncated);

	/// <summary>
	/// Lists a folder. The folder is read completely before the first entry is returned (a session has one conversation, so a listing that a slow reader pulls entry by entry would block every other
	/// call for as long as the reader takes), but at most <see cref="FtpOptions.MaxEntriesPerFolder"/> entries are held: a longer folder ends with <see cref="FtpFailureReason.FolderTooLarge"/> after
	/// the entries that were read. <c>.</c> and <c>..</c> are not returned, and neither is an entry whose name is not a valid file name (<see cref="FtpPath.IsValidName"/>): such a name could point
	/// out of the folder, and a server is not trusted to name things sanely.
	/// </summary>
	/// <remarks>
	/// The client library reads the whole listing before it returns anything, so <see cref="FtpOptions.MaxEntriesPerFolder"/> does not bound what it holds while the listing arrives: a server that never
	/// ends a listing holds the call until the caller cancels it (the caller is let go at once, and the session ends after <see cref="FtpOptions.OperationTimeout"/> if the request is still going on) or
	/// closes the session.
	/// What a server lists is what the listing format says: a machine-readable listing (<c>MLSD</c>, preferred when the server offers it) gives exact UTC times and no permissions, the listing in the
	/// style of <c>ls -l</c> gives permissions and owners and times that are the server's local time to the minute (<see cref="FtpEntry.IsModifiedExact"/>).
	/// </remarks>
	/// <exception cref="FtpOperationException">The folder does not exist (<see cref="FtpFailureReason.NotFound"/>), is a file (<see cref="FtpFailureReason.NotADirectory"/>), is not readable, or the connection failed.</exception>
	public async IAsyncEnumerable<FtpEntry> ListAsync(string path, [EnumeratorCancellation] CancellationToken cancellationToken = default)
	{
		FtpPath.ThrowIfInvalid(path, nameof(path));

		string directory = FtpPath.Normalize(path);

		FolderListing listing = await RunAsync(directory, (client, token) => ReadFolderAsync(client, directory, forceList: false, includeHidden: _options.ListHiddenEntries, token), cancellationToken).ConfigureAwait(false);

		foreach (FtpEntry entry in listing.Entries)
			yield return entry;

		if (listing.Truncated)
		{
			FtpLog.ListingTruncated(_logger, _endpoint, _options.MaxEntriesPerFolder);

			throw new FtpOperationException(FtpFailureReason.FolderTooLarge, $"The folder holds more than {_options.MaxEntriesPerFolder} entries; the first ones were listed.", directory);
		}
	}

	/// <summary>
	/// Describes what is at <paramref name="path"/> as the server reports it. Whether a symbolic link is described as a link or as what it points to depends on the server (the servers that answer
	/// <c>MLST</c> mostly follow it); the entries of <see cref="ListAsync"/> describe a link as a link on every server that lists in the style of <c>ls -l</c>.
	/// </summary>
	/// <exception cref="FtpOperationException"><see cref="FtpFailureReason.NotFound"/> when there is nothing at the path, or none that the user may see.</exception>
	public async Task<FtpEntry> StatAsync(string path, CancellationToken cancellationToken = default)
	{
		FtpPath.ThrowIfInvalid(path, nameof(path));

		string normalized = FtpPath.Normalize(path);

		return await RunAsync(
			normalized,
			async (client, token) => await TryStatAsync(client, normalized, token).ConfigureAwait(false)
				?? throw new FtpOperationException(FtpFailureReason.NotFound, "The path does not exist on the server.", normalized),
			cancellationToken).ConfigureAwait(false);
	}

	/// <summary>True when something is at <paramref name="path"/>, as far as the user may see it.</summary>
	public async Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default)
	{
		FtpPath.ThrowIfInvalid(path, nameof(path));

		string normalized = FtpPath.Normalize(path);

		return await RunAsync(normalized, async (client, token) => await TryStatAsync(client, normalized, token).ConfigureAwait(false) is not null, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Reads a folder on the connection, with the gate held by the caller. A server that cannot list the folder says so in its reply, but the client library hands out an empty listing and keeps
	/// the reply for whoever looks, so the reply is looked at here: an empty folder is a folder, not a failure to read it.
	/// </summary>
	/// <param name="forceList">Use the listing in the style of <c>ls -l</c> even when the server has a machine-readable one: the only listing that tells a link from what it points to.</param>
	/// <param name="includeHidden">Ask for the entries that start with a dot in a listing that leaves them out unless asked.</param>
	private async Task<FolderListing> ReadFolderAsync(AsyncFtpClient client, string directory, bool forceList, bool includeHidden, CancellationToken token)
	{
		bool machine = !forceList && client.HasFeature(FtpCapability.MLST);
		bool withHidden = includeHidden && !machine;

		while (true)
		{
			FtpListOption option = forceList ? FtpListOption.ForceList : FtpListOption.Auto;

			if (withHidden)
				option |= FtpListOption.AllFiles;

			List<FtpEntry> entries = [];
			int skipped = 0;
			bool truncated = false;

			// How the server refused, when it did: the library throws for some refusals (a machine-readable listing) and for others only keeps the reply.
			int refusedCode = 0;
			string? refusedMessage = null;

			try
			{
				await foreach (FtpListItem item in client.GetListingEnumerable(directory, option, token, token).ConfigureAwait(false))
				{
					if (item.SubType is FtpObjectSubType.ParentDirectory or FtpObjectSubType.SelfDirectory || item.Name is "." or "..")
						continue;

					if (!FtpEntryMapper.TryCreate(item, directory, out FtpEntry? entry))
					{
						skipped++;
						continue;
					}

					if (entries.Count >= _options.MaxEntriesPerFolder)
					{
						truncated = true;
						break;
					}

					entries.Add(entry);
				}
			}
			catch (FtpCommandException ex)
			{
				(refusedCode, refusedMessage) = FtpErrors.Describe(ex);
			}

			if (skipped > 0)
				FtpLog.SkippedInvalidNames(_logger, _endpoint, skipped);

			if (refusedCode is 0 && !truncated)
			{
				FtpReply reply = client.LastReply;

				if (!reply.Success)
					(refusedCode, refusedMessage) = (FtpErrors.ParseCode(reply.Code), reply.Message);
			}

			if (refusedCode is 0)
			{
				// "LIST file" is answered with the line of that file, which is no folder with one entry in it.
				if (!truncated && entries is [{ Kind: FtpEntryKind.File } only] && only.Name == FtpPath.GetName(directory)
					&& await TryStatAsync(client, directory, token).ConfigureAwait(false) is { Kind: not (FtpEntryKind.Directory or FtpEntryKind.SymbolicLink) })
				{
					throw new FtpOperationException(FtpFailureReason.NotADirectory, "The path is a file, not a folder.", directory);
				}

				return new FolderListing(entries, truncated);
			}

			// A few servers do not understand the option that asks for the entries with a dot: they refuse the whole listing. Without it, the folder can be read.
			if (withHidden)
			{
				FtpLog.HiddenFilesOptionNotUnderstood(_logger, _endpoint);
				withHidden = false;
				continue;
			}

			throw await ListingFailureAsync(client, directory, refusedCode, refusedMessage, token).ConfigureAwait(false);
		}
	}

	/// <summary>Says what a refused listing means: a reply of 550 is sent for a folder that is not there, a file where a folder is needed and a folder that may not be read alike, so the path is looked at.</summary>
	private async Task<FtpOperationException> ListingFailureAsync(AsyncFtpClient client, string directory, int code, string? serverMessage, CancellationToken token)
	{
		FtpFailureReason reason = FtpErrors.ReasonOf(code);

		if (reason is FtpFailureReason.PermissionDenied or FtpFailureReason.Failure)
		{
			FtpEntry? existing = await TryStatAsync(client, directory, token).ConfigureAwait(false);

			reason = existing switch
			{
				null => FtpFailureReason.NotFound,
				{ Kind: FtpEntryKind.Directory or FtpEntryKind.SymbolicLink } => reason,
				_ => FtpFailureReason.NotADirectory,
			};
		}

		return FtpErrors.FromCode(code, serverMessage, _endpoint, directory, reason);
	}

	/// <summary>
	/// The entry at <paramref name="path"/>, or <see langword="null"/> when the server has none that the user may see. A server answers a request for an object that is not there with a reply of
	/// 550 (or 501 for a name it cannot parse). FluentFTP 55.1.0 returns nothing for every refused reply to the lookup (550, 501, 500 and 504 were tried), so a refusal for another reason than "not
	/// there" is told as "not there" too. The catch is for a version of the library that throws instead: 550 and 501 are "not there", any other refusal is thrown. No test reaches it.
	/// </summary>
	private static async Task<FtpEntry?> TryStatAsync(AsyncFtpClient client, string path, CancellationToken token)
	{
		if (path is FtpPath.Root)
			return new FtpEntry { Name = FtpPath.Root, FullPath = FtpPath.Root, Kind = FtpEntryKind.Directory };

		string name = FtpPath.GetName(path);
		string directory = FtpPath.GetParent(path) ?? FtpPath.Root;

		FtpListItem? item;

		try
		{
			// MLST gives the time exactly. The library's own request for the exact time (the second argument) replaces it with one that no longer says that it is in UTC, so it is not used.
			item = await client.GetObjectInfo(path, false, token).ConfigureAwait(false);

			// A server without MLST gives the time of a listing in the style of ls (to the minute, server time); MDTM, when it has it, is the exact time of a file in UTC by definition.
			if (item is { Type: FtpObjectType.File } && item.Modified.Kind is not DateTimeKind.Utc && client.HasFeature(FtpCapability.MDTM))
			{
				DateTime exact = await client.GetModifiedTime(path, token).ConfigureAwait(false);

				if (exact != DateTime.MinValue)
					item.Modified = DateTime.SpecifyKind(exact, DateTimeKind.Utc);
			}
		}
		catch (FtpCommandException ex) when (FtpErrors.ParseCode(ex.CompletionCode) is 550 or 501)
		{
			return null;
		}

		if (item is null)
			return null;

		return FtpEntryMapper.TryCreate(item, directory, out FtpEntry? entry, name) ? entry : null;
	}
}
