// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text.Json;

namespace FilenQ.Databases.Tests;

/// <summary>
/// What a SQL tab keeps of its target in the file of saved tabs: the identity of an endpoint, a title, and nothing that could connect by itself. What is read back from that
/// file is not trusted.
/// </summary>
[TestClass]
public sealed class SqlTabTargetTests
{
	private static readonly Guid Profile = new("11111111-2222-3333-4444-555555555555");
	private static readonly Guid Endpoint = new("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
	private static readonly string Token = new('a', SqlTabTarget.LaunchChars);

	[TestMethod]
	public void A_target_is_kept_as_a_short_json_text_and_read_back_whole()
	{
		SqlTabTarget target = new(Profile, Endpoint, "reports on db.example.test", Token);

		string text = target.Serialize();

		Assert.AreEqual(
			$$"""{"v":1,"kind":"sql","profile":"11111111-2222-3333-4444-555555555555","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","title":"reports on db.example.test","launch":"{{Token}}"}""",
			text);
		Assert.IsLessThan(SqlTabTarget.MaxTextChars, text.Length);
		Assert.IsTrue(SqlTabTarget.TryParse(text, out SqlTabTarget? back));
		Assert.AreEqual(target, back);
	}

	[TestMethod]
	public void A_target_without_a_title_or_a_launch_token_has_neither_in_its_text()
	{
		string text = new SqlTabTarget(Profile, Endpoint).Serialize();

		Assert.AreEqual("""{"v":1,"kind":"sql","profile":"11111111-2222-3333-4444-555555555555","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"}""", text);
		Assert.IsTrue(SqlTabTarget.TryParse(text, out SqlTabTarget? back));
		Assert.IsNull(back.Title);
		Assert.IsNull(back.Launch);
	}

	[TestMethod]
	public void The_text_holds_no_address_no_user_and_no_secret_because_the_target_has_none_to_hold()
	{
		string[] members = [.. typeof(SqlTabTarget).GetProperties().Select(static property => property.Name).Order(StringComparer.Ordinal)];

		CollectionAssert.AreEqual(new[] { nameof(SqlTabTarget.EndpointId), nameof(SqlTabTarget.Launch), nameof(SqlTabTarget.ProfileId), nameof(SqlTabTarget.Title) }, members);
	}

	[TestMethod]
	public void An_empty_identity_is_refused()
	{
		_ = Assert.Throws<ArgumentException>(() => new SqlTabTarget(Guid.Empty, Endpoint));
		_ = Assert.Throws<ArgumentException>(() => new SqlTabTarget(Profile, Guid.Empty));
	}

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow("   ")]
	[DataRow("not json")]
	[DataRow("[]")]
	[DataRow("\"sql\"")]
	[DataRow("null")]
	[DataRow("42")]
	[DataRow("{}")]
	[DataRow("""{"v":1,"kind":"terminal","profile":"11111111-2222-3333-4444-555555555555","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"}""")]
	[DataRow("""{"v":1,"profile":"11111111-2222-3333-4444-555555555555","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"}""")]
	[DataRow("""{"v":1,"kind":7,"profile":"11111111-2222-3333-4444-555555555555","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"}""")]
	[DataRow("""{"v":2,"kind":"sql","profile":"11111111-2222-3333-4444-555555555555","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"}""")]
	[DataRow("""{"v":"1","kind":"sql","profile":"11111111-2222-3333-4444-555555555555","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"}""")]
	[DataRow("""{"v":1.5,"kind":"sql","profile":"11111111-2222-3333-4444-555555555555","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"}""")]
	[DataRow("""{"kind":"sql","profile":"11111111-2222-3333-4444-555555555555","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"}""")]
	[DataRow("""{"v":1,"kind":"sql","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"}""")]
	[DataRow("""{"v":1,"kind":"sql","profile":"11111111-2222-3333-4444-555555555555"}""")]
	[DataRow("""{"v":1,"kind":"sql","profile":"00000000-0000-0000-0000-000000000000","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"}""")]
	[DataRow("""{"v":1,"kind":"sql","profile":"11111111-2222-3333-4444-555555555555","endpoint":"00000000-0000-0000-0000-000000000000"}""")]
	[DataRow("""{"v":1,"kind":"sql","profile":"not a guid","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"}""")]
	[DataRow("""{"v":1,"kind":"sql","profile":"11111111222233334444555555555555","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"}""")]
	[DataRow("""{"v":1,"kind":"sql","profile":5,"endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"}""")]
	[DataRow("""{"v":1,"kind":"sql","profile":"11111111-2222-3333-4444-555555555555","endpoint":null}""")]
	[DataRow("""{"v":1,"kind":"sql","profile":"11111111-2222-3333-4444-555555555555","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","title":5}""")]
	[DataRow("""{"v":1,"kind":"sql","profile":"11111111-2222-3333-4444-555555555555","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","title":["a"]}""")]
	[DataRow("""{"v":1,"kind":"sql","profile":"11111111-2222-3333-4444-555555555555","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee""")]
	public void Text_that_is_not_exactly_a_target_is_refused(string? text)
	{
		Assert.IsFalse(SqlTabTarget.TryParse(text, out SqlTabTarget? target));
		Assert.IsNull(target);
	}

	[TestMethod]
	public void Text_that_is_too_long_is_refused_however_well_formed_it_is()
	{
		string title = new('t', SqlTabTarget.MaxTextChars);
		string text = $$"""{"v":1,"kind":"sql","profile":"11111111-2222-3333-4444-555555555555","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","x":"{{title}}"}""";

		Assert.IsGreaterThan(SqlTabTarget.MaxTextChars, text.Length);
		Assert.IsFalse(SqlTabTarget.TryParse(text, out _));
	}

	[TestMethod]
	public void A_text_that_is_exactly_as_long_as_the_limit_is_read()
	{
		string head = """{"v":1,"kind":"sql","profile":"11111111-2222-3333-4444-555555555555","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","x":""";
		string padding = new('p', SqlTabTarget.MaxTextChars - head.Length - 3);
		string text = head + "\"" + padding + "\"}";

		Assert.AreEqual(SqlTabTarget.MaxTextChars, text.Length);
		Assert.IsTrue(SqlTabTarget.TryParse(text, out SqlTabTarget? target));
		Assert.AreEqual(new SqlTabTarget(Profile, Endpoint), target);
	}

	[TestMethod]
	public void Members_that_are_not_known_are_left_alone_so_that_a_later_version_can_add_some()
	{
		string text = """{"v":1,"kind":"sql","profile":"11111111-2222-3333-4444-555555555555","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","future":{"a":[1,2]}}""";

		Assert.IsTrue(SqlTabTarget.TryParse(text, out SqlTabTarget? target));
		Assert.AreEqual(new SqlTabTarget(Profile, Endpoint), target);
	}

	[TestMethod]
	[DataRow("""{"v":1,"kind":"sql","kind":"sql","profile":"11111111-2222-3333-4444-555555555555","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"}""")]
	[DataRow("""{"v":1,"v":1,"kind":"sql","profile":"11111111-2222-3333-4444-555555555555","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"}""")]
	[DataRow("""{"v":1,"kind":"sql","profile":"11111111-2222-3333-4444-555555555555","profile":"99999999-2222-3333-4444-555555555555","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"}""")]
	[DataRow("""{"v":1,"kind":"sql","profile":"11111111-2222-3333-4444-555555555555","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","title":"a","title":"b"}""")]
	[DataRow("""{"v":1,"kind":"sql","profile":"11111111-2222-3333-4444-555555555555","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","launch":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","launch":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"}""")]
	public void A_member_that_is_given_twice_makes_the_text_refused_where_the_default_reading_would_throw_on_the_first_lookup(string text)
	{
		Assert.IsFalse(SqlTabTarget.TryParse(text, out SqlTabTarget? target), "the file of saved tabs can be edited, and which of two values is meant cannot be told");
		Assert.IsNull(target);
	}

	[TestMethod]
	[DataRow("""{"v":1,"kind":"sql","profile":"11111111-2222-3333-4444-555555555555","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","\ud800":1}""")]
	[DataRow("""{"\udc00":1,"v":1,"kind":"sql","profile":"11111111-2222-3333-4444-555555555555","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"}""")]
	[DataRow("""{"v":1,"kind":"\ud800","profile":"11111111-2222-3333-4444-555555555555","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"}""")]
	[DataRow("""{"v":1,"kind":"sql","profile":"11111111-2222-3333-4444-555555555555","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","title":"\ud83d"}""")]
	public void A_name_or_a_value_that_is_half_of_a_pair_makes_the_text_refused_and_nothing_throws(string text)
	{
		Assert.IsFalse(SqlTabTarget.TryParse(text, out SqlTabTarget? target), "the file of saved tabs can be edited, and a name that is no text makes the reader throw unless it is caught");
		Assert.IsNull(target);
	}

	[TestMethod]
	[DataRow("zz")]
	[DataRow("")]
	[DataRow("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
	[DataRow("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
	[DataRow("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
	[DataRow("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaag")]
	public void A_launch_token_that_is_not_one_is_left_out_and_the_target_still_reads_but_connects_nothing(string launch)
	{
		string text = $$"""{"v":1,"kind":"sql","profile":"11111111-2222-3333-4444-555555555555","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","launch":"{{launch}}"}""";

		Assert.IsTrue(SqlTabTarget.TryParse(text, out SqlTabTarget? target));
		Assert.IsNull(target.Launch);
		Assert.IsNull(new SqlTabTarget(Profile, Endpoint, launch: launch).Launch);
	}

	[TestMethod]
	public void A_launch_member_that_is_not_text_is_left_out_too()
	{
		string text = """{"v":1,"kind":"sql","profile":"11111111-2222-3333-4444-555555555555","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","launch":12}""";

		Assert.IsTrue(SqlTabTarget.TryParse(text, out SqlTabTarget? target));
		Assert.IsNull(target.Launch);
	}

	[TestMethod]
	public void A_launch_token_of_the_form_that_the_registry_gives_is_kept()
	{
		string token = SqlLaunchRegistry.Shared.Register();

		Assert.AreEqual(token, new SqlTabTarget(Profile, Endpoint, launch: token).Launch);
		Assert.IsTrue(SqlTabTarget.TryParse(new SqlTabTarget(Profile, Endpoint, launch: token).Serialize(), out SqlTabTarget? back));
		Assert.AreEqual(token, back.Launch);
	}

	[TestMethod]
	public void A_title_is_cleaned_of_what_cannot_be_seen_or_turns_the_text_around_it_and_is_trimmed()
	{
		Assert.AreEqual("a b", new SqlTabTarget(Profile, Endpoint, "  a\u0000\u0007 \u202E\u200Bb\r\n\t  ").Title);
		Assert.AreEqual("ab", new SqlTabTarget(Profile, Endpoint, "a\u2028\u2029b").Title);
		Assert.AreEqual("db – prod", new SqlTabTarget(Profile, Endpoint, "db – prod").Title);
		Assert.AreEqual("příliš žluťoučký", new SqlTabTarget(Profile, Endpoint, "příliš žluťoučký").Title);
	}

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow("   ")]
	[DataRow("\u0000\u202E\u200B")]
	public void A_title_that_is_nothing_once_cleaned_is_no_title(string? title)
	{
		Assert.IsNull(new SqlTabTarget(Profile, Endpoint, title).Title);
		Assert.IsFalse(new SqlTabTarget(Profile, Endpoint, title).Serialize().Contains("title", StringComparison.Ordinal));
	}

	[TestMethod]
	public void A_title_is_cut_at_the_limit_and_the_cut_never_leaves_half_of_a_pair_of_surrogates()
	{
		string exact = new('x', SqlTabTarget.MaxTitleChars);

		Assert.AreEqual(exact, new SqlTabTarget(Profile, Endpoint, exact).Title);
		Assert.AreEqual(exact, new SqlTabTarget(Profile, Endpoint, exact + "y").Title);

		string pair = "\U0001F600";
		string cutInTheMiddle = new string('x', SqlTabTarget.MaxTitleChars - 1) + pair;

		Assert.AreEqual(new string('x', SqlTabTarget.MaxTitleChars - 1), new SqlTabTarget(Profile, Endpoint, cutInTheMiddle).Title);

		string fits = new string('x', SqlTabTarget.MaxTitleChars - 2) + pair;

		Assert.AreEqual(fits, new SqlTabTarget(Profile, Endpoint, fits).Title);
	}

	[TestMethod]
	public void A_title_that_was_cut_and_ends_in_white_space_is_trimmed()
	{
		string text = new string('x', SqlTabTarget.MaxTitleChars - 1) + " " + "tail";

		Assert.AreEqual(new string('x', SqlTabTarget.MaxTitleChars - 1), new SqlTabTarget(Profile, Endpoint, text).Title);
	}

	[TestMethod]
	public void A_title_that_was_written_to_the_file_by_hand_is_cleaned_when_it_is_read_back()
	{
		string text = """{"v":1,"kind":"sql","profile":"11111111-2222-3333-4444-555555555555","endpoint":"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee","title":"\u202Eevil\u0000"}""";

		Assert.IsTrue(SqlTabTarget.TryParse(text, out SqlTabTarget? target));
		Assert.AreEqual("evil", target.Title);
	}

	[TestMethod]
	public void A_title_with_quotes_and_backslashes_survives_the_trip_through_json()
	{
		SqlTabTarget target = new(Profile, Endpoint, "say \"hi\" \\ there");

		Assert.IsTrue(SqlTabTarget.TryParse(target.Serialize(), out SqlTabTarget? back));
		Assert.AreEqual("say \"hi\" \\ there", back.Title);

		using JsonDocument document = JsonDocument.Parse(target.Serialize());

		Assert.AreEqual("say \"hi\" \\ there", document.RootElement.GetProperty("title").GetString());
	}

	[TestMethod]
	public void The_launch_registry_gives_each_request_a_token_of_its_own_that_is_used_once()
	{
		SqlLaunchRegistry registry = new();
		string first = registry.Register();
		string second = registry.Register();

		Assert.AreEqual(SqlTabTarget.LaunchChars, first.Length);
		Assert.IsTrue(first.All(static c => c is >= '0' and <= '9' or >= 'a' and <= 'f'), first);
		Assert.AreNotEqual(first, second);

		Assert.IsTrue(registry.TryConsume(first));
		Assert.IsFalse(registry.TryConsume(first), "a token is used once");
		Assert.IsTrue(registry.TryConsume(second), "the other one was not touched");
	}

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow("never registered")]
	[DataRow("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
	[DataRow("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
	public void A_token_that_was_never_given_is_not_a_request(string? token)
	{
		SqlLaunchRegistry registry = new();

		_ = registry.Register();

		Assert.IsFalse(registry.TryConsume(token));
	}

	[TestMethod]
	public void A_token_of_another_process_is_not_a_request_here()
	{
		SqlLaunchRegistry elsewhere = new();
		SqlLaunchRegistry here = new();

		Assert.IsFalse(here.TryConsume(elsewhere.Register()));
	}

	[TestMethod]
	public void Requests_that_were_not_answered_are_forgotten_oldest_first_when_there_are_too_many()
	{
		SqlLaunchRegistry registry = new();
		string[] tokens = [.. Enumerable.Range(0, SqlLaunchRegistry.Capacity + 3).Select(_ => registry.Register())];

		for (int index = 0; index < 3; index++)
			Assert.IsFalse(registry.TryConsume(tokens[index]), $"request {index} was forgotten");

		for (int index = 3; index < tokens.Length; index++)
			Assert.IsTrue(registry.TryConsume(tokens[index]), $"request {index} is kept");
	}

	[TestMethod]
	public void Exactly_as_many_requests_as_the_capacity_are_all_kept()
	{
		SqlLaunchRegistry registry = new();
		string[] tokens = [.. Enumerable.Range(0, SqlLaunchRegistry.Capacity).Select(_ => registry.Register())];

		foreach (string token in tokens)
			Assert.IsTrue(registry.TryConsume(token));
	}

	[TestMethod]
	public async Task Requests_made_from_many_threads_all_get_their_own_token_and_each_is_used_once()
	{
		SqlLaunchRegistry registry = new();
		string[][] perThread = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => Enumerable.Range(0, 8).Select(_ => registry.Register()).ToArray())));
		string[] all = [.. perThread.SelectMany(static tokens => tokens)];

		Assert.HasCount(all.Length, all.Distinct(StringComparer.Ordinal).ToArray());

		bool[] results = await Task.WhenAll(all.Select(token => Task.Run(() => registry.TryConsume(token))));

		Assert.IsTrue(results.All(static result => result), "each of the 64 requests is kept: they are exactly as many as the capacity");
		Assert.IsFalse(registry.TryConsume(all[0]));
	}
}
