// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Workspace.Storage;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

[TestClass]
public sealed class WorkspaceDocumentTests
{
	[TestMethod]
	public void A_workspace_with_an_identity_a_name_and_a_valid_layout_breaks_no_rule()
	{
		Assert.IsNull(W.Doc(1).FindProblem());
		Assert.IsNull(W.Doc(2, host: 7).FindProblem());
	}

	[TestMethod]
	public void The_host_is_any_identity_or_none_because_whether_the_profile_exists_is_for_the_binding_to_say()
	{
		Assert.IsNull(new WorkspaceDocument(H.G(1), "Main", L.Squares(), Guid.Empty).FindProblem());
		Assert.IsNull(new WorkspaceDocument(H.G(1), "Main", L.Squares(), H.G(999)).FindProblem());
		Assert.AreEqual(Guid.Empty, new WorkspaceDocument(H.G(1), "Main", L.Squares()).LinkedHost);
	}

	[TestMethod]
	public void A_workspace_needs_an_identity()
	{
		Assert.AreEqual("A workspace needs an identity.", new WorkspaceDocument(Guid.Empty, "Main", L.Squares()).FindProblem());
	}

	[TestMethod]
	[DataRow("")]
	[DataRow(" ")]
	[DataRow("   \t ")]
	[DataRow(null)]
	public void A_workspace_needs_a_name_that_is_not_blank(string? name)
	{
		Assert.AreEqual("A workspace needs a name.", new WorkspaceDocument(H.G(1), name!, L.Squares()).FindProblem());
	}

	[TestMethod]
	public void A_name_may_have_the_most_characters_and_not_one_more()
	{
		Assert.IsNull(W.Doc(1, new string('n', WorkspaceLimits.MaxNameLength)).FindProblem());
		Assert.AreEqual($"The name of a workspace has at most {WorkspaceLimits.MaxNameLength} characters.", W.Doc(1, new string('n', WorkspaceLimits.MaxNameLength + 1)).FindProblem());
	}

	[TestMethod]
	public void The_length_of_a_name_is_counted_without_the_white_space_around_it()
	{
		string padded = "  " + new string('n', WorkspaceLimits.MaxNameLength) + "\t ";

		Assert.IsNull(W.Doc(1, padded).FindProblem());
	}

	[TestMethod]
	[DataRow("two\nlines")]
	[DataRow("tab\tinside")]
	[DataRow("nul\0inside")]
	[DataRow("bell\u0007")]
	[DataRow("delete\u007F")]
	[DataRow("next\u0085line")]
	public void A_name_may_not_contain_a_control_character(string name)
	{
		Assert.AreEqual("The name of a workspace may not contain control characters.", W.Doc(1, name).FindProblem());
	}

	[TestMethod]
	public void A_name_that_is_half_of_a_surrogate_pair_is_not_text_and_cannot_be_kept()
	{
		// A text box that stops at a number of characters can cut a character that UTF-16 writes as two, and a file cannot hold half of one.
		// The names are built in code: a string in the argument of an attribute is stored as UTF-8, which cannot hold half a pair, and the compiler replaces it.
		string[] names = ["a\uD800b", "\uDC00", "cut \uD83D", "\uDE00\uD83D", "\uD83D\uD83D", "\uD83D\uD83D\uDE00", "\uD83D\uDE00\uDE00"];

		foreach (string name in names)
			Assert.AreEqual("The name of a workspace is not valid Unicode text.", W.Doc(1, name).FindProblem(), name.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));

		Assert.IsNull(W.Doc(1, "a\U0001F600b").FindProblem());
		Assert.IsNull(W.Doc(1, "\U0001F600\U0001F600").FindProblem());
		Assert.IsNull(W.Doc(1, "\uFFFD").FindProblem(), "The replacement character is text like any other.");
	}

	[TestMethod]
	[DataRow("a")]
	[DataRow("Správa serverů")]
	[DataRow("Prod / DB — Přehled")]
	[DataRow("日本語のワークスペース")]
	[DataRow("with  two  spaces")]
	[DataRow("emoji 😀")]
	public void A_name_may_be_any_text_without_control_characters(string name)
	{
		Assert.IsNull(W.Doc(1, name).FindProblem());
	}

	[TestMethod]
	public void A_workspace_needs_a_layout()
	{
		Assert.AreEqual("A workspace needs a layout.", new WorkspaceDocument(H.G(1), "Main", null!).FindProblem());
	}

	[TestMethod]
	public void A_layout_that_breaks_a_rule_makes_the_workspace_one_that_cannot_be_kept_and_says_which_rule()
	{
		TileLayout broken = L.Squares() with { NextId = 0 };
		string? problem = W.Doc(1, layout: broken).FindProblem();

		Assert.IsNotNull(problem);
		StringAssert.StartsWith(problem, "The layout is not valid: ");
		Assert.AreEqual("The layout is not valid: " + TileLayoutValidator.Validate(broken)[0].Message, problem);
	}

	[TestMethod]
	public void The_identity_is_checked_before_the_name_and_the_name_before_the_layout()
	{
		TileLayout broken = L.Squares() with { NextId = 0 };

		Assert.AreEqual("A workspace needs an identity.", new WorkspaceDocument(Guid.Empty, "", broken).FindProblem());
		Assert.AreEqual("A workspace needs a name.", new WorkspaceDocument(H.G(1), "", broken).FindProblem());
		Assert.AreEqual("A workspace needs a layout.", new WorkspaceDocument(H.G(1), "Main", null!).FindProblem());
	}

	[TestMethod]
	public void No_problem_quotes_the_name_or_a_place()
	{
		const string name = "SECRET-NAME-\u0001-7";
		TileLayout layout = TilePresets.OneTile(TileContent.Of(TileKind.Files, HostBinding.None, "/srv/SECRET-PLACE-3")) with { NextId = 0 };

		foreach (WorkspaceDocument workspace in new[] { W.Doc(1, name), W.Doc(1, layout: layout), W.Doc(1, new string('x', 200) + "SECRET-NAME") })
		{
			string? problem = workspace.FindProblem();

			Assert.IsNotNull(problem);
			Assert.IsFalse(problem.Contains("SECRET", StringComparison.Ordinal), problem);
		}
	}

	[TestMethod]
	public void Normalizing_trims_the_name_and_changes_nothing_else()
	{
		WorkspaceDocument original = W.Doc(4, "  Main \t", host: 9);
		WorkspaceDocument normalized = original.Normalized();

		Assert.AreEqual("Main", normalized.Name);
		Assert.AreEqual(original.Id, normalized.Id);
		Assert.AreEqual(original.LinkedHost, normalized.LinkedHost);
		Assert.AreSame(original.Layout, normalized.Layout);
	}

	[TestMethod]
	public void Normalizing_a_name_that_is_trimmed_already_gives_an_equal_workspace_and_a_missing_name_does_not_throw()
	{
		WorkspaceDocument original = W.Doc(4, "Main");

		Assert.AreEqual(original, original.Normalized());
		Assert.IsNull(new WorkspaceDocument(H.G(1), null!, L.Squares()).Normalized().Name);
	}
}
