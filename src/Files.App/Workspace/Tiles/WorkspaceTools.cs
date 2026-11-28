// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Workspace.Plans;
using FilenQ.Workspace.Tiles;

namespace Files.App.Workspace.Tiles
{
	/// <summary>A tool that a tile can show, as the menus and the choice in a tile that has none list it.</summary>
	/// <param name="Kind">The tool.</param>
	/// <param name="Name">What the person reads.</param>
	/// <param name="Glyph">A glyph of the symbol font.</param>
	internal sealed record ToolChoice(TileKind Kind, string Name, string Glyph);

	/// <summary>The tools of the tiles, with the names and glyphs that the window shows. Which tools exist, and what a tile holds when one is put in it, is <see cref="TileTools"/>.</summary>
	internal static class WorkspaceTools
	{
		/// <summary>The glyph of a tile that has no tool.</summary>
		private const string EmptyGlyph = "\uE80A";

		/// <summary>The tools that a person can put in a tile, in the order that the menus list them.</summary>
		public static ImmutableArray<ToolChoice> All { get; } = [.. TileTools.Offered.Select(static kind => new ToolChoice(kind, NameOf(kind), GlyphOf(kind)))];

		/// <summary>The name of a tool for a title bar: a tile that has none is called empty.</summary>
		public static string NameOf(TileKind kind)
			=> kind switch
			{
				TileKind.Files => WorkspaceText.ToolFiles,
				TileKind.Terminal => WorkspaceText.ToolTerminal,
				TileKind.Hosts => WorkspaceText.ToolHosts,
				TileKind.Sql => WorkspaceText.ToolSql,
				TileKind.Transfers => WorkspaceText.ToolTransfers,
				TileKind.RemoteDesktop => WorkspaceText.ToolRemoteDesktop,
				_ => WorkspaceText.ToolEmpty,
			};

		/// <summary>The glyph of a tool for a title bar.</summary>
		public static string GlyphOf(TileKind kind)
			=> kind switch
			{
				TileKind.Files => "\uE838",
				TileKind.Terminal => "\uE756",
				TileKind.Hosts => "\uE839",
				TileKind.Sql => "\uE943",
				TileKind.Transfers => "\uE8AB",
				TileKind.RemoteDesktop => "\uE7F4",
				_ => EmptyGlyph,
			};
	}
}
