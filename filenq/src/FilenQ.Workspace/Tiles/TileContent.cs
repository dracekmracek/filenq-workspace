// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers;
using System.Text;

namespace FilenQ.Workspace.Tiles;

/// <summary>
/// What a tile shows: a tool, the host it works on and where in that tool it starts. It holds what is needed to open the tool again after a restart and nothing
/// that a session holds: no password, no key, no connection.
/// </summary>
public sealed record TileContent
{
	/// <summary>A tile that has no tool yet.</summary>
	public static TileContent Empty { get; } = new();

	/// <summary>The tool.</summary>
	public TileKind Kind { get; init; }

	/// <summary>The host the tool works on. Only a tool that <see cref="TileKindInfo.Host"/> allows one holds a host.</summary>
	public HostBinding Host { get; init; }

	/// <summary>
	/// Where the tool starts, for a tool that has a place (<see cref="TileKindInfo.UsesLocation"/>): the folder of the files, the folder the terminal starts in, the
	/// database of the SQL window. Null is the tool's own default. The text is the tool's to read; it is not a command and nothing runs it.
	/// </summary>
	public string? Location { get; init; }

	/// <summary>A tile of <paramref name="kind"/> with the host and the place that are given.</summary>
	public static TileContent Of(TileKind kind, HostBinding host = default, string? location = null)
		=> new() { Kind = kind, Host = host, Location = location };

	/// <summary>
	/// The same tile with another tool. The host stays when the new tool can use one, and the place never does: a folder is not a database. The result may still
	/// be one that <see cref="FindProblem"/> refuses, for a kind that is not one of the kinds.
	/// </summary>
	public TileContent WithKind(TileKind kind)
	{
		bool usesHost = TileKinds.IsDefined(kind) && TileKinds.Of(kind).Host != HostUse.Never;

		return new TileContent { Kind = kind, Host = usesHost ? Host : HostBinding.None };
	}

	/// <summary>The first thing that makes this content one that a layout cannot hold, or null when it is fine.</summary>
	public string? FindProblem()
	{
		if (!TileKinds.IsDefined(Kind))
			return "The tool is not one of the known tools.";

		TileKindInfo info = TileKinds.Of(Kind);

		if (!Enum.IsDefined(Host.Mode))
			return "The way the tile gets its host is not one of the known ways.";

		if (Host.Mode == HostBindingMode.Pinned && Host.Profile == Guid.Empty)
			return "A tile that stays on a host needs the identity of the host's profile.";

		if (Host.Mode != HostBindingMode.Pinned && Host.Profile != Guid.Empty)
			return "Only a tile that stays on a host holds the identity of a profile.";

		if (Host.Mode != HostBindingMode.None && info.Host == HostUse.Never)
			return $"A tile of the tool \"{info.Name}\" does not work on a host.";

		if (Location is null)
			return null;

		if (!info.UsesLocation)
			return $"A tile of the tool \"{info.Name}\" has no place to start in.";

		if (Location.Length == 0)
			return "The place to start in is empty; a tile that has none says nothing.";

		if (Location.Length > TileLimits.MaxLocationLength)
			return $"The place to start in is longer than {TileLimits.MaxLocationLength} characters.";

		foreach (char c in Location)
		{
			if (char.IsControl(c))
				return "The place to start in contains a control character.";
		}

		// A text that is saved as JSON has to be valid Unicode: a half of a surrogate pair cannot be written, and a reader would have to guess what it meant.
		ReadOnlySpan<char> rest = Location;

		while (!rest.IsEmpty)
		{
			if (Rune.DecodeFromUtf16(rest, out _, out int consumed) != OperationStatus.Done)
				return "The place to start in is not valid Unicode text.";

			rest = rest[consumed..];
		}

		return null;
	}
}
