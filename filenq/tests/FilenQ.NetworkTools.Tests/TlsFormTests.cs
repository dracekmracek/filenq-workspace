// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.NetworkTools.Tls;
using FilenQ.NetworkTools.Workbench;

namespace FilenQ.NetworkTools.Tests;

/// <summary>What the boxes of the TLS tool turn into, and what is refused with a sentence.</summary>
[TestClass]
public sealed class TlsFormTests
{
	private static readonly string PinA = TlsCertificateFingerprint.Prefix + new string('A', 43);
	private static readonly string PinB = TlsCertificateFingerprint.Prefix + new string('b', 43);

	private static TlsToolRequest Build(TlsForm form)
	{
		Assert.IsTrue(form.TryBuild(out TlsToolRequest? request, out string? problem), problem);

		return request;
	}

	private static string Refused(TlsForm form)
	{
		Assert.IsFalse(form.TryBuild(out TlsToolRequest? request, out string? problem));
		Assert.IsNull(request);
		Assert.IsFalse(string.IsNullOrWhiteSpace(problem));

		return problem;
	}

	[TestMethod]
	public void A_host_alone_is_inspected_on_port_443_with_the_modern_versions_and_no_pin()
	{
		TlsToolRequest request = Build(new TlsForm("example.com"));

		Assert.AreEqual("example.com:443", request.Target.ToString());
		Assert.IsNull(request.Options.ServerName);
		Assert.AreEqual(TlsProtocolSelection.Modern, request.Options.Protocols);
		Assert.IsEmpty(request.Options.ApplicationProtocols);
		Assert.IsNull(request.Options.PinnedFingerprints);
		Assert.IsFalse(request.Options.RequirePinned);
	}

	[TestMethod]
	public void A_port_that_was_typed_is_the_port()
		=> Assert.AreEqual("example.com:8443", Build(new TlsForm(" example.com:8443 ")).Target.ToString());

	[TestMethod]
	public void An_empty_target_asks_for_the_host_only_because_the_port_has_a_default()
		=> Assert.AreEqual("Type the host, as in example.com:443.", Refused(new TlsForm("")));

	[TestMethod]
	public void A_text_that_is_not_a_host_is_refused_and_shown_back()
		=> Assert.AreEqual("\"bad host\" is not a host name or an address. Write it in full, as in example.com:443.", Refused(new TlsForm("bad host")));

	[TestMethod]
	public void A_server_name_that_differs_from_the_host_is_what_the_certificate_is_checked_for()
	{
		TlsToolRequest request = Build(new TlsForm("192.0.2.10:443", " app.example.com "));

		Assert.AreEqual("192.0.2.10:443", request.Target.ToString());
		Assert.AreEqual("app.example.com", request.Options.ServerName);
	}

	[TestMethod]
	[DataRow("app.example.com:443")]
	[DataRow("bad name")]
	[DataRow("https://app.example.com")]
	public void A_server_name_with_a_port_or_a_scheme_or_a_space_is_refused(string name)
		=> Assert.AreEqual("The server name must be a host name or an address, without a port.", Refused(new TlsForm("example.com", name)));

	[TestMethod]
	public void A_choice_of_versions_that_is_none_of_the_known_ones_is_refused()
		=> Assert.AreEqual("Choose which versions of TLS to offer.", Refused(new TlsForm("example.com", Protocols: (TlsProtocolSelection)1234)));

	[TestMethod]
	public void Every_choice_of_versions_that_exists_is_passed_on()
	{
		foreach (TlsProtocolSelection selection in Enum.GetValues<TlsProtocolSelection>())
			Assert.AreEqual(selection, Build(new TlsForm("example.com", Protocols: selection)).Options.Protocols);
	}

	[TestMethod]
	[DataRow("h2", "h2")]
	[DataRow("h2, http/1.1", "h2|http/1.1")]
	[DataRow("h2 http/1.1;acme-tls/1", "h2|http/1.1|acme-tls/1")]
	[DataRow("h2\thttp/1.1", "h2|http/1.1")]
	[DataRow("h2,h2, H2", "h2|H2")]
	[DataRow("  ", "")]
	public void The_application_protocols_are_split_at_commas_spaces_semicolons_and_tabs_and_each_is_offered_once(string text, string expected)
	{
		TlsToolRequest request = Build(new TlsForm("example.com", ApplicationProtocols: text));

		Assert.AreEqual(expected, string.Join('|', request.Options.ApplicationProtocols));
	}

	[TestMethod]
	public void More_application_protocols_than_the_inspection_takes_are_refused()
	{
		string text = string.Join(',', Enumerable.Range(1, TlsInspectionOptions.MaxApplicationProtocols + 1).Select(static i => "p" + i));

		Assert.AreEqual($"At most {TlsInspectionOptions.MaxApplicationProtocols} application protocols can be offered.", Refused(new TlsForm("example.com", ApplicationProtocols: text)));
	}

	[TestMethod]
	public void The_most_application_protocols_that_the_inspection_takes_are_accepted()
	{
		string text = string.Join(',', Enumerable.Range(1, TlsInspectionOptions.MaxApplicationProtocols).Select(static i => "p" + i));

		Assert.HasCount(TlsInspectionOptions.MaxApplicationProtocols, Build(new TlsForm("example.com", ApplicationProtocols: text)).Options.ApplicationProtocols);
	}

	[TestMethod]
	[DataRow("h\u00e9")]
	[DataRow("h\u0001")]
	[DataRow("h\u007f")]
	public void An_application_protocol_in_anything_but_printable_ASCII_is_refused(string text)
		=> Assert.AreEqual("An application protocol is a name such as h2 or http/1.1, in printable ASCII.", Refused(new TlsForm("example.com", ApplicationProtocols: text)));

	[TestMethod]
	public void An_application_protocol_of_more_than_255_characters_is_refused()
		=> Assert.AreEqual("An application protocol is a name such as h2 or http/1.1, in printable ASCII.", Refused(new TlsForm("example.com", ApplicationProtocols: new string('p', 256))));

	[TestMethod]
	public void An_application_protocol_of_255_characters_is_accepted()
		=> Assert.HasCount(1, Build(new TlsForm("example.com", ApplicationProtocols: new string('p', 255))).Options.ApplicationProtocols);

	[TestMethod]
	public void A_pin_makes_the_inspection_accept_that_certificate_only()
	{
		TlsToolRequest request = Build(new TlsForm("example.com", Pin: PinA));

		CollectionAssert.AreEqual(new[] { PinA }, request.Options.PinnedFingerprints!.ToArray());
		Assert.IsTrue(request.Options.RequirePinned);
	}

	[TestMethod]
	public void Pins_may_be_apart_by_spaces_commas_semicolons_and_line_breaks_and_each_counts_once()
	{
		string text = $"{PinA}, {PinB}\r\n{PinA};\t{PinB}\n";

		TlsToolRequest request = Build(new TlsForm("example.com", Pin: text));

		CollectionAssert.AreEqual(new[] { PinA, PinB }, request.Options.PinnedFingerprints!.ToArray());
	}

	[TestMethod]
	public void A_pin_box_with_nothing_in_it_pins_nothing()
	{
		TlsToolRequest request = Build(new TlsForm("example.com", Pin: " \r\n ,; "));

		Assert.IsNull(request.Options.PinnedFingerprints);
		Assert.IsFalse(request.Options.RequirePinned);
	}

	[TestMethod]
	[DataRow("SHA256:short")]
	[DataRow("AA:BB:CC")]
	[DataRow("sha256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
	[DataRow("SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
	public void Text_that_is_not_a_pin_is_refused_and_shown_back(string text)
		=> Assert.AreEqual($"\"{text}\" is not a pin. A pin is SHA256: and 43 characters, as the TLS tool shows it.", Refused(new TlsForm("example.com", Pin: text)));

	[TestMethod]
	public void A_good_pin_does_not_make_up_for_a_bad_one()
		=> Assert.Contains("is not a pin", Refused(new TlsForm("example.com", Pin: PinA + " nonsense")));

	[TestMethod]
	public void More_pins_than_the_inspection_takes_are_refused()
	{
		string text = string.Join(' ', Enumerable.Range(0, FormFields.MaxPins + 1).Select(static i => TlsCertificateFingerprint.Prefix + new string((char)('A' + i), 43)));

		Assert.AreEqual($"At most {FormFields.MaxPins} pinned certificates can be given.", Refused(new TlsForm("example.com", Pin: text)));
	}

	[TestMethod]
	public void The_most_pins_that_the_inspection_takes_are_accepted()
	{
		string text = string.Join(' ', Enumerable.Range(0, FormFields.MaxPins).Select(static i => TlsCertificateFingerprint.Prefix + new string((char)('A' + i), 43)));

		Assert.HasCount(FormFields.MaxPins, Build(new TlsForm("example.com", Pin: text)).Options.PinnedFingerprints!);
	}

	[TestMethod]
	public void Eight_pins_are_the_most_and_nine_are_too_many()
	{
		static string Pins(int count)
			=> string.Join(' ', Enumerable.Range(0, count).Select(static i => TlsCertificateFingerprint.Prefix + new string((char)('A' + i), 43)));

		Assert.HasCount(8, Build(new TlsForm("example.com", Pin: Pins(8))).Options.PinnedFingerprints!);
		Assert.AreEqual("At most 8 pinned certificates can be given.", Refused(new TlsForm("example.com", Pin: Pins(9))));
	}

	[TestMethod]
	public void Two_pins_that_differ_only_in_case_are_two_pins()
	{
		string lower = TlsCertificateFingerprint.Prefix + new string('a', 43);

		TlsToolRequest request = Build(new TlsForm("example.com", Pin: $"{PinA} {lower}"));

		CollectionAssert.AreEqual(new[] { PinA, lower }, request.Options.PinnedFingerprints!.ToArray());
	}

	[TestMethod]
	public void A_text_that_is_not_a_pin_is_shown_back_short_and_without_control_characters()
	{
		string cut = Refused(new TlsForm("example.com", Pin: new string('x', 500)));
		string escaped = Refused(new TlsForm("example.com", Pin: "SHA256:\u001b[31mred"));

		Assert.IsLessThan(200, cut.Length);
		Assert.Contains("\u2026", cut);
		Assert.DoesNotContain("\u001b", escaped);
		Assert.Contains("SHA256:?[31mred", escaped);
	}

	[TestMethod]
	public void A_tilde_is_a_printable_character_of_a_protocol_name_and_a_delete_character_is_not()
	{
		Assert.AreEqual("a~b", string.Join('|', Build(new TlsForm("example.com", ApplicationProtocols: "a~b")).Options.ApplicationProtocols));
		Assert.AreEqual("An application protocol is a name such as h2 or http/1.1, in printable ASCII.", Refused(new TlsForm("example.com", ApplicationProtocols: "a\u007fb")));
	}

	[TestMethod]
	public void The_target_is_read_before_the_server_name_and_the_server_name_before_the_rest()
	{
		Assert.AreEqual("Type the host, as in example.com:443.", Refused(new TlsForm(string.Empty, "bad name", Pin: "nonsense")));
		Assert.AreEqual("The server name must be a host name or an address, without a port.", Refused(new TlsForm("example.com", "bad name", Pin: "nonsense")));
	}
}
