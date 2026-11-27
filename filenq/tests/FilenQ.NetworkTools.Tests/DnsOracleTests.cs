// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Net;
using FilenQ.NetworkTools.Dns;
using FilenQ.TestSupport;

namespace FilenQ.NetworkTools.Tests;

/// <summary>
/// The client against <c>dig</c> of BIND, which shares no code or assumption with it: the same bytes are read by both and the lines they write are compared, the same damaged messages are given to both and
/// the verdicts are compared, and the same question is asked by both of a scripted server that writes down what it was sent. A mistake that the library and the hand-written bytes of its own tests make in
/// the same way is found here.
/// <para>
/// Where the client differs from <c>dig</c> on purpose, the difference is not tested against <c>dig</c> (another version of it may do as it likes) but in <c>DnsWireTests</c>: it refuses a message that has bytes
/// after its last record, an answer without a question unless the code is an error, a pointer into the header, a message that is not an answer to a query, and an answer to a question of the Internet class
/// whose records are of another class; it shows the data of a record that is not of the form of its type as bytes, where <c>dig</c> refuses the message; it writes names in lower case; and it does not read the
/// options of EDNS, which <c>dig</c> does (it refuses a cookie of the wrong length, for instance).
/// </para>
/// </summary>
[TestClass]
public sealed class DnsOracleTests
{
	// The client waits for the end of its limit only where a message is not the answer to the question and is thrown away. Where a message is read or refused the limit does not matter, and a machine under load must
	// not decide it.
	private static readonly TimeSpan Patient = TimeSpan.FromSeconds(10);
	private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(500);

	private static readonly string[][] NameRows =
	[
		["example", "com"],
		["Example", "COM"],
		["a.b", "example", "com"],
		["a b", "example", "com"],
		["a\\b", "example", "com"],
		["a\"b", "example", "com"],
		["(a)", "example", "com"],
		["a;b", "example", "com"],
		["@", "example", "com"],
		["$x", "example", "com"],
		["a'b", "example", "com"],
		["a\u0001b", "example", "com"],
		["a\u007fb", "example", "com"],
		["\u00e9\u00ff", "example", "com"],
		["\u0000", "example", "com"],
		["a\tb", "example", "com"],
		["_sip", "_tcp", "example", "com"],
		["*", "example", "com"],
		["-x-", "9", "example"],
		["a/b#c=d<e>f{g}h|i~j!k%l&m^n`o,p:q?r[s]", "example"],
		[new string('a', 63), "example", "com"],
		["x"],
		[],
	];

	private static TempDirectory? s_home;

	public TestContext TestContext { get; set; } = null!;

	[ClassInitialize]
	public static void CreateHome(TestContext context)
	{
		_ = context;
		s_home = new TempDirectory("filenq-dig");
	}

	[ClassCleanup]
	public static void DeleteHome()
		=> s_home?.Dispose();

	private static string Dig()
		=> Integration.Require(static () => ToolLocator.Dig);

	/// <summary>Runs dig against the server. Its own home directory keeps a <c>.digrc</c> of the person who runs the tests from changing what it writes.</summary>
	private static async Task<string> DigAsync(ScriptedDnsServer server, params string[] arguments)
	{
		string dig = Dig();

		return await ManagedProcess.RunAsync(
			dig,
			["@127.0.0.1", "-p", server.Endpoint.Port.ToString(CultureInfo.InvariantCulture), "+time=5", "+tries=1", .. arguments],
			TimeSpan.FromSeconds(60),
			environment: new Dictionary<string, string> { ["HOME"] = s_home!.Path },
			acceptedExitCodes: [0, 1, 8, 9, 10]).ConfigureAwait(false);
	}

	/// <summary>
	/// A line as both write it, made the same where the two differ in nothing but white space: dig separates the owner, the time to live, the class and the type with tabs or with spaces, as the width of its
	/// columns lets it, breaks the hexadecimal digits of a fingerprint or of data that it does not know after 28 bytes, and leaves a space after the length of data that is empty; the client writes one tab, one
	/// run of digits and nothing after the last one.
	/// </summary>
	private static string Normalize(string line)
	{
		string[] fields = line.TrimEnd().Split([' ', '\t'], 5, StringSplitOptions.RemoveEmptyEntries);

		if (fields.Length < 5 || line.StartsWith(';'))
			return line;

		string data = fields[4];

		if (fields[3] is "SSHFP" || data.StartsWith("\\#", StringComparison.Ordinal))
		{
			// Two words come first (the algorithm and the type of the fingerprint, or the marker and the length), then the digits.
			string[] words = data.Split(' ', StringSplitOptions.RemoveEmptyEntries);

			string digits = string.Concat(words.Skip(2));

			data = digits.Length is 0 ? string.Join(' ', words) : string.Join(' ', [.. words.Take(2), digits]);
		}

		return string.Join('\t', fields[0], fields[1], fields[2], fields[3], data);
	}

	private static string[] DigLines(string output)
		=> [.. output.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(Normalize)];

	private static string[] Written(DnsResponse response)
		=> [.. response.Answers.Concat(response.Authority).Concat(response.Additional).Select(static record => record.ToString())];

	private static void AssertSame(string[] ours, string[] dig, string output)
	{
		List<string> differences = [];

		for (int i = 0; i < Math.Max(ours.Length, dig.Length); i++)
		{
			string mine = i < ours.Length ? ours[i] : "(no line)";
			string theirs = i < dig.Length ? dig[i] : "(no line)";

			if (!string.Equals(mine, theirs, StringComparison.Ordinal))
				differences.Add($"line {i + 1}:{Environment.NewLine}  client  {mine}{Environment.NewLine}  dig     {theirs}");
		}

		Assert.IsNotEmpty(ours, $"The client read no record. dig said:{Environment.NewLine}{output}");
		Assert.IsEmpty(differences, string.Join(Environment.NewLine, differences));
	}

	private static byte[] Records(DnsQueryInfo query, int count, Action<WireBuilder> write, int authority = 0, int additional = 0)
	{
		WireBuilder message = query.Reply(0x8180, count, authority, additional);

		write(message);

		return message.ToArray();
	}

	private static void Labels(WireBuilder b, IEnumerable<string> labels)
	{
		foreach (string label in labels)
			_ = b.Label(label);

		_ = b.U8(0);
	}

	/// <summary>Both read what the server sends for a question of this type and write what they read.</summary>
	private async Task CompareAsync(DnsRecordType type, Func<DnsQueryInfo, byte[]> answer)
	{
		_ = Dig();

		await using ScriptedDnsServer server = ScriptedDnsServer.Start(request => DnsServerAction.Reply(answer(request.Query)));

		DnsQueryResult result = await new DnsClient().QueryAsync(
			new DnsQuestion(DnsName.Parse("example.com"), type),
			new DnsQueryOptions { Server = server.Endpoint, AttemptTimeout = TimeSpan.FromSeconds(10) },
			TestContext.CancellationToken);

		Assert.AreEqual(DnsOutcome.Answered, result.Outcome, result.Attempts[0].Detail);

		string output = await DigAsync(server, "+noall", "+answer", "+authority", "+additional", "example.com", $"TYPE{(int)type}");

		AssertSame(Written(result.Response!), DigLines(output), output);
	}

	// ---- the lines that are written for each kind of record ---------------------------------------------------------------------------------------------

	[TestMethod]
	public Task Both_write_an_address_record_in_the_same_way()
		=> CompareAsync(DnsRecordType.A, static query => Records(
			query,
			6,
			static b =>
			{
				_ = b.Answer(1, 300, static r => r.Bytes(192, 0, 2, 1));
				_ = b.Answer(1, 300, static r => r.Bytes(0, 0, 0, 0));
				_ = b.Answer(1, 300, static r => r.Bytes(255, 255, 255, 255));
				_ = b.Answer(1, 300, static r => r.Bytes(10, 20, 30, 40));
				_ = b.Answer(1, 300, static r => r.Bytes(127, 0, 0, 1));
				_ = b.Answer(1, 300, static r => r.Bytes(1, 2, 3, 4));
			}));

	[TestMethod]
	public Task Both_write_every_kind_of_ipv6_address_in_the_same_way()
		=> CompareAsync(DnsRecordType.AAAA, static query =>
		{
			string[] addresses =
			[
				"::", "::1", "2001:db8::1", "2001:db8:0:0:1:0:0:1", "1:0:0:2:0:0:0:3", "1:0:2:0:3:0:4:5", "::ffff:192.0.2.1", "::192.0.2.1", "::1.2.3.4", "64:ff9b::192.0.2.33", "fe80::1",
				"ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff", "0:0:0:0:0:ffff:0:0", "0:0:0:0:0:0:0:2", "1::", "::0.0.0.1", "::ffff:0:0", "2001:0:0:1::1", "1:2:3:4:5:6:7:8", "0:0:0:0:0:0:ffff:ffff",
				"::2:0:0", "5efe::1.2.3.4", "::5efe:1.2.3.4", "0:0:0:0:ffff::1.2.3.4", "::ffff:1.2.3.4", "::1:0", "0:1::", "1:0:0:0:0:0:0:0", "0:0:1:0:0:0:0:1",
			];

			// Many zeros, a few ones, a few other numbers: runs of zeros of every length, ties between them, and runs at the start and at the end.
			Random random = new(20261127);
			List<byte[]> bytes = [.. addresses.Select(static address => IPAddress.Parse(address).GetAddressBytes())];

			for (int n = 0; n < 90; n++)
			{
				int[] words = new int[8];

				for (int w = 0; w < 8; w++)
					words[w] = random.Next(4) switch { 0 => random.Next(65536), 1 => 1, _ => 0 };

				if (n % 10 is 0)
				{
					Array.Fill(words, 0, 0, 5);
					words[5] = 0xFFFF;
				}
				else if (n % 10 is 5)
				{
					Array.Fill(words, 0, 0, 6);
				}

				bytes.Add([.. words.SelectMany(static word => new[] { (byte)(word >> 8), (byte)word })]);
			}

			return Records(query, bytes.Count, b =>
			{
				foreach (byte[] address in bytes)
					_ = b.Answer(28, 60, r => r.Bytes(address));
			});
		});

	[TestMethod]
	public Task Both_write_the_ttl_as_a_number_of_seconds_without_a_sign()
		=> CompareAsync(DnsRecordType.A, static query => Records(
			query,
			6,
			static b =>
			{
				foreach (long ttl in new long[] { 0, 1, 86400, 2147483647, 2147483648, 4294967295 })
					_ = b.Answer(1, ttl, static r => r.Bytes(192, 0, 2, 1));
			}));

	[TestMethod]
	[DataRow(DnsRecordType.NS, 2)]
	[DataRow(DnsRecordType.CNAME, 5)]
	[DataRow(DnsRecordType.PTR, 12)]
	public Task Both_write_every_kind_of_name_in_the_same_way(DnsRecordType type, int code)
		=> CompareAsync(type, query => Records(
			query,
			NameRows.Length,
			b =>
			{
				foreach (string[] row in NameRows)
					_ = b.Record(owner => Labels(owner, row), code, 1, 300, data => Labels(data, row));
			}));

	[TestMethod]
	public Task Both_write_names_that_are_compressed_in_the_same_way()
		=> CompareAsync(DnsRecordType.NS, static query => Records(
			query,
			5,
			static b =>
			{
				// ns1.example.com (a label and the question), ns2 below it (a label and the name inside the first record), and a pointer to a record that is a pointer.
				int first = 0;
				int second = 0;

				_ = b.Answer(2, 300, r =>
				{
					first = r.Position;
					_ = r.Label("ns1").Pointer(12);
				});

				_ = b.Answer(2, 300, r =>
				{
					second = r.Position;
					_ = r.Label("ns2").Pointer(first);
				});

				_ = b.Answer(2, 300, r => r.Label("ns3").Pointer(second));
				_ = b.Record(r => r.Label("www").Pointer(second), 2, 1, 300, r => r.Pointer(first));
				_ = b.Record(r => r.Pointer(first), 2, 1, 300, r => r.Pointer(12));
			}));

	[TestMethod]
	public Task Both_write_a_mail_exchange_and_a_start_of_authority_in_the_same_way()
		=> CompareAsync(DnsRecordType.MX, static query => Records(
			query,
			6,
			static b =>
			{
				_ = b.Answer(15, 300, static r => r.U16(0).Label("mail").Pointer(12));
				_ = b.Answer(15, 300, static r => r.U16(10).U8(0));
				_ = b.Answer(15, 300, static r => r.U16(65535).Label("a.b").Label("example").U8(0));
				_ = b.Answer(6, 300, static r => r.Label("ns1").Pointer(12).Label("host.master").Pointer(12).U32(2020010101).U32(7200).U32(3600).U32(1209600).U32(300));
				_ = b.Answer(6, 0, static r => r.U8(0).U8(0).U32(0).U32(0).U32(0).U32(0).U32(0));
				_ = b.Answer(6, 4294967295, static r => r.Label("p").U8(0).Label("m").U8(0).U32(4294967295).U32(4294967295).U32(4294967295).U32(4294967295).U32(4294967295));
			}));

	[TestMethod]
	public Task Both_write_a_service_record_in_the_same_way()
		=> CompareAsync(DnsRecordType.SRV, static query => Records(
			query,
			3,
			static b =>
			{
				_ = b.Answer(33, 300, static r => r.U16(0).U16(0).U16(0).U8(0));
				_ = b.Answer(33, 300, static r => r.U16(65535).U16(65535).U16(65535).Label("t").Label("example").U8(0));
				_ = b.Answer(33, 300, static r => r.U16(10).U16(60).U16(5060).Label("sip").Pointer(12));
			}));

	[TestMethod]
	public Task Both_write_text_in_the_same_way()
		=> CompareAsync(DnsRecordType.TXT, static query =>
		{
			string[][] rows =
			[
				["hello world"],
				[""],
				["a", "b", "c"],
				["say \"hi\""],
				["back\\slash"],
				["\u0001\u007f\u00e9\u00ff"],
				["semi;colon (paren) @ $ 'quote'"],
				[new string('x', 255)],
				[.. Enumerable.Range(1, 20).Select(static i => $"s{i}")],
				["\u0000"],
				["a\tb"],
				["ends with space "],
				["  "],
				["\\\\"],
				["\"\""],
				["\\\""],
				["ab\u0080\u009f\u00a0cd"],
				["v=spf1 include:_spf.example.com ~all", "second part"],
			];

			return Records(query, rows.Length, b =>
			{
				foreach (string[] row in rows)
					_ = b.Answer(16, 300, r =>
					{
						foreach (string text in row)
							_ = r.Label(text);
					});
			});
		});

	[TestMethod]
	public Task Both_write_a_certification_authority_record_in_the_same_way()
		=> CompareAsync(DnsRecordType.CAA, static query =>
		{
			(int Flags, string Tag, string Value)[] rows =
			[
				(0, "issue", "letsencrypt.org"),
				(128, "issue", ";"),
				(0, "issuewild", "ca.example.net; account=1234"),
				(0, "iodef", "mailto:security@example.com"),
				(0, "issue", string.Empty),
				(0, "issue", "a\"b\\c\u00e9\u0001"),
				(255, "Issue", "x"),
				(0, "tag0", "v"),
			];

			return Records(query, rows.Length, b =>
			{
				foreach ((int flags, string tag, string value) in rows)
					_ = b.Answer(257, 300, r => r.U8(flags).Label(tag).Bytes(System.Text.Encoding.Latin1.GetBytes(value)));
			});
		});

	[TestMethod]
	public Task Both_write_a_secure_shell_fingerprint_in_the_same_way()
		=> CompareAsync(DnsRecordType.SSHFP, static query => Records(
			query,
			5,
			static b =>
			{
				// The lengths are those of the digests, which dig checks (it refuses a message with a fingerprint of the wrong length; the client shows what a server sent).
				_ = b.Answer(44, 300, static r => r.U8(1).U8(1).Bytes([.. Enumerable.Range(1, 20).Select(static i => (byte)(i * 11))]));
				_ = b.Answer(44, 300, static r => r.U8(2).U8(2).Bytes([.. Enumerable.Range(1, 32).Select(static i => (byte)(i * 7))]));
				_ = b.Answer(44, 300, static r => r.U8(3).U8(1).Bytes([.. Enumerable.Range(0, 20).Select(static i => (byte)(255 - i))]));
				_ = b.Answer(44, 300, static r => r.U8(4).U8(2).Bytes([.. Enumerable.Range(0, 32).Select(static i => (byte)(i * 8))]));
				_ = b.Answer(44, 300, static r => r.U8(1).U8(2).Bytes([.. Enumerable.Range(0, 32).Select(static i => (byte)i)]));
			}));

	[TestMethod]
	public Task Both_write_the_data_of_a_type_that_neither_knows_as_bytes()
		=> CompareAsync((DnsRecordType)65280, static query => Records(
			query,
			4,
			static b =>
			{
				_ = b.Record(static r => r.Pointer(12), 65280, 1, 60, static _ => { });
				_ = b.Record(static r => r.Pointer(12), 65280, 1, 60, static r => r.Bytes(0x0A));
				_ = b.Record(static r => r.Pointer(12), 65280, 1, 60, static r => r.Bytes(0x0A, 0x0B, 0x0C));
				_ = b.Record(static r => r.Pointer(12), 65280, 1, 60, static r => r.Bytes([.. Enumerable.Range(0, 100).Select(static i => (byte)i)]));
			}));

	[TestMethod]
	public Task Both_write_the_three_sections_of_an_answer_in_the_same_order()
		=> CompareAsync(DnsRecordType.A, static query => Records(
			query,
			1,
			static b =>
			{
				_ = b.Answer(1, 300, static r => r.Bytes(192, 0, 2, 1));
				_ = b.Record("example.com", 2, 1, 3600, static r => r.Label("ns1").Pointer(12));
				_ = b.Record("example.com", 2, 1, 3600, static r => r.Label("ns2").Pointer(12));
				_ = b.Record("ns1.example.com", 1, 1, 3600, static r => r.Bytes(192, 0, 2, 53));
				_ = b.Record("ns1.example.com", 28, 1, 3600, static r => r.Bytes(IPAddress.Parse("2001:db8::53").GetAddressBytes()));
				_ = b.Record("ns2.example.com", 1, 1, 3600, static r => r.Bytes(192, 0, 2, 54));
			},
			authority: 2,
			additional: 3));

	// ---- which messages can be read -----------------------------------------------------------------------------------------------------------------------

	private static WireBuilder Start(DnsQueryInfo query, int flags = 0x8180, int questions = 1, int answers = 0, int authority = 0, int additional = 0, bool question = true)
	{
		WireBuilder message = new WireBuilder().Header(query.Id, flags, questions, answers, authority, additional);

		return question ? message.Question(query.Name, query.Type) : message;
	}

	private static byte[] Ordinary(DnsQueryInfo query, Action<WireBuilder>? more = null, int answers = 1, int additional = 0)
	{
		WireBuilder message = Start(query, answers: answers, additional: additional).Answer(1, 60, static r => r.Bytes(192, 0, 2, 1));

		more?.Invoke(message);

		return message.ToArray();
	}

	private static byte[] LongOwner(DnsQueryInfo query, int totalLength)
	{
		// Labels of 63 bytes and a last one that makes the name as long as asked, the length byte of each label and the root counted.
		List<string> labels = [];
		int remaining = totalLength - 1;

		while (remaining > 0)
		{
			int label = Math.Min(63, remaining - 1);

			labels.Add(new string('a', label));
			remaining -= label + 1;
		}

		return Start(query, answers: 1).Record(owner => Labels(owner, labels), 1, 1, 60, static r => r.Bytes(192, 0, 2, 1)).ToArray();
	}

	/// <summary>The messages that neither <c>dig</c> nor the client can read, and what the client makes of each (a message that is not an answer to the question is thrown away, and then none comes).</summary>
	private static readonly (string Label, Func<DnsQueryInfo, byte[]> Build, DnsOutcome Ours)[] Unreadable =
	[
		("the question that the header announces is missing", static query => Start(query, question: false).ToArray(), DnsOutcome.TimedOut),
		("two questions are announced and one is there", static query => Start(query, questions: 2, answers: 1).Answer(1, 60, static r => r.Bytes(192, 0, 2, 1)).ToArray(), DnsOutcome.TimedOut),
		("two questions that are the same", static query => Start(query, questions: 2, answers: 1).Question(query.Name, query.Type).Answer(1, 60, static r => r.Bytes(192, 0, 2, 1)).ToArray(), DnsOutcome.TimedOut),
		("an answer is announced and is missing", static query => Start(query, answers: 1).ToArray(), DnsOutcome.Malformed),
		("one answer more than there are is announced", static query => Start(query, answers: 2).Answer(1, 60, static r => r.Bytes(192, 0, 2, 1)).ToArray(), DnsOutcome.Malformed),
		("a name that points to itself", static query => Start(query, answers: 1).Record(static r => r.Pointer(r.Position), 1, 1, 60, static r => r.Bytes(192, 0, 2, 1)).ToArray(), DnsOutcome.Malformed),
		("two names that point to each other", static query =>
		{
			WireBuilder message = Start(query, answers: 2);
			int first = message.Position;

			// Each record is 2 + 10 + 4 bytes long.
			return message
				.Record(r => r.Pointer(first + 16), 1, 1, 60, static r => r.Bytes(192, 0, 2, 1))
				.Record(r => r.Pointer(first), 1, 1, 60, static r => r.Bytes(192, 0, 2, 2))
				.ToArray();
		}, DnsOutcome.Malformed),
		("a pointer past the end of the message", static query => Start(query, answers: 1).Record(static r => r.Pointer(0x3FFF), 1, 1, 60, static r => r.Bytes(192, 0, 2, 1)).ToArray(), DnsOutcome.Malformed),
		("a label of the reserved type 01", static query => Start(query, answers: 1).Record(static r => r.U8(0x41).U8(1).U8(0), 1, 1, 60, static r => r.Bytes(192, 0, 2, 1)).ToArray(), DnsOutcome.Malformed),
		("a label of the reserved type 10", static query => Start(query, answers: 1).Record(static r => r.U8(0x81).U8(1).U8(0), 1, 1, 60, static r => r.Bytes(192, 0, 2, 1)).ToArray(), DnsOutcome.Malformed),
		("a name of 256 bytes", static query => LongOwner(query, 256), DnsOutcome.Malformed),
		("a name of 257 bytes", static query => LongOwner(query, 257), DnsOutcome.Malformed),
		("two records of EDNS", static query => Ordinary(query, static b => b.Opt(1232).Opt(1232), additional: 2), DnsOutcome.Malformed),
		("a record of EDNS among the answers", static query => Start(query, answers: 2).Answer(1, 60, static r => r.Bytes(192, 0, 2, 1)).Opt(1232).ToArray(), DnsOutcome.Malformed),
		("a record of EDNS that has a name for owner", static query => Ordinary(query, static b => b.Record(static r => r.Pointer(12), 41, 1232, 0, static _ => { }), additional: 1), DnsOutcome.Malformed),
		("a record of EDNS with an option that is cut off", static query => Ordinary(query, static b => b.Opt(1232, options: static r => r.U16(65001).U16(8).Bytes(1, 2)), additional: 1), DnsOutcome.Malformed),
	];

	private static readonly (string Label, Func<DnsQueryInfo, byte[]> Build)[] Readable =
	[
		("an ordinary answer", static query => Ordinary(query)),
		("a name of 255 bytes", static query => LongOwner(query, 255)),
		("a chain of pointers", static query => Start(query, answers: 3)
			.Record(static r => r.Pointer(12), 5, 1, 60, static r => r.Label("a").Pointer(12))
			.Record(static r => r.Label("a").Pointer(12), 5, 1, 60, static r => r.Label("b").Pointer(12))
			.Record(static r => r.Label("b").Label("a").Pointer(12), 1, 1, 60, static r => r.Bytes(192, 0, 2, 1))
			.ToArray()),
		("a record of EDNS among the additional records", static query => Ordinary(query, static b => b.Opt(1232), additional: 1)),
		("a record of EDNS with an extended code", static query => Ordinary(query, static b => b.Opt(1232, extendedCode: 1), additional: 1)),
		("a record of EDNS with an option", static query => Ordinary(query, static b => b.Opt(1232, options: static r => r.U16(65001).U16(2).Bytes(1, 2)), additional: 1)),
		("the flags that a server sets", static query => Start(query, flags: 0x85A0, answers: 1).Answer(1, 60, static r => r.Bytes(192, 0, 2, 1)).ToArray()),
		("a name and an address after it", static query => Start(query, answers: 2)
			.Answer(5, 60, static r => r.Label("www").Pointer(12))
			.Record("www.example.com", 1, 1, 60, static r => r.Bytes(192, 0, 2, 1))
			.ToArray()),
		("authority and additional records", static query => Start(query, answers: 1, authority: 1, additional: 1)
			.Answer(1, 60, static r => r.Bytes(192, 0, 2, 1))
			.Answer(2, 60, static r => r.Label("ns").Pointer(12))
			.Record("ns.example.com", 1, 1, 60, static r => r.Bytes(192, 0, 2, 53))
			.ToArray()),
	];

	private async Task<(DnsOutcome Ours, string Dig)> JudgeAsync(Func<DnsQueryInfo, byte[]> build, TimeSpan limit)
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(request => DnsServerAction.Reply(build(request.Query)));

		DnsQueryResult result = await new DnsClient().QueryAsync(
			new DnsQuestion(DnsName.Parse("example.com"), DnsRecordType.A),
			new DnsQueryOptions { Server = server.Endpoint, Attempts = 1, AttemptTimeout = limit, UseEdns = false },
			TestContext.CancellationToken);

		string output = await DigAsync(server, "+noall", "+answer", "example.com", "A");

		return (result.Outcome, output);
	}

	private static bool DigRefused(string output)
		=> output.Contains("malformed", StringComparison.OrdinalIgnoreCase) || output.Contains("bad packet", StringComparison.OrdinalIgnoreCase);

	[TestMethod]
	public async Task Both_refuse_each_message_that_cannot_be_read()
	{
		_ = Dig();

		List<string> failures = [];

		foreach ((string label, Func<DnsQueryInfo, byte[]> build, DnsOutcome expected) in Unreadable)
		{
			(DnsOutcome ours, string dig) = await JudgeAsync(build, expected is DnsOutcome.TimedOut ? Short : Patient);

			if (ours != expected)
				failures.Add($"{label}: the client said {ours}, not {expected}.");

			if (!DigRefused(dig))
				failures.Add($"{label}: dig did not refuse it. It said: {dig}");
		}

		Assert.IsEmpty(failures, string.Join(Environment.NewLine, failures));
	}

	[TestMethod]
	public async Task Both_read_each_message_that_is_well_formed_and_find_the_address_in_it()
	{
		_ = Dig();

		List<string> failures = [];

		foreach ((string label, Func<DnsQueryInfo, byte[]> build) in Readable)
		{
			(DnsOutcome ours, string dig) = await JudgeAsync(build, Patient);

			if (ours is not DnsOutcome.Answered)
				failures.Add($"{label}: the client said {ours}.");

			if (DigRefused(dig) || !dig.Contains("192.0.2.1", StringComparison.Ordinal))
				failures.Add($"{label}: dig did not read it. It said: {dig}");
		}

		Assert.IsEmpty(failures, string.Join(Environment.NewLine, failures));
	}

	// ---- the question that is asked ---------------------------------------------------------------------------------------------------------------------

	/// <summary>Dig and the client ask the same server, which writes down what each of them sent.</summary>
	private async Task<(DnsQueryInfo Dig, DnsQueryInfo Ours)> AskBothAsync(string[] digArguments, DnsQuestion question, DnsQueryOptions? options = null)
	{
		_ = Dig();

		await using ScriptedDnsServer server = ScriptedDnsServer.Start(static request => DnsServerAction.Reply(request.Query.ReplyCode(0)));

		_ = await DigAsync(server, digArguments);
		_ = await new DnsClient().QueryAsync(question, (options ?? new DnsQueryOptions()) with { Server = server.Endpoint, AttemptTimeout = TimeSpan.FromSeconds(10) }, TestContext.CancellationToken);

		IReadOnlyList<DnsServerRequest> seen = server.Requests;

		Assert.HasCount(2, seen, "dig asked once and the client asked once.");

		return (seen[0].Query, seen[1].Query);
	}

	[TestMethod]
	[DataRow("example.com")]
	[DataRow("a.b.c.d.example.org")]
	[DataRow("_sip._tcp.example.com")]
	[DataRow("xn--bcher-kva.example")]
	[DataRow("x")]
	[DataRow(".")]
	[DataRow("1.0.0.127.in-addr.arpa")]
	public async Task Both_write_the_name_of_the_question_in_the_same_way(string name)
	{
		(DnsQueryInfo dig, DnsQueryInfo ours) = await AskBothAsync([name, "TYPE1"], new DnsQuestion(DnsName.Parse(name), DnsRecordType.A));

		Assert.AreEqual(dig.Name, ours.Name);
		Assert.AreEqual(dig.Type, ours.Type);
		Assert.AreEqual(dig.Class, ours.Class);
	}

	[TestMethod]
	public async Task Both_write_a_name_of_the_longest_length_in_the_same_way()
	{
		string name = string.Join('.', new string('a', 63), new string('b', 63), new string('c', 63), new string('d', 61));

		(DnsQueryInfo dig, DnsQueryInfo ours) = await AskBothAsync([name, "TYPE1"], new DnsQuestion(DnsName.Parse(name), DnsRecordType.A));

		Assert.AreEqual(dig.Name, ours.Name);
		Assert.AreEqual(name + ".", ours.Name);
	}

	[TestMethod]
	public async Task Both_write_the_code_of_every_type_that_can_be_asked_in_the_same_way()
	{
		_ = Dig();

		List<string> failures = [];

		foreach (DnsRecordType type in Enum.GetValues<DnsRecordType>().Where(static type => DnsRecordTypes.CanBeAsked(type, out _)))
		{
			// dig is given the number: a mnemonic that a version of dig does not know (SVCB, HTTPS) is not what is being tested.
			(DnsQueryInfo dig, DnsQueryInfo ours) = await AskBothAsync(["example.com", $"TYPE{(int)type}"], new DnsQuestion(DnsName.Parse("example.com"), type));

			if (dig.Type != ours.Type || ours.Type != (int)type)
				failures.Add($"{type}: dig sent {dig.Type}, the client sent {ours.Type}, and the type is {(int)type}.");
		}

		Assert.IsEmpty(failures, string.Join(Environment.NewLine, failures));
	}

	[TestMethod]
	public async Task Dig_means_by_the_name_of_each_type_that_the_client_knows_what_the_client_means()
	{
		_ = Dig();

		List<string> failures = [];

		foreach (DnsRecordType type in Enum.GetValues<DnsRecordType>().Where(static type => DnsRecordTypes.CanBeAsked(type, out _) && type is not (DnsRecordType.SVCB or DnsRecordType.HTTPS)))
		{
			string name = DnsRecordTypes.Name(type);

			Assert.IsTrue(DnsRecordTypes.TryParse(name, out DnsRecordType parsed) && parsed == type, $"The client does not read its own name for {type}.");

			(DnsQueryInfo dig, _) = await AskBothAsync(["example.com", name], new DnsQuestion(DnsName.Parse("example.com"), type));

			if (dig.Type != (int)type)
				failures.Add($"dig takes {name} for {dig.Type}, and the client for {(int)type}.");
		}

		Assert.IsEmpty(failures, string.Join(Environment.NewLine, failures));
	}

	[TestMethod]
	public async Task Both_set_the_flags_and_the_record_of_edns_as_the_options_say()
	{
		_ = Dig();

		(string Label, string[] Dig, DnsQueryOptions Ours)[] rows =
		[
			("defaults", [], new DnsQueryOptions()),
			("no recursion", ["+norecurse"], new DnsQueryOptions { RecursionDesired = false }),
			("checking disabled", ["+cdflag"], new DnsQueryOptions { CheckingDisabled = true }),
			("a signature is wanted", ["+dnssec"], new DnsQueryOptions { DnssecOk = true }),
			("a size of datagram", ["+bufsize=1400"], new DnsQueryOptions { UdpPayloadSize = 1400 }),
			("no edns", ["+noedns"], new DnsQueryOptions { UseEdns = false }),
			("all of them", ["+norecurse", "+cdflag", "+dnssec", "+bufsize=2048"], new DnsQueryOptions { RecursionDesired = false, CheckingDisabled = true, DnssecOk = true, UdpPayloadSize = 2048 }),
		];

		List<string> failures = [];

		foreach ((string label, string[] digOptions, DnsQueryOptions options) in rows)
		{
			(DnsQueryInfo dig, DnsQueryInfo ours) = await AskBothAsync([.. digOptions, "example.com", "TYPE1"], new DnsQuestion(DnsName.Parse("example.com"), DnsRecordType.A), options);

			if (dig.RecursionDesired != ours.RecursionDesired)
				failures.Add($"{label}: recursion desired is {dig.RecursionDesired} for dig and {ours.RecursionDesired} for the client.");

			if (dig.CheckingDisabled != ours.CheckingDisabled)
				failures.Add($"{label}: checking disabled is {dig.CheckingDisabled} for dig and {ours.CheckingDisabled} for the client.");

			if (dig.DnssecOk != ours.DnssecOk)
				failures.Add($"{label}: the signature bit is {dig.DnssecOk} for dig and {ours.DnssecOk} for the client.");

			if (dig.EdnsPayloadSize.HasValue != ours.EdnsPayloadSize.HasValue)
				failures.Add($"{label}: the record of EDNS is there for {(dig.EdnsPayloadSize.HasValue ? "dig" : "the client")} and not for the other.");

			if (options.UdpPayloadSize != 1232 && dig.EdnsPayloadSize != ours.EdnsPayloadSize)
				failures.Add($"{label}: the size of datagram is {dig.EdnsPayloadSize} for dig and {ours.EdnsPayloadSize} for the client.");

			if (dig.AdditionalCount != ours.AdditionalCount)
				failures.Add($"{label}: {dig.AdditionalCount} additional records for dig and {ours.AdditionalCount} for the client.");
		}

		Assert.IsEmpty(failures, string.Join(Environment.NewLine, failures));
	}

	[TestMethod]
	[DataRow("192.0.2.10")]
	[DataRow("0.0.0.0")]
	[DataRow("255.255.255.255")]
	[DataRow("127.0.0.1")]
	[DataRow("::1")]
	[DataRow("::")]
	[DataRow("2001:db8::1")]
	[DataRow("4321:0:1:2:3:4:567:89ab")]
	[DataRow("ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff")]
	[DataRow("::ffff:192.0.2.1")]
	[DataRow("64:ff9b::192.0.2.33")]
	public async Task Both_ask_for_the_name_of_an_address_in_the_same_way(string address)
	{
		(DnsQueryInfo dig, DnsQueryInfo ours) = await AskBothAsync(["-x", address], DnsQuestion.Reverse(IPAddress.Parse(address)));

		Assert.AreEqual(dig.Name, ours.Name);
		Assert.AreEqual(12, ours.Type);
		Assert.AreEqual(dig.Type, ours.Type);
	}
}
