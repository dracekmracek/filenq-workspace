// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Profiles;
using FilenQ.Workspace.Binding;
using FilenQ.Workspace.Controller;
using FilenQ.Workspace.Storage;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

/// <summary>Which workspace a tab opens, for every way that it can name a workspace, a host or nothing, with a file that has the workspace, other ones, or none.</summary>
[TestClass]
public sealed class WorkspaceChooserTests
{
	private const string DefaultName = "Workspace";

	private static HostProfile Host(int number, string? preferredLayout = null, string? name = null)
		=> H.Host(number) with { PreferredLayout = preferredLayout, Name = name ?? "host-" + number };

	private static WorkspaceChoice Choose(WorkspaceTabTarget target, ImmutableArray<WorkspaceDocument>? existing, params HostProfile[] hosts)
		=> WorkspaceChooser.Choose(target, existing, new HostDirectory(hosts), DefaultName);

	private static string Text(TileLayout layout)
		=> TileLayoutJson.Write(layout);

	[TestMethod]
	public void A_tab_that_names_nothing_gets_the_first_workspace_of_the_file_unchanged()
	{
		ImmutableArray<WorkspaceDocument> file = W.Docs(5, 6, 7);

		WorkspaceChoice choice = Choose(WorkspaceTabTarget.Default, file);

		Assert.AreSame(file[0], choice.Document);
		Assert.IsFalse(choice.IsNew);
		Assert.AreEqual(WorkspaceNotices.None, choice.Notices);
		Assert.IsNull(choice.UnknownLayoutKey);
	}

	[TestMethod]
	public void A_tab_that_names_nothing_with_a_file_that_has_none_gets_a_new_workspace_of_the_standard_layout()
	{
		WorkspaceChoice choice = Choose(WorkspaceTabTarget.Default, ImmutableArray<WorkspaceDocument>.Empty);

		Assert.IsTrue(choice.IsNew);
		Assert.AreEqual(DefaultName, choice.Document.Name);
		Assert.AreEqual(Guid.Empty, choice.Document.LinkedHost);
		Assert.AreNotEqual(Guid.Empty, choice.Document.Id);
		Assert.AreEqual(Text(BuiltInLayouts.Create(BuiltInLayouts.SysadminKey)!), Text(choice.Document.Layout));
		Assert.AreEqual(WorkspaceNotices.None, choice.Notices);
		Assert.IsNull(choice.Document.FindProblem());
	}

	[TestMethod]
	public void A_workspace_that_the_tab_names_is_the_one_that_is_opened_whatever_else_it_names()
	{
		ImmutableArray<WorkspaceDocument> file = [W.Doc(1), W.Doc(2, host: 3), W.Doc(3)];

		WorkspaceChoice choice = Choose(new WorkspaceTabTarget(H.G(3), H.G(3)), file, Host(3));

		Assert.AreSame(file[2], choice.Document);
		Assert.IsFalse(choice.IsNew);
		Assert.AreEqual(WorkspaceNotices.None, choice.Notices);
	}

	[TestMethod]
	public void A_workspace_that_the_file_does_not_have_gives_the_first_one_and_a_notice()
	{
		ImmutableArray<WorkspaceDocument> file = W.Docs(1, 2);

		WorkspaceChoice choice = Choose(new WorkspaceTabTarget(H.G(9)), file);

		Assert.AreSame(file[0], choice.Document);
		Assert.IsFalse(choice.IsNew);
		Assert.AreEqual(WorkspaceNotices.WorkspaceNotFound, choice.Notices);
	}

	[TestMethod]
	public void A_workspace_that_the_file_does_not_have_in_a_file_that_has_none_gives_a_new_one_and_a_notice()
	{
		WorkspaceChoice choice = Choose(new WorkspaceTabTarget(H.G(9)), []);

		Assert.IsTrue(choice.IsNew);
		Assert.AreEqual(WorkspaceNotices.WorkspaceNotFound, choice.Notices);
		Assert.AreNotEqual(H.G(9), choice.Document.Id, "The identity that the tab named is not taken for a workspace that did not exist.");
	}

	[TestMethod]
	public void A_host_that_has_a_workspace_gives_the_first_workspace_that_is_on_it_and_not_the_first_of_the_file()
	{
		ImmutableArray<WorkspaceDocument> file = [W.Doc(1), W.Doc(2, host: 4), W.Doc(3, host: 4), W.Doc(5, host: 6)];

		WorkspaceChoice choice = Choose(new WorkspaceTabTarget(host: H.G(4)), file, Host(4), Host(6));

		Assert.AreSame(file[1], choice.Document);
		Assert.IsFalse(choice.IsNew);
		Assert.AreEqual(WorkspaceNotices.None, choice.Notices);
	}

	[TestMethod]
	public void A_host_that_has_no_workspace_gets_a_new_one_named_after_it_on_it_with_the_layout_that_its_profile_prefers()
	{
		ImmutableArray<WorkspaceDocument> file = [W.Doc(1), W.Doc(2, host: 6)];

		WorkspaceChoice choice = Choose(new WorkspaceTabTarget(host: H.G(4)), file, Host(4, BuiltInLayouts.PairKey, "db one"), Host(6));

		Assert.IsTrue(choice.IsNew);
		Assert.AreEqual("db one", choice.Document.Name);
		Assert.AreEqual(H.G(4), choice.Document.LinkedHost);
		Assert.AreEqual(Text(BuiltInLayouts.Create(BuiltInLayouts.PairKey)!), Text(choice.Document.Layout));
		Assert.AreEqual(WorkspaceNotices.None, choice.Notices);
		Assert.IsNull(choice.UnknownLayoutKey);
		Assert.IsNull(choice.Document.FindProblem());
	}

	[TestMethod]
	[DataRow("single")]
	[DataRow("pair")]
	[DataRow("sysadmin")]
	public void Every_built_in_layout_that_a_profile_can_prefer_is_used(string key)
	{
		WorkspaceChoice choice = Choose(new WorkspaceTabTarget(host: H.G(4)), [], Host(4, key));

		Assert.AreEqual(Text(BuiltInLayouts.Create(key)!), Text(choice.Document.Layout));
		Assert.AreEqual(WorkspaceNotices.None, choice.Notices);
	}

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	public void A_profile_that_prefers_no_layout_gets_the_standard_one_without_a_notice(string? preferred)
	{
		WorkspaceChoice choice = Choose(new WorkspaceTabTarget(host: H.G(4)), [], Host(4, preferred));

		Assert.AreEqual(Text(BuiltInLayouts.Create(WorkspaceController.DefaultLayoutKey)!), Text(choice.Document.Layout));
		Assert.AreEqual(WorkspaceNotices.None, choice.Notices);
		Assert.IsNull(choice.UnknownLayoutKey);
	}

	[TestMethod]
	[DataRow("mine")]
	[DataRow("Sysadmin")]
	[DataRow("pair2")]
	[DataRow("a:b_c-d")]
	public void A_profile_that_prefers_a_layout_that_is_not_built_in_gets_the_standard_one_and_a_notice_with_the_key(string preferred)
	{
		WorkspaceChoice choice = Choose(new WorkspaceTabTarget(host: H.G(4)), [], Host(4, preferred));

		Assert.AreEqual(Text(BuiltInLayouts.Create(WorkspaceController.DefaultLayoutKey)!), Text(choice.Document.Layout));
		Assert.AreEqual(WorkspaceNotices.UnknownLayout, choice.Notices);
		Assert.AreEqual(preferred, choice.UnknownLayoutKey);
		Assert.AreEqual(H.G(4), choice.Document.LinkedHost, "The workspace is still on the host.");
	}

	[TestMethod]
	public void A_host_that_is_not_among_the_profiles_gives_the_first_workspace_and_a_notice_and_no_host_is_made_up()
	{
		ImmutableArray<WorkspaceDocument> file = W.Docs(1, 2);

		WorkspaceChoice choice = Choose(new WorkspaceTabTarget(host: H.G(9)), file, Host(4));

		Assert.AreSame(file[0], choice.Document);
		Assert.IsFalse(choice.IsNew);
		Assert.AreEqual(WorkspaceNotices.HostNotFound, choice.Notices);
	}

	[TestMethod]
	public void A_host_that_is_not_among_the_profiles_with_a_file_that_has_none_gives_a_new_workspace_on_no_host()
	{
		WorkspaceChoice choice = Choose(new WorkspaceTabTarget(host: H.G(9)), [], Host(4, BuiltInLayouts.SingleKey));

		Assert.IsTrue(choice.IsNew);
		Assert.AreEqual(DefaultName, choice.Document.Name);
		Assert.AreEqual(Guid.Empty, choice.Document.LinkedHost);
		Assert.AreEqual(WorkspaceNotices.HostNotFound, choice.Notices);
		Assert.AreEqual(Text(BuiltInLayouts.Create(WorkspaceController.DefaultLayoutKey)!), Text(choice.Document.Layout));
	}

	[TestMethod]
	public void A_workspace_that_is_missing_and_a_host_that_has_one_gives_the_workspace_of_the_host_and_the_notice_for_the_missing_one()
	{
		ImmutableArray<WorkspaceDocument> file = [W.Doc(1), W.Doc(2, host: 4)];

		WorkspaceChoice choice = Choose(new WorkspaceTabTarget(H.G(9), H.G(4)), file, Host(4));

		Assert.AreSame(file[1], choice.Document);
		Assert.AreEqual(WorkspaceNotices.WorkspaceNotFound, choice.Notices);
	}

	[TestMethod]
	public void A_workspace_that_is_missing_and_a_host_that_is_missing_say_both()
	{
		WorkspaceChoice choice = Choose(new WorkspaceTabTarget(H.G(9), H.G(8)), W.Docs(1));

		Assert.AreEqual(WorkspaceNotices.WorkspaceNotFound | WorkspaceNotices.HostNotFound, choice.Notices);
		Assert.AreEqual(H.G(1), choice.Document.Id);
	}

	[TestMethod]
	public void A_workspace_that_is_missing_and_a_host_without_a_workspace_makes_one_for_the_host_with_both_notices_that_apply()
	{
		WorkspaceChoice choice = Choose(new WorkspaceTabTarget(H.G(9), H.G(4)), W.Docs(1), Host(4, "custom"));

		Assert.IsTrue(choice.IsNew);
		Assert.AreEqual(WorkspaceNotices.WorkspaceNotFound | WorkspaceNotices.UnknownLayout, choice.Notices);
		Assert.AreEqual("custom", choice.UnknownLayoutKey);
		Assert.AreEqual(H.G(4), choice.Document.LinkedHost);
	}

	[TestMethod]
	public void A_file_that_cannot_be_used_finds_nothing_and_says_nothing_is_missing_and_what_is_made_is_new()
	{
		WorkspaceChoice named = Choose(new WorkspaceTabTarget(H.G(9)), null);
		WorkspaceChoice forHost = Choose(new WorkspaceTabTarget(H.G(9), H.G(4)), null, Host(4, BuiltInLayouts.PairKey, "box"));
		WorkspaceChoice hostGone = Choose(new WorkspaceTabTarget(host: H.G(7)), null);

		Assert.IsTrue(named.IsNew);
		Assert.AreEqual(WorkspaceNotices.None, named.Notices, "The workspace may well be in the file; it cannot be told.");
		Assert.AreEqual(DefaultName, named.Document.Name);
		Assert.IsTrue(forHost.IsNew);
		Assert.AreEqual("box", forHost.Document.Name);
		Assert.AreEqual(H.G(4), forHost.Document.LinkedHost);
		Assert.AreEqual(Text(BuiltInLayouts.Create(BuiltInLayouts.PairKey)!), Text(forHost.Document.Layout));
		Assert.AreEqual(WorkspaceNotices.None, forHost.Notices);
		Assert.AreEqual(WorkspaceNotices.HostNotFound, hostGone.Notices, "A host that is not among the profiles is still not found.");
	}

	[TestMethod]
	public void A_workspace_that_is_new_has_a_name_that_none_of_the_names_in_the_file_has()
	{
		ImmutableArray<WorkspaceDocument> file = [W.Doc(1, "host-4"), W.Doc(2, "HOST-4 2"), W.Doc(3, DefaultName)];

		WorkspaceChoice forHost = Choose(new WorkspaceTabTarget(host: H.G(4)), file, Host(4));
		WorkspaceChoice none = Choose(new WorkspaceTabTarget(host: H.G(9)), file, Host(4));

		Assert.AreEqual("host-4 3", forHost.Document.Name);
		Assert.AreSame(file[0], none.Document, "A file that has workspaces opens the first and makes none.");
	}

	[TestMethod]
	public void A_workspace_that_is_made_for_a_host_is_named_apart_from_a_workspace_of_the_same_name_in_the_file()
	{
		ImmutableArray<WorkspaceDocument> file = [W.Doc(1, DefaultName, host: 4)];

		WorkspaceChoice choice = Choose(new WorkspaceTabTarget(host: H.G(5)), file, Host(5, name: DefaultName));

		Assert.AreEqual("Workspace 2", choice.Document.Name);
	}

	[TestMethod]
	public void A_host_with_a_name_that_the_file_would_refuse_gets_a_workspace_with_a_name_that_it_accepts()
	{
		HostProfile odd = Host(4, name: "line\none\u0001 " + '\uD83D' + " end");

		WorkspaceChoice choice = Choose(new WorkspaceTabTarget(host: H.G(4)), [], odd);

		Assert.IsNull(choice.Document.FindProblem());
		Assert.AreEqual("line one  \uFFFD end", choice.Document.Name);
	}

	[TestMethod]
	public void A_host_with_a_very_long_name_gets_a_name_of_the_longest_length()
	{
		WorkspaceChoice choice = Choose(new WorkspaceTabTarget(host: H.G(4)), [], Host(4, name: new string('n', 300)));

		Assert.AreEqual(WorkspaceLimits.MaxNameLength, choice.Document.Name.Length);
		Assert.IsNull(choice.Document.FindProblem());
	}

	[TestMethod]
	public void The_default_name_that_the_window_gives_is_cleaned_and_a_name_of_nothing_is_the_name_of_last_resort()
	{
		Assert.AreEqual("Arbeitsbereich", WorkspaceChooser.Choose(WorkspaceTabTarget.Default, [], HostDirectory.Empty, "  Arbeitsbereich ").Document.Name);
		Assert.AreEqual("Workspace", WorkspaceChooser.Choose(WorkspaceTabTarget.Default, [], HostDirectory.Empty, string.Empty).Document.Name);
		Assert.AreEqual("a b", WorkspaceChooser.Choose(WorkspaceTabTarget.Default, [], HostDirectory.Empty, "a\tb").Document.Name);
	}

	[TestMethod]
	public void Every_new_workspace_has_an_identity_of_its_own()
	{
		HashSet<Guid> ids = [];

		for (int index = 0; index < 50; index++)
			Assert.IsTrue(ids.Add(Choose(WorkspaceTabTarget.Default, []).Document.Id));
	}

	[TestMethod]
	public void An_array_that_was_never_made_is_taken_for_an_empty_file_and_the_arguments_are_checked()
	{
		WorkspaceChoice choice = Choose(WorkspaceTabTarget.Default, default(ImmutableArray<WorkspaceDocument>));

		Assert.IsTrue(choice.IsNew);
		Assert.AreEqual(WorkspaceNotices.WorkspaceNotFound, Choose(new WorkspaceTabTarget(H.G(2)), default(ImmutableArray<WorkspaceDocument>)).Notices);
		Assert.ThrowsExactly<ArgumentNullException>(() => WorkspaceChooser.Choose(null!, [], HostDirectory.Empty, DefaultName));
		Assert.ThrowsExactly<ArgumentNullException>(() => WorkspaceChooser.Choose(WorkspaceTabTarget.Default, [], null!, DefaultName));
	}

	[TestMethod]
	public void What_is_chosen_does_not_change_the_file_it_was_chosen_from()
	{
		ImmutableArray<WorkspaceDocument> file = W.Docs(1, 2, 3);
		ImmutableArray<WorkspaceDocument> copy = [.. file];

		_ = Choose(new WorkspaceTabTarget(H.G(2), H.G(4)), file, Host(4));
		_ = Choose(new WorkspaceTabTarget(host: H.G(4)), file, Host(4));

		CollectionAssert.AreEqual(copy.ToArray(), file.ToArray());
	}
}
