// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics.CodeAnalysis;
using FluentFTP;

namespace FilenQ.Ftp;

/// <summary>Turns what the client library parsed out of a listing into entries. What a server lists is not trusted: the path of an entry is made here from the folder and the name, never taken from the listing.</summary>
internal static class FtpEntryMapper
{
	/// <summary>
	/// Maps one listing item. <see langword="false"/> for the entries that are not returned: <c>.</c> and <c>..</c>, and any whose name is not a valid file name (<see cref="FtpPath.IsValidName"/>),
	/// which could point out of the folder or end a command line.
	/// </summary>
	/// <param name="name">The name to use instead of the one the server listed: the name of the path that was asked for, when the item is the answer to a request for one path (a server may answer with a full path).</param>
	public static bool TryCreate(FtpListItem item, string directory, [NotNullWhen(true)] out FtpEntry? entry, string? name = null)
	{
		ArgumentNullException.ThrowIfNull(item);
		ArgumentNullException.ThrowIfNull(directory);

		entry = null;

		if (item.SubType is FtpObjectSubType.ParentDirectory or FtpObjectSubType.SelfDirectory)
			return false;

		name ??= item.Name;

		if (!FtpPath.IsValidName(name))
			return false;

		entry = new FtpEntry
		{
			Name = name,
			FullPath = FtpPath.Combine(directory, name),
			Kind = item.Type switch
			{
				FtpObjectType.Directory => FtpEntryKind.Directory,
				FtpObjectType.Link => FtpEntryKind.SymbolicLink,
				_ => FtpEntryKind.File,
			},
			Size = item.Size >= 0 ? item.Size : null,
			Modified = ModifiedOf(item),
			IsModifiedExact = item.Modified.Kind is DateTimeKind.Utc,
			Mode = ModeOf(item),
			Owner = CleanName(item.RawOwner),
			Group = CleanName(item.RawGroup),
			LinkTarget = item.Type is FtpObjectType.Link && !string.IsNullOrEmpty(item.LinkTarget) && !FtpPath.HasControlCharacter(item.LinkTarget) ? item.LinkTarget : null,
		};

		return true;
	}

	/// <summary>
	/// The time of a listing item, to the second: a server may list fractions of a second, but a version of a file that is kept (an edit's journal) and compared with a later listing is to the second, as
	/// the other protocols give it. A time with no zone is the server's local time and is read as UTC: it is only shown, see <see cref="FtpEntry.IsModifiedExact"/>.
	/// </summary>
	private static DateTimeOffset? ModifiedOf(FtpListItem item)
	{
		DateTime time = item.Modified;

		if (time == DateTime.MinValue || time.Year < 1970)
			return null;

		return new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Utc).AddTicks(-(time.Ticks % TimeSpan.TicksPerSecond)));
	}

	/// <summary>The permission bits of a listing in the style of <c>ls -l</c>, or <see langword="null"/> when the listing had none (a machine-readable listing, a listing of another kind of server).</summary>
	private static int? ModeOf(FtpListItem item)
	{
		if (string.IsNullOrEmpty(item.RawPermissions))
			return null;

		int mode = (Bits(item.OwnerPermissions) << 6) | (Bits(item.GroupPermissions) << 3) | Bits(item.OthersPermissions);

		if (item.SpecialPermissions.HasFlag(FtpSpecialPermissions.SetUserID))
			mode |= 0b100_000_000_000;

		if (item.SpecialPermissions.HasFlag(FtpSpecialPermissions.SetGroupID))
			mode |= 0b010_000_000_000;

		if (item.SpecialPermissions.HasFlag(FtpSpecialPermissions.Sticky))
			mode |= 0b001_000_000_000;

		return mode;
	}

	private static int Bits(FtpPermission permission)
		=> (permission.HasFlag(FtpPermission.Read) ? 4 : 0) | (permission.HasFlag(FtpPermission.Write) ? 2 : 0) | (permission.HasFlag(FtpPermission.Execute) ? 1 : 0);

	/// <summary>An owner or group name as shown: not empty and without control characters, or <see langword="null"/>.</summary>
	private static string? CleanName(string? name)
		=> string.IsNullOrWhiteSpace(name) || FtpPath.HasControlCharacter(name) ? null : name;
}
