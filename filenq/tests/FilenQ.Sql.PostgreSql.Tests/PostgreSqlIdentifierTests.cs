// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Sql.PostgreSql.Tests;

/// <summary>Names that become part of SQL text. These tests need no server; the round trip through a real one is in <see cref="PostgreSqlCatalogTests"/>.</summary>
[TestClass]
public sealed class PostgreSqlIdentifierTests
{
	[TestMethod]
	[DataRow("abc", "\"abc\"")]
	[DataRow("Mixed Case", "\"Mixed Case\"")]
	[DataRow("a\"b", "\"a\"\"b\"")]
	[DataRow("\"", "\"\"\"\"")]
	[DataRow("\"\"", "\"\"\"\"\"\"")]
	[DataRow("a;b", "\"a;b\"")]
	[DataRow("a--b", "\"a--b\"")]
	[DataRow("a/*b*/", "\"a/*b*/\"")]
	[DataRow("a\\b", "\"a\\b\"")]
	[DataRow("it's", "\"it's\"")]
	[DataRow("$$x$$", "\"$$x$$\"")]
	[DataRow("select", "\"select\"")]
	[DataRow(" ", "\" \"")]
	[DataRow("\u011b\u0161\u010d\u0159 \u65e5\u672c", "\"\u011b\u0161\u010d\u0159 \u65e5\u672c\"")]
	[DataRow("a\r\nb", "\"a\r\nb\"")]
	public void A_name_is_wrapped_in_double_quotes_and_a_double_quote_inside_it_is_doubled(string name, string expected)
		=> Assert.AreEqual(expected, PostgreSqlIdentifier.Quote(name));

	[TestMethod]
	public void A_name_in_a_schema_is_two_quoted_names_joined_by_a_dot()
	{
		Assert.AreEqual("\"public\".\"t\"", PostgreSqlIdentifier.Qualify("public", "t"));
		Assert.AreEqual("\"a.b\".\"c\"\"d\"", PostgreSqlIdentifier.Qualify("a.b", "c\"d"));
	}

	[TestMethod]
	public void A_name_that_the_server_cannot_receive_is_refused()
	{
		_ = Assert.Throws<ArgumentException>(static () => PostgreSqlIdentifier.Quote(string.Empty));
		_ = Assert.Throws<ArgumentException>(static () => PostgreSqlIdentifier.Quote("a\0b"));
		_ = Assert.Throws<ArgumentException>(static () => PostgreSqlIdentifier.Qualify("s", string.Empty));
		_ = Assert.Throws<ArgumentException>(static () => PostgreSqlIdentifier.Qualify("a\0", "t"));
		_ = Assert.Throws<ArgumentNullException>(static () => PostgreSqlIdentifier.Quote(null!));
	}

	[TestMethod]
	public void A_refused_name_is_named_in_the_exception_by_its_parameter()
	{
		ArgumentException refused = Assert.Throws<ArgumentException>(static () => PostgreSqlIdentifier.Quote(string.Empty));

		Assert.AreEqual("name", refused.ParamName);
	}

	[TestMethod]
	[DataRow("t", true)]
	[DataRow(" ", true)]
	[DataRow("a\"b", true)]
	[DataRow("", false)]
	[DataRow(null, false)]
	[DataRow("a\0", false)]
	[DataRow("\0", false)]
	public void Whether_a_text_can_be_a_name_is_known_without_a_server(string? text, bool expected)
		=> Assert.AreEqual(expected, PostgreSqlIdentifier.IsName(text));

	[TestMethod]
	public void A_pair_of_surrogates_is_a_character_and_half_of_a_pair_is_not_valid_text()
	{
		string grin = "\U0001F600";

		Assert.IsTrue(PostgreSqlIdentifier.IsName(grin));
		Assert.IsTrue(PostgreSqlIdentifier.IsName(grin + grin));
		Assert.IsTrue(PostgreSqlIdentifier.IsName("a" + grin + "b"));
		Assert.AreEqual("\"" + grin + "\"", PostgreSqlIdentifier.Quote(grin));

		Assert.IsFalse(PostgreSqlIdentifier.IsName("a\uD83D"), "a high surrogate at the end");
		Assert.IsFalse(PostgreSqlIdentifier.IsName("a\uD83Db"), "a high surrogate that an ordinary character follows");
		Assert.IsFalse(PostgreSqlIdentifier.IsName("\uD83D\uD83D"), "two high surrogates are not a pair");
		Assert.IsFalse(PostgreSqlIdentifier.IsName("\uDE00b"), "a low surrogate at the start");
		Assert.IsFalse(PostgreSqlIdentifier.IsName("\uD83D\uD83D\uDE00"), "a high surrogate that no low one follows, before a pair");
		Assert.IsFalse(PostgreSqlIdentifier.IsName("\uDE00\uD83D"), "the two halves the wrong way round");
		Assert.IsFalse(PostgreSqlIdentifier.IsName(grin + "\uDE00"), "a pair and a stray low surrogate");
		_ = Assert.Throws<ArgumentException>(static () => PostgreSqlIdentifier.Quote("a\uD83D"));
		_ = Assert.Throws<ArgumentException>(static () => PostgreSqlIdentifier.Qualify("s", "\uDE00"));
	}

	[TestMethod]
	public void A_name_longer_than_the_server_keeps_is_still_quoted_as_it_is_because_only_the_server_knows_its_encoding()
	{
		string name = new('a', 200);

		Assert.AreEqual("\"" + name + "\"", PostgreSqlIdentifier.Quote(name));
		Assert.IsTrue(PostgreSqlIdentifier.IsName(name));
	}
}
