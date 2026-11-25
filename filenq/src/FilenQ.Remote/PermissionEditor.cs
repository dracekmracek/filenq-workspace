// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.RemoteFiles;

namespace FilenQ.Remote;

/// <summary>Whose permission it is: the owner of the item, the members of its group, or everybody else.</summary>
public enum PermissionClass
{
	Owner,
	Group,
	Others,
}

/// <summary>What a permission allows. For a folder, "execute" is the right to enter it and to reach what is inside.</summary>
public enum PermissionAccess
{
	Read,
	Write,
	Execute,
}

/// <summary>The three bits above the permissions: what runs with the rights of its owner or group, and what is kept from being removed by others.</summary>
public enum PermissionSpecialBit
{
	SetUserId,
	SetGroupId,
	Sticky,
}

/// <summary>What an edit of the permissions of a folder means for what is inside it.</summary>
public enum PermissionRecursion
{
	/// <summary>Only what was changed in the editor is changed in every item; the other permissions of each item stay as they are (<c>chmod -R g+w</c>).</summary>
	ChangedOnly,

	/// <summary>
	/// Every item gets the permissions of the editor, whatever it had (<c>chmod -R 755</c>). The special bits are the exception: only the ones that were switched on or off in
	/// the editor change, so that a tree is never made setuid by an edit that did not touch the bit.
	/// </summary>
	ExactlyThese,
}

/// <summary>Something about a set of permissions that a person should know before it is applied. It does not stop anything.</summary>
public enum PermissionWarning
{
	/// <summary>Everybody can change the item; for a folder, everybody can add and remove what is in it, and no sticky bit keeps them from removing what is not theirs.</summary>
	WritableByEveryone,

	/// <summary>The owner would not be able to read the item (and, for a folder, to enter it) any more.</summary>
	OwnerLockedOut,

	/// <summary>A program that runs with the rights of its owner or group, whoever starts it.</summary>
	RunsWithOtherRights,
}

/// <summary>What to ask of the server to apply an edit: the change and how far it reaches.</summary>
public sealed record PermissionRequest(PermissionChange Change, PermissionChangeOptions Options);

/// <summary>
/// The state of a permission editor, without the window: the permissions of one item as a person edits them (a box for each of read, write and execute of the owner, the group
/// and the others, three special bits, an octal field), and what applying the edit asks of the server. A window only shows this and calls it; the rules are here so that they
/// can be tested.
/// </summary>
/// <remarks>
/// <para>
/// An edit of one item sets exactly the permissions that the editor shows. An edit of a folder with <see cref="Recursive"/> can change only what was edited
/// (<see cref="PermissionRecursion.ChangedOnly"/>, the safe way: a tree with different permissions in different places keeps them) or set the same permissions everywhere
/// (<see cref="PermissionRecursion.ExactlyThese"/>); then the execute bits can go only to the folders and to the files that are executable already
/// (<see cref="ExecuteOnlyWhereUseful"/>), so that the files of a tree are not made programs.
/// </para>
/// <para>Not thread-safe: it belongs to the thread of the window.</para>
/// </remarks>
public sealed class PermissionEditor
{
	/// <summary>The nine bits of read, write and execute.</summary>
	private const int AccessBits = 0x1FF;

	private const int SpecialBits = UnixPermissions.SetUserId | UnixPermissions.SetGroupId | UnixPermissions.Sticky;

	private bool _recursive;
	private PermissionTargets _targets = PermissionTargets.All;

	/// <param name="mode">The permissions that the item has now (<see cref="RemoteEntry.Mode"/>).</param>
	/// <param name="kind">What the item is. Only a folder can be changed recursively.</param>
	/// <exception cref="ArgumentOutOfRangeException">The mode has bits that are not permission bits, or the kind is not one of the known ones.</exception>
	public PermissionEditor(int mode, RemoteEntryKind kind)
	{
		if (!UnixPermissions.IsValid(mode))
			throw new ArgumentOutOfRangeException(nameof(mode), "A mode has at most the twelve permission bits.");

		if (!Enum.IsDefined(kind))
			throw new ArgumentOutOfRangeException(nameof(kind));

		OriginalMode = mode;
		Mode = mode;
		Kind = kind;
	}

	/// <summary>The permissions that the item had when the editor was opened.</summary>
	public int OriginalMode { get; }

	/// <summary>The permissions as edited so far.</summary>
	public int Mode { get; private set; }

	public RemoteEntryKind Kind { get; }

	/// <summary>True for a folder: the only kind of item that has anything inside it to change.</summary>
	public bool CanRecurse
		=> Kind is RemoteEntryKind.Directory;

	/// <summary>True when the permissions shown differ from the ones the item had.</summary>
	public bool IsEdited
		=> Mode != OriginalMode;

	/// <summary>The permissions in octal: three digits, or four when a special bit is on.</summary>
	public string Octal
		=> UnixPermissions.ToOctal(Mode);

	/// <summary>The permissions as <c>ls -l</c> writes them, with the letter of the kind of the item in front.</summary>
	public string Symbolic
		=> UnixPermissions.ToSymbolic(Mode, Kind);

	/// <summary>Whether what is inside the folder is changed too. Can only be switched on for a folder.</summary>
	/// <exception cref="InvalidOperationException">Switched on for something that is not a folder.</exception>
	public bool Recursive
	{
		get => _recursive;
		set
		{
			if (value && !CanRecurse)
				throw new InvalidOperationException("Only a folder has anything inside it to change.");

			_recursive = value;
		}
	}

	/// <summary>What an edit means for what is inside the folder. Matters only while <see cref="Recursive"/> is on.</summary>
	public PermissionRecursion Recursion { get; set; } = PermissionRecursion.ChangedOnly;

	/// <summary>Which of the items inside the folder are changed. The folder itself is changed whatever this says. Matters only while <see cref="Recursive"/> is on.</summary>
	/// <exception cref="ArgumentOutOfRangeException">The value holds anything but files and folders.</exception>
	public PermissionTargets Targets
	{
		get => _targets;
		set
		{
			if ((value & ~PermissionTargets.All) != 0)
				throw new ArgumentOutOfRangeException(nameof(value), "The targets are files and folders only.");

			_targets = value;
		}
	}

	/// <summary>
	/// For <see cref="PermissionRecursion.ExactlyThese"/>: the execute bits go only to folders and to files that are executable already, as <c>chmod</c> does with <c>X</c>.
	/// On by default, because a file that is made readable for a group is rarely meant to become a program.
	/// </summary>
	public bool ExecuteOnlyWhereUseful { get; set; } = true;

	/// <summary>True when there is something to apply: the permissions were edited, or they are to be set on everything inside a folder.</summary>
	public bool CanApply
		=> IsEdited || (Recursive && Recursion is PermissionRecursion.ExactlyThese);

	/// <summary>What a person should be told about the permissions as they are now; nothing for the ordinary ones.</summary>
	public IReadOnlyList<PermissionWarning> Warnings
	{
		get
		{
			List<PermissionWarning> warnings = [];
			bool folder = Kind is RemoteEntryKind.Directory;

			if (IsAllowed(PermissionClass.Others, PermissionAccess.Write) && !(folder && IsSet(PermissionSpecialBit.Sticky)))
				warnings.Add(PermissionWarning.WritableByEveryone);

			if (!IsAllowed(PermissionClass.Owner, PermissionAccess.Read) || (folder && !IsAllowed(PermissionClass.Owner, PermissionAccess.Execute)))
				warnings.Add(PermissionWarning.OwnerLockedOut);

			// On a folder the group bit is the usual way to share one, and the user bit means nothing.
			if (!folder && (IsSet(PermissionSpecialBit.SetUserId) || IsSet(PermissionSpecialBit.SetGroupId)))
				warnings.Add(PermissionWarning.RunsWithOtherRights);

			return warnings;
		}
	}

	public bool IsAllowed(PermissionClass who, PermissionAccess what)
		=> (Mode & BitOf(who, what)) != 0;

	public void SetAllowed(PermissionClass who, PermissionAccess what, bool allowed)
		=> Mode = UnixPermissions.With(Mode, BitOf(who, what), allowed);

	public bool IsSet(PermissionSpecialBit bit)
		=> (Mode & BitOf(bit)) != 0;

	public void SetSpecial(PermissionSpecialBit bit, bool on)
		=> Mode = UnixPermissions.With(Mode, BitOf(bit), on);

	/// <summary>Takes the permissions from what a person typed: one to four octal digits. Anything else changes nothing.</summary>
	/// <returns><see langword="true"/> when the text was a mode and the editor shows it now.</returns>
	public bool TrySetOctal(string? text)
	{
		if (!UnixPermissions.TryParseOctal(text, out int mode))
			return false;

		Mode = mode;

		return true;
	}

	/// <summary>Shows the permissions that the item had again.</summary>
	public void Reset()
		=> Mode = OriginalMode;

	/// <summary>The change to send to the server and how far it reaches.</summary>
	/// <exception cref="InvalidOperationException">There is nothing to apply (<see cref="CanApply"/>).</exception>
	public PermissionRequest CreateRequest()
	{
		if (!CanApply)
			throw new InvalidOperationException("The permissions were not edited, so there is nothing to apply.");

		if (!Recursive)
			return new PermissionRequest(PermissionChange.Exact(Mode), new PermissionChangeOptions());

		PermissionChangeOptions options = new() { Recursive = true, Targets = Targets };

		if (Recursion is PermissionRecursion.ChangedOnly)
			return new PermissionRequest(PermissionChange.Difference(OriginalMode, Mode), options);

		// The nine bits are the same for everything; a special bit changes only where the person changed it.
		int switchedOn = Mode & ~OriginalMode & SpecialBits;
		int switchedOff = OriginalMode & ~Mode & SpecialBits;
		PermissionChange exactly = PermissionChange.Of(set: (Mode & AccessBits) | switchedOn, clear: (~Mode & AccessBits) | switchedOff);

		return new PermissionRequest(ExecuteOnlyWhereUseful ? exactly.WithExecuteWhereUseful() : exactly, options);
	}

	private static int BitOf(PermissionClass who, PermissionAccess what)
	{
		int shift = who switch
		{
			PermissionClass.Owner => 6,
			PermissionClass.Group => 3,
			PermissionClass.Others => 0,
			_ => throw new ArgumentOutOfRangeException(nameof(who)),
		};

		int bit = what switch
		{
			PermissionAccess.Read => 4,
			PermissionAccess.Write => 2,
			PermissionAccess.Execute => 1,
			_ => throw new ArgumentOutOfRangeException(nameof(what)),
		};

		return bit << shift;
	}

	private static int BitOf(PermissionSpecialBit bit)
		=> bit switch
		{
			PermissionSpecialBit.SetUserId => UnixPermissions.SetUserId,
			PermissionSpecialBit.SetGroupId => UnixPermissions.SetGroupId,
			PermissionSpecialBit.Sticky => UnixPermissions.Sticky,
			_ => throw new ArgumentOutOfRangeException(nameof(bit)),
		};
}
