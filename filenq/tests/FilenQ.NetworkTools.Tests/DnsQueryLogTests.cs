// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Text.Json;
using FilenQ.NetworkTools.Dns;

namespace FilenQ.NetworkTools.Tests;

[TestClass]
public sealed class DnsQueryLogTests
{
	private static readonly DateTimeOffset At = new(2026, 11, 24, 12, 30, 15, TimeSpan.Zero);
	private static readonly IPEndPoint Server = new(IPAddress.Parse("192.0.2.53"), 53);

	private static DnsQuestion Question(string name, DnsRecordType type = DnsRecordType.A)
		=> new(DnsName.Parse(name), type);

	private static DnsResponse Response(Action<WireBuilder> records, int answers, int authority = 0, int additional = 0, int flags = 0x8180, string name = "example.com", int type = 1)
	{
		WireBuilder builder = new WireBuilder().Header(0x1234, flags, 1, answers, authority, additional).Question(name, type);

		records(builder);

		Assert.IsTrue(DnsResponseParser.TryParse(builder.ToArray(), out DnsResponse? response, out string? problem), problem);

		return response;
	}

	private static DnsQueryResult Answered(DnsQuestion question, DnsResponse response, DnsOutcome outcome = DnsOutcome.Answered, DnsTransportKind transport = DnsTransportKind.Udp, TimeSpan? elapsed = null, IReadOnlyList<DnsAttempt>? attempts = null)
		=> new(question, outcome, response, Server, transport, attempts ?? [new DnsAttempt(Server, transport, true, DnsAttemptOutcome.Answered, TimeSpan.FromMilliseconds(12.34), 0, null)], elapsed ?? TimeSpan.FromMilliseconds(12.34));

	private static DnsResponse ThreeAddresses()
		=> Response(
			static b =>
			{
				_ = b.Answer(1, 300, static r => r.Bytes(10, 20, 30, 40));
				_ = b.Answer(1, 300, static r => r.Bytes(10, 20, 30, 41));
				_ = b.Record(static r => r.Name("ns.example.com"), 2, 1, 300, static r => r.Label("secret-ns").Name("example.net"));
				_ = b.Record(static r => r.Name("ns.example.com"), 1, 1, 300, static r => r.Bytes(10, 20, 30, 42));
			},
			2,
			1,
			1);

	private static JsonElement Json(DnsQueryLogEntry entry)
		=> JsonDocument.Parse(entry.ToJsonLine()).RootElement;

	// ---- what an entry holds -----------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public void An_entry_holds_the_question_the_outcome_the_code_the_counts_and_the_exchanges()
	{
		DnsQuestion question = Question("www.example.com");
		DnsQueryLogEntry entry = DnsQueryLogEntry.From(Answered(question, ThreeAddresses()), At);

		Assert.AreEqual(At, entry.At);
		Assert.AreEqual("www.example.com.", entry.Name);
		Assert.AreEqual(DnsRecordType.A, entry.Type);
		Assert.AreEqual(DnsOutcome.Answered, entry.Outcome);
		Assert.AreEqual("NOERROR", entry.ResponseCode);
		Assert.AreEqual(DnsTransportKind.Udp, entry.Transport);
		Assert.AreEqual("192.0.2.53", entry.Server);
		Assert.AreEqual(12.3, entry.TotalMilliseconds);
		Assert.AreEqual(2, entry.AnswerRecords);
		Assert.AreEqual(1, entry.AuthorityRecords);
		Assert.AreEqual(1, entry.AdditionalRecords);
		Assert.HasCount(1, entry.Attempts);
		Assert.AreEqual(new DnsLogAttempt("192.0.2.53", DnsTransportKind.Udp, true, DnsAttemptOutcome.Answered, 12.3, 0), entry.Attempts[0]);
	}

	[TestMethod]
	public void The_code_is_written_as_dig_writes_it_and_an_error_still_has_its_counts()
	{
		DnsResponse refused = Response(static _ => { }, 0, flags: 0x8185);
		DnsQueryLogEntry entry = DnsQueryLogEntry.From(Answered(Question("example.com"), refused), At);

		Assert.AreEqual("REFUSED", entry.ResponseCode);
		Assert.AreEqual(0, entry.AnswerRecords);

		DnsResponse missing = Response(static b => b.Record(static r => r.Name("example.com"), 6, 1, 60, static r => r.Name("ns.example.com").Name("h.example.com").U32(1).U32(2).U32(3).U32(4).U32(5)), 0, 1, flags: 0x8183);

		Assert.AreEqual("NXDOMAIN", DnsQueryLogEntry.From(Answered(Question("example.com"), missing), At).ResponseCode);
		Assert.AreEqual(1, DnsQueryLogEntry.From(Answered(Question("example.com"), missing), At).AuthorityRecords);
	}

	[TestMethod]
	public void A_query_that_nobody_answered_has_no_code_no_server_no_transport_and_no_counts()
	{
		DnsAttempt[] attempts =
		[
			new(Server, DnsTransportKind.Udp, true, DnsAttemptOutcome.TimedOut, TimeSpan.FromSeconds(3), 0, null),
			new(Server, DnsTransportKind.Udp, true, DnsAttemptOutcome.TimedOut, TimeSpan.FromSeconds(3), 0, null),
		];
		DnsQueryResult result = new(Question("example.com", DnsRecordType.MX), DnsOutcome.TimedOut, null, null, null, attempts, TimeSpan.FromSeconds(6));
		DnsQueryLogEntry entry = DnsQueryLogEntry.From(result, At);

		Assert.AreEqual(DnsOutcome.TimedOut, entry.Outcome);
		Assert.IsNull(entry.ResponseCode);
		Assert.IsNull(entry.Server);
		Assert.IsNull(entry.Transport);
		Assert.AreEqual(0, entry.AnswerRecords);
		Assert.AreEqual(0, entry.AuthorityRecords);
		Assert.AreEqual(0, entry.AdditionalRecords);
		Assert.AreEqual(6000.0, entry.TotalMilliseconds);
		Assert.HasCount(2, entry.Attempts);
		Assert.IsTrue(entry.Attempts.All(static attempt => attempt.Outcome is DnsAttemptOutcome.TimedOut));
	}

	[TestMethod]
	public void A_query_that_had_no_servers_is_an_entry_without_exchanges()
	{
		DnsQueryLogEntry entry = DnsQueryLogEntry.From(new DnsQueryResult(Question("example.com"), DnsOutcome.NoServers, null, null, null, [], TimeSpan.Zero), At);

		Assert.AreEqual(DnsOutcome.NoServers, entry.Outcome);
		Assert.IsEmpty(entry.Attempts);
		Assert.AreEqual(0.0, entry.TotalMilliseconds);
	}

	[TestMethod]
	public void The_server_of_an_answer_over_tcp_and_the_transport_are_recorded()
	{
		DnsQueryLogEntry entry = DnsQueryLogEntry.From(Answered(Question("example.com"), ThreeAddresses(), transport: DnsTransportKind.Tcp), At);

		Assert.AreEqual(DnsTransportKind.Tcp, entry.Transport);
		Assert.AreEqual(DnsTransportKind.Tcp, entry.Attempts[0].Transport);
	}

	[TestMethod]
	public void An_ipv6_server_is_written_without_a_port()
	{
		IPEndPoint server = new(IPAddress.Parse("2001:db8::53"), 53);
		DnsQueryResult result = new(Question("example.com"), DnsOutcome.Answered, ThreeAddresses(), server, DnsTransportKind.Udp, [new DnsAttempt(server, DnsTransportKind.Udp, false, DnsAttemptOutcome.Answered, TimeSpan.Zero, 3, null)], TimeSpan.Zero);
		DnsQueryLogEntry entry = DnsQueryLogEntry.From(result, At);

		Assert.AreEqual("2001:db8::53", entry.Server);
		Assert.AreEqual("2001:db8::53", entry.Attempts[0].Server);
		Assert.IsFalse(entry.Attempts[0].Edns);
		Assert.AreEqual(3, entry.Attempts[0].IgnoredPackets);
	}

	[TestMethod]
	[DataRow(0.04, 0.0)]
	[DataRow(0.05, 0.1)]
	[DataRow(12.34, 12.3)]
	[DataRow(12.36, 12.4)]
	[DataRow(999.949, 999.9)]
	public void The_times_are_in_milliseconds_with_one_decimal(double milliseconds, double expected)
	{
		DnsQueryResult result = Answered(Question("example.com"), ThreeAddresses(), elapsed: TimeSpan.FromMilliseconds(milliseconds));

		Assert.AreEqual(expected, DnsQueryLogEntry.From(result, At).TotalMilliseconds);
	}

	[TestMethod]
	public void An_entry_holds_no_more_exchanges_than_a_query_can_make()
	{
		DnsAttempt attempt = new(Server, DnsTransportKind.Udp, true, DnsAttemptOutcome.TimedOut, TimeSpan.FromSeconds(1), 0, null);
		DnsQueryResult result = new(Question("example.com"), DnsOutcome.TimedOut, null, null, null, [.. Enumerable.Repeat(attempt, 100)], TimeSpan.FromMinutes(1));

		Assert.AreEqual(64, DnsQueryLogEntry.MaxAttempts);
		Assert.HasCount(64, DnsQueryLogEntry.From(result, At).Attempts);
	}

	[TestMethod]
	public void A_result_is_required()
		=> Assert.ThrowsExactly<ArgumentNullException>(() => DnsQueryLogEntry.From(null!, At));

	// ---- what is not kept -------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public void A_label_that_looks_like_a_token_is_replaced_wherever_it_stands()
	{
		Assert.AreEqual("***.example.com.", DnsQueryLogEntry.RedactName(DnsName.Parse("0123456789abcdef0123456789abcdef.example.com")));
		Assert.AreEqual("www.***.com.", DnsQueryLogEntry.RedactName(DnsName.Parse("www.9f8e7d6c5b4a39281706.com")));
		Assert.AreEqual("a.b.***.", DnsQueryLogEntry.RedactName(DnsName.Parse("a.b.AbCdEfGhIjKlMnOpQrSt1234")));
		Assert.AreEqual("***.***.example.com.", DnsQueryLogEntry.RedactName(DnsName.Parse("0123456789abcdef.fedcba9876543210.example.com")));
	}

	[TestMethod]
	[DataRow("example.com", "example.com.")]
	[DataRow("www.example.com", "www.example.com.")]
	[DataRow("_dmarc.example.com", "_dmarc.example.com.")]
	[DataRow("_acme-challenge.example.com", "_acme-challenge.example.com.")]
	[DataRow("selector1._domainkey.example.com", "selector1._domainkey.example.com.")]
	[DataRow("xn--bcher-kva.example", "xn--bcher-kva.example.")]
	[DataRow("internationalization.example", "internationalization.example.")]
	[DataRow("10.2.0.192.in-addr.arpa", "10.2.0.192.in-addr.arpa.")]
	[DataRow("*.example.com", "*.example.com.")]
	[DataRow("0123456789abcde.example.com", "0123456789abcde.example.com.")]
	public void A_name_that_is_made_of_words_is_kept_as_it_is(string typed, string expected)
		=> Assert.AreEqual(expected, DnsQueryLogEntry.RedactName(DnsName.Parse(typed)));

	[TestMethod]
	public void The_name_of_an_ipv6_address_is_kept_as_it_is_because_its_labels_are_single_digits()
	{
		DnsName name = DnsName.ForAddress(IPAddress.Parse("2001:db8:1234:5678:9abc:def0:1234:5678"));

		Assert.AreEqual(name.Text, DnsQueryLogEntry.RedactName(name));
	}

	[TestMethod]
	public void The_root_is_kept_as_a_single_dot()
		=> Assert.AreEqual(".", DnsQueryLogEntry.RedactName(DnsName.Root));

	[TestMethod]
	public void The_name_of_the_question_in_an_entry_is_the_redacted_one()
	{
		DnsQueryLogEntry entry = DnsQueryLogEntry.From(Answered(Question("0123456789abcdef0123456789abcdef.example.com"), ThreeAddresses()), At);

		Assert.AreEqual("***.example.com.", entry.Name);
		Assert.DoesNotContain("0123456789abcdef", entry.ToJsonLine());
	}

	[TestMethod]
	public void Nothing_that_a_server_said_is_in_the_entry_not_a_name_not_an_address_not_text()
	{
		// The answer holds a text with a secret in it, an address, and the name of a server; the entry holds the counts of these and nothing else of them.
		DnsResponse response = Response(
			static b =>
			{
				_ = b.Answer(16, 60, static r => r.U8(31).Bytes("v=secret-token-9f8e7d6c5b4a3928"u8.ToArray()));
				_ = b.Answer(1, 60, static r => r.Bytes(10, 99, 98, 97));
				_ = b.Record(static r => r.Label("hidden-owner").Pointer(12), 2, 1, 60, static r => r.Label("hidden-server").Pointer(12));
			},
			2,
			1,
			type: 16);

		string line = DnsQueryLogEntry.From(Answered(Question("example.com", DnsRecordType.TXT), response), At).ToJsonLine();

		foreach (string leaked in new[] { "secret-token", "10.99.98.97", "hidden-owner", "hidden-server", "v=" })
			Assert.DoesNotContain(leaked, line, leaked);
	}

	[TestMethod]
	public void The_words_of_a_failure_are_not_in_the_entry()
	{
		DnsAttempt attempt = new(Server, DnsTransportKind.Udp, true, DnsAttemptOutcome.Failed, TimeSpan.FromMilliseconds(5), 0, "secret detail from a server");
		DnsQueryResult result = new(Question("example.com"), DnsOutcome.Failed, null, null, null, [attempt], TimeSpan.FromMilliseconds(5));

		Assert.DoesNotContain("secret", DnsQueryLogEntry.From(result, At).ToJsonLine());
	}

	[TestMethod]
	public void The_entry_has_no_field_that_could_hold_a_record_or_a_text()
	{
		string[] names = [.. typeof(DnsQueryLogEntry).GetProperties().Select(static property => property.Name), .. typeof(DnsLogAttempt).GetProperties().Select(static property => property.Name)];

		CollectionAssert.AreEquivalent(
			new[] { "At", "Name", "Type", "Outcome", "ResponseCode", "Transport", "Server", "TotalMilliseconds", "AnswerRecords", "AuthorityRecords", "AdditionalRecords", "Attempts", "Server", "Transport", "Edns", "Outcome", "Milliseconds", "IgnoredPackets" },
			names);
	}

	// ---- the line of json -------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public void An_entry_is_one_line_of_json_in_ascii_with_camel_case_names_and_enums_as_words()
	{
		DnsQueryLogEntry entry = DnsQueryLogEntry.From(Answered(Question("www.example.com", DnsRecordType.AAAA), ThreeAddresses(), transport: DnsTransportKind.Tcp), At);
		string line = entry.ToJsonLine();

		Assert.DoesNotContain("\n", line);
		Assert.DoesNotContain("\r", line);
		Assert.IsTrue(line.All(char.IsAscii));

		JsonElement json = Json(entry);

		Assert.AreEqual("2026-11-24T12:30:15+00:00", json.GetProperty("at").GetString());
		Assert.AreEqual("www.example.com.", json.GetProperty("name").GetString());
		Assert.AreEqual("AAAA", json.GetProperty("type").GetString());
		Assert.AreEqual("Answered", json.GetProperty("outcome").GetString());
		Assert.AreEqual("NOERROR", json.GetProperty("responseCode").GetString());
		Assert.AreEqual("Tcp", json.GetProperty("transport").GetString());
		Assert.AreEqual("192.0.2.53", json.GetProperty("server").GetString());
		Assert.AreEqual(12.3, json.GetProperty("totalMilliseconds").GetDouble());
		Assert.AreEqual(2, json.GetProperty("answerRecords").GetInt32());
		Assert.AreEqual(1, json.GetProperty("authorityRecords").GetInt32());
		Assert.AreEqual(1, json.GetProperty("additionalRecords").GetInt32());

		JsonElement attempt = json.GetProperty("attempts")[0];

		Assert.AreEqual("192.0.2.53", attempt.GetProperty("server").GetString());
		Assert.AreEqual("Tcp", attempt.GetProperty("transport").GetString());
		Assert.IsTrue(attempt.GetProperty("edns").GetBoolean());
		Assert.AreEqual("Answered", attempt.GetProperty("outcome").GetString());
		Assert.AreEqual(12.3, attempt.GetProperty("milliseconds").GetDouble());
		Assert.AreEqual(0, attempt.GetProperty("ignoredPackets").GetInt32());
	}

	[TestMethod]
	public void What_is_not_known_is_left_out_of_the_line()
	{
		DnsQueryLogEntry entry = DnsQueryLogEntry.From(new DnsQueryResult(Question("example.com"), DnsOutcome.NoServers, null, null, null, [], TimeSpan.Zero), At);
		JsonElement json = Json(entry);

		Assert.IsFalse(json.TryGetProperty("responseCode", out _));
		Assert.IsFalse(json.TryGetProperty("server", out _));
		Assert.IsFalse(json.TryGetProperty("transport", out _));
		Assert.AreEqual("NoServers", json.GetProperty("outcome").GetString());
		Assert.AreEqual(0, json.GetProperty("attempts").GetArrayLength());
	}

	[TestMethod]
	public void A_type_that_has_no_name_is_written_as_its_number_and_the_line_is_still_json()
	{
		DnsQueryLogEntry entry = DnsQueryLogEntry.From(Answered(Question("example.com", (DnsRecordType)65280), ThreeAddresses()), At);

		Assert.AreEqual(65280, Json(entry).GetProperty("type").GetInt32());
	}

	[TestMethod]
	public void Every_outcome_and_every_kind_of_exchange_is_written_as_its_name()
	{
		foreach (DnsOutcome outcome in Enum.GetValues<DnsOutcome>())
		{
			DnsQueryLogEntry entry = DnsQueryLogEntry.From(new DnsQueryResult(Question("example.com"), outcome, null, null, null, [], TimeSpan.Zero), At);

			Assert.AreEqual(outcome.ToString(), Json(entry).GetProperty("outcome").GetString());
		}

		foreach (DnsAttemptOutcome outcome in Enum.GetValues<DnsAttemptOutcome>())
		{
			DnsAttempt attempt = new(Server, DnsTransportKind.Udp, true, outcome, TimeSpan.Zero, 0, null);
			DnsQueryLogEntry entry = DnsQueryLogEntry.From(new DnsQueryResult(Question("example.com"), DnsOutcome.Failed, null, null, null, [attempt], TimeSpan.Zero), At);

			Assert.AreEqual(outcome.ToString(), Json(entry).GetProperty("attempts")[0].GetProperty("outcome").GetString());
		}
	}
}
