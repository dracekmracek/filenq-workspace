// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Terminal.Bridge;

namespace FilenQ.Terminal.Tests.Bridge;

/// <summary>
/// The page is code in a browser control that shows what servers print, so what it posts is untrusted: the reader accepts exactly the messages of the
/// protocol and nothing else, and says why it refused (never with a part of the message).
/// </summary>
[TestClass]
public sealed class PageMessageReaderTests
{
	private static PageMessage Read(string json)
	{
		bool accepted = PageMessageReader.TryRead(json, out PageMessage? message, out MessageProblem problem);

		Assert.IsTrue(accepted, $"was refused as {problem}: {json}");
		Assert.IsNotNull(message);

		return message;
	}

	private static string Refuse(string json)
	{
		bool accepted = PageMessageReader.TryRead(json, out PageMessage? message, out MessageProblem problem);

		Assert.IsFalse(accepted, $"was accepted: {json}");
		Assert.IsNull(message);

		return problem.ToString();
	}

	[TestMethod]
	public void A_ready_message_carries_the_version_and_the_size_of_the_page()
		=> Assert.AreEqual(new ReadyMessage(1, new TerminalSize(120, 40)), Read("""{"t":"ready","v":1,"cols":120,"rows":40}"""));

	[TestMethod]
	public void Typed_text_is_read_as_it_is_with_every_escape_decoded()
	{
		Assert.AreEqual(new InputMessage("ls\r"), Read("""{"t":"input","d":"ls\r"}"""));
		Assert.AreEqual(new InputMessage("a\nb\t\"q\"\\ \u00e9 \U0001F600"), Read("""{"t":"input","d":"a\nb\t\"q\"\\ \u00e9 \ud83d\ude00"}"""));
	}

	[TestMethod]
	public void The_sequences_of_keys_are_not_cleaned_because_a_terminal_has_to_send_them()
	{
		Assert.AreEqual(new InputMessage("\u001b[A"), Read("""{"t":"input","d":"\u001b[A"}"""));
		Assert.AreEqual(new InputMessage("\u0003"), Read("""{"t":"input","d":"\u0003"}"""));
	}

	[TestMethod]
	public void Binary_input_is_standard_base64_and_comes_out_as_the_bytes()
	{
		BinaryInputMessage message = (BinaryInputMessage)Read("""{"t":"binary","d":"AAEC/f7/"}""");

		CollectionAssert.AreEqual(new byte[] { 0, 1, 2, 0xFD, 0xFE, 0xFF }, message.Bytes);
	}

	[TestMethod]
	public void An_acknowledgement_names_the_piece_of_output_that_was_drawn()
		=> Assert.AreEqual(new AckMessage(42), Read("""{"t":"ack","s":42}"""));

	[TestMethod]
	public void A_size_message_carries_the_new_size_of_the_window()
		=> Assert.AreEqual(new SizeMessage(new TerminalSize(100, 30)), Read("""{"t":"size","cols":100,"rows":30}"""));

	[TestMethod]
	public void A_title_is_read_as_untrusted_text_and_may_be_empty()
	{
		Assert.AreEqual(new TitleMessage("user@host: ~"), Read("""{"t":"title","d":"user@host: ~"}"""));
		Assert.AreEqual(new TitleMessage(string.Empty), Read("""{"t":"title","d":""}"""));
	}

	[TestMethod]
	public void A_link_carries_the_address_that_was_clicked()
		=> Assert.AreEqual(new LinkMessage("https://example.org/a?b=c"), Read("""{"t":"link","u":"https://example.org/a?b=c"}"""));

	[TestMethod]
	public void A_paste_carries_the_text_and_whether_the_program_asked_for_bracketed_paste()
	{
		Assert.AreEqual(new PasteMessage("one\ntwo", true), Read("""{"t":"paste","d":"one\ntwo","b":true}"""));
		Assert.AreEqual(new PasteMessage("x", false), Read("""{"t":"paste","d":"x","b":false}"""));
	}

	[TestMethod]
	public void Properties_may_come_in_any_order_and_white_space_is_allowed_between_the_tokens()
	{
		Assert.AreEqual(new ReadyMessage(1, new TerminalSize(80, 24)), Read("""{"cols":80,"rows":24,"v":1,"t":"ready"}"""));
		Assert.AreEqual(new AckMessage(7), Read(" \r\n\t{ \"t\" : \"ack\" ,\n \"s\" : 7 }\r\n "));
	}

	[TestMethod]
	public void A_property_name_with_an_escape_is_the_property_it_spells()
		=> Assert.AreEqual(new AckMessage(1), Read("""{"\u0074":"ack","s":1}"""));

	[TestMethod]
	public void Messages_at_the_edge_of_every_limit_are_accepted()
	{
		Assert.AreEqual(new SizeMessage(new TerminalSize(TerminalSize.MinColumns, TerminalSize.MinRows)), Read("""{"t":"size","cols":2,"rows":1}"""));
		Assert.AreEqual(new SizeMessage(new TerminalSize(TerminalSize.MaxColumns, TerminalSize.MaxRows)), Read("""{"t":"size","cols":1000,"rows":500}"""));
		Assert.AreEqual(new ReadyMessage(0, TerminalSize.Default), Read("""{"t":"ready","v":0,"cols":80,"rows":24}"""));
		Assert.AreEqual(new ReadyMessage(1000, TerminalSize.Default), Read("""{"t":"ready","v":1000,"cols":80,"rows":24}"""));
		Assert.AreEqual(new AckMessage(long.MaxValue), Read($$"""{"t":"ack","s":{{long.MaxValue}}}"""));

		Assert.AreEqual(BridgeLimits.MaxInputChars, ((InputMessage)Read(Page.Input(new string('a', BridgeLimits.MaxInputChars)))).Text.Length);
		Assert.AreEqual(BridgeLimits.MaxTitleChars, ((TitleMessage)Read(Page.Title(new string('t', BridgeLimits.MaxTitleChars)))).Text.Length);
		Assert.AreEqual(BridgeLimits.MaxLinkChars, ((LinkMessage)Read(Page.Link("https://e.org/" + new string('p', BridgeLimits.MaxLinkChars - 14)))).Url.Length);
		Assert.AreEqual(BridgeLimits.MaxBinaryBytes, ((BinaryInputMessage)Read(Page.Binary(new byte[BridgeLimits.MaxBinaryBytes]))).Bytes.Length);
	}

	[TestMethod]
	public void A_large_paste_is_read_whole_because_what_is_too_large_for_a_program_is_for_the_host_to_report()
		=> Assert.AreEqual(1_500_000, ((PasteMessage)Read(Page.Paste(new string('p', 1_500_000)))).Text.Length);

	[TestMethod]
	public void A_message_beyond_the_limit_is_refused_before_anything_is_parsed()
	{
		Assert.AreEqual(nameof(MessageProblem.TooLong), Refuse(new string(' ', BridgeLimits.MaxMessageChars + 1)));
		Assert.AreEqual(nameof(MessageProblem.NotJson), Refuse(new string(' ', BridgeLimits.MaxMessageChars)), "the limit itself is not beyond the limit");
	}

	[TestMethod]
	[DataRow("")]
	[DataRow("   ")]
	[DataRow("abc")]
	[DataRow("{")]
	[DataRow("}")]
	[DataRow("""{"t":"ack","s":1""")]
	[DataRow("""{"t":"ack","s":1}}""")]
	[DataRow("""{"t":"ack","s":1} x""")]
	[DataRow("""{"t":"ack","s":1}{"t":"ack","s":1}""")]
	[DataRow("""{"t":"ack","s":1},""")]
	[DataRow("""{"t":"ack","s":1,}""")]
	[DataRow("""{"t":"ack",,"s":1}""")]
	[DataRow("""{'t':'ack','s':1}""")]
	[DataRow("""{t:"ack",s:1}""")]
	[DataRow("""{"t":"ack"/* c */,"s":1}""")]
	[DataRow("""// c{"t":"ack","s":1}""")]
	[DataRow("""{"t":"ack","s":1}// c""")]
	[DataRow("""{"t":"ack" "s":1}""")]
	[DataRow("""{"t":"ack","s"}""")]
	[DataRow("""{"t":"ack","s":}""")]
	[DataRow("""{"t":"ack","s":01}""")]
	[DataRow("""{"t":"ack","s":+1}""")]
	[DataRow("""{"t":"ack","s":NaN}""")]
	[DataRow("""{"t":"input","d":"abc}""")]
	[DataRow("""{"t":"input","d":"bad \q escape"}""")]
	[DataRow("{\"t\":\"input\",\"d\":\"raw\u0001control\"}")]
	[DataRow("""{"t":"input","d":["a"]}""")]
	[DataRow("""{"t":"input","d":{"x":"a"}}""")]
	[DataRow("""{"t":"ack","s":[1]}""")]
	[DataRow("""{"t":"ack","s":{"n":1}}""")]
	[DataRow("""{"t":["input"]}""")]
	public void Text_that_is_not_one_object_of_valid_JSON_is_refused_as_not_JSON(string json)
		=> Assert.AreEqual(nameof(MessageProblem.NotJson), Refuse(json));

	[TestMethod]
	[DataRow("1")]
	[DataRow("\"ack\"")]
	[DataRow("null")]
	[DataRow("true")]
	[DataRow("[]")]
	[DataRow("""[{"t":"ack","s":1}]""")]
	public void A_value_that_is_not_an_object_is_refused(string json)
		=> Assert.AreEqual(nameof(MessageProblem.NotAnObject), Refuse(json));

	[TestMethod]
	[DataRow("{}")]
	[DataRow("""{"d":"x"}""")]
	[DataRow("""{"s":1}""")]
	public void A_message_without_a_type_is_refused(string json)
		=> Assert.AreEqual(nameof(MessageProblem.MissingType), Refuse(json));

	[TestMethod]
	[DataRow("""{"t":""}""")]
	[DataRow("""{"t":"exec"}""")]
	[DataRow("""{"t":"INPUT","d":"x"}""")]
	[DataRow("""{"t":"input ","d":"x"}""")]
	[DataRow("""{"t":"output","s":1,"d":"x"}""")]
	[DataRow("""{"t":"end"}""")]
	public void A_type_that_the_page_may_not_send_is_refused_even_when_the_host_has_it(string json)
		=> Assert.AreEqual(nameof(MessageProblem.UnknownType), Refuse(json));

	[TestMethod]
	[DataRow("""{"t":"ack","s":1,"x":1}""")]
	[DataRow("""{"T":"ack","s":1}""")]
	[DataRow("""{"t":"ack","S":1}""")]
	[DataRow("""{"t":"ack","s":1,"":1}""")]
	[DataRow("""{"t":"ack","s":1,"__proto__":{}}""")]
	[DataRow("""{"t":"ack","s":1,"r":"x"}""")]
	[DataRow("""{"t":"ack","s":1,"c":1}""")]
	public void A_property_that_no_message_has_is_refused(string json)
		=> Assert.AreEqual(nameof(MessageProblem.UnknownProperty), Refuse(json));

	[TestMethod]
	[DataRow("""{"t":"ack","s":1,"d":"x"}""")]
	[DataRow("""{"t":"ack","s":1,"cols":80}""")]
	[DataRow("""{"t":"input","d":"x","s":1}""")]
	[DataRow("""{"t":"input","d":"x","b":true}""")]
	[DataRow("""{"t":"size","cols":80,"rows":24,"v":1}""")]
	[DataRow("""{"t":"size","cols":80,"rows":24,"d":"x"}""")]
	[DataRow("""{"t":"ready","v":1,"cols":80,"rows":24,"d":"x"}""")]
	[DataRow("""{"t":"title","d":"x","u":"https://example.org/"}""")]
	[DataRow("""{"t":"link","u":"https://example.org/","d":"x"}""")]
	[DataRow("""{"t":"paste","d":"x","b":false,"s":1}""")]
	[DataRow("""{"t":"binary","d":"AAEC","b":true}""")]
	public void A_property_of_another_kind_of_message_is_refused(string json)
		=> Assert.AreEqual(nameof(MessageProblem.UnexpectedProperty), Refuse(json));

	[TestMethod]
	[DataRow("""{"t":"ack","t":"ack","s":1}""")]
	[DataRow("""{"t":"ack","s":1,"s":2}""")]
	[DataRow("""{"t":"ack","s":1,"\u0073":2}""")]
	[DataRow("""{"t":"input","d":"a","d":"b"}""")]
	[DataRow("""{"t":"paste","d":"a","b":true,"b":false}""")]
	[DataRow("""{"t":"input","t":"title","d":"a"}""")]
	public void A_property_given_twice_is_refused_whatever_its_values(string json)
		=> Assert.AreEqual(nameof(MessageProblem.DuplicateProperty), Refuse(json));

	[TestMethod]
	[DataRow("""{"t":"ack"}""")]
	[DataRow("""{"t":"input"}""")]
	[DataRow("""{"t":"binary"}""")]
	[DataRow("""{"t":"title"}""")]
	[DataRow("""{"t":"link"}""")]
	[DataRow("""{"t":"size","cols":80}""")]
	[DataRow("""{"t":"size","rows":24}""")]
	[DataRow("""{"t":"paste","d":"x"}""")]
	[DataRow("""{"t":"paste","b":true}""")]
	[DataRow("""{"t":"ready","cols":80,"rows":24}""")]
	[DataRow("""{"t":"ready","v":1,"rows":24}""")]
	[DataRow("""{"t":"ready","v":1,"cols":80}""")]
	public void A_message_without_a_property_that_its_kind_needs_is_refused(string json)
		=> Assert.AreEqual(nameof(MessageProblem.MissingProperty), Refuse(json));

	[TestMethod]
	[DataRow("""{"t":"ack","s":"1"}""")]
	[DataRow("""{"t":"ack","s":1.5}""")]
	[DataRow("""{"t":"ack","s":1.0}""")]
	[DataRow("""{"t":"ack","s":1e2}""")]
	[DataRow("""{"t":"ack","s":1E0}""")]
	[DataRow("""{"t":"ack","s":99999999999999999999}""")]
	[DataRow("""{"t":"ack","s":null}""")]
	[DataRow("""{"t":"ack","s":true}""")]
	[DataRow("""{"t":"size","cols":80.5,"rows":24}""")]
	[DataRow("""{"t":"size","cols":"80","rows":24}""")]
	[DataRow("""{"t":"size","cols":null,"rows":24}""")]
	[DataRow("""{"t":"ready","v":"1","cols":80,"rows":24}""")]
	[DataRow("""{"t":"input","d":1}""")]
	[DataRow("""{"t":"input","d":null}""")]
	[DataRow("""{"t":"input","d":true}""")]
	[DataRow("""{"t":5}""")]
	[DataRow("""{"t":null}""")]
	[DataRow("""{"t":"paste","d":"x","b":"true"}""")]
	[DataRow("""{"t":"paste","d":"x","b":1}""")]
	[DataRow("""{"t":"paste","d":"x","b":null}""")]
	[DataRow("""{"t":"link","u":5}""")]
	public void A_value_of_the_wrong_kind_is_refused_and_so_is_an_integer_that_is_written_as_anything_else(string json)
		=> Assert.AreEqual(nameof(MessageProblem.WrongType), Refuse(json));

	[TestMethod]
	[DataRow("""{"t":"ack","s":0}""")]
	[DataRow("""{"t":"ack","s":-1}""")]
	[DataRow("""{"t":"size","cols":1,"rows":24}""")]
	[DataRow("""{"t":"size","cols":1001,"rows":24}""")]
	[DataRow("""{"t":"size","cols":80,"rows":0}""")]
	[DataRow("""{"t":"size","cols":80,"rows":501}""")]
	[DataRow("""{"t":"size","cols":-80,"rows":24}""")]
	[DataRow("""{"t":"size","cols":9223372036854775807,"rows":24}""")]
	[DataRow("""{"t":"size","cols":80,"rows":-9223372036854775808}""")]
	[DataRow("""{"t":"size","cols":4294967376,"rows":24}""")]
	[DataRow("""{"t":"ready","v":-1,"cols":80,"rows":24}""")]
	[DataRow("""{"t":"ready","v":1001,"cols":80,"rows":24}""")]
	[DataRow("""{"t":"ready","v":4294967297,"cols":80,"rows":24}""")]
	[DataRow("""{"t":"ready","v":1,"cols":0,"rows":24}""")]
	[DataRow("""{"t":"input","d":""}""")]
	[DataRow("""{"t":"binary","d":""}""")]
	[DataRow("""{"t":"link","u":""}""")]
	[DataRow("""{"t":"paste","d":"","b":false}""")]
	public void A_number_or_a_text_outside_its_limits_is_refused(string json)
		=> Assert.AreEqual(nameof(MessageProblem.OutOfRange), Refuse(json));

	[TestMethod]
	public void A_text_one_character_beyond_its_limit_is_refused()
	{
		Assert.AreEqual(nameof(MessageProblem.OutOfRange), Refuse(Page.Input(new string('a', BridgeLimits.MaxInputChars + 1))));
		Assert.AreEqual(nameof(MessageProblem.OutOfRange), Refuse(Page.Title(new string('t', BridgeLimits.MaxTitleChars + 1))));
		Assert.AreEqual(nameof(MessageProblem.OutOfRange), Refuse(Page.Link("https://e.org/" + new string('p', BridgeLimits.MaxLinkChars - 13))));
		Assert.AreEqual(nameof(MessageProblem.OutOfRange), Refuse(Page.Binary(new byte[BridgeLimits.MaxBinaryBytes + 1])));
	}

	[TestMethod]
	[DataRow("""{"t":"input","d":"\ud800"}""")]
	[DataRow("""{"t":"input","d":"\udc00"}""")]
	[DataRow("""{"t":"input","d":"a\ud83dz"}""")]
	[DataRow("""{"t":"title","d":"\udfff"}""")]
	[DataRow("""{"t":"link","u":"https://e.org/\ud800"}""")]
	[DataRow("""{"t":"paste","d":"\udc00\ud800","b":false}""")]
	public void A_text_with_a_surrogate_that_has_no_partner_is_refused_because_it_cannot_be_encoded(string json)
		=> Assert.AreEqual(nameof(MessageProblem.InvalidText), Refuse(json));

	[TestMethod]
	[DataRow("!!!!")]
	[DataRow("AAEC AwQ=")]
	[DataRow("AAE")]
	[DataRow("AAE=\n")]
	[DataRow("AA==AA==")]
	[DataRow("=AAA")]
	[DataRow("AAE-")]
	[DataRow("AA_A")]
	[DataRow("\u00c4\u00c4\u00c4\u00c4")]
	public void Binary_input_that_is_not_strict_base64_is_refused(string data)
	{
		string json = $$"""{"t":"binary","d":{{Page.Quote(data)}}}""";

		Assert.AreEqual(nameof(MessageProblem.InvalidText), Refuse(json));
	}

	[TestMethod]
	public void Anything_the_reader_is_given_ends_in_an_answer_and_never_in_an_exception()
	{
		string[] samples =
		[
			Page.Ready(),
			Page.Input("hello \u001b[A"),
			Page.Binary(1, 2, 3, 250),
			Page.Ack(5),
			Page.Size(100, 30),
			Page.Title("a title"),
			Page.Link("https://example.org/x"),
			Page.Paste("one\ntwo", true),
		];

		Random random = new(20260521);
		int accepted = 0;

		for (int round = 0; round < 20_000; round++)
		{
			char[] text = samples[random.Next(samples.Length)].ToCharArray();

			switch (random.Next(4))
			{
				case 0:
					text[random.Next(text.Length)] = (char)random.Next(0x20, 0x7F);
					break;

				case 1:
					text[random.Next(text.Length)] = (char)random.Next(0, 0xFFFF);
					break;

				case 2:
					text = text[..random.Next(text.Length)];
					break;

				default:
					text = [.. text, .. samples[random.Next(samples.Length)]];
					break;
			}

			if (PageMessageReader.TryRead(new string(text), out PageMessage? message, out _))
			{
				accepted++;

				Assert.IsNotNull(message);
			}
		}

		Assert.IsGreaterThan(0, accepted, "some mutations leave a valid message, or the test checks nothing");
	}

	[TestMethod]
	public void A_null_text_is_a_programming_error_and_not_a_message()
		=> Assert.ThrowsExactly<ArgumentNullException>(() => PageMessageReader.TryRead(null!, out _, out _));
}
