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
	private static readonly SearchValues<char> AuthorityEnd = SearchValues.Create("/\\?#");

	/// <summary>A tile that has no tool yet.</summary>
	public static TileContent Empty { get; } = new();

	/// <summary>The tool.</summary>
	public TileKind Kind { get; init; }

	/// <summary>The host the tool works on. Only a tool that <see cref="TileKindInfo.Host"/> allows one holds a host.</summary>
	public HostBinding Host { get; init; }

	/// <summary>
	/// Where the tool starts, for a tool that has a place (<see cref="TileKindInfo.UsesLocation"/>): the folder of the files, the folder the terminal starts in, the
	/// schema or table that the SQL window opens first (the database itself is the endpoint's). Null is the tool's own default. The text is the tool's to read; it is not a command and nothing runs it. It is saved as it is, so an address that has
	/// a password written in it is refused (<see cref="FindProblem"/>).
	/// </summary>
	public string? Location { get; init; }

	/// <summary>A tile of <paramref name="kind"/> with the host and the place that are given.</summary>
	public static TileContent Of(TileKind kind, HostBinding host = default, string? location = null)
		=> new() { Kind = kind, Host = host, Location = location };

	/// <summary>
	/// The same tile with another tool. The host stays when the new tool can use one, and the place and the endpoint never do: a folder is not a database, and an endpoint serves
	/// one tool. The result may still be one that <see cref="FindProblem"/> refuses, for a kind that is not one of the kinds.
	/// </summary>
	public TileContent WithKind(TileKind kind)
	{
		bool usesHost = TileKinds.IsDefined(kind) && TileKinds.Of(kind).Host != HostUse.Never;

		return new TileContent { Kind = kind, Host = usesHost ? Host with { Endpoint = Guid.Empty } : HostBinding.None };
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

		if (Host.Mode != HostBindingMode.Pinned && Host.Endpoint != Guid.Empty)
			return "Only a tile that stays on a host holds the identity of an endpoint.";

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

		// A layout is saved in a file, and a password does not belong in a file: an address with one in it is refused, however it got there.
		if (HasPasswordInAddress(Location))
			return "The place to start in has a password written in it.";

		return null;
	}

	/// <summary>
	/// Whether the place is an address with a password in front of the host, as in <c>ftp://user:secret@host/</c>. An address is a scheme, <c>://</c> and an authority that ends at the first
	/// <c>/</c>, <c>\</c>, <c>?</c> or <c>#</c>; what stands before the last <c>@</c> of the authority is the user information, and what follows a colon in it is the password. A colon with
	/// nothing after it is a password that is empty, which is no secret. Another way of writing a secret into a text is not recognized.
	/// </summary>
	private static bool HasPasswordInAddress(string place)
	{
		int separator = place.IndexOf("://", StringComparison.Ordinal);

		if (separator <= 0 || !IsScheme(place.AsSpan(0, separator)))
			return false;

		ReadOnlySpan<char> rest = place.AsSpan(separator + 3);
		int end = rest.IndexOfAny(AuthorityEnd);
		ReadOnlySpan<char> authority = end < 0 ? rest : rest[..end];
		int at = authority.LastIndexOf('@');

		if (at < 0)
			return false;

		ReadOnlySpan<char> userInformation = authority[..at];
		int colon = userInformation.IndexOf(':');

		return colon >= 0 && colon < userInformation.Length - 1;
	}

	private static bool IsScheme(ReadOnlySpan<char> text)
	{
		if (!char.IsAsciiLetter(text[0]))
			return false;

		foreach (char c in text)
		{
			if (!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '-' or '.'))
				return false;
		}

		return true;
	}
}
