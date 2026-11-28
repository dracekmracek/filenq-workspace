// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace FilenQ.Workspace.Tiles;

/// <summary>How a read of a layout ended.</summary>
public enum LayoutReadStatus
{
	/// <summary>The text is a layout, and it is valid.</summary>
	Ok = 0,

	/// <summary>There is no text: nothing was saved yet.</summary>
	Empty = 1,

	/// <summary>The text is not a layout this build can use: it is not JSON, has the wrong shape, breaks a rule or is past a limit. Whatever holds it must not overwrite it without the person's say.</summary>
	Unreadable = 2,

	/// <summary>A newer version of the application wrote the text. An older build leaves it alone instead of dropping what it does not know.</summary>
	Newer = 3,
}

/// <summary>What reading a layout gave.</summary>
/// <param name="Status">How the read ended.</param>
/// <param name="Layout">The layout when <paramref name="Status"/> is <see cref="LayoutReadStatus.Ok"/>, otherwise null.</param>
/// <param name="Problem">A sentence about why the text is unreadable, for a log or a message; it never quotes the text. Null when it was read.</param>
public sealed record LayoutReadResult(LayoutReadStatus Status, TileLayout? Layout, string? Problem);

/// <summary>
/// A layout as text: JSON of a fixed form with a schema version. Writing refuses an invalid layout; reading is strict and bounded, and never throws for a text that is wrong, however wrong:
/// it says so in the result. A text can carry no secret: a tile names a tool, the identity of a host's profile and of one of its endpoints, and a place to start in.
/// </summary>
public static class TileLayoutJson
{
	private const int MaxJsonDepth = 32;

	private static readonly JsonDocumentOptions ParseOptions = new() { MaxDepth = MaxJsonDepth, AllowDuplicateProperties = false };

	/// <summary>The text of a layout.</summary>
	/// <exception cref="ArgumentException">The layout is not valid.</exception>
	public static string Write(TileLayout layout)
	{
		ArgumentNullException.ThrowIfNull(layout);

		if (TileLayoutValidator.Validate(layout) is { IsEmpty: false } problems)
			throw new ArgumentException("The layout is not valid: " + problems[0].Message, nameof(layout));

		LayoutDocument document = new()
		{
			SchemaVersion = LayoutDocument.CurrentSchemaVersion,
			Focused = layout.Focused.Value,
			Zoomed = layout.Zoomed?.Value,
			NextId = layout.NextId,
			Root = ToDocument(layout.Root),
		};

		return JsonSerializer.Serialize(document, LayoutJsonContext.Default.LayoutDocument);
	}

	/// <summary>Reads the text of a layout.</summary>
	public static LayoutReadResult Read(string? text)
	{
		if (string.IsNullOrWhiteSpace(text))
			return new LayoutReadResult(LayoutReadStatus.Empty, null, null);

		if (text.Length > TileLimits.MaxJsonLength)
			return Unreadable("The text is longer than a layout can be.");

		int? version;

		try
		{
			using JsonDocument parsed = JsonDocument.Parse(text, ParseOptions);

			if (parsed.RootElement.ValueKind != JsonValueKind.Object)
				return Unreadable("The text is not an object.");

			version = parsed.RootElement.TryGetProperty("schemaVersion", out JsonElement element) && element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out int number)
				? number
				: null;
		}
		catch (Exception ex) when (ex is JsonException or InvalidOperationException)
		{
			// The check for a property that is named twice reads every name, and a name that is written as half of a surrogate pair is no text: the reader reports that with an exception of its own.
			return Unreadable("The text is not valid JSON, or is nested deeper than a layout is, or names a property twice.");
		}

		if (version is null || version < 1)
			return Unreadable("The text has no valid schema version.");

		if (version > LayoutDocument.CurrentSchemaVersion)
			return new LayoutReadResult(LayoutReadStatus.Newer, null, "A newer version of the application wrote the layout.");

		LayoutDocument? document;

		try
		{
			document = JsonSerializer.Deserialize(text, LayoutJsonContext.Default.LayoutDocument);
		}
		catch (JsonException)
		{
			return Unreadable("The text does not have the form of a layout.");
		}

		if (document?.Root is null)
			return Unreadable("The layout has no tiles.");

		int count = 0;

		if (!TryConvert(document.Root, 0, ref count, out LayoutNode? root, out string? problem))
			return Unreadable(problem);

		TileLayout layout = new()
		{
			Root = root,
			Focused = new TileId(document.Focused),
			Zoomed = document.Zoomed is { } zoomed ? new TileId(zoomed) : null,
			NextId = document.NextId,
		};

		if (TileLayoutValidator.Validate(layout) is { IsEmpty: false } problems)
			return Unreadable(problems[0].Message);

		return new LayoutReadResult(LayoutReadStatus.Ok, layout, null);
	}

	private static LayoutReadResult Unreadable(string? problem)
		=> new(LayoutReadStatus.Unreadable, null, problem);

	private static LayoutNodeDocument ToDocument(LayoutNode node)
	{
		switch (node)
		{
			case TileNode tile:
				return new LayoutNodeDocument
				{
					Type = LayoutNodeDocument.TileType,
					Id = tile.Id.Value,
					Kind = TileKinds.Of(tile.Content.Kind).Name,
					Host = tile.Content.Host.Mode switch
					{
						HostBindingMode.Linked => new HostDocument { Mode = HostDocument.LinkedMode },
						HostBindingMode.Pinned => new HostDocument
						{
							Mode = HostDocument.PinnedMode,
							Profile = tile.Content.Host.Profile,
							Endpoint = tile.Content.Host.Endpoint == Guid.Empty ? null : tile.Content.Host.Endpoint,
						},
						_ => null,
					},
					Location = tile.Content.Location,
				};

			case SplitNode split:
				return new LayoutNodeDocument
				{
					Type = LayoutNodeDocument.SplitType,
					Id = split.Id.Value,
					Direction = split.Direction == SplitDirection.Columns ? "columns" : "rows",
					Share = split.FirstShare,
					First = ToDocument(split.First),
					Second = ToDocument(split.Second),
				};

			default:
				throw new InvalidOperationException("A layout holds a part that is neither a tile nor a split.");
		}
	}

	private static bool TryConvert(LayoutNodeDocument document, int depth, ref int count, [NotNullWhen(true)] out LayoutNode? node, [NotNullWhen(false)] out string? problem)
	{
		node = null;
		problem = null;

		// Both limits are checked before anything is built, so that no text can make the read do much work.
		if (++count > TileLimits.MaxTiles * 2 - 1)
		{
			problem = "The layout has more parts than a layout can have.";
			return false;
		}

		if (depth > TileLimits.MaxDepth)
		{
			problem = "The layout is deeper than a layout can be.";
			return false;
		}

		switch (document.Type)
		{
			case LayoutNodeDocument.TileType:
				return TryConvertTile(document, out node, out problem);

			case LayoutNodeDocument.SplitType:
				return TryConvertSplit(document, depth, ref count, out node, out problem);

			default:
				problem = "A part of the layout is neither a tile nor a split.";
				return false;
		}
	}

	private static bool TryConvertTile(LayoutNodeDocument document, [NotNullWhen(true)] out LayoutNode? node, [NotNullWhen(false)] out string? problem)
	{
		node = null;
		problem = null;

		if (document.Direction is not null || document.Share is not null || document.First is not null || document.Second is not null)
		{
			problem = "A tile has what only a split has.";
			return false;
		}

		if (!TileKinds.TryParse(document.Kind, out TileKind kind))
		{
			problem = "A tile names a tool that is not one of the known tools.";
			return false;
		}

		HostBinding host = HostBinding.None;

		if (document.Host is { } hostDocument)
		{
			if (hostDocument.Mode == HostDocument.LinkedMode && hostDocument.Profile is null && hostDocument.Endpoint is null)
			{
				host = HostBinding.Linked;
			}
			else if (hostDocument.Mode == HostDocument.PinnedMode && hostDocument.Profile is { } profile && hostDocument.Endpoint != Guid.Empty)
			{
				host = HostBinding.Pinned(profile, hostDocument.Endpoint ?? Guid.Empty);
			}
			else
			{
				problem = "The host of a tile is not one of the known forms.";
				return false;
			}
		}

		node = new TileNode(new TileId(document.Id), TileContent.Of(kind, host, document.Location));
		return true;
	}

	private static bool TryConvertSplit(LayoutNodeDocument document, int depth, ref int count, [NotNullWhen(true)] out LayoutNode? node, [NotNullWhen(false)] out string? problem)
	{
		node = null;
		problem = null;

		if (document.Kind is not null || document.Host is not null || document.Location is not null)
		{
			problem = "A split has what only a tile has.";
			return false;
		}

		SplitDirection direction;

		switch (document.Direction)
		{
			case "columns":
				direction = SplitDirection.Columns;
				break;

			case "rows":
				direction = SplitDirection.Rows;
				break;

			default:
				problem = "A split has a direction that is not one of the known directions.";
				return false;
		}

		if (document.Share is not { } share || document.First is null || document.Second is null)
		{
			problem = "A split lacks its share or one of its sides.";
			return false;
		}

		if (!TryConvert(document.First, depth + 1, ref count, out LayoutNode? first, out problem) || !TryConvert(document.Second, depth + 1, ref count, out LayoutNode? second, out problem))
			return false;

		node = new SplitNode(new SplitId(document.Id), direction, share, first, second);
		return true;
	}
}
