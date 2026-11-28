// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text.Json.Nodes;

namespace FilenQ.Terminal.Tests;

/// <summary>
/// The text that a terminal tab of this computer keeps as its navigation parameter. Like the one of a login it is saved with the tabs and read back after a restart,
/// so what is read is not trusted: it can name a shell by its key and nothing else, and the two kinds of text can never be taken for each other.
/// </summary>
[TestClass]
public sealed class LocalTerminalTargetTests
{
	private const string Token = "0123456789abcdef0123456789abcdef";
	private const string Profile = "0f8fad5b-d9cb-469f-a165-70867728950e";
	private const string Endpoint = "7c9e6679-7425-40de-944b-e07fc1f90ae7";

	private static string Text(string shell = "\"pwsh\"", string extra = "")
		=> $"{{\"v\":1,\"shell\":{shell}{extra}}}";

	[TestMethod]
	public void A_target_survives_its_own_text()
	{
		LocalTerminalTarget target = new("pwsh", "PowerShell", Token);

		Assert.IsTrue(LocalTerminalTarget.TryParse(target.Serialize(), out LocalTerminalTarget? read));
		Assert.AreEqual(target, read);
		Assert.AreEqual("pwsh", read.ShellId);
		Assert.AreEqual("PowerShell", read.Title);
		Assert.AreEqual(Token, read.Launch);
	}

	[TestMethod]
	public void A_target_without_a_title_or_a_launch_is_just_the_version_and_the_key()
	{
		JsonObject text = JsonNode.Parse(new LocalTerminalTarget("cmd").Serialize())!.AsObject();

		Assert.AreEqual(2, text.Count);
		Assert.AreEqual(1, text["v"]!.GetValue<int>());
		Assert.AreEqual("cmd", text["shell"]!.GetValue<string>());

		string full = new LocalTerminalTarget("cmd", "Command Prompt", Token).Serialize();

		CollectionAssert.AreEquivalent(new[] { "v", "shell", "title", "launch" }, JsonNode.Parse(full)!.AsObject().Select(static pair => pair.Key).ToArray(), "no path, no address, no secret");
		Assert.IsFalse(full.Contains('\\', StringComparison.Ordinal), "no path");
	}

	[TestMethod]
	[DataRow("")]
	[DataRow(" ")]
	[DataRow("a b")]
	[DataRow("a/b")]
	[DataRow("C:\\Windows\\System32\\cmd.exe")]
	[DataRow("ä")]
	public void A_key_that_is_not_the_key_of_a_shell_is_refused_when_a_target_is_made(string shell)
	{
		ArgumentException failure = Assert.Throws<ArgumentException>(() => new LocalTerminalTarget(shell));

		Assert.AreEqual("shellId", failure.ParamName);
	}

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow("   ")]
	[DataRow("not json")]
	[DataRow("{")]
	[DataRow("[]")]
	[DataRow("\"pwsh\"")]
	[DataRow("42")]
	[DataRow("null")]
	[DataRow("{}")]
	public void Text_that_is_not_a_target_is_refused(string? text)
	{
		Assert.IsFalse(LocalTerminalTarget.TryParse(text, out LocalTerminalTarget? target));
		Assert.IsNull(target);
	}

	[TestMethod]
	[DataRow("""{"v":1,"shell":"pwsh","shell":"cmd"}""")]
	[DataRow("""{"v":1,"v":1,"shell":"pwsh"}""")]
	[DataRow("""{"v":1,"shell":"pwsh","title":"a","title":"b"}""")]
	public void A_member_that_is_given_twice_makes_the_text_refused_where_the_default_reading_would_throw_on_the_first_lookup(string text)
	{
		Assert.IsFalse(LocalTerminalTarget.TryParse(text, out LocalTerminalTarget? target));
		Assert.IsNull(target);
	}

	[TestMethod]
	[DataRow("""{"v":1,"shell":"pwsh","\ud800":1}""")]
	[DataRow("""{"\udc00":1,"v":1,"shell":"pwsh"}""")]
	[DataRow("""{"v":1,"shell":"\ud800"}""")]
	[DataRow("""{"v":1,"shell":"pwsh","title":"\ud83d"}""")]
	public void A_name_or_a_value_that_is_half_of_a_pair_makes_the_text_refused_and_nothing_throws(string text)
	{
		Assert.IsFalse(LocalTerminalTarget.TryParse(text, out LocalTerminalTarget? target));
		Assert.IsNull(target);
	}

	[TestMethod]
	public void What_is_missing_wrong_or_empty_in_a_target_makes_it_refused()
	{
		Assert.IsTrue(LocalTerminalTarget.TryParse(Text(), out _), "the text that the other cases change is a target");

		Assert.IsFalse(LocalTerminalTarget.TryParse("{\"shell\":\"pwsh\"}", out _), "no version");
		Assert.IsFalse(LocalTerminalTarget.TryParse(Text().Replace("\"v\":1", "\"v\":2", StringComparison.Ordinal), out _), "another version");
		Assert.IsFalse(LocalTerminalTarget.TryParse(Text().Replace("\"v\":1", "\"v\":\"1\"", StringComparison.Ordinal), out _), "a version that is text");
		Assert.IsFalse(LocalTerminalTarget.TryParse("{\"v\":1}", out _), "no shell");
		Assert.IsFalse(LocalTerminalTarget.TryParse(Text(shell: "null"), out _), "a shell of nothing");
		Assert.IsFalse(LocalTerminalTarget.TryParse(Text(shell: "42"), out _), "a shell that is a number");
		Assert.IsFalse(LocalTerminalTarget.TryParse(Text(shell: "{\"a\":1}"), out _), "a shell that is an object");
		Assert.IsFalse(LocalTerminalTarget.TryParse(Text(shell: "\"\""), out _), "a shell with an empty key");
		Assert.IsFalse(LocalTerminalTarget.TryParse(Text(shell: "\"C:\\\\Windows\\\\System32\\\\cmd.exe\""), out _), "a path is not a key: what a file of saved tabs says cannot choose a program");
		Assert.IsFalse(LocalTerminalTarget.TryParse(Text(shell: "\"a b\""), out _), "a key with a space");
		Assert.IsFalse(LocalTerminalTarget.TryParse(Text(shell: $"\"{new string('a', LocalShell.MaxIdChars + 1)}\""), out _), "a key that is too long");
		Assert.IsFalse(LocalTerminalTarget.TryParse(Text(extra: ",\"title\":42"), out _), "a title that is a number");
		Assert.IsFalse(LocalTerminalTarget.TryParse(Text(extra: ",\"title\":{\"a\":1}"), out _), "a title that is an object");
		Assert.IsTrue(LocalTerminalTarget.TryParse(Text(shell: $"\"{new string('a', LocalShell.MaxIdChars)}\""), out _), "the longest key");
	}

	[TestMethod]
	public void A_text_that_also_names_a_login_is_not_a_shell_target_and_one_that_names_a_shell_is_not_a_login_target()
	{
		Assert.IsFalse(LocalTerminalTarget.TryParse(Text(extra: $",\"profile\":\"{Profile}\""), out _), "a profile next to the shell");
		Assert.IsFalse(LocalTerminalTarget.TryParse(Text(extra: $",\"endpoint\":\"{Endpoint}\""), out _), "a login next to the shell");

		string login = $"{{\"v\":1,\"profile\":\"{Profile}\",\"endpoint\":\"{Endpoint}\"}}";

		Assert.IsFalse(LocalTerminalTarget.TryParse(login, out _), "a text of a login is not read as a shell");
		Assert.IsTrue(TerminalTarget.TryParse(login, out _), "positive control: it is a login");
		Assert.IsFalse(TerminalTarget.TryParse(Text(), out _), "a text of a shell is not read as a login");
		Assert.IsFalse(TerminalTarget.TryParse($"{{\"v\":1,\"profile\":\"{Profile}\",\"endpoint\":\"{Endpoint}\",\"shell\":\"pwsh\"}}", out _), "a login that also names a shell is neither");
		Assert.IsFalse(TerminalTarget.TryParse($"{{\"v\":1,\"profile\":\"{Profile}\",\"endpoint\":\"{Endpoint}\",\"shell\":null}}", out _), "even with a shell of nothing");
	}

	[TestMethod]
	public void A_launch_that_is_not_a_token_is_left_out_and_the_target_is_still_read()
	{
		string[] launches = ["\"\"", "\"abc\"", "42", "\"0123456789ABCDEF0123456789ABCDEF\"", "\"0123456789abcdef0123456789abcdeg\"", "\"0123456789abcdef0123456789abcdef0\"", "{}", "null"];

		foreach (string launch in launches)
		{
			Assert.IsTrue(LocalTerminalTarget.TryParse(Text(extra: $",\"launch\":{launch}"), out LocalTerminalTarget? target), launch);
			Assert.IsNull(target.Launch, launch);
			Assert.AreEqual("pwsh", target.ShellId, launch);
		}

		Assert.IsTrue(LocalTerminalTarget.TryParse(Text(extra: $",\"launch\":\"{Token}\""), out LocalTerminalTarget? kept));
		Assert.AreEqual(Token, kept.Launch);
		Assert.IsNull(new LocalTerminalTarget("pwsh", null, Token.ToUpperInvariant()).Launch);
		Assert.IsNull(new LocalTerminalTarget("pwsh", null, null).Launch);
	}

	[TestMethod]
	public void A_title_is_cleaned_trimmed_and_cut_exactly_as_the_one_of_a_login()
	{
		Assert.AreEqual("Power Shell", new LocalTerminalTarget("pwsh", "  Power\u202E Shell\u0007 ").Title);
		Assert.IsNull(new LocalTerminalTarget("pwsh", "\u0007\u202E ").Title);
		Assert.IsNull(new LocalTerminalTarget("pwsh", null).Title);
		Assert.AreEqual(new string('a', TerminalTarget.MaxTitleChars), new LocalTerminalTarget("pwsh", new string('a', 5000)).Title);

		Assert.IsTrue(LocalTerminalTarget.TryParse(Text(extra: ",\"title\":\"x\\u001b[2Jy\\u202Ez\""), out LocalTerminalTarget? read));
		Assert.IsFalse(read.Title!.Any(static c => c is '\u001b' or '\u202E'));
		Assert.IsTrue(LocalTerminalTarget.TryParse(Text(extra: ",\"title\":null"), out LocalTerminalTarget? none));
		Assert.IsNull(none.Title);
	}

	[TestMethod]
	public void Properties_that_nobody_asked_for_are_ignored_and_a_text_that_is_too_long_is_refused()
	{
		Assert.IsTrue(LocalTerminalTarget.TryParse(Text(extra: ",\"later\":{\"x\":[1,2,3]}"), out LocalTerminalTarget? target));
		Assert.AreEqual("pwsh", target.ShellId);

		int bare = Text(extra: ",\"x\":\"\"").Length;
		string edge = Text(extra: $",\"x\":\"{new string('a', TerminalTarget.MaxTextChars - bare)}\"");

		Assert.AreEqual(TerminalTarget.MaxTextChars, edge.Length);
		Assert.IsTrue(LocalTerminalTarget.TryParse(edge, out _), "the longest text that is read");
		Assert.IsFalse(LocalTerminalTarget.TryParse(edge + " ", out _), "and one character more is not");
	}
}
