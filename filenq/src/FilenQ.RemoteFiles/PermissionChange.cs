// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.RemoteFiles;

/// <summary>
/// What a change of permissions does to the bits of each item it reaches: it clears some bits, sets some, and may set the execute bits only where they make sense
/// (<c>chmod</c> calls that <c>X</c>). The bits an item ends up with are a function of the bits it has, so a change over a whole folder leaves everything it does not
/// mention as it is: taking the write bit from the group of a tree does not make every file of it executable or change the files that never had the bit.
/// </summary>
public sealed record PermissionChange
{
	private const int ExecuteBits = 0x049;

	/// <summary>The bits that are switched on in every item (see <see cref="UnixPermissions"/> for the numbers).</summary>
	public int Set { get; private init; }

	/// <summary>The bits that are switched off in every item. None of them is in <see cref="Set"/>.</summary>
	public int Clear { get; private init; }

	/// <summary>The execute bits that are switched on in folders and in items that have an execute bit already, and nowhere else (<c>chmod u=rwX</c>). Applied last.</summary>
	public int SetWhereUseful { get; private init; }

	/// <summary>The change that does nothing.</summary>
	public static PermissionChange None { get; } = new();

	/// <summary>True when no item can be changed by it.</summary>
	public bool IsEmpty
		=> Set == 0 && Clear == 0 && SetWhereUseful == 0;

	/// <summary>The bits of <paramref name="mode"/> on and every other bit off, whatever an item has now (<c>chmod 755</c>); special bits that are not in the mode are cleared too.</summary>
	public static PermissionChange Exact(int mode)
	{
		ThrowIfNotMode(mode, nameof(mode));

		return new PermissionChange { Set = mode, Clear = UnixPermissions.AllBits & ~mode };
	}

	/// <summary>
	/// Only the bits in which the two modes differ: what a user changed in an editor that showed <paramref name="from"/> and now shows <paramref name="to"/>. Applied to the item
	/// whose mode is <paramref name="from"/> it gives <paramref name="to"/>, and it leaves the bits of every other item that the user did not touch alone.
	/// </summary>
	public static PermissionChange Difference(int from, int to)
	{
		ThrowIfNotMode(from, nameof(from));
		ThrowIfNotMode(to, nameof(to));

		return new PermissionChange { Set = to & ~from, Clear = from & ~to };
	}

	/// <summary>Any combination. A bit cannot be set and cleared by the same change, and <paramref name="setWhereUseful"/> holds execute bits only.</summary>
	/// <exception cref="ArgumentOutOfRangeException">A value has bits that are not permission bits, or <paramref name="setWhereUseful"/> has bits that are not execute bits.</exception>
	/// <exception cref="ArgumentException">A bit is both set and cleared.</exception>
	public static PermissionChange Of(int set, int clear, int setWhereUseful = 0)
	{
		ThrowIfNotMode(set, nameof(set));
		ThrowIfNotMode(clear, nameof(clear));
		ThrowIfNotMode(setWhereUseful, nameof(setWhereUseful));

		if ((setWhereUseful & ~ExecuteBits) != 0)
			throw new ArgumentOutOfRangeException(nameof(setWhereUseful), "Only execute bits can be set where they are useful.");

		if ((set & clear) != 0)
			throw new ArgumentException("A bit cannot be both set and cleared.", nameof(clear));

		return new PermissionChange { Set = set, Clear = clear, SetWhereUseful = setWhereUseful };
	}

	/// <summary>
	/// The same change with its execute bits applied only where they are useful: to folders and to items that have an execute bit already, so that a plain file that is
	/// made readable for everyone is not made a program at the same time (<c>chmod -R u=rwX,go=rX</c>). The bits that the change clears are still cleared everywhere.
	/// </summary>
	public PermissionChange WithExecuteWhereUseful()
		=> new() { Set = Set & ~ExecuteBits, Clear = Clear, SetWhereUseful = SetWhereUseful | (Set & ExecuteBits) };

	/// <summary>The bits that an item with <paramref name="mode"/> has after the change. <paramref name="kind"/> only matters for <see cref="SetWhereUseful"/>.</summary>
	public int ApplyTo(int mode, RemoteEntryKind kind)
	{
		ThrowIfNotMode(mode, nameof(mode));

		int result = (mode & ~Clear) | Set;

		// "Already executable" is judged by the bits the item has before the change, as chmod does.
		if (SetWhereUseful != 0 && (kind is RemoteEntryKind.Directory || (mode & ExecuteBits) != 0))
			result |= SetWhereUseful;

		return result;
	}

	private static void ThrowIfNotMode(int value, string name)
	{
		if (!UnixPermissions.IsValid(value))
			throw new ArgumentOutOfRangeException(name, "A mode has at most the twelve permission bits.");
	}
}

/// <summary>Which of the items inside a folder a recursive change of permissions reaches.</summary>
[Flags]
public enum PermissionTargets
{
	None = 0,

	/// <summary>Regular files.</summary>
	Files = 1,

	/// <summary>Folders. A folder that is not a target is still entered, to reach what is inside it.</summary>
	Folders = 2,

	All = Files | Folders,
}

/// <summary>How <see cref="IRemoteFileSession.ChangePermissionsAsync"/> treats what is inside a folder.</summary>
public sealed record PermissionChangeOptions
{
	/// <summary>Whether a folder is entered and what is inside it is changed too. Symbolic links are never followed, and special files are never touched.</summary>
	public bool Recursive { get; init; }

	/// <summary>Which of the items inside the folder are changed. The item that was named is always changed, whatever it is.</summary>
	public PermissionTargets Targets { get; init; } = PermissionTargets.All;
}

/// <summary>An item whose permissions could not be changed: its path on the server and why.</summary>
public sealed record PermissionChangeFailure(string Path, Exception Error);

/// <summary>What a change of permissions has done so far.</summary>
/// <param name="Visited">Items that were looked at: changed, already as wanted, left out, or failed.</param>
/// <param name="Changed">Items whose permissions were written.</param>
/// <param name="Failed">Items that could not be changed.</param>
public readonly record struct PermissionChangeProgress(int Visited, int Changed, int Failed);

/// <summary>What a change of permissions did. The list keeps the first 1000 failures; the totals count all of them.</summary>
/// <param name="Changed">Items whose permissions were written.</param>
/// <param name="Unchanged">Items that had the wanted permissions already; nothing was sent for them.</param>
/// <param name="LinksSkipped">Symbolic links inside a folder: never followed, so a tree cannot lead the change out of itself.</param>
/// <param name="OthersSkipped">Sockets, devices and pipes: never touched.</param>
/// <param name="FailuresTotal">Items that could not be changed, all of them. A folder that could not be read counts once, and what is inside it is not reached.</param>
/// <param name="Failures">The first items that failed, and why.</param>
public sealed record PermissionChangeResult(
	int Changed,
	int Unchanged,
	int LinksSkipped,
	int OthersSkipped,
	int FailuresTotal,
	IReadOnlyList<PermissionChangeFailure> Failures)
{
	/// <summary>All items that were looked at.</summary>
	public int Visited
		=> Changed + Unchanged + LinksSkipped + OthersSkipped + FailuresTotal;

	/// <summary>True when no item failed.</summary>
	public bool Succeeded
		=> FailuresTotal == 0;
}
