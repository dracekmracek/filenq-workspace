// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using FilenQ.NetworkTools.Http;

namespace FilenQ.NetworkTools.Tests;

[TestClass]
public sealed class HttpProbeRedactorTests
{
	[TestMethod]
	[DataRow("https://api.example/v1/items?access_token=SECRET1&page=2&q=hello%20world", "https://api.example/v1/items?access_token=***&page=***&q=***")]
	[DataRow("http://api.example/?a=1", "http://api.example/?a=***")]
	[DataRow("http://api.example/?a=", "http://api.example/?a=***")]
	[DataRow("http://api.example/?a=1&a=2", "http://api.example/?a=***&a=***")]
	[DataRow("http://api.example/?a==b", "http://api.example/?a=***")]
	[DataRow("http://api.example/?=secretvalue", "http://api.example/?=***")]
	[DataRow("http://api.example/?debug&verbose", "http://api.example/?debug&verbose")]
	[DataRow("http://api.example/?", "http://api.example/?")]
	[DataRow("http://api.example/?&", "http://api.example/?&")]
	public void Every_value_of_a_query_is_replaced_and_the_names_stay(string url, string expected)
		=> Assert.AreEqual(expected, HttpProbeRedactor.RedactUrl(url));

	[TestMethod]
	[DataRow("http://api.example/?5f3a9c1b7d2e4f60a8b1c3d5e7f90123", "http://api.example/?***")]
	[DataRow("http://api.example/?token_AbCdEfGhIjKlMnOp1234=1", "http://api.example/?***=***")]
	[DataRow("http://api.example/?debug&5f3a9c1b7d2e4f60", "http://api.example/?debug&***")]
	public void A_name_or_a_word_that_looks_like_a_token_is_replaced_too(string url, string expected)
		=> Assert.AreEqual(expected, HttpProbeRedactor.RedactUrl(url));

	[TestMethod]
	[DataRow("https://a.example/reset/9f8e7d6c5b4a39281706f5e4d3c2b1a0", "https://a.example/reset/***")]
	[DataRow("https://a.example/users/550e8400-e29b-41d4-a716-446655440000/profile", "https://a.example/users/***/profile")]
	[DataRow("https://a.example/cb/eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.abc123SIGNATURE", "https://a.example/cb/***")]
	[DataRow("https://a.example/hooks/T0123456789/B0123456789/XXXXXXXXXXXXXXXXXXXXXXXX1", "https://a.example/hooks/T0123456789/B0123456789/***")]
	[DataRow("https://a.example/invoice-2024-annual-summary-final", "https://a.example/***")]
	public void A_path_segment_that_looks_like_a_token_is_replaced(string url, string expected)
		=> Assert.AreEqual(expected, HttpProbeRedactor.RedactUrl(url));

	[TestMethod]
	[DataRow("https://a.example/docs/getting-started/installation-guide-for-beginners", "https://a.example/docs/getting-started/installation-guide-for-beginners")]
	[DataRow("https://a.example/ABCDEFGHIJKLMNOPQRSTUVWXYZ", "https://a.example/ABCDEFGHIJKLMNOPQRSTUVWXYZ")]
	[DataRow("https://a.example/a/b/c.html", "https://a.example/a/b/c.html")]
	[DataRow("https://a.example/", "https://a.example/")]
	[DataRow("https://a.example", "https://a.example/")]
	[DataRow("https://a.example//double//slashes/", "https://a.example//double//slashes/")]
	public void A_path_of_words_is_kept(string url, string expected)
		=> Assert.AreEqual(expected, HttpProbeRedactor.RedactUrl(url));

	[TestMethod]
	[DataRow("aB3dE6gH9jK2mN5pQ8sT", true)]
	[DataRow("aB3dE6gH9jK2mN5pQ8s", false)]
	[DataRow("abcdefghijklmnopqrstuvwxyz", false)]
	[DataRow("abcdefghij0klmnopqrst", true)]
	[DataRow("abcdefghijKlmnopqrst", true)]
	[DataRow("ABCDEFGHIJKLMNOPQRST", false)]
	[DataRow("0123456789abcdef", true)]
	[DataRow("0123456789abcde", false)]
	[DataRow("0123456789ABCDEF", true)]
	[DataRow("0123456789abcdeg", false)]
	[DataRow("1234567890123456", true)]
	[DataRow("aB3dE6gH9jK2mN5pQ8s%", true)]
	[DataRow("aB3dE6gH9jK2mN5pQ8s=", true)]
	[DataRow("aB3dE6gH9jK2mN5p~Q8+", true)]
	[DataRow("aB3dE6gH9jK2mN5pQ8s$", false)]
	[DataRow("aB3dE6gH9jK2mN5pQ8s/", false)]
	[DataRow("1234567890123456789012345", true)]
	[DataRow("with_underscore_and_digit_1", true)]
	[DataRow("has space inside and digits 1234", false)]
	[DataRow("", false)]
	public void The_rule_that_tells_a_token_from_a_word_is_the_one_that_is_written_down(string text, bool secret)
		=> Assert.AreEqual(secret, HttpProbeRedactor.LooksLikeSecret(text));

	[TestMethod]
	public void Only_the_characters_that_are_written_down_can_be_part_of_a_token()
	{
		const string Others = "-_.~%+=";
		const string Token = "aB3dE6gH9jK2mN5pQ8s";

		for (char c = '\0'; c < 128; c++)
		{
			bool belongs = char.IsAsciiLetterOrDigit(c) || Others.Contains(c, StringComparison.Ordinal);

			Assert.AreEqual(belongs, HttpProbeRedactor.LooksLikeSecret(Token + c), $"The character U+{((int)c).ToString("X4", CultureInfo.InvariantCulture)}");
		}

		foreach (char c in "\u00e9\u20ac\u0660\u0e50\u00b2")
			Assert.IsFalse(HttpProbeRedactor.LooksLikeSecret(Token + c), $"The character U+{((int)c).ToString("X4", CultureInfo.InvariantCulture)} is not one of the characters of a token");
	}

	/// <summary>The rule is a heuristic, and this is where it stops: a secret that is short, or that is a plain word, is kept. That is why a path is not safe to share.</summary>
	[TestMethod]
	[DataRow("https://a.example/reset/abc12345", "https://a.example/reset/abc12345")]
	[DataRow("https://a.example/invite/correct-horse-battery-staple", "https://a.example/invite/correct-horse-battery-staple")]
	[DataRow("https://a.example/s/CANARY_PATH_TOKEN", "https://a.example/s/CANARY_PATH_TOKEN")]
	public void A_short_secret_in_a_path_is_not_recognized_which_is_why_a_path_is_not_safe_to_share(string url, string expected)
		=> Assert.AreEqual(expected, HttpProbeRedactor.RedactUrl(url));

	[TestMethod]
	public void The_limits_of_the_rule_are_the_ones_that_are_written_down()
		=> CollectionAssert.AreEqual(new[] { 20, 16 }, new[] { HttpProbeRedactor.MinTokenLength, HttpProbeRedactor.MinHexLength });

	[TestMethod]
	[DataRow("https://a.example/app;jsessionid=ABC123/page", "https://a.example/app;jsessionid=***/page")]
	[DataRow("https://a.example/app;v=1;w=2", "https://a.example/app;v=***;w=***")]
	[DataRow("https://a.example/app;flag", "https://a.example/app;flag")]
	public void The_parameters_of_a_path_segment_are_values_like_those_of_a_query(string url, string expected)
		=> Assert.AreEqual(expected, HttpProbeRedactor.RedactUrl(url));

	[TestMethod]
	[DataRow("https://3fa9c1b7d2e4f60a8b1c3d5e7f.ngrok.io/hook", "https://***.ngrok.io/hook")]
	[DataRow("https://3fa9c1b7d2e4f60a8b1c3d5e7f.ngrok.io:8443/hook", "https://***.ngrok.io:8443/hook")]
	[DataRow("https://ab12cd34ef56gh78ij90kl.example/", "https://***.example/")]
	[DataRow("https://AB12CD34EF56GH78IJ90KL.example/", "https://***.example/")]
	[DataRow("https://abcdefghijklmnopqrstuvwxyz.example/", "https://abcdefghijklmnopqrstuvwxyz.example/")]
	[DataRow("https://my-very-long-service-name-without-digits.example.com/", "https://my-very-long-service-name-without-digits.example.com/")]
	[DataRow("https://api.3fa9c1b7d2e4f60a8b1c3d5e7f.example/", "https://api.3fa9c1b7d2e4f60a8b1c3d5e7f.example/")]
	[DataRow("https://api.example.com/", "https://api.example.com/")]
	[DataRow("https://api.example.com:8443/", "https://api.example.com:8443/")]
	[DataRow("https://192.0.2.5/", "https://192.0.2.5/")]
	[DataRow("http://192.0.2.5:8080/x", "http://192.0.2.5:8080/x")]
	[DataRow("https://[2001:db8::1]:8443/x", "https://[2001:db8::1]:8443/x")]
	[DataRow("https://localhost/", "https://localhost/")]
	public void Only_the_first_label_of_a_name_is_looked_at_and_an_address_is_kept(string url, string expected)
		=> Assert.AreEqual(expected, HttpProbeRedactor.RedactUrl(url));

	[TestMethod]
	[DataRow("https://a.example/p#access_token=SECRET", "https://a.example/p")]
	[DataRow("https://a.example/p?x=1#frag", "https://a.example/p?x=***")]
	[DataRow("HTTPS://A.EXAMPLE:443/P", "https://a.example/P")]
	[DataRow("  https://a.example/p  ", "https://a.example/p")]
	[DataRow("https://a.example/caf\u00e9?x=\u00fc", "https://a.example/caf%C3%A9?x=***")]
	public void A_fragment_is_dropped_and_the_address_is_written_as_the_probe_writes_it(string url, string expected)
		=> Assert.AreEqual(expected, HttpProbeRedactor.RedactUrl(url));

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow("   ")]
	[DataRow("not an address")]
	[DataRow("ftp://user:secret@host.example/file")]
	[DataRow("javascript:alert(1)")]
	[DataRow("https://user:secret@a.example/")]
	[DataRow("https://:secret@a.example/")]
	[DataRow("https://a.example/\u0001")]
	[DataRow("https://a.example\\@b.example/")]
	[DataRow("//a.example/path")]
	public void Text_that_is_not_an_address_of_the_probe_is_not_shown_at_all(string? text)
		=> Assert.AreEqual(HttpProbeRedactor.NotShown, HttpProbeRedactor.RedactUrl(text));

	[TestMethod]
	public void What_stands_for_a_value_and_for_an_address_that_is_not_shown_is_the_same_wherever_it_is_read()
	{
		Assert.AreEqual("***", HttpProbeRedactor.Mask);
		Assert.AreEqual("(address not shown)", HttpProbeRedactor.NotShown);
		Assert.AreEqual("(address not shown)", HttpProbeRedactor.RedactUrl("not an address"));
	}

	[TestMethod]
	[DataRow("https://a.example/Zm9vYmFyYmF6cXV4MTIzNDU2Nzg5MA==", "https://a.example/***")]
	[DataRow("https://a.example/Abc9%2Fdef0Ghi1%2Fjkl2Mno3", "https://a.example/***")]
	[DataRow("https://a.example/Abc123Def456Ghi789Jkl$mno", "https://a.example/Abc123Def456Ghi789Jkl$mno")]
	public void The_characters_that_a_token_is_made_of_are_the_ones_that_decide_whether_a_segment_is_one(string url, string expected)
		=> Assert.AreEqual(expected, HttpProbeRedactor.RedactUrl(url));

	[TestMethod]
	public void An_address_that_is_redacted_again_stays_as_it_is()
	{
		string once = HttpProbeRedactor.RedactUrl("https://a.example/reset/9f8e7d6c5b4a39281706f5e4d3c2b1a0;sid=abc?token=SECRET&page=2");

		Assert.AreEqual("https://a.example/reset/***;sid=***?token=***&page=***", once);
		Assert.AreEqual(once, HttpProbeRedactor.RedactUrl(once));
	}

	[TestMethod]
	public void A_long_address_is_cut_to_the_length_that_a_shown_address_has()
	{
		string text = HttpProbeRedactor.RedactUrl("https://a.example/" + string.Join('/', Enumerable.Repeat("words-only", 100)));

		Assert.AreEqual(HttpProbe.MaxTargetLength, text.Length);
		Assert.EndsWith("\u2026", text, StringComparison.Ordinal);
	}

	[TestMethod]
	public void The_text_of_a_mask_is_the_one_that_is_written_down()
		=> Assert.AreEqual("***", HttpProbeRedactor.Mask);
}
