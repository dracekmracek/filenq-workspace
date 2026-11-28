// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FilenQ.Workspace.Storage;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

/// <summary>
/// The form of the file of workspaces without a disk: what is written, what is read, and what is refused. Every way that a file can be wrong must give a status and a sentence and must never throw,
/// and the sentence must never quote the file.
/// </summary>
[TestClass]
public sealed class WorkspaceFileTests
{
	private const string Marker = "MARKER-";

	private static void AssertUnusable(string label, string text, WorkspaceStoreStatus status, string problem)
	{
		WorkspaceFileContent content = W.Parse(text);

		Assert.AreEqual(status, content.Status, label);
		Assert.IsTrue(content.Workspaces.IsEmpty, label + ": nothing is read from a file that is not used.");
		Assert.AreEqual(0, content.Revision, label);
		Assert.IsNotNull(content.Problem, label);
		StringAssert.Contains(content.Problem, problem, label);
		Assert.IsFalse(content.Problem.Contains(Marker, StringComparison.Ordinal), label + ": the sentence quotes the file: " + content.Problem);
	}

	private static string One(string entry)
		=> W.FileText(workspaces: "[" + entry + "]");

	[TestMethod]
	public void A_file_that_is_written_reads_back_as_the_workspaces_with_the_revision()
	{
		ImmutableArray<WorkspaceDocument> workspaces =
		[
			W.Doc(1, "Main", L.Squares(), host: 5),
			W.Doc(2, "Czech Správa serverů 😀", TilePresets.TwoColumns(L.Files("/srv/www"), L.Terminal(HostBinding.Pinned(L.HostA), "/home"))),
			W.Doc(3, "Empty", TilePresets.OneTile(TileContent.Empty)),
		];

		WorkspaceFileContent content = WorkspaceFile.Parse(WorkspaceFile.Serialize(41, workspaces));

		Assert.AreEqual(WorkspaceStoreStatus.Ok, content.Status);
		Assert.AreEqual(41, content.Revision);
		Assert.IsNull(content.Problem);
		W.AssertSame(workspaces, content.Workspaces, "read back");
	}

	[TestMethod]
	public void A_file_without_workspaces_is_a_file_and_reads_back_empty()
	{
		WorkspaceFileContent content = WorkspaceFile.Parse(WorkspaceFile.Serialize(3, []));

		Assert.AreEqual(WorkspaceStoreStatus.Ok, content.Status);
		Assert.AreEqual(3, content.Revision);
		Assert.IsTrue(content.Workspaces.IsEmpty);
	}

	[TestMethod]
	public void The_text_is_indented_JSON_with_unix_line_ends_and_no_byte_order_mark_and_the_members_in_a_fixed_order()
	{
		byte[] bytes = WorkspaceFile.Serialize(7, W.Docs(1));
		string text = Encoding.UTF8.GetString(bytes);

		Assert.AreNotEqual(0xEF, bytes[0], "A byte order mark is not written.");
		Assert.IsFalse(text.Contains('\r', StringComparison.Ordinal));
		StringAssert.StartsWith(text, "{\n  \"schemaVersion\": 1,\n  \"revision\": 7,\n  \"workspaces\": [\n    {\n      \"id\": \"00000001-0000-0000-0000-000000000000\",\n      \"name\": \"Workspace 1\",\n      \"layout\": {\n");
		Assert.IsFalse(text.EndsWith('\n'), "The text ends with the bracket.");
		Assert.IsTrue(text.EndsWith('}'));
	}

	[TestMethod]
	public void The_text_of_the_same_workspaces_is_always_the_same_bytes()
	{
		ImmutableArray<WorkspaceDocument> workspaces = W.Docs(1, 2, 3);

		CollectionAssert.AreEqual(WorkspaceFile.Serialize(9, workspaces), WorkspaceFile.Serialize(9, workspaces));
	}

	[TestMethod]
	public void The_host_is_written_only_when_there_is_one_and_as_the_identity_of_a_profile()
	{
		string without = Encoding.UTF8.GetString(WorkspaceFile.Serialize(1, [W.Doc(1)]));
		string with = Encoding.UTF8.GetString(WorkspaceFile.Serialize(1, [W.Doc(1, host: 10)]));

		Assert.IsFalse(without.Contains("linkedHost", StringComparison.Ordinal));
		StringAssert.Contains(with, "      \"linkedHost\": \"0000000a-0000-0000-0000-000000000000\",\n      \"layout\": {");
	}

	[TestMethod]
	public void The_layout_is_embedded_in_the_form_that_the_layout_defines_and_reads_back_through_its_own_reader()
	{
		TileLayout layout = TilePresets.FourSquares(L.Files("/a"), L.Hosts(), L.Terminal(HostBinding.Linked), L.Sql(HostBinding.Pinned(L.HostB, L.EndpointB), "orders"));
		using JsonDocument file = JsonDocument.Parse(WorkspaceFile.Serialize(1, [W.Doc(1, layout: layout)]));
		JsonElement embedded = file.RootElement.GetProperty("workspaces")[0].GetProperty("layout");

		LayoutReadResult read = TileLayoutJson.Read(embedded.GetRawText());

		Assert.AreEqual(LayoutReadStatus.Ok, read.Status);
		Assert.AreEqual(TileLayoutJson.Write(layout), TileLayoutJson.Write(read.Layout!));
	}

	[TestMethod]
	public void A_workspace_with_a_layout_that_is_not_valid_is_not_written()
	{
		ArgumentException failure = Assert.ThrowsExactly<ArgumentException>(() => WorkspaceFile.Serialize(1, [W.Doc(1, layout: L.Squares() with { NextId = 0 })]));

		StringAssert.Contains(failure.Message, "The layout is not valid");
	}

	[TestMethod]
	public void The_places_in_the_tiles_of_the_most_workspaces_with_every_character_escaped_are_smaller_than_the_file_and_than_a_layout_may_be()
	{
		// The longest place in all the tiles, in a character that is written as six: the worst that the rules allow.
		string place = new('<', TileLimits.MaxLocationLength);
		TileLayout layout = TilePresets.Grid(4, 4, [.. Enumerable.Range(0, TileLimits.MaxTiles).Select(_ => L.Files(place))]);

		byte[] one = WorkspaceFile.Serialize(1, [W.Doc(1, layout: layout)]);
		using JsonDocument file = JsonDocument.Parse(one);
		string embedded = file.RootElement.GetProperty("workspaces")[0].GetProperty("layout").GetRawText();

		Assert.IsGreaterThan(TileLimits.MaxTiles * TileLimits.MaxLocationLength * 6, one.Length, "The places are escaped.");
		Assert.IsLessThan(TileLimits.MaxJsonLength, embedded.Length, "The layout as it stands in the file is within what the reader of a layout takes.");
		Assert.IsLessThan(WorkspaceLimits.MaxFileBytes, (long)WorkspaceLimits.MaxWorkspaces * one.Length, "The most workspaces of this kind fit in the file.");
		Assert.AreEqual(WorkspaceStoreStatus.Ok, WorkspaceFile.Parse(one).Status, "What is written can be read.");
	}

	[TestMethod]
	public void Members_may_come_in_any_order_and_white_space_and_a_byte_order_mark_do_not_matter()
	{
		string entry = W.Entry(id: "\"AAAAAAAA-AAAA-AAAA-AAAA-AAAAAAAAAAAA\"", name: "\"  Main \"", linkedHost: "\"0000000A-0000-0000-0000-000000000000\"");
		string reordered = "{\r\n  \"workspaces\" : [ " + entry + " ],\r\n\t\"revision\" : 12 ,\n  \"schemaVersion\" : 1\r\n}";

		foreach (byte[] bytes in new[] { Encoding.UTF8.GetBytes(reordered), [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(reordered)] })
		{
			WorkspaceFileContent content = WorkspaceFile.Parse(bytes);

			Assert.AreEqual(WorkspaceStoreStatus.Ok, content.Status, content.Problem);
			Assert.AreEqual(12, content.Revision);
			Assert.HasCount(1, content.Workspaces);
			Assert.AreEqual(new Guid("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"), content.Workspaces[0].Id, "An identity in capitals is the same identity.");
			Assert.AreEqual("Main", content.Workspaces[0].Name, "The name is trimmed when it is read.");
			Assert.AreEqual(H.G(10), content.Workspaces[0].LinkedHost);
		}
	}

	[TestMethod]
	public void A_name_may_be_written_with_escapes_and_a_revision_of_zero_is_a_revision()
	{
		WorkspaceFileContent content = W.Parse(W.FileText(revision: "0", workspaces: "[" + W.Entry(name: "\"Spr\\u00e1va \\ud83d\\ude00\"") + "]"));

		Assert.AreEqual(WorkspaceStoreStatus.Ok, content.Status, content.Problem);
		Assert.AreEqual(0, content.Revision);
		Assert.AreEqual("Správa 😀", content.Workspaces[0].Name);
	}

	[TestMethod]
	public void The_most_workspaces_are_read_and_one_more_makes_the_file_unreadable()
	{
		string Many(int count)
			=> W.FileText(workspaces: "[" + string.Join(",", Enumerable.Range(1, count).Select(n => W.Entry(id: $"\"{H.G(n)}\""))) + "]");

		Assert.AreEqual(WorkspaceLimits.MaxWorkspaces, W.Parse(Many(WorkspaceLimits.MaxWorkspaces)).Workspaces.Length);
		AssertUnusable("one more", Many(WorkspaceLimits.MaxWorkspaces + 1), WorkspaceStoreStatus.Unreadable, "more workspaces than there can be");
	}

	[TestMethod]
	public void Bytes_that_are_not_JSON_make_the_file_unreadable_and_never_throw()
	{
		string valid = W.FileText(workspaces: "[" + W.Entry() + "]");

		AssertUnusable("empty", string.Empty, WorkspaceStoreStatus.Unreadable, "not valid JSON");
		AssertUnusable("blank", "  \n ", WorkspaceStoreStatus.Unreadable, "not valid JSON");
		AssertUnusable("text", "this is not JSON", WorkspaceStoreStatus.Unreadable, "not valid JSON");
		AssertUnusable("truncated", valid[..^7], WorkspaceStoreStatus.Unreadable, "not valid JSON");
		AssertUnusable("half", valid[..(valid.Length / 2)], WorkspaceStoreStatus.Unreadable, "not valid JSON");
		AssertUnusable("trailing text", valid + " tail", WorkspaceStoreStatus.Unreadable, "not valid JSON");
		AssertUnusable("two documents", valid + valid, WorkspaceStoreStatus.Unreadable, "not valid JSON");
		AssertUnusable("comment", "/* note */" + valid, WorkspaceStoreStatus.Unreadable, "not valid JSON");
		AssertUnusable("trailing comma", W.FileText(workspaces: "[],"), WorkspaceStoreStatus.Unreadable, "not valid JSON");
		AssertUnusable("single quotes", valid.Replace('"', '\''), WorkspaceStoreStatus.Unreadable, "not valid JSON");

		WorkspaceFileContent bytes = WorkspaceFile.Parse([0xFF, 0xFE, 0x00, 0x80, 0xC0, 0xC1, 0x7B]);
		Assert.AreEqual(WorkspaceStoreStatus.Unreadable, bytes.Status);
	}

	[TestMethod]
	public void Bytes_that_are_not_UTF_8_are_unreadable_wherever_they_are_and_the_text_is_not_quoted()
	{
		byte[] valid = Encoding.UTF8.GetBytes(W.FileText(workspaces: "[" + W.Entry(name: "\"" + Marker + "NAME\"") + "]"));
		int inName = Array.IndexOf(valid, (byte)'N');

		foreach (byte bad in new byte[] { 0x80, 0xC0, 0xC1, 0xF5, 0xFF })
		{
			byte[] changed = [.. valid];
			changed[inName] = bad;

			WorkspaceFileContent content = WorkspaceFile.Parse(changed);

			Assert.AreEqual(WorkspaceStoreStatus.Unreadable, content.Status, $"0x{bad:X2}");
			Assert.AreEqual("The file is not valid UTF-8 text.", content.Problem);
		}

		// A character that is cut in half, and one that is written as a surrogate of UTF-16 (which UTF-8 does not allow).
		AssertBytes(Encoding.UTF8.GetBytes("{\"schemaVersion\":1,\"revision\":1,\"workspaces\":[],\"x\":\"").Concat(new byte[] { 0xC3 }).Concat("\"}"u8.ToArray()).ToArray());
		AssertBytes(Encoding.UTF8.GetBytes("{\"schemaVersion\":1,\"revision\":1,\"workspaces\":[],\"x\":\"").Concat(new byte[] { 0xED, 0xA0, 0x80 }).Concat("\"}"u8.ToArray()).ToArray());

		static void AssertBytes(byte[] bytes)
			=> Assert.AreEqual(WorkspaceStoreStatus.Unreadable, WorkspaceFile.Parse(bytes).Status);
	}

	[TestMethod]
	public void A_name_that_is_written_as_half_of_a_surrogate_pair_is_unreadable_and_does_not_throw()
	{
		foreach (string name in new[] { "\"\\ud800\"", "\"\\udc00\"", "\"a\\ud83db\"", "\"\\ude00\\ud83d\"" })
		{
			WorkspaceFileContent content = W.Parse(One(W.Entry(name: name)));

			Assert.AreEqual(WorkspaceStoreStatus.Unreadable, content.Status, name);
			StringAssert.Contains(content.Problem, "no valid name", name);
		}

		Assert.AreEqual("\ud83d\ude00", W.Parse(One(W.Entry(name: "\"\\ud83d\\ude00\""))).Workspaces[0].Name, "A whole pair is a character.");
	}

	[TestMethod]
	public void A_layout_nested_as_deep_as_the_layout_reader_reads_is_refused_in_the_words_of_the_layout_and_not_for_its_depth_in_the_file()
	{
		// The layout reader reads 32 levels; the file adds the object, the list and the workspace around them, and its own limit leaves room for that.
		string nested = string.Concat(Enumerable.Repeat("{\"a\":", 31)) + "{}" + new string('}', 31);

		AssertUnusable("nested", One(W.Entry(layout: nested)), WorkspaceStoreStatus.Unreadable, "layout of workspace 1 is not usable");
	}

	[TestMethod]
	public void A_member_named_with_half_of_a_surrogate_pair_makes_the_file_unreadable_without_a_throw()
	{
		AssertUnusable("in a workspace", One(W.Entry(extra: "\"\\ud800\":1")), WorkspaceStoreStatus.Unreadable, "not valid JSON");
		AssertUnusable("in the file", W.FileText(workspaces: "[]", extra: "\"\\ud800\":1"), WorkspaceStoreStatus.Unreadable, "not valid JSON");
		AssertUnusable("in the layout", One(W.Entry(layout: "{\"schemaVersion\":1,\"\\udc00\":1}")), WorkspaceStoreStatus.Unreadable, "not valid JSON");
	}

	[TestMethod]
	public void A_place_in_a_layout_that_is_written_as_half_of_a_surrogate_pair_makes_the_layout_unusable_and_does_not_throw()
	{
		string layout = W.LayoutText(TilePresets.OneTile(L.Files("/srv/aaaa"))).Replace("aaaa", "\\ud800", StringComparison.Ordinal);

		AssertUnusable("place", One(W.Entry(layout: layout)), WorkspaceStoreStatus.Unreadable, "The layout of workspace 1 is not usable");
	}

	[TestMethod]
	public void A_file_nested_deeper_than_a_file_can_be_or_naming_a_property_twice_is_unreadable()
	{
		AssertUnusable("deep", W.FileText(workspaces: new string('[', 60) + new string(']', 60)), WorkspaceStoreStatus.Unreadable, "nested deeper");
		AssertUnusable("twice at the top", "{\"schemaVersion\":1,\"revision\":1,\"revision\":2,\"workspaces\":[]}", WorkspaceStoreStatus.Unreadable, "names a property twice");
		AssertUnusable("twice in a workspace", One(W.Entry(extra: "\"name\":\"Other\"")), WorkspaceStoreStatus.Unreadable, "names a property twice");
		AssertUnusable("twice in the layout", One(W.Entry(layout: "{\"schemaVersion\":1,\"schemaVersion\":1}")), WorkspaceStoreStatus.Unreadable, "names a property twice");
	}

	[TestMethod]
	public void A_file_that_is_not_an_object_or_has_no_version_that_is_a_whole_number_of_one_or_more_is_unreadable()
	{
		foreach (string text in new[] { "[]", "null", "42", "\"text\"", "true" })
			AssertUnusable(text, text, WorkspaceStoreStatus.Unreadable, "does not contain a JSON object");

		foreach (string version in new[] { "0", "-1", "\"1\"", "1.5", "1.0", "1e0", "null", "true", "[1]", "{}", "99999999999" })
			AssertUnusable("version " + version, W.FileText(version: version, workspaces: "[]"), WorkspaceStoreStatus.Unreadable, "no valid schema version");

		AssertUnusable("no members", "{}", WorkspaceStoreStatus.Unreadable, "no valid schema version");
		AssertUnusable("no version", W.FileText(version: null, workspaces: "[]"), WorkspaceStoreStatus.Unreadable, "no valid schema version");
	}

	[TestMethod]
	public void A_file_of_a_newer_version_is_newer_whatever_else_is_in_it()
	{
		AssertUnusable("2", W.FileText(version: "2", workspaces: "[]"), WorkspaceStoreStatus.NewerVersion, "schema version 2");
		AssertUnusable("99", W.FileText(version: "99", revision: null, workspaces: null, extra: "\"x\":[1,2,3]"), WorkspaceStoreStatus.NewerVersion, "schema version 99");
		AssertUnusable("another shape", "{\"schemaVersion\":3,\"workspaces\":\"not a list\",\"revision\":-5}", WorkspaceStoreStatus.NewerVersion, "schema version 3");
		AssertUnusable("maximum", W.FileText(version: int.MaxValue.ToString(System.Globalization.CultureInfo.InvariantCulture), workspaces: "[]"), WorkspaceStoreStatus.NewerVersion, "schema version");
	}

	[TestMethod]
	public void A_layout_of_a_newer_version_makes_the_whole_file_newer_so_that_nothing_of_it_is_dropped()
	{
		string newer = Regex.Replace(W.LayoutText(), "\"schemaVersion\": 1", "\"schemaVersion\": 2");

		AssertUnusable("newer layout", One(W.Entry(layout: newer)), WorkspaceStoreStatus.NewerVersion, "newer version of the application");
		AssertUnusable("the second", W.FileText(workspaces: "[" + W.Entry() + "," + W.Entry(id: "\"22222222-2222-2222-2222-222222222222\"", layout: newer) + "]"), WorkspaceStoreStatus.NewerVersion, "workspace 2");
	}

	[TestMethod]
	public void The_members_of_the_file_are_exactly_the_known_ones_and_all_of_them_are_needed()
	{
		AssertUnusable("extra", W.FileText(workspaces: "[]", extra: "\"saved\":\"yesterday\""), WorkspaceStoreStatus.Unreadable, "member that this version does not know");
		AssertUnusable("no revision", W.FileText(revision: null, workspaces: "[]"), WorkspaceStoreStatus.Unreadable, "lacks its revision or its workspaces");
		AssertUnusable("no workspaces", W.FileText(workspaces: null), WorkspaceStoreStatus.Unreadable, "lacks its revision or its workspaces");

		foreach (string revision in new[] { "-1", "\"1\"", "1.5", "null", "[]", "99999999999999999999" })
			AssertUnusable("revision " + revision, W.FileText(revision: revision, workspaces: "[]"), WorkspaceStoreStatus.Unreadable, "revision is not valid");

		foreach (string workspaces in new[] { "{}", "null", "\"x\"", "1", "true" })
			AssertUnusable("workspaces " + workspaces, W.FileText(workspaces: workspaces), WorkspaceStoreStatus.Unreadable, "not a list");
	}

	[TestMethod]
	public void A_workspace_has_the_five_members_it_has_and_a_value_of_the_right_kind_in_each()
	{
		foreach (string entry in new[] { "1", "\"x\"", "null", "[]", "true" })
			AssertUnusable("entry " + entry, One(entry), WorkspaceStoreStatus.Unreadable, "Workspace 1 is not an object");

		AssertUnusable("extra", One(W.Entry(extra: "\"colour\":\"red\"")), WorkspaceStoreStatus.Unreadable, "Workspace 1 has a member that this version does not know");
		AssertUnusable("no id", One(W.Entry(id: null)), WorkspaceStoreStatus.Unreadable, "lacks its identity, its name or its layout");
		AssertUnusable("no name", One(W.Entry(name: null)), WorkspaceStoreStatus.Unreadable, "lacks its identity, its name or its layout");
		AssertUnusable("no layout", One("{\"id\":\"11111111-1111-1111-1111-111111111111\",\"name\":\"Main\"}"), WorkspaceStoreStatus.Unreadable, "lacks its identity, its name or its layout");
		AssertUnusable("an empty object", One("{}"), WorkspaceStoreStatus.Unreadable, "lacks its identity, its name or its layout");
	}

	[TestMethod]
	public void The_identity_is_a_standard_text_of_a_guid_and_not_the_empty_one()
	{
		foreach (string id in new[] { "\"abc\"", "\"\"", "1", "null", "[]", "\"{11111111-1111-1111-1111-111111111111}\"", "\"11111111111111111111111111111111\"", "\"(11111111-1111-1111-1111-111111111111)\"" })
			AssertUnusable("id " + id, One(W.Entry(id: id)), WorkspaceStoreStatus.Unreadable, "no valid identity");

		AssertUnusable("empty identity", One(W.Entry(id: "\"00000000-0000-0000-0000-000000000000\"")), WorkspaceStoreStatus.Unreadable, "lacks its identity");
	}

	[TestMethod]
	public void The_name_is_text_that_follows_the_rules_of_a_name()
	{
		foreach (string name in new[] { "1", "null", "[\"x\"]", "{}", "true" })
			AssertUnusable("name " + name, One(W.Entry(name: name)), WorkspaceStoreStatus.Unreadable, "no valid name");

		AssertUnusable("empty", One(W.Entry(name: "\"\"")), WorkspaceStoreStatus.Unreadable, "needs a name");
		AssertUnusable("blank", One(W.Entry(name: "\"   \"")), WorkspaceStoreStatus.Unreadable, "needs a name");
		AssertUnusable("long", One(W.Entry(name: "\"" + new string('n', WorkspaceLimits.MaxNameLength + 1) + "\"")), WorkspaceStoreStatus.Unreadable, "at most");
		AssertUnusable("control", One(W.Entry(name: "\"a\\u0001b\"")), WorkspaceStoreStatus.Unreadable, "control characters");
		AssertUnusable("new line", One(W.Entry(name: "\"a\\nb\"")), WorkspaceStoreStatus.Unreadable, "control characters");
		Assert.AreEqual(WorkspaceStoreStatus.Ok, W.Parse(One(W.Entry(name: "\"" + new string('n', WorkspaceLimits.MaxNameLength) + "\""))).Status);
	}

	[TestMethod]
	public void The_host_is_an_identity_and_not_the_empty_one()
	{
		foreach (string host in new[] { "\"abc\"", "\"\"", "1", "null", "[]", "\"00000000-0000-0000-0000-000000000000\"" })
			AssertUnusable("host " + host, One(W.Entry(linkedHost: host)), WorkspaceStoreStatus.Unreadable, "no valid host");

		WorkspaceFileContent content = W.Parse(One(W.Entry(linkedHost: "\"22222222-2222-2222-2222-222222222222\"")));
		Assert.AreEqual(L.HostB, content.Workspaces[0].LinkedHost);
	}

	[TestMethod]
	public void A_layout_that_is_not_a_layout_makes_the_file_unreadable_and_says_what_the_layout_reader_said()
	{
		string wrongFocus = Regex.Replace(W.LayoutText(), "\"focused\": \\d+", "\"focused\": 99");
		string unknownMember = W.LayoutText().Replace("\"nextId\": ", "\"nextId\": 0, \"was\": ", StringComparison.Ordinal);

		foreach (string layout in new[] { "null", "1", "\"text\"", "[]", "{}", "{\"schemaVersion\":1}", "{\"schemaVersion\":0}", wrongFocus, unknownMember })
			AssertUnusable("layout " + layout[..Math.Min(layout.Length, 24)], One(W.Entry(layout: layout)), WorkspaceStoreStatus.Unreadable, "The layout of workspace 1 is not usable: ");

		LayoutReadResult direct = TileLayoutJson.Read(wrongFocus);
		AssertUnusable("the reason", One(W.Entry(layout: wrongFocus)), WorkspaceStoreStatus.Unreadable, direct.Problem!);
	}

	[TestMethod]
	public void A_workspace_that_breaks_a_rule_of_a_workspace_names_the_rule_and_its_number()
	{
		string second = W.FileText(workspaces: "[" + W.Entry() + "," + W.Entry(id: "\"22222222-2222-2222-2222-222222222222\"", name: "\"\"") + "]");

		AssertUnusable("second", second, WorkspaceStoreStatus.Unreadable, "Workspace 2 breaks a rule: A workspace needs a name.");
	}

	[TestMethod]
	public void Two_workspaces_may_not_have_the_same_identity_though_they_may_have_the_same_name()
	{
		string same = W.FileText(workspaces: "[" + W.Entry() + "," + W.Entry(name: "\"Other\"") + "]");
		string names = W.FileText(workspaces: "[" + W.Entry() + "," + W.Entry(id: "\"22222222-2222-2222-2222-222222222222\"") + "]");

		AssertUnusable("same identity", same, WorkspaceStoreStatus.Unreadable, "Workspace 2 has the identity of an earlier one");
		Assert.AreEqual(2, W.Parse(names).Workspaces.Length);
	}

	[TestMethod]
	public void The_numbers_in_the_sentences_are_those_of_the_workspace_in_the_list()
	{
		string third = W.FileText(workspaces: "[" + W.Entry() + "," + W.Entry(id: "\"22222222-2222-2222-2222-222222222222\"") + "," + W.Entry(id: "\"33333333-3333-3333-3333-333333333333\"", linkedHost: "1") + "]");

		AssertUnusable("third", third, WorkspaceStoreStatus.Unreadable, "Workspace 3 has no valid host");
	}

	[TestMethod]
	public void No_sentence_quotes_the_name_a_place_or_an_unknown_member()
	{
		string name = "\"" + Marker + "NAME\\u0001\"";
		string place = Regex.Replace(W.LayoutText(TilePresets.OneTile(L.Files("/srv/" + Marker + "PLACE"))), "\"focused\": \\d+", "\"focused\": 99");

		AssertUnusable("name", One(W.Entry(name: name)), WorkspaceStoreStatus.Unreadable, "control characters");
		AssertUnusable("place", One(W.Entry(layout: place)), WorkspaceStoreStatus.Unreadable, "not usable");
		AssertUnusable("member", One(W.Entry(extra: "\"" + Marker + "MEMBER\":1")), WorkspaceStoreStatus.Unreadable, "does not know");
		AssertUnusable("root member", W.FileText(workspaces: "[]", extra: "\"" + Marker + "ROOT\":1"), WorkspaceStoreStatus.Unreadable, "does not know");
	}

	[TestMethod]
	public void Whatever_a_file_is_changed_into_it_is_read_or_refused_and_never_throws_and_what_is_read_is_stable()
	{
		ImmutableArray<WorkspaceDocument> workspaces =
		[
			W.Doc(1, Marker + "ONE", TilePresets.OneTile(L.Files("/srv/" + Marker + "ONE")), host: 3),
			W.Doc(2, "Two", TilePresets.TwoColumns(L.Files(), L.Terminal(HostBinding.Pinned(L.HostA, L.EndpointA)))),
			W.Doc(3, "Three č", L.Squares()),
		];

		byte[] original = WorkspaceFile.Serialize(5, workspaces);
		int ok = 0;
		int unreadable = 0;
		int newer = 0;

		for (int run = 0; run < 1500; run++)
		{
			Random random = new(3000 + run);
			byte[] changed = Change(random, original);
			WorkspaceFileContent content = WorkspaceFile.Parse(changed);

			switch (content.Status)
			{
				case WorkspaceStoreStatus.Ok:
					ok++;
					Assert.IsNull(content.Problem, $"seed {3000 + run}");
					Assert.IsTrue(content.Workspaces.All(w => w.FindProblem() is null), $"seed {3000 + run}: a workspace that was read breaks a rule.");
					Assert.AreEqual(content.Workspaces.Length, content.Workspaces.Select(w => w.Id).Distinct().Count(), $"seed {3000 + run}");

					WorkspaceFileContent again = WorkspaceFile.Parse(WorkspaceFile.Serialize(content.Revision, content.Workspaces));
					Assert.AreEqual(WorkspaceStoreStatus.Ok, again.Status, $"seed {3000 + run}");
					W.AssertSame(content.Workspaces, again.Workspaces, $"seed {3000 + run}");
					break;

				case WorkspaceStoreStatus.Unreadable:
				case WorkspaceStoreStatus.NewerVersion:
					if (content.Status == WorkspaceStoreStatus.Unreadable)
						unreadable++;
					else
						newer++;

					Assert.IsTrue(content.Workspaces.IsEmpty, $"seed {3000 + run}");
					Assert.IsFalse(string.IsNullOrWhiteSpace(content.Problem), $"seed {3000 + run}");
					Assert.IsFalse(content.Problem.Contains(Marker, StringComparison.Ordinal), $"seed {3000 + run}: {content.Problem}");
					break;

				default:
					Assert.Fail($"seed {3000 + run}: the status {content.Status} is not one a read can give.");
					break;
			}
		}

		Assert.IsGreaterThan(100, ok, "Many of the changes leave a file that is read, or the runs look at nothing.");
		Assert.IsGreaterThan(300, unreadable, "Many of the changes break the file.");
		Assert.IsGreaterThan(0, newer + ok, "The runs reach a file that is read.");
	}

	private static byte[] Change(Random random, byte[] original)
	{
		List<byte> bytes = [.. original];

		switch (random.Next(7))
		{
			case 0:
				bytes.RemoveRange(random.Next(bytes.Count), 1);
				break;

			case 1:
				{
					int start = random.Next(bytes.Count);
					bytes.RemoveRange(start, Math.Min(bytes.Count - start, random.Next(1, 40)));
					break;
				}

			case 2:
				bytes[random.Next(bytes.Count)] = (byte)random.Next(256);
				break;

			case 3:
				bytes.Insert(random.Next(bytes.Count), (byte)random.Next(256));
				break;

			case 4:
				{
					int cut = random.Next(1, bytes.Count);
					bytes.RemoveRange(cut, bytes.Count - cut);
					break;
				}

			case 5:
				{
					// A digit becomes another digit: the value changes and the form stays, which is how a file is changed by a person who edits a number.
					int[] digits = [.. Enumerable.Range(0, bytes.Count).Where(i => bytes[i] is >= (byte)'0' and <= (byte)'9')];
					bytes[digits[random.Next(digits.Length)]] = (byte)('0' + random.Next(10));
					break;
				}

			default:
				{
					// A name of a member is changed by a letter.
					int[] letters = [.. Enumerable.Range(0, bytes.Count).Where(i => bytes[i] is >= (byte)'a' and <= (byte)'z')];
					bytes[letters[random.Next(letters.Length)]] = (byte)('a' + random.Next(26));
					break;
				}
		}

		return [.. bytes];
	}
}
