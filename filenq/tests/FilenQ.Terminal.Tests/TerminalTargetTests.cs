// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text.Json.Nodes;

namespace FilenQ.Terminal.Tests;

/// <summary>
/// The text that a terminal tab keeps as its navigation parameter. It is saved with the tabs and read back after a restart, so what is read is not trusted: these
/// tests give it everything that a damaged or edited file can hold, and look that it is refused or read as the safe thing.
/// </summary>
[TestClass]
public sealed class TerminalTargetTests
{
	private static readonly Guid Profile = new("0f8fad5b-d9cb-469f-a165-70867728950e");
	private static readonly Guid Endpoint = new("7c9e6679-7425-40de-944b-e07fc1f90ae7");
	private const string Token = "0123456789abcdef0123456789abcdef";

	private static string Text(string profile = "0f8fad5b-d9cb-469f-a165-70867728950e", string endpoint = "7c9e6679-7425-40de-944b-e07fc1f90ae7", string extra = "")
		=> $"{{\"v\":1,\"profile\":\"{profile}\",\"endpoint\":\"{endpoint}\"{extra}}}";

	[TestMethod]
	public void A_target_survives_its_own_text()
	{
		TerminalTarget target = new(Profile, Endpoint, "root@example.org", Token);

		Assert.IsTrue(TerminalTarget.TryParse(target.Serialize(), out TerminalTarget? read));
		Assert.AreEqual(target, read);
		Assert.AreEqual(Profile, read.ProfileId);
		Assert.AreEqual(Endpoint, read.EndpointId);
		Assert.AreEqual("root@example.org", read.Title);
		Assert.AreEqual(Token, read.Launch);
	}

	[TestMethod]
	public void A_target_without_a_title_or_a_launch_is_just_the_two_identities()
	{
		TerminalTarget target = new(Profile, Endpoint);

		JsonObject text = JsonNode.Parse(target.Serialize())!.AsObject();

		Assert.AreEqual(3, text.Count, "the version and the two identities, nothing else");
		Assert.AreEqual(1, text["v"]!.GetValue<int>());
		Assert.AreEqual("0f8fad5b-d9cb-469f-a165-70867728950e", text["profile"]!.GetValue<string>());
		Assert.AreEqual("7c9e6679-7425-40de-944b-e07fc1f90ae7", text["endpoint"]!.GetValue<string>());
		Assert.IsTrue(TerminalTarget.TryParse(target.Serialize(), out TerminalTarget? read));
		Assert.IsNull(read.Title);
		Assert.IsNull(read.Launch);
	}

	[TestMethod]
	public void The_text_holds_no_secret_and_no_address_only_what_names_the_login()
	{
		string text = new TerminalTarget(Profile, Endpoint, "anna@files.example", Token).Serialize();
		JsonObject parsed = JsonNode.Parse(text)!.AsObject();

		string[] expected = ["v", "profile", "endpoint", "title", "launch"];

		CollectionAssert.AreEquivalent(expected, parsed.Select(static pair => pair.Key).ToArray());
	}

	[TestMethod]
	public void An_identity_of_nothing_is_refused_when_a_target_is_made()
	{
		Assert.Throws<ArgumentException>(() => new TerminalTarget(Guid.Empty, Endpoint));
		Assert.Throws<ArgumentException>(() => new TerminalTarget(Profile, Guid.Empty));
	}

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow("   ")]
	[DataRow("not json")]
	[DataRow("{")]
	[DataRow("[]")]
	[DataRow("\"text\"")]
	[DataRow("42")]
	[DataRow("null")]
	[DataRow("{}")]
	public void Text_that_is_not_a_target_is_refused(string? text)
	{
		Assert.IsFalse(TerminalTarget.TryParse(text, out TerminalTarget? target));
		Assert.IsNull(target);
	}

	[TestMethod]
	[DataRow("""{"v":1,"v":1,"profile":"0f8fad5b-d9cb-469f-a165-70867728950e","endpoint":"7c9e6679-7425-40de-944b-e07fc1f90ae7"}""")]
	[DataRow("""{"v":1,"profile":"0f8fad5b-d9cb-469f-a165-70867728950e","profile":"0f8fad5b-d9cb-469f-a165-70867728950e","endpoint":"7c9e6679-7425-40de-944b-e07fc1f90ae7"}""")]
	[DataRow("""{"v":1,"profile":"0f8fad5b-d9cb-469f-a165-70867728950e","endpoint":"7c9e6679-7425-40de-944b-e07fc1f90ae7","title":"a","title":"b"}""")]
	public void A_member_that_is_given_twice_makes_the_text_refused_where_the_default_reading_would_throw_on_the_first_lookup(string text)
	{
		Assert.IsFalse(TerminalTarget.TryParse(text, out TerminalTarget? target));
		Assert.IsNull(target);
	}

	[TestMethod]
	[DataRow("""{"v":1,"profile":"0f8fad5b-d9cb-469f-a165-70867728950e","endpoint":"7c9e6679-7425-40de-944b-e07fc1f90ae7","\ud800":1}""")]
	[DataRow("""{"\udc00":1,"v":1,"profile":"0f8fad5b-d9cb-469f-a165-70867728950e","endpoint":"7c9e6679-7425-40de-944b-e07fc1f90ae7"}""")]
	[DataRow("""{"v":1,"profile":"0f8fad5b-d9cb-469f-a165-70867728950e","endpoint":"7c9e6679-7425-40de-944b-e07fc1f90ae7","title":"\ud800"}""")]
	[DataRow("""{"v":1,"profile":"\ud83d","endpoint":"7c9e6679-7425-40de-944b-e07fc1f90ae7"}""")]
	public void A_name_or_a_value_that_is_half_of_a_pair_makes_the_text_refused_and_nothing_throws(string text)
	{
		Assert.IsFalse(TerminalTarget.TryParse(text, out TerminalTarget? target));
		Assert.IsNull(target);
	}

	[TestMethod]
	public void What_is_missing_wrong_or_empty_in_a_target_makes_it_refused()
	{
		Assert.IsTrue(TerminalTarget.TryParse(Text(), out _), "the text that the other cases change is a target");

		Assert.IsFalse(TerminalTarget.TryParse("{\"profile\":\"0f8fad5b-d9cb-469f-a165-70867728950e\",\"endpoint\":\"7c9e6679-7425-40de-944b-e07fc1f90ae7\"}", out _), "no version");
		Assert.IsFalse(TerminalTarget.TryParse(Text().Replace("\"v\":1", "\"v\":2", StringComparison.Ordinal), out _), "another version");
		Assert.IsFalse(TerminalTarget.TryParse(Text().Replace("\"v\":1", "\"v\":\"1\"", StringComparison.Ordinal), out _), "a version that is text");
		Assert.IsFalse(TerminalTarget.TryParse(Text().Replace("\"v\":1", "\"v\":1.5", StringComparison.Ordinal), out _), "a version that is not whole");
		Assert.IsFalse(TerminalTarget.TryParse("{\"v\":1,\"endpoint\":\"7c9e6679-7425-40de-944b-e07fc1f90ae7\"}", out _), "no profile");
		Assert.IsFalse(TerminalTarget.TryParse("{\"v\":1,\"profile\":\"0f8fad5b-d9cb-469f-a165-70867728950e\"}", out _), "no login");
		Assert.IsFalse(TerminalTarget.TryParse(Text(profile: "not a guid"), out _), "a profile that is not a GUID");
		Assert.IsFalse(TerminalTarget.TryParse(Text(endpoint: "7c9e6679"), out _), "a login that is not a GUID");
		Assert.IsFalse(TerminalTarget.TryParse(Text(profile: Guid.Empty.ToString()), out _), "a profile of nothing");
		Assert.IsFalse(TerminalTarget.TryParse(Text(endpoint: Guid.Empty.ToString()), out _), "a login of nothing");
		Assert.IsFalse(TerminalTarget.TryParse(Text(profile: "{0f8fad5b-d9cb-469f-a165-70867728950e}"), out _), "a GUID in another form");
		Assert.IsFalse(TerminalTarget.TryParse(Text(profile: "0F8FAD5BD9CB469FA16570867728950E"), out _), "a GUID without hyphens");
		Assert.IsFalse(TerminalTarget.TryParse(Text().Replace("\"profile\":\"0f8fad5b-d9cb-469f-a165-70867728950e\"", "\"profile\":42", StringComparison.Ordinal), out _), "a profile that is a number");
		Assert.IsFalse(TerminalTarget.TryParse(Text(extra: ",\"title\":42"), out _), "a title that is a number");
		Assert.IsFalse(TerminalTarget.TryParse(Text(extra: ",\"title\":{\"a\":1}"), out _), "a title that is an object");
	}

	[TestMethod]
	public void A_launch_that_is_not_a_token_is_left_out_and_the_target_is_still_read()
	{
		string[] launches = ["\"\"", "\"abc\"", "42", "\"0123456789ABCDEF0123456789ABCDEF\"", "\"0123456789abcdef0123456789abcdeg\"", "\"0123456789abcdef0123456789abcdef0\"", "{}"];

		foreach (string launch in launches)
		{
			Assert.IsTrue(TerminalTarget.TryParse(Text(extra: $",\"launch\":{launch}"), out TerminalTarget? target), launch);
			Assert.IsNull(target.Launch, launch);
			Assert.AreEqual(Profile, target.ProfileId, launch);
		}
	}

	[TestMethod]
	public void A_launch_that_is_a_token_is_kept_and_other_texts_are_not()
	{
		Assert.AreEqual(Token, new TerminalTarget(Profile, Endpoint, null, Token).Launch);
		Assert.IsNull(new TerminalTarget(Profile, Endpoint, null, Token.ToUpperInvariant()).Launch);
		Assert.IsNull(new TerminalTarget(Profile, Endpoint, null, Token[1..]).Launch);
		Assert.IsNull(new TerminalTarget(Profile, Endpoint, null, string.Empty).Launch);
		Assert.IsNull(new TerminalTarget(Profile, Endpoint, null, null).Launch);
	}

	[TestMethod]
	public void Properties_that_nobody_asked_for_are_ignored_and_a_text_that_is_too_long_is_refused()
	{
		Assert.IsTrue(TerminalTarget.TryParse(Text(extra: ",\"later\":{\"x\":[1,2,3]}"), out TerminalTarget? target));
		Assert.AreEqual(Profile, target.ProfileId);

		string padded = Text(extra: ",\"later\":\"" + new string('x', TerminalTarget.MaxTextChars) + "\"");
		Assert.IsFalse(TerminalTarget.TryParse(padded, out _));

		string edge = Text(extra: ",\"later\":\"" + new string('x', TerminalTarget.MaxTextChars - Text(extra: ",\"later\":\"\"").Length) + "\"");
		Assert.AreEqual(TerminalTarget.MaxTextChars, edge.Length);
		Assert.IsTrue(TerminalTarget.TryParse(edge, out _), "the longest text that is read");
		Assert.IsFalse(TerminalTarget.TryParse(edge + " ", out _), "and one character more is not");
	}

	[TestMethod]
	public void A_title_is_cleaned_of_controls_and_direction_marks_trimmed_and_cut()
	{
		Assert.AreEqual("root@host", new TerminalTarget(Profile, Endpoint, "  root@host \t").Title);
		Assert.AreEqual("root[31mevil", new TerminalTarget(Profile, Endpoint, "root\u001b[31m\u0007\u202Eevil").Title, "the escape, the bell and the direction mark do not stay, and what is left is only text");
		Assert.AreEqual("ab", new TerminalTarget(Profile, Endpoint, "a\r\nb\u0085\u200E\u200F\u061C\u2066\u2069").Title);
		Assert.IsNull(new TerminalTarget(Profile, Endpoint, "   ").Title);
		Assert.IsNull(new TerminalTarget(Profile, Endpoint, "\u0007\u202E").Title);
		Assert.IsNull(new TerminalTarget(Profile, Endpoint, string.Empty).Title);
		Assert.IsNull(new TerminalTarget(Profile, Endpoint, null).Title);
		Assert.AreEqual("Zürich ☃ 日本語", new TerminalTarget(Profile, Endpoint, "Zürich ☃ 日本語").Title);
	}

	[TestMethod]
	public void A_title_is_cut_at_the_limit_and_never_in_the_middle_of_a_pair()
	{
		string exactly = new('a', TerminalTarget.MaxTitleChars);
		Assert.AreEqual(exactly, new TerminalTarget(Profile, Endpoint, exactly).Title);
		Assert.AreEqual(exactly, new TerminalTarget(Profile, Endpoint, exactly + "b").Title);
		Assert.AreEqual(exactly, new TerminalTarget(Profile, Endpoint, new string('a', 5000)).Title![..TerminalTarget.MaxTitleChars]);
		Assert.AreEqual(TerminalTarget.MaxTitleChars, new TerminalTarget(Profile, Endpoint, new string('a', 5000)).Title!.Length);

		string pairAtTheEnd = new string('a', TerminalTarget.MaxTitleChars - 1) + "😀";
		string? cut = new TerminalTarget(Profile, Endpoint, pairAtTheEnd).Title;
		Assert.AreEqual(new string('a', TerminalTarget.MaxTitleChars - 1), cut, "half of a pair is not kept");
		Assert.IsFalse(char.IsHighSurrogate(cut![^1]));

		string pairInside = new string('a', TerminalTarget.MaxTitleChars - 2) + "😀";
		Assert.AreEqual(pairInside, new TerminalTarget(Profile, Endpoint, pairInside).Title, "a pair that fits is kept whole");
	}

	[TestMethod]
	public void A_title_that_was_cleaned_before_it_was_written_reads_back_the_same()
	{
		TerminalTarget target = new(Profile, Endpoint, "  a\u202Eb  ");

		Assert.IsTrue(TerminalTarget.TryParse(target.Serialize(), out TerminalTarget? read));
		Assert.AreEqual("ab", read.Title);
		Assert.AreEqual(target, read);
	}

	[TestMethod]
	public void A_title_that_a_file_holds_in_a_form_that_is_not_clean_is_cleaned_when_it_is_read()
	{
		Assert.IsTrue(TerminalTarget.TryParse(Text(extra: ",\"title\":\"x\\u001b[2Jy\\u202Ez\""), out TerminalTarget? target));
		Assert.IsFalse(target.Title!.Any(static c => c is '\u001b' or '\u202E'));
		Assert.IsTrue(target.Title!.StartsWith('x'));
		Assert.IsTrue(target.Title.EndsWith('z'));
	}

	[TestMethod]
	public void A_null_title_or_launch_in_the_text_is_none()
	{
		Assert.IsTrue(TerminalTarget.TryParse(Text(extra: ",\"title\":null,\"launch\":null"), out TerminalTarget? target));
		Assert.IsNull(target.Title);
		Assert.IsNull(target.Launch);
	}

	[TestMethod]
	public void A_title_is_kept_up_to_128_characters_and_cut_there_not_before_or_after()
	{
		int[] fitting = [1, 127, 128];

		foreach (int length in fitting)
		{
			string title = new('a', length);

			Assert.AreEqual(title, new TerminalTarget(Profile, Endpoint, title).Title, $"{length} characters fit");
		}

		Assert.AreEqual(new string('b', 128), new TerminalTarget(Profile, Endpoint, new string('b', 129)).Title, "one character too many is cut off");
		Assert.AreEqual(new string('c', 128), new TerminalTarget(Profile, Endpoint, new string('c', 5000)).Title);
	}

	[TestMethod]
	public void A_text_of_1024_characters_is_read_and_one_of_1025_is_refused()
	{
		string fitting = TextOfLength(1024);
		string tooLong = TextOfLength(1025);

		Assert.AreEqual(1024, fitting.Length);
		Assert.AreEqual(1025, tooLong.Length);
		Assert.IsTrue(TerminalTarget.TryParse(fitting, out TerminalTarget? read), "the longest text that is read");
		Assert.AreEqual(Profile, read.ProfileId);
		Assert.IsFalse(TerminalTarget.TryParse(tooLong, out _), "one character more is not what a tab ever wrote");
	}

	/// <summary>A valid text of exactly <paramref name="length"/> characters: the unknown property that pads it is ignored by the reader.</summary>
	private static string TextOfLength(int length)
	{
		int bare = Text(extra: ",\"x\":\"\"").Length;

		return Text(extra: $",\"x\":\"{new string('a', length - bare)}\"");
	}
}
