// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

[TestClass]
public sealed class TileLayoutValidatorTests
{
	private static ImmutableArray<LayoutProblem> Problems(TileLayout layout)
		=> TileLayoutValidator.Validate(layout);

	private static void AssertOneProblem(TileLayout layout, string path, string text)
	{
		ImmutableArray<LayoutProblem> problems = Problems(layout);

		Assert.AreEqual(1, problems.Length, string.Join("; ", problems.Select(p => p.Path + " " + p.Message)));
		Assert.AreEqual(path, problems[0].Path);
		StringAssert.Contains(problems[0].Message, text);
		Assert.IsFalse(TileLayoutValidator.IsValid(layout));
	}

	[TestMethod]
	public void Every_preset_is_valid()
	{
		L.AssertValid(TilePresets.OneTile(L.Files()));
		L.AssertValid(TilePresets.TwoColumns(L.Files(), L.Hosts()));
		L.AssertValid(TilePresets.TwoRows(L.Files(), L.Hosts()));
		L.AssertValid(L.Squares());
		Assert.IsTrue(TileLayoutValidator.IsValid(L.Squares()));
	}

	[TestMethod]
	public void A_layout_may_have_the_most_tiles_and_the_most_depth()
	{
		L.AssertValid(TilePresets.Grid(4, 4, []));
		L.AssertValid(L.Chain(9, SplitDirection.Columns));
		L.AssertValid(L.Chain(9, SplitDirection.Rows));
	}

	[TestMethod]
	public void A_zoomed_tile_is_valid_when_it_is_the_focused_one_of_two_or_more()
	{
		TileLayout layout = L.Squares();

		L.AssertValid(layout with { Zoomed = layout.Focused });
	}

	[TestMethod]
	public void The_shapes_of_the_tests_are_valid_layouts_with_the_numbers_that_the_edits_would_give()
	{
		TileLayout layout = L.Parse("R500(C500(1 2) C250(3 R750(4 5)))", focused: 4);

		L.AssertValid(layout);
		Assert.AreEqual("R#6:500(C#7:500(1 2) C#8:250(3 R#9:750(4 5)))", L.ShapeWithSplitIds(layout));
		Assert.AreEqual(10, layout.NextId);
		Assert.AreEqual(new TileId(4), layout.Focused);
	}

	[TestMethod]
	public void A_tile_identity_that_is_used_twice_is_a_problem()
		=> AssertOneProblem(L.Parse("C500(1 2)") with { Root = new SplitNode(new SplitId(3), SplitDirection.Columns, 500, new TileNode(new TileId(1), TileContent.Empty), new TileNode(new TileId(1), TileContent.Empty)) }, "root.second", "used twice");

	[TestMethod]
	public void A_tile_and_a_split_that_share_a_number_are_a_problem()
	{
		TileLayout layout = L.Parse("C500(1 2)") with { Root = new SplitNode(new SplitId(2), SplitDirection.Columns, 500, new TileNode(new TileId(1), TileContent.Empty), new TileNode(new TileId(2), TileContent.Empty)) };

		AssertOneProblem(layout, "root.second", "used twice");
	}

	[TestMethod]
	public void A_split_and_a_tile_that_share_a_number_are_a_problem_whichever_is_met_first()
	{
		TileLayout layout = L.Parse("C500(1 2)") with { Root = new SplitNode(new SplitId(1), SplitDirection.Columns, 500, new TileNode(new TileId(1), TileContent.Empty), new TileNode(new TileId(2), TileContent.Empty)) };

		AssertOneProblem(layout, "root.first", "used twice");
	}

	[TestMethod]
	public void Two_splits_that_share_a_number_are_a_problem()
	{
		TileLayout layout = L.Parse("R500(C500(1 2) C500(3 4))");
		SplitNode root = (SplitNode)layout.Root;
		SplitNode first = (SplitNode)root.First;
		SplitNode second = (SplitNode)root.Second;

		AssertOneProblem(layout with { Root = root with { Second = second with { Id = first.Id } } }, "root.second", "used twice");
	}

	[TestMethod]
	[DataRow(0)]
	[DataRow(-3)]
	public void An_identity_that_is_not_positive_is_a_problem(int id)
	{
		TileLayout layout = L.Parse("C500(1 2)");
		SplitNode root = (SplitNode)layout.Root;

		AssertOneProblem(layout with { Root = root with { Second = new TileNode(new TileId(id), TileContent.Empty) } }, "root.second", "not positive");
		AssertOneProblem(layout with { Root = root with { Id = new SplitId(id) } }, "root", "not positive");
	}

	[TestMethod]
	[DataRow(0)]
	[DataRow(TileLimits.MinShare - 1)]
	[DataRow(TileLimits.MaxShare + 1)]
	[DataRow(1000)]
	[DataRow(-1)]
	public void A_share_outside_the_limits_is_a_problem(int share)
	{
		TileLayout layout = L.Parse("C500(1 2)");

		AssertOneProblem(layout with { Root = ((SplitNode)layout.Root) with { FirstShare = share } }, "root", "thousandths");
	}

	[TestMethod]
	[DataRow(TileLimits.MinShare)]
	[DataRow(TileLimits.MaxShare)]
	public void A_share_at_a_limit_is_fine(int share)
	{
		TileLayout layout = L.Parse("C500(1 2)");

		L.AssertValid(layout with { Root = ((SplitNode)layout.Root) with { FirstShare = share } });
	}

	[TestMethod]
	public void A_direction_that_is_not_one_of_the_two_is_a_problem()
	{
		TileLayout layout = L.Parse("C500(1 2)");

		AssertOneProblem(layout with { Root = ((SplitNode)layout.Root) with { Direction = (SplitDirection)2 } }, "root", "direction");
	}

	[TestMethod]
	public void A_content_that_a_layout_cannot_hold_is_a_problem_at_its_tile()
	{
		TileLayout layout = L.Parse("C500(1 R500(2 3))");
		SplitNode root = (SplitNode)layout.Root;
		SplitNode inner = (SplitNode)root.Second;
		TileLayout broken = layout with { Root = root with { Second = inner with { Second = new TileNode(new TileId(3), TileContent.Of(TileKind.Hosts, HostBinding.Linked)) } } };

		AssertOneProblem(broken, "root.second.second", "does not work on a host");
	}

	[TestMethod]
	public void A_tile_without_content_and_a_missing_part_are_problems_and_not_faults()
	{
		TileLayout layout = L.Parse("C500(1 2)");
		SplitNode root = (SplitNode)layout.Root;

		AssertOneProblem(layout with { Root = root with { Second = new TileNode(new TileId(2), null!) } }, "root.second", "no content");
		AssertOneProblem(layout with { Root = root with { Second = null! } }, "root.second", "missing");
	}

	[TestMethod]
	public void A_focus_that_is_not_a_tile_of_the_layout_is_a_problem()
	{
		AssertOneProblem(L.Parse("C500(1 2)") with { Focused = new TileId(3) }, "focused", "not a tile");
		AssertOneProblem(L.Parse("C500(1 2)") with { Focused = new TileId(0) }, "focused", "not a tile");
	}

	[TestMethod]
	public void A_split_is_not_a_tile_to_focus()
	{
		TileLayout layout = L.Parse("C500(1 2)");

		AssertOneProblem(layout with { Focused = new TileId(3) }, "focused", "not a tile");
	}

	[TestMethod]
	public void A_zoomed_tile_other_than_the_focused_one_is_a_problem()
	{
		TileLayout layout = L.Parse("C500(1 2)");

		AssertOneProblem(layout with { Zoomed = new TileId(2) }, "zoomed", "not the focused one");
	}

	[TestMethod]
	public void A_zoomed_tile_in_a_layout_of_one_is_a_problem()
	{
		TileLayout layout = TilePresets.OneTile(L.Files());

		AssertOneProblem(layout with { Zoomed = layout.Focused }, "zoomed", "nothing to show alone");
	}

	[TestMethod]
	public void A_next_identity_that_is_in_use_or_below_one_is_a_problem()
	{
		TileLayout layout = L.Parse("C500(1 2)");

		AssertOneProblem(layout with { NextId = 3 }, "nextId", "larger than every identity");
		AssertOneProblem(layout with { NextId = 1 }, "nextId", "larger than every identity");
		AssertOneProblem(layout with { NextId = 0 }, "nextId", "larger than every identity");
		AssertOneProblem(layout with { NextId = -5 }, "nextId", "larger than every identity");
		L.AssertValid(layout with { NextId = 4 });
		L.AssertValid(layout with { NextId = 4000 });
	}

	[TestMethod]
	public void More_tiles_than_the_limit_are_a_problem()
	{
		// 17 tiles in a balanced tree, which is shallow enough: the only problem is the count.
		LayoutNode Build(int first, int count, ref int splitId)
		{
			if (count == 1)
				return new TileNode(new TileId(first), TileContent.Empty);

			int left = count / 2;
			SplitId id = new(splitId++);
			LayoutNode a = Build(first, left, ref splitId);
			LayoutNode b = Build(first + left, count - left, ref splitId);
			return new SplitNode(id, SplitDirection.Columns, 500, a, b);
		}

		int next = 18;
		LayoutNode root = Build(1, TileLimits.MaxTiles + 1, ref next);
		TileLayout layout = new() { Root = root, Focused = new TileId(1), NextId = next };

		AssertOneProblem(layout, "root", "has 17 tiles");
	}

	[TestMethod]
	public void A_tree_deeper_than_the_limit_is_a_problem_and_is_not_walked_to_the_bottom()
	{
		// A chain of 100 000 splits would overflow the stack of a walk that did not stop; the validator looks no deeper than the limit.
		LayoutNode node = new TileNode(new TileId(1), TileContent.Empty);

		for (int i = 0; i < 100_000; i++)
			node = new SplitNode(new SplitId(i + 2), SplitDirection.Columns, 500, new TileNode(new TileId(i + 100_003), TileContent.Empty), node);

		TileLayout layout = new() { Root = node, Focused = new TileId(1), NextId = 300_000 };
		ImmutableArray<LayoutProblem> problems = Problems(layout);

		Assert.IsTrue(problems.Any(p => p.Message.Contains("deeper than 8", StringComparison.Ordinal)), string.Join("; ", problems.Select(p => p.Message)));
	}

	[TestMethod]
	public void A_chain_one_split_deeper_than_the_limit_is_a_problem_at_the_split_that_is_too_deep()
	{
		TileLayout layout = L.Chain(10, SplitDirection.Columns);
		ImmutableArray<LayoutProblem> problems = Problems(layout);

		Assert.IsTrue(problems.Any(p => p.Message.Contains("deeper than 8", StringComparison.Ordinal)), string.Join("; ", problems.Select(p => p.Message)));
		Assert.IsTrue(problems.Any(p => p.Path == "root.second.second.second.second.second.second.second.second"), string.Join("; ", problems.Select(p => p.Path)));
	}

	[TestMethod]
	public void A_chain_down_the_first_sides_is_as_deep_as_one_down_the_second_sides()
	{
		L.AssertValid(L.LeftChain(9, SplitDirection.Columns), "Eight splits above the deepest tile.");

		ImmutableArray<LayoutProblem> problems = Problems(L.LeftChain(10, SplitDirection.Rows));

		Assert.IsTrue(problems.Any(p => p.Message.Contains("deeper than 8", StringComparison.Ordinal)), string.Join("; ", problems.Select(p => p.Message)));
		Assert.IsTrue(problems.Any(p => p.Path == "root.first.first.first.first.first.first.first.first"), string.Join("; ", problems.Select(p => p.Path)));
	}

	[TestMethod]
	public void Depth_is_counted_down_a_path_that_turns_from_one_side_to_the_other()
	{
		// First, second, first, second ... : nine splits above the deepest tile.
		LayoutNode node = new TileNode(new TileId(1), TileContent.Empty);
		int tile = 2;
		int split = 100;

		for (int i = 0; i < 9; i++)
		{
			TileNode other = new(new TileId(tile++), TileContent.Empty);
			node = new SplitNode(new SplitId(split++), SplitDirection.Columns, 500, i % 2 == 0 ? node : other, i % 2 == 0 ? other : node);
		}

		ImmutableArray<LayoutProblem> problems = Problems(new TileLayout { Root = node, Focused = new TileId(1), NextId = 200 });

		Assert.IsTrue(problems.Any(p => p.Message.Contains("deeper than 8", StringComparison.Ordinal)), string.Join("; ", problems.Select(p => p.Message)));
	}

	[TestMethod]
	public void A_tile_and_a_split_that_share_a_number_are_a_problem_also_when_the_tile_is_met_first()
	{
		TileLayout layout = L.Parse("R500(1 C500(2 3))");
		SplitNode root = (SplitNode)layout.Root;
		SplitNode inner = (SplitNode)root.Second;

		AssertOneProblem(layout with { Root = root with { Second = inner with { Id = new SplitId(1) } } }, "root.second", "used twice");
	}

	[TestMethod]
	public void A_null_layout_is_a_fault_of_the_caller()
		=> Assert.ThrowsExactly<ArgumentNullException>(() => TileLayoutValidator.Validate(null!));

	[TestMethod]
	public void The_problems_of_a_layout_are_all_listed()
	{
		TileLayout layout = L.Parse("C500(1 2)") with { Focused = new TileId(9), NextId = 1, Zoomed = new TileId(2) };

		ImmutableArray<LayoutProblem> problems = Problems(layout);

		CollectionAssert.AreEquivalent(new[] { "focused", "zoomed", "nextId" }, problems.Select(p => p.Path).ToArray());
	}

	[TestMethod]
	public void The_text_of_a_problem_never_holds_what_a_tile_was_given()
	{
		TileLayout layout = L.Parse("C500(1 2)", content: n => n == 1 ? L.Files("C:\\hunter2\\\u0007") : TileContent.Empty);

		ImmutableArray<LayoutProblem> problems = Problems(layout);

		Assert.AreEqual(1, problems.Length);
		Assert.IsFalse(problems[0].Message.Contains("hunter2", StringComparison.Ordinal));
	}
}
