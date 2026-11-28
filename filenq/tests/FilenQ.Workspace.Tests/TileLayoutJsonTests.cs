// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Text;
using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

[TestClass]
public sealed class TileLayoutJsonTests
{
	private static string Tile(int id, string kind = "empty", string extra = "")
		=> $"{{\"type\":\"tile\",\"id\":{id},\"kind\":\"{kind}\"{extra}}}";

	private static string Split(int id, string first, string second, string direction = "columns", string share = "500", string extra = "")
		=> $"{{\"type\":\"split\",\"id\":{id},\"direction\":\"{direction}\",\"share\":{share},\"first\":{first},\"second\":{second}{extra}}}";

	private static string Document(string root, string focused = "1", string nextId = "10", string version = "1", string extra = "")
		=> $"{{\"schemaVersion\":{version},\"focused\":{focused},\"nextId\":{nextId},\"root\":{root}{extra}}}";

	private static string TwoTiles()
		=> Document(Split(3, Tile(1, "files"), Tile(2, "terminal")));

	private static LayoutReadResult Read(string text)
		=> TileLayoutJson.Read(text);

	private static void AssertUnreadable(string text, string? because = null)
	{
		LayoutReadResult result = Read(text);

		Assert.AreEqual(LayoutReadStatus.Unreadable, result.Status, because ?? text);
		Assert.IsNull(result.Layout, because ?? text);
		Assert.IsFalse(string.IsNullOrWhiteSpace(result.Problem), because ?? text);
	}

	[TestMethod]
	public void The_text_of_a_layout_is_what_the_format_says()
	{
		TileLayout layout = TilePresets.TwoColumns(L.Files("/srv"), L.Terminal(HostBinding.Pinned(L.HostA)));

		string text = TileLayoutJson.Write(layout).Replace("\r\n", "\n", StringComparison.Ordinal);

		const string Expected = """
			{
			  "schemaVersion": 1,
			  "focused": 1,
			  "nextId": 4,
			  "root": {
			    "type": "split",
			    "id": 3,
			    "direction": "columns",
			    "share": 500,
			    "first": {
			      "type": "tile",
			      "id": 1,
			      "kind": "files",
			      "location": "/srv"
			    },
			    "second": {
			      "type": "tile",
			      "id": 2,
			      "kind": "terminal",
			      "host": {
			        "mode": "pinned",
			        "profile": "11111111-1111-1111-1111-111111111111"
			      }
			    }
			  }
			}
			""";

		Assert.AreEqual(Expected.Replace("\r\n", "\n", StringComparison.Ordinal), text);
	}

	[TestMethod]
	public void A_linked_host_is_written_without_a_profile_and_a_zoom_is_written_when_there_is_one()
	{
		TileLayout layout = TilePresets.TwoRows(L.Sql(HostBinding.Linked, "orders"), L.Hosts()).Zoom(L.T(1)).Layout;

		string text = TileLayoutJson.Write(layout);

		StringAssert.Contains(text, "\"mode\": \"linked\"");
		Assert.IsFalse(text.Contains("profile", StringComparison.Ordinal));
		StringAssert.Contains(text, "\"zoomed\": 1");
		StringAssert.Contains(text, "\"direction\": \"rows\"");
		StringAssert.Contains(text, "\"kind\": \"sql\"");
		StringAssert.Contains(text, "\"location\": \"orders\"");
	}

	[TestMethod]
	public void A_layout_is_read_back_as_it_was_written()
	{
		TileLayout[] layouts =
		[
			TilePresets.OneTile(TileContent.Empty),
			TilePresets.OneTile(L.Files("C:\\Users\\Someone\\Documents")),
			L.Squares(),
			L.Squares().Zoom(L.T(4)).Layout,
			L.Squares().Focus(L.T(3)).Layout,
			TilePresets.Grid(4, 4, [L.Files(), L.Hosts(), L.Terminal(HostBinding.Linked, "/tmp"), L.Sql(HostBinding.Pinned(L.HostB), "db"), TileContent.Of(TileKind.Transfers), TileContent.Of(TileKind.RemoteDesktop, HostBinding.Linked)]),
			L.Chain(9, SplitDirection.Rows),
			L.Parse($"C333({L.Balanced(1, 8, 'C')} {L.Balanced(9, 8, 'R')})", focused: 12),
			L.Squares().Split(L.T(2), SplitDirection.Rows, L.Files("x")).Layout.Close(L.T(1)).Layout.Resize(L.S(7), 777).Layout,
		];

		foreach (TileLayout layout in layouts)
		{
			LayoutReadResult result = Read(TileLayoutJson.Write(layout));

			Assert.AreEqual(LayoutReadStatus.Ok, result.Status, L.ShapeWithSplitIds(layout));
			Assert.IsNull(result.Problem);
			Assert.AreEqual(layout, result.Layout);
		}
	}

	[TestMethod]
	public void Writing_gives_the_same_text_every_time_and_reading_then_writing_gives_the_text_back()
	{
		TileLayout layout = L.Squares().Zoom(L.T(2)).Layout;

		string first = TileLayoutJson.Write(layout);
		string second = TileLayoutJson.Write(layout);
		string again = TileLayoutJson.Write(Read(first).Layout!);

		Assert.AreEqual(first, second);
		Assert.AreEqual(first, again);
	}

	[TestMethod]
	public void A_place_with_characters_that_json_escapes_is_read_back_the_same()
	{
		string[] places = ["a\"b", "a\\b", "a/b", "<tag> & 'quote' + plus", "\u00E9\u00E8 \u4E2D\u6587", "\U0001F600 emoji", "tab\tinside", new string('x', TileLimits.MaxLocationLength)];

		foreach (string place in places)
		{
			if (TileContent.Of(TileKind.Files, HostBinding.None, place).FindProblem() is not null)
				continue;

			TileLayout layout = TilePresets.OneTile(L.Files(place));

			LayoutReadResult result = Read(TileLayoutJson.Write(layout));

			Assert.AreEqual(LayoutReadStatus.Ok, result.Status, place);
			Assert.AreEqual(place, result.Layout!.Find(L.T(1))!.Content.Location);
		}
	}

	[TestMethod]
	public void A_layout_that_is_not_valid_is_not_written()
	{
		TileLayout layout = L.Squares();

		Assert.ThrowsExactly<ArgumentException>(() => TileLayoutJson.Write(layout with { Focused = L.T(99) }));
		Assert.ThrowsExactly<ArgumentException>(() => TileLayoutJson.Write(layout with { NextId = 1 }));
		Assert.ThrowsExactly<ArgumentException>(() => TileLayoutJson.Write(layout with { Zoomed = L.T(3) }));
		Assert.ThrowsExactly<ArgumentException>(() => TileLayoutJson.Write(TilePresets.OneTile(L.Files()) with { Root = new TileNode(L.T(1), L.Files("a\nb")) }));
		Assert.ThrowsExactly<ArgumentNullException>(() => TileLayoutJson.Write(null!));
	}

	[TestMethod]
	public void Text_of_nothing_says_that_nothing_was_saved()
	{
		foreach (string? text in new string?[] { null, string.Empty, " ", "\n", "\t \r\n" })
		{
			LayoutReadResult result = TileLayoutJson.Read(text);

			Assert.AreEqual(LayoutReadStatus.Empty, result.Status);
			Assert.IsNull(result.Layout);
			Assert.IsNull(result.Problem);
		}
	}

	[TestMethod]
	public void A_valid_text_that_is_written_by_hand_is_read()
	{
		LayoutReadResult result = Read(TwoTiles());

		Assert.AreEqual(LayoutReadStatus.Ok, result.Status);
		Assert.AreEqual("C500(1 2)", L.Shape(result.Layout!));
		Assert.AreEqual(L.Files(), result.Layout!.Find(L.T(1))!.Content);
		Assert.AreEqual(L.Terminal(), result.Layout!.Find(L.T(2))!.Content);
		Assert.AreEqual(L.T(1), result.Layout!.Focused);
		Assert.IsNull(result.Layout!.Zoomed);
		Assert.AreEqual(10, result.Layout!.NextId);
	}

	[TestMethod]
	public void Whitespace_around_and_inside_the_text_does_not_matter()
	{
		LayoutReadResult result = Read("\r\n\t " + TwoTiles().Replace(",", " ,\n ", StringComparison.Ordinal) + " \r\n");

		Assert.AreEqual(LayoutReadStatus.Ok, result.Status);
	}

	[TestMethod]
	public void Text_that_is_not_a_layout_is_unreadable()
	{
		string[] texts =
		[
			"{",
			"}",
			"[]",
			"null",
			"42",
			"true",
			"\"text\"",
			"not json",
			"{}",
			"{\"schemaVersion\":1}",
			"{\"schemaVersion\":1,\"root\":null}",
			"[" + TwoTiles() + "]",
			"\uFEFF" + TwoTiles(),
			TwoTiles() + " x",
			TwoTiles() + TwoTiles(),
			"{\"schemaVersion\":1,\"focused\":1,\"nextId\":10,\"root\":{}}",
		];

		foreach (string text in texts)
			AssertUnreadable(text);
	}

	[TestMethod]
	public void A_newer_version_is_left_alone_whatever_else_the_text_says()
	{
		string[] texts =
		[
			"{\"schemaVersion\":2}",
			"{\"schemaVersion\":2,\"somethingNew\":[1,2,3]}",
			Document(Tile(1), version: "2"),
			TwoTiles().Replace("\"schemaVersion\":1", "\"schemaVersion\":" + int.MaxValue.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal),
		];

		foreach (string text in texts)
		{
			LayoutReadResult result = Read(text);

			Assert.AreEqual(LayoutReadStatus.Newer, result.Status, text);
			Assert.IsNull(result.Layout);
			Assert.IsFalse(string.IsNullOrWhiteSpace(result.Problem));
		}
	}

	[TestMethod]
	public void A_version_that_is_not_a_version_is_unreadable()
	{
		foreach (string version in new[] { "0", "-1", "\"1\"", "1.0", "1.5", "null", "true", "[1]", "99999999999", "1e0" })
			AssertUnreadable(TwoTiles().Replace("\"schemaVersion\":1", "\"schemaVersion\":" + version, StringComparison.Ordinal), version);

		AssertUnreadable(TwoTiles().Replace("\"schemaVersion\":1,", string.Empty, StringComparison.Ordinal), "no version");
	}

	[TestMethod]
	public void A_property_that_is_not_known_or_is_given_twice_makes_the_text_unreadable()
	{
		AssertUnreadable(Document(Split(3, Tile(1), Tile(2)), extra: ",\"password\":\"x\""), "unknown in the document");
		AssertUnreadable(Document(Split(3, Tile(1), Tile(2), extra: ",\"colour\":\"red\"")), "unknown in a split");
		AssertUnreadable(Document(Split(3, Tile(1, extra: ",\"colour\":\"red\""), Tile(2))), "unknown in a tile");
		AssertUnreadable(Document(Split(3, Tile(1), Tile(2)), extra: ",\"focused\":2"), "twice in the document");
		AssertUnreadable(Document(Split(3, Tile(1), Tile(2), extra: ",\"share\":400")), "twice in a split");
		AssertUnreadable(Document(Split(3, Tile(1, extra: ",\"kind\":\"files\""), Tile(2))), "twice in a tile");
		AssertUnreadable(Document(Split(3, Tile(1), Tile(2))).Replace("\"focused\"", "\"Focused\"", StringComparison.Ordinal), "the wrong case");
		AssertUnreadable(Document(Split(3, Tile(1, extra: ",\"host\":{\"mode\":\"linked\",\"colour\":1}"), Tile(2))), "unknown in a host");
	}

	[TestMethod]
	public void Text_that_is_not_strict_json_is_unreadable()
	{
		AssertUnreadable(TwoTiles().Replace("}}", ",}}", StringComparison.Ordinal), "a trailing comma");
		AssertUnreadable("// comment\n" + TwoTiles(), "a comment");
		AssertUnreadable("/* x */" + TwoTiles(), "a block comment");
		AssertUnreadable(TwoTiles().Replace('"', '\'' ), "single quotes");
		AssertUnreadable(TwoTiles().Replace("\"schemaVersion\"", "schemaVersion", StringComparison.Ordinal), "an unquoted name");
		AssertUnreadable(TwoTiles().Replace(":1,", ":+1,", StringComparison.Ordinal), "a plus sign");
		AssertUnreadable(TwoTiles().Replace("\"focused\":1", "\"focused\":01", StringComparison.Ordinal), "a leading zero");
		AssertUnreadable(TwoTiles().Replace("\"focused\":1", "\"focused\":NaN", StringComparison.Ordinal), "NaN");
	}

	[TestMethod]
	public void A_value_of_the_wrong_kind_makes_the_text_unreadable()
	{
		AssertUnreadable(Document(Split(3, Tile(1), Tile(2)), focused: "\"1\""), "a text for the focus");
		AssertUnreadable(Document(Split(3, Tile(1), Tile(2)), focused: "null"), "no focus");
		AssertUnreadable(Document(Split(3, Tile(1), Tile(2)), focused: "1.5"), "a fraction for the focus");
		AssertUnreadable(Document(Split(3, Tile(1), Tile(2)), focused: "1e0"), "an exponent for the focus");
		AssertUnreadable(Document(Split(3, Tile(1), Tile(2)), focused: "99999999999"), "a number too large for the focus");
		AssertUnreadable(Document(Split(3, Tile(1), Tile(2)), nextId: "\"10\""), "a text for the next number");
		AssertUnreadable(Document(Split(3, Tile(1), Tile(2), share: "500.5")), "a fraction for the share");
		AssertUnreadable(Document(Split(3, Tile(1), Tile(2), share: "\"500\"")), "a text for the share");
		AssertUnreadable(Document(Split(3, Tile(1), Tile(2), direction: "columns").Replace("\"id\":3", "\"id\":\"3\"", StringComparison.Ordinal)), "a text for an id");
		AssertUnreadable(Document(Split(3, Tile(1, extra: ",\"location\":5"), Tile(2))), "a number for a place");
		AssertUnreadable(Document(Split(3, Tile(1, extra: ",\"host\":\"linked\""), Tile(2))), "a text for a host");
		AssertUnreadable(Document(Split(3, Tile(1, "files", ",\"host\":{\"mode\":\"pinned\",\"profile\":\"not a guid\"}"), Tile(2))), "a profile that is not a guid");
		AssertUnreadable(Document(Split(3, Tile(1), Tile(2)), extra: ",\"zoomed\":\"1\""), "a text for the zoom");
	}

	[TestMethod]
	public void A_part_that_is_neither_a_tile_nor_a_split_is_unreadable()
	{
		AssertUnreadable(Document("{\"type\":\"leaf\",\"id\":1,\"kind\":\"empty\"}"), "an unknown type");
		AssertUnreadable(Document("{\"id\":1,\"kind\":\"empty\"}"), "no type");
		AssertUnreadable(Document("{\"type\":\"Tile\",\"id\":1,\"kind\":\"empty\"}"), "the wrong case");
		AssertUnreadable(Document("{\"type\":null,\"id\":1,\"kind\":\"empty\"}"), "a null type");
		AssertUnreadable(Document(Split(3, Tile(1), "null")), "a missing second side");
		AssertUnreadable(Document(Split(3, "null", Tile(2))), "a missing first side");
		AssertUnreadable(Document(Split(3, Tile(1), "5")), "a number for a side");
	}

	[TestMethod]
	public void A_tile_with_what_only_a_split_has_and_a_split_with_what_only_a_tile_has_are_unreadable()
	{
		AssertUnreadable(Document(Tile(1, extra: ",\"direction\":\"columns\"")), "a tile with a direction");
		AssertUnreadable(Document(Tile(1, extra: ",\"share\":500")), "a tile with a share");
		AssertUnreadable(Document(Tile(1, extra: ",\"first\":" + Tile(2))), "a tile with a first side");
		AssertUnreadable(Document(Tile(1, extra: ",\"second\":" + Tile(2))), "a tile with a second side");
		AssertUnreadable(Document(Split(3, Tile(1), Tile(2), extra: ",\"kind\":\"files\"")), "a split with a tool");
		AssertUnreadable(Document(Split(3, Tile(1), Tile(2), extra: ",\"host\":{\"mode\":\"linked\"}")), "a split with a host");
		AssertUnreadable(Document(Split(3, Tile(1), Tile(2), extra: ",\"location\":\"/x\"")), "a split with a place");
	}

	[TestMethod]
	public void A_pinned_host_with_an_endpoint_is_written_with_it_and_read_back()
	{
		TileLayout layout = TilePresets.TwoColumns(L.Sql(HostBinding.Pinned(L.HostA, L.EndpointA), "public.orders"), L.Terminal(HostBinding.Pinned(L.HostA)));

		string text = TileLayoutJson.Write(layout).Replace("\r\n", "\n", StringComparison.Ordinal);

		StringAssert.Contains(text, "\"host\": {\n        \"mode\": \"pinned\",\n        \"profile\": \"11111111-1111-1111-1111-111111111111\",\n        \"endpoint\": \"aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa\"\n      }", StringComparison.Ordinal);
		Assert.AreEqual(1, text.Split("\"endpoint\"").Length - 1, "A pinned host that names no endpoint has no such property.");

		LayoutReadResult result = TileLayoutJson.Read(text);

		Assert.AreEqual(LayoutReadStatus.Ok, result.Status);
		Assert.AreEqual(layout, result.Layout);
		Assert.AreEqual(L.EndpointA, ((TileNode)result.Layout!.Tiles[0]).Content.Host.Endpoint);
		Assert.AreEqual(Guid.Empty, ((TileNode)result.Layout.Tiles[1]).Content.Host.Endpoint);
	}

	[TestMethod]
	public void An_endpoint_where_it_does_not_belong_or_that_says_nothing_is_unreadable()
	{
		AssertUnreadable(Document(Tile(1, "terminal", ",\"host\":{\"mode\":\"linked\",\"endpoint\":\"aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa\"}")), "a linked host with an endpoint");
		AssertUnreadable(Document(Tile(1, "terminal", ",\"host\":{\"mode\":\"pinned\",\"endpoint\":\"aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa\"}")), "an endpoint without a profile");
		AssertUnreadable(Document(Tile(1, "terminal", ",\"host\":{\"mode\":\"pinned\",\"profile\":\"11111111-1111-1111-1111-111111111111\",\"endpoint\":\"00000000-0000-0000-0000-000000000000\"}")), "an endpoint that is the empty identity, which a writer never writes");
		AssertUnreadable(Document(Tile(1, "terminal", ",\"host\":{\"mode\":\"pinned\",\"profile\":\"11111111-1111-1111-1111-111111111111\",\"endpoint\":\"nope\"}")), "an endpoint that is not an identity");
		AssertUnreadable(Document(Tile(1, "terminal", ",\"host\":{\"mode\":\"pinned\",\"profile\":\"11111111-1111-1111-1111-111111111111\",\"endpoint\":7}")), "an endpoint that is a number");
		AssertUnreadable(Document(Tile(1, "hosts", ",\"host\":{\"mode\":\"pinned\",\"profile\":\"11111111-1111-1111-1111-111111111111\",\"endpoint\":\"aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa\"}")), "an endpoint of a tool that has no host");
	}

	[TestMethod]
	public void A_tool_a_direction_or_a_host_that_is_not_one_of_the_known_is_unreadable()
	{
		AssertUnreadable(Document(Tile(1, "browser")), "an unknown tool");
		AssertUnreadable(Document(Tile(1, "Files")), "a tool in another case");
		AssertUnreadable(Document(Tile(1, "")), "an empty tool");
		AssertUnreadable(Document(Tile(1, "remote desktop")), "a tool by its display name");
		AssertUnreadable(Document(Tile(1, "RemoteDesktop")), "a tool by the name of the enumeration member");
		AssertUnreadable(Document("{\"type\":\"tile\",\"id\":1}"), "no tool");
		AssertUnreadable(Document(Split(3, Tile(1), Tile(2), direction: "diagonal")), "an unknown direction");
		AssertUnreadable(Document(Split(3, Tile(1), Tile(2), direction: "Columns")), "a direction in another case");
		AssertUnreadable(Document(Split(3, Tile(1), Tile(2)).Replace("\"direction\":\"columns\",", string.Empty, StringComparison.Ordinal)), "no direction");
		AssertUnreadable(Document(Tile(1, "terminal", ",\"host\":{\"mode\":\"Linked\"}")), "a host mode in another case");
		AssertUnreadable(Document(Tile(1, "terminal", ",\"host\":{\"mode\":\"roaming\"}")), "an unknown host mode");
		AssertUnreadable(Document(Tile(1, "terminal", ",\"host\":{}")), "a host without a mode");
		AssertUnreadable(Document(Tile(1, "terminal", ",\"host\":{\"mode\":\"none\"}")), "a mode that is the absence of a host");
		AssertUnreadable(Document(Tile(1, "terminal", ",\"host\":{\"mode\":\"linked\",\"profile\":\"11111111-1111-1111-1111-111111111111\"}")), "a linked host with a profile");
		AssertUnreadable(Document(Tile(1, "terminal", ",\"host\":{\"mode\":\"pinned\"}")), "a pinned host without a profile");
		AssertUnreadable(Document(Tile(1, "terminal", ",\"host\":{\"mode\":\"pinned\",\"profile\":\"00000000-0000-0000-0000-000000000000\"}")), "a pinned host with the empty profile");
	}

	[TestMethod]
	public void A_share_outside_the_bounds_is_unreadable_and_one_on_the_bounds_is_read()
	{
		foreach (string share in new[] { "-1", "0", "1", "49", "951", "1000", "1001" })
			AssertUnreadable(Document(Split(3, Tile(1), Tile(2), share: share)), share);

		foreach (string share in new[] { "50", "51", "500", "949", "950" })
			Assert.AreEqual(LayoutReadStatus.Ok, Read(Document(Split(3, Tile(1), Tile(2), share: share))).Status, share);
	}

	[TestMethod]
	public void A_layout_that_breaks_a_rule_of_layouts_is_unreadable()
	{
		AssertUnreadable(Document(Split(3, Tile(1), Tile(2)), focused: "9"), "a focus on a tile that is not there");
		AssertUnreadable(Document(Split(3, Tile(1), Tile(2)), focused: "3"), "a focus on a split");
		AssertUnreadable(Document(Split(3, Tile(1), Tile(2)), focused: "0"), "a focus on nothing");
		AssertUnreadable(Document(Split(3, Tile(1), Tile(2)), extra: ",\"zoomed\":2"), "a zoom on a tile that is not the focus");
		AssertUnreadable(Document(Tile(1), extra: ",\"zoomed\":1"), "a zoom of the only tile");
		AssertUnreadable(Document(Split(3, Tile(1), Tile(2)), nextId: "3"), "a next number that is in use");
		AssertUnreadable(Document(Split(3, Tile(1), Tile(2)), nextId: "0"), "a next number of nothing");
		AssertUnreadable(Document(Split(3, Tile(1), Tile(1))), "a tile twice");
		AssertUnreadable(Document(Split(3, Tile(1), Tile(3))), "a split and a tile with one number");
		AssertUnreadable(Document(Split(3, Split(3, Tile(1), Tile(2)), Tile(4))), "a split twice");
		AssertUnreadable(Document(Split(3, Tile(0), Tile(2)), focused: "2"), "a tile numbered 0");
		AssertUnreadable(Document(Split(3, Tile(-1), Tile(2)), focused: "2"), "a tile numbered below 0");
		AssertUnreadable(Document(Split(0, Tile(1), Tile(2))), "a split numbered 0");
		AssertUnreadable(Document(Tile(1, "hosts", ",\"location\":\"/x\"")), "a place for a tool that has none");
		AssertUnreadable(Document(Tile(1, "files", ",\"location\":\"\"")), "an empty place");
		AssertUnreadable(Document(Tile(1, "files", ",\"location\":\"a\\nb\"")), "a place with a line break");
		AssertUnreadable(Document(Tile(1, "files", ",\"location\":\"a\\u0000b\"")), "a place with a null character");
		AssertUnreadable(Document(Tile(1, "files", ",\"location\":\"" + new string('x', TileLimits.MaxLocationLength + 1) + "\"")), "a place that is too long");
		AssertUnreadable(Document(Tile(1, "empty", ",\"host\":{\"mode\":\"linked\"}")), "a host for a tool that has none");
	}

	[TestMethod]
	public void A_place_as_long_as_the_limit_is_read()
	{
		string place = new('x', TileLimits.MaxLocationLength);

		LayoutReadResult result = Read(Document(Tile(1, "files", ",\"location\":\"" + place + "\"")));

		Assert.AreEqual(LayoutReadStatus.Ok, result.Status);
		Assert.AreEqual(place, result.Layout!.Find(L.T(1))!.Content.Location);
	}

	[TestMethod]
	public void A_place_with_a_lone_surrogate_is_never_a_fault_of_the_reader_or_the_writer()
	{
		LayoutReadResult read = Read(Document(Tile(1, "files", ",\"location\":\"a\\ud800b\"")));

		Assert.AreNotEqual(LayoutReadStatus.Ok, read.Status);
		Assert.ThrowsExactly<ArgumentException>(() => TileLayoutJson.Write(TilePresets.OneTile(L.Files("a\uD800b"))));
		Assert.ThrowsExactly<ArgumentException>(() => TileLayoutJson.Write(TilePresets.OneTile(L.Files("a\uDC00b"))));
		Assert.AreEqual(LayoutReadStatus.Ok, Read(TileLayoutJson.Write(TilePresets.OneTile(L.Files("a\U0001F600b")))).Status);
	}

	[TestMethod]
	public void A_text_longer_than_the_limit_is_unreadable_and_one_as_long_as_it_is_read()
	{
		string text = TwoTiles();
		string atTheLimit = text + new string(' ', TileLimits.MaxJsonLength - text.Length);
		string past = atTheLimit + " ";

		Assert.AreEqual(TileLimits.MaxJsonLength, atTheLimit.Length);
		Assert.AreEqual(LayoutReadStatus.Ok, Read(atTheLimit).Status);
		Assert.AreEqual(LayoutReadStatus.Unreadable, Read(past).Status);
		Assert.AreEqual(LayoutReadStatus.Unreadable, Read(new string('x', TileLimits.MaxJsonLength + 1)).Status);
		Assert.AreEqual(LayoutReadStatus.Empty, Read(new string(' ', TileLimits.MaxJsonLength + 1)).Status, "Text that is nothing but white space is nothing, however long.");
	}

	private static string ChainText(int tiles)
	{
		StringBuilder text = new();

		for (int i = 1; i < tiles; i++)
			text.Append(CultureInfo.InvariantCulture, $"{{\"type\":\"split\",\"id\":{tiles + i},\"direction\":\"columns\",\"share\":500,\"first\":{Tile(i)},\"second\":");

		text.Append(Tile(tiles));
		text.Append('}', tiles - 1);

		return Document(text.ToString(), nextId: (tiles * 2).ToString(CultureInfo.InvariantCulture));
	}

	[TestMethod]
	public void A_layout_as_deep_as_the_limit_is_read_and_one_deeper_is_not()
	{
		Assert.AreEqual(LayoutReadStatus.Ok, Read(ChainText(9)).Status, "Eight splits above the deepest tile.");
		AssertUnreadable(ChainText(10), "Nine splits above the deepest tile.");
		AssertUnreadable(ChainText(11), "Ten splits above the deepest tile.");
	}

	[TestMethod]
	public void A_layout_that_is_too_deep_is_stopped_by_the_reader_before_it_is_built_and_not_only_by_the_rules_of_layouts()
	{
		// The rules of layouts would also refuse it, in other words: what is checked here is that the reader stops first.
		foreach (int tiles in new[] { 10, 11, 12 })
			StringAssert.Contains(Read(ChainText(tiles)).Problem, "deeper than a layout can be", $"{tiles} tiles in a chain.");
	}

	[TestMethod]
	public void A_split_that_lacks_its_share_or_one_of_its_sides_is_unreadable_and_says_so()
	{
		string noShare = $"{{\"type\":\"split\",\"id\":3,\"direction\":\"columns\",\"first\":{Tile(1)},\"second\":{Tile(2)}}}";
		string nullShare = $"{{\"type\":\"split\",\"id\":3,\"direction\":\"columns\",\"share\":null,\"first\":{Tile(1)},\"second\":{Tile(2)}}}";
		string noFirst = $"{{\"type\":\"split\",\"id\":3,\"direction\":\"columns\",\"share\":500,\"second\":{Tile(2)}}}";
		string noSecond = $"{{\"type\":\"split\",\"id\":3,\"direction\":\"columns\",\"share\":500,\"first\":{Tile(1)}}}";
		string nullSecond = $"{{\"type\":\"split\",\"id\":3,\"direction\":\"columns\",\"share\":500,\"first\":{Tile(1)},\"second\":null}}";

		foreach (string split in new[] { noShare, nullShare, noFirst, noSecond, nullSecond })
		{
			LayoutReadResult result = Read(Document(split));

			Assert.AreEqual(LayoutReadStatus.Unreadable, result.Status, split);
			StringAssert.Contains(result.Problem, "lacks its share or one of its sides", split);
		}
	}

	[TestMethod]
	public void Text_nested_far_deeper_than_json_may_be_is_unreadable_and_costs_no_stack()
	{
		string deep = string.Concat(Enumerable.Repeat("{\"a\":", 100_000)) + "1" + new string('}', 100_000);
		string deepArrays = new string('[', 100_000) + new string(']', 100_000);

		AssertUnreadable(deep);
		AssertUnreadable(deepArrays);
		AssertUnreadable(Document(Split(3, Tile(1), Tile(2)), extra: ",\"x\":" + deepArrays));
	}

	[TestMethod]
	public void Text_nested_deeper_than_json_may_be_is_stopped_before_the_form_of_a_layout_is_looked_at()
	{
		string deep = new string('[', 40) + new string(']', 40);
		string shallow = new string('[', 20) + new string(']', 20);

		LayoutReadResult tooDeep = Read(Document(Split(3, Tile(1), Tile(2)), extra: ",\"x\":" + deep));
		LayoutReadResult wrongForm = Read(Document(Split(3, Tile(1), Tile(2)), extra: ",\"x\":" + shallow));

		Assert.AreEqual(LayoutReadStatus.Unreadable, tooDeep.Status);
		StringAssert.Contains(tooDeep.Problem, "nested deeper");
		Assert.AreEqual(LayoutReadStatus.Unreadable, wrongForm.Status);
		StringAssert.Contains(wrongForm.Problem, "form of a layout");
	}

	[TestMethod]
	public void Text_with_half_of_a_surrogate_pair_written_as_an_escape_is_unreadable_and_never_throws()
	{
		string half = "\\ud800";
		string other = "\\udc00";

		// In the name of a member at the top, in a tile, and in a value that a layout keeps (the place of a tile).
		AssertUnreadable(Document(Split(3, Tile(1), Tile(2)), extra: ",\"" + half + "\":1"));
		AssertUnreadable("{\"" + other + "\":1,\"schemaVersion\":1}");
		AssertUnreadable("{\"schemaVersion\":1,\"root\":{\"type\":\"tile\",\"id\":1,\"kind\":\"files\",\"" + half + "\":1}}");
		AssertUnreadable(TileLayoutJson.Write(TilePresets.OneTile(L.Files("/srv/aaaa"))).Replace("aaaa", half, StringComparison.Ordinal));
		AssertUnreadable(TileLayoutJson.Write(TilePresets.OneTile(L.Files("/srv/aaaa"))).Replace("aaaa", other + half, StringComparison.Ordinal));

		// A whole pair is one character and is read.
		Assert.AreEqual(LayoutReadStatus.Ok, Read(TileLayoutJson.Write(TilePresets.OneTile(L.Files("/srv/aaaa"))).Replace("aaaa", "\\ud83d\\ude00", StringComparison.Ordinal)).Status);
	}

	[TestMethod]
	public void A_layout_with_the_most_tiles_is_read_and_one_with_one_more_is_not()
	{
		TileLayout sixteen = L.Parse($"C500({L.Balanced(1, 8, 'C')} {L.Balanced(9, 8, 'R')})");

		Assert.AreEqual(LayoutReadStatus.Ok, Read(TileLayoutJson.Write(sixteen)).Status);

		string seventeen = Document(
			Split(100, BalancedText(1, 9, 200), BalancedText(10, 8, 300)),
			nextId: "1000");
		LayoutReadResult tooMany = Read(seventeen);
		Assert.AreEqual(LayoutReadStatus.Unreadable, tooMany.Status);
		StringAssert.Contains(tooMany.Problem, "more parts", "The count of parts is checked before anything is built.");
	}

	private static string BalancedText(int first, int count, int firstSplitId)
	{
		int nextSplit = firstSplitId;
		return BalancedNode(first, count, ref nextSplit);
	}

	private static string BalancedNode(int first, int count, ref int nextSplit)
	{
		if (count == 1)
			return Tile(first);

		int id = nextSplit++;
		int left = count / 2;
		string a = BalancedNode(first, left, ref nextSplit);
		string b = BalancedNode(first + left, count - left, ref nextSplit);
		return Split(id, a, b);
	}

	[TestMethod]
	public void The_reason_that_a_text_is_unreadable_never_quotes_the_text()
	{
		string[] texts =
		[
			"{\"schemaVersion\":1,\"secret\":\"hunter2\"",
			"{\"schemaVersion\":1,\"password\":\"hunter2\"}",
			Document(Tile(1, "hunter2")),
			Document(Tile(1, "files", ",\"location\":\"C:\\\\hunter2\\u0007\"")),
			Document(Tile(1, "terminal", ",\"host\":{\"mode\":\"hunter2\"}")),
			Document(Split(3, Tile(1), Tile(2), direction: "hunter2")),
			Document("{\"type\":\"hunter2\"}"),
			"hunter2",
		];

		foreach (string text in texts)
		{
			LayoutReadResult result = Read(text);

			Assert.AreEqual(LayoutReadStatus.Unreadable, result.Status, text);
			Assert.IsFalse(result.Problem!.Contains("hunter2", StringComparison.OrdinalIgnoreCase), result.Problem);
			Assert.IsFalse(result.Problem.Contains("password", StringComparison.OrdinalIgnoreCase), result.Problem);
		}
	}

	[TestMethod]
	public void Reading_never_throws_and_never_gives_a_layout_that_is_not_valid_however_the_text_is_broken()
	{
		string text = TileLayoutJson.Write(L.Squares().Zoom(L.T(2)).Layout);
		string[] replacements = ["0", "x", "\"", "{", "}", "[", ",", ":", "-", "9", "\\", " "];
		int readable = 0;
		int unreadable = 0;

		for (int length = 0; length <= text.Length; length++)
			Check(text[..length]);

		for (int position = 0; position < text.Length; position++)
		{
			foreach (string replacement in replacements)
				Check(string.Concat(text.AsSpan(0, position), replacement, text.AsSpan(position + 1)));

			Check(text.Remove(position, 1));
			Check(text.Insert(position, "\"x\":1,"));
		}

		Assert.IsTrue(unreadable > readable, "Most breakages are noticed.");

		void Check(string broken)
		{
			LayoutReadResult result = TileLayoutJson.Read(broken);

			switch (result.Status)
			{
				case LayoutReadStatus.Ok:
					readable++;
					Assert.IsTrue(TileLayoutValidator.IsValid(result.Layout!), broken);
					Assert.IsNull(result.Problem);
					break;

				case LayoutReadStatus.Empty:
					Assert.IsTrue(string.IsNullOrWhiteSpace(broken));
					break;

				case LayoutReadStatus.Newer:
					Assert.IsNull(result.Layout);
					break;

				default:
					unreadable++;
					Assert.IsNull(result.Layout, broken);
					Assert.IsFalse(string.IsNullOrWhiteSpace(result.Problem), broken);
					break;
			}
		}
	}

	[TestMethod]
	public void A_text_that_changes_what_a_layout_holds_but_not_how_it_is_valid_is_read_as_what_it_says()
	{
		string text = TileLayoutJson.Write(L.Squares()).Replace("\"focused\": 1", "\"focused\": 4", StringComparison.Ordinal);

		LayoutReadResult result = Read(text);

		Assert.AreEqual(LayoutReadStatus.Ok, result.Status);
		Assert.AreEqual(L.T(4), result.Layout!.Focused);
	}

	[TestMethod]
	public void A_place_with_a_password_in_it_is_not_written_and_not_read_and_the_reason_does_not_quote_it()
	{
		TileLayout clean = L.Parse("C500(1 2)", content: number => number == 1 ? L.Files("sftp://deploy@host/srv") : TileContent.Empty);
		string text = TileLayoutJson.Write(clean);
		string spoiled = text.Replace("deploy@host", "deploy:hunter2@host", StringComparison.Ordinal);

		Assert.AreNotEqual(text, spoiled);

		LayoutReadResult result = Read(spoiled);

		Assert.AreEqual(LayoutReadStatus.Unreadable, result.Status);
		Assert.IsNull(result.Layout);
		StringAssert.Contains(result.Problem, "password written in it");
		Assert.IsFalse(result.Problem!.Contains("hunter2", StringComparison.Ordinal), result.Problem);

		SplitNode split = (SplitNode)clean.Root;
		TileLayout bad = clean with { Root = split with { First = new TileNode(L.T(1), L.Files("sftp://deploy:hunter2@host/srv")) } };
		ArgumentException refused = Assert.ThrowsExactly<ArgumentException>(() => TileLayoutJson.Write(bad));

		Assert.IsFalse(refused.Message.Contains("hunter2", StringComparison.Ordinal), refused.Message);
	}
}
