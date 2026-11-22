// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text.Json;
using FilenQ.Terminal.Bridge;

namespace FilenQ.Terminal.Tests.Bridge;

/// <summary>
/// What a server prints is written into a message for the page: whatever it prints must stay inside one string of one message, however many quotes,
/// backslashes, control characters or lookalikes of the message's own structure it holds.
/// </summary>
[TestClass]
public sealed class HostMessageWriterTests
{
	private static string DecodeOutput(string message, long expectedSequence)
	{
		using JsonDocument document = JsonDocument.Parse(message);
		JsonElement root = document.RootElement;

		Assert.AreEqual(JsonValueKind.Object, root.ValueKind);
		Assert.AreEqual(3, root.EnumerateObject().Count(), "type, sequence and data, and nothing else");
		Assert.AreEqual("output", root.GetProperty("t").GetString());
		Assert.AreEqual(expectedSequence, root.GetProperty("s").GetInt64());

		return root.GetProperty("d").GetString()!;
	}

	[TestMethod]
	public void A_piece_of_output_is_one_object_with_its_number_and_its_text()
		=> Assert.AreEqual("""{"t":"output","s":1,"d":"hello"}""", HostMessageWriter.Output(1, "hello"));

	[TestMethod]
	public void The_number_of_the_piece_is_written_whole()
		=> Assert.AreEqual($$"""{"t":"output","s":{{long.MaxValue}},"d":""}""", HostMessageWriter.Output(long.MaxValue, string.Empty));

	[TestMethod]
	[DataRow("plain text")]
	[DataRow("")]
	[DataRow("quote \" and backslash \\ and slash /")]
	[DataRow("\u001b[1;31mred\u001b[0m \u0007 \u0000 \u007f \u0008\t\r\n")]
	[DataRow("\u0080 \u009b31m")]
	[DataRow("</script><!-- & ' < > +")]
	[DataRow("\u00e9 \u20ac \u4e2d\u6587 \u0645\u0631\u062d\u0628\u0627")]
	[DataRow("emoji \U0001F600 \U0001F1E8\U0001F1FF")]
	[DataRow("\u2028 \u2029 \ufeff \u200b \u00a0 \u202e")]
	[DataRow("\ufffd \uffff \ufffe")]
	[DataRow("\",\"t\":\"end\",\"r\":\"failed\",\"c\":null,\"x\":\"")]
	[DataRow("\"}{\"t\":\"output\",\"s\":99,\"d\":\"injected")]
	[DataRow("\\\",\\\"t\\\":\\\"end")]
	public void Whatever_is_printed_comes_out_of_the_message_as_the_same_text(string text)
	{
		string message = HostMessageWriter.Output(7, text);

		Assert.AreEqual(text, DecodeOutput(message, 7));
		Assert.IsFalse(message.Any(static c => c < ' '), "a raw control character would be written as it is, and some parsers do not accept one");
		Assert.IsFalse(message.Contains('\u2028', StringComparison.Ordinal) || message.Contains('\u2029', StringComparison.Ordinal), "the line separators end a line of a script");
	}

	[TestMethod]
	public void Text_of_every_kind_survives_in_pieces_of_every_size()
	{
		Random random = new(20260522);
		char[] alphabet = [.. "ab \"\\/\u001b\u0000\u00e9\u20ac\r\n\t{}[],:", .. "\ud83d\ude00"];

		for (int round = 0; round < 500; round++)
		{
			// Whole pairs only: the decoder of the output never produces half of one.
			char[] chars = new char[random.Next(0, 300)];

			for (int i = 0; i < chars.Length; i++)
			{
				chars[i] = alphabet[random.Next(alphabet.Length - 2)];
			}

			string text = new(chars);

			if (random.Next(3) is 0)
				text += "\ud83d\ude00";

			Assert.AreEqual(text, DecodeOutput(HostMessageWriter.Output(round + 1, text), round + 1));
		}
	}

	[TestMethod]
	public void A_large_piece_is_written_whole()
	{
		string text = new string('x', 100_000) + "\"\\\u001b" + new string('y', 100_000);

		Assert.AreEqual(text, DecodeOutput(HostMessageWriter.Output(3, text), 3));
	}

	[TestMethod]
	[DataRow(TerminalEndReason.Exited, "exited", 3, "3")]
	[DataRow(TerminalEndReason.Exited, "exited", 0, "0")]
	[DataRow(TerminalEndReason.Closed, "closed", null, "null")]
	[DataRow(TerminalEndReason.ConnectionLost, "connectionLost", null, "null")]
	[DataRow(TerminalEndReason.Disposed, "disposed", null, "null")]
	[DataRow(TerminalEndReason.Failed, "failed", null, "null")]
	public void The_end_names_the_reason_and_the_exit_code_where_there_is_one(TerminalEndReason reason, string name, int? code, string codeText)
		=> Assert.AreEqual($$"""{"t":"end","r":"{{name}}","c":{{codeText}}}""", HostMessageWriter.End(new TerminalEnd(reason, code)));

	[TestMethod]
	public void An_exit_code_may_be_negative_or_large()
	{
		Assert.AreEqual("""{"t":"end","r":"exited","c":-1}""", HostMessageWriter.End(new TerminalEnd(TerminalEndReason.Exited, -1)));
		Assert.AreEqual($$"""{"t":"end","r":"exited","c":{{int.MaxValue}}}""", HostMessageWriter.End(new TerminalEnd(TerminalEndReason.Exited, int.MaxValue)));
	}

	[TestMethod]
	public void A_reason_that_the_page_does_not_know_is_not_written()
		=> Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => HostMessageWriter.End(new TerminalEnd((TerminalEndReason)99)));

	[TestMethod]
	public void An_end_without_a_value_is_a_programming_error()
		=> Assert.ThrowsExactly<ArgumentNullException>(() => HostMessageWriter.End(null!));
}
