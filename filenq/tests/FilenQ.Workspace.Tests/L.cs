// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Text;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

/// <summary>
/// What the tests of the layout share: a short text for the shape of a layout (<c>R500(C500(1 2) C500(3 4))</c>: a split of rows with the first side getting 500 thousandths, holding
/// a split of columns of the tiles 1 and 2, and so on), a reader for that text, and the checks that every layout and every arrangement must pass.
/// </summary>
internal static class L
{
	public static readonly Guid HostA = new("11111111-1111-1111-1111-111111111111");
	public static readonly Guid HostB = new("22222222-2222-2222-2222-222222222222");
	public static readonly Guid EndpointA = new("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
	public static readonly Guid EndpointB = new("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

	public static TileId T(int number)
		=> new(number);

	public static SplitId S(int number)
		=> new(number);

	public static TileContent Files(string? location = null)
		=> TileContent.Of(TileKind.Files, HostBinding.None, location);

	public static TileContent Hosts()
		=> TileContent.Of(TileKind.Hosts);

	public static TileContent Terminal(HostBinding host = default, string? location = null)
		=> TileContent.Of(TileKind.Terminal, host, location);

	public static TileContent Sql(HostBinding host = default, string? database = null)
		=> TileContent.Of(TileKind.Sql, host, database);

	public static TileLayout Squares()
		=> TilePresets.FourSquares(Files(), Hosts(), Terminal(), Sql(HostBinding.Linked));

	/// <summary>The shape of a layout: a tile is its number; a split is C (columns) or R (rows), the share of the first side, and the two sides in parentheses.</summary>
	public static string Shape(TileLayout layout)
		=> Shape(layout.Root, withSplitIds: false);

	/// <summary>The shape with the number of every split after its letter, as <c>C#7:500(1 2)</c>.</summary>
	public static string ShapeWithSplitIds(TileLayout layout)
		=> Shape(layout.Root, withSplitIds: true);

	private static string Shape(LayoutNode node, bool withSplitIds)
	{
		switch (node)
		{
			case TileNode tile:
				return tile.Id.ToString();

			case SplitNode split:
				string letter = split.Direction == SplitDirection.Columns ? "C" : "R";
				string head = withSplitIds ? $"{letter}#{split.Id}:" : letter;
				return $"{head}{split.FirstShare.ToString(CultureInfo.InvariantCulture)}({Shape(split.First, withSplitIds)} {Shape(split.Second, withSplitIds)})";

			default:
				throw new InvalidOperationException();
		}
	}

	/// <summary>
	/// Makes the layout that a shape describes. The tiles keep the numbers that the shape gives them; the splits are numbered after the largest tile, outermost first. The first tile in
	/// reading order has the focus unless <paramref name="focused"/> says another. A tile is empty unless <paramref name="content"/> gives it a content.
	/// </summary>
	public static TileLayout Parse(string shape, int? focused = null, Func<int, TileContent>? content = null)
	{
		int position = 0;
		List<int> tileNumbers = [];
		LayoutNode root = ParseNode(shape, ref position, tileNumbers, content ?? (_ => TileContent.Empty));

		if (position != shape.Length)
			throw new FormatException("Text after the shape: " + shape[position..]);

		int next = tileNumbers.Max() + 1;
		root = Renumber(root, ref next);

		return new TileLayout { Root = root, Focused = new TileId(focused ?? tileNumbers[0]), NextId = next };
	}

	private static LayoutNode Renumber(LayoutNode node, ref int next)
	{
		if (node is not SplitNode split)
			return node;

		SplitId id = new(next++);
		LayoutNode first = Renumber(split.First, ref next);
		LayoutNode second = Renumber(split.Second, ref next);

		return split with { Id = id, First = first, Second = second };
	}

	private static LayoutNode ParseNode(string text, ref int position, List<int> tiles, Func<int, TileContent> content)
	{
		if (char.IsDigit(text[position]))
		{
			int start = position;
			while (position < text.Length && char.IsDigit(text[position]))
				position++;

			int number = int.Parse(text[start..position], CultureInfo.InvariantCulture);
			tiles.Add(number);
			return new TileNode(new TileId(number), content(number));
		}

		SplitDirection direction = text[position] switch
		{
			'C' => SplitDirection.Columns,
			'R' => SplitDirection.Rows,
			_ => throw new FormatException("Expected a tile, C or R at " + position),
		};

		position++;

		int shareStart = position;
		while (char.IsDigit(text[position]))
			position++;

		int share = int.Parse(text[shareStart..position], CultureInfo.InvariantCulture);

		Expect(text, ref position, '(');
		LayoutNode first = ParseNode(text, ref position, tiles, content);
		Expect(text, ref position, ' ');
		LayoutNode second = ParseNode(text, ref position, tiles, content);
		Expect(text, ref position, ')');

		return new SplitNode(new SplitId(1), direction, share, first, second);
	}

	private static void Expect(string text, ref int position, char expected)
	{
		if (position >= text.Length || text[position] != expected)
			throw new FormatException($"Expected '{expected}' at {position} of {text}");

		position++;
	}

	/// <summary>The shape of <paramref name="count"/> tiles numbered from <paramref name="first"/>, split in half again and again in one direction, which is as shallow as a line of tiles can be.</summary>
	public static string Balanced(int first, int count, char letter)
	{
		if (count == 1)
			return first.ToString(CultureInfo.InvariantCulture);

		int left = count / 2;
		return $"{letter}500({Balanced(first, left, letter)} {Balanced(first + left, count - left, letter)})";
	}

	/// <summary>A chain of <paramref name="count"/> tiles in one direction, each split holding one tile and the rest of the chain: the tile with the largest number is deepest.</summary>
	public static TileLayout Chain(int count, SplitDirection direction)
	{
		StringBuilder shape = new();
		char letter = direction == SplitDirection.Columns ? 'C' : 'R';

		for (int i = 1; i < count; i++)
			shape.Append(CultureInfo.InvariantCulture, $"{letter}500({i} ");

		shape.Append(count.ToString(CultureInfo.InvariantCulture));
		shape.Append(')', count - 1);

		return Parse(shape.ToString());
	}

	/// <summary>A chain like <see cref="Chain"/> that goes down the first side of each split: the tile with the largest number is deepest.</summary>
	public static TileLayout LeftChain(int count, SplitDirection direction)
	{
		if (count == 1)
			return Parse("1");

		char letter = direction == SplitDirection.Columns ? 'C' : 'R';
		StringBuilder shape = new();

		for (int i = 1; i < count; i++)
			shape.Append(letter).Append("500(");

		shape.Append("1 2)");

		for (int i = 3; i <= count; i++)
			shape.Append(CultureInfo.InvariantCulture, $" {i})");

		return Parse(shape.ToString());
	}

	/// <summary>A layout that must hold: the rules of the validator, and the identities that it numbers in the way that the edits do.</summary>
	public static void AssertValid(TileLayout layout, string? because = null)
	{
		System.Collections.Immutable.ImmutableArray<LayoutProblem> problems = TileLayoutValidator.Validate(layout);
		Assert.IsTrue(problems.IsEmpty, (because is null ? string.Empty : because + ": ") + string.Join("; ", problems.Select(p => p.Path + " " + p.Message)) + " in " + ShapeWithSplitIds(layout));
	}

	/// <summary>
	/// The tiles and the dividers of an arrangement cover the area exactly: every one is inside it, none overlaps another, and their areas add up to the area. Every tile that is shown is here once.
	/// </summary>
	public static void AssertCovers(Arrangement arrangement, TileLayout layout)
	{
		List<TileRect> rects = [];

		foreach (TilePlacement tile in arrangement.Tiles)
		{
			if (tile.Visible)
				rects.Add(tile.Bounds);
			else
				Assert.AreEqual(default, tile.Bounds, "A tile that is not shown has no area.");
		}

		foreach (DividerPlacement divider in arrangement.Dividers)
			rects.Add(divider.Bounds);

		TileRect bounds = arrangement.Bounds;
		long total = 0;

		for (int i = 0; i < rects.Count; i++)
		{
			TileRect r = rects[i];
			Assert.IsTrue(r.Width >= 0 && r.Height >= 0, $"Negative size {r}.");
			Assert.IsTrue(r.X >= bounds.X && r.Y >= bounds.Y && r.Right <= bounds.Right && r.Bottom <= bounds.Bottom, $"{r} is outside {bounds}.");
			total += r.Area;

			for (int j = i + 1; j < rects.Count; j++)
			{
				TileRect s = rects[j];
				bool overlap = !r.IsEmpty && !s.IsEmpty && r.X < s.Right && s.X < r.Right && r.Y < s.Bottom && s.Y < r.Bottom;
				Assert.IsFalse(overlap, $"{r} overlaps {s} in {ShapeWithSplitIds(layout)} at {bounds}.");
			}
		}

		Assert.AreEqual(bounds.Area, total, $"The areas add up to {total}, the area is {bounds.Area}, in {ShapeWithSplitIds(layout)} at {bounds}.");
		Assert.AreEqual(layout.TileCount, arrangement.Tiles.Length, "Every tile is in the arrangement once.");
		CollectionAssert.AreEqual(layout.Tiles.Select(t => t.Id).ToArray(), arrangement.Tiles.Select(t => t.Id).ToArray(), "The tiles are in reading order.");
	}
}
