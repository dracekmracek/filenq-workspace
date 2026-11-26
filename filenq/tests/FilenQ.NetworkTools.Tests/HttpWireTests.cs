// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.NetworkTools.Http;

namespace FilenQ.NetworkTools.Tests;

/// <summary>A stream that gives its bytes one at a time, so that every boundary between reads is a boundary of what is parsed.</summary>
internal sealed class TrickleStream(byte[] bytes) : Stream
{
	private int _position;

	public override bool CanRead => true;

	public override bool CanSeek => false;

	public override bool CanWrite => false;

	public override long Length => throw new NotSupportedException();

	public override long Position
	{
		get => throw new NotSupportedException();
		set => throw new NotSupportedException();
	}

	public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
	{
		if (_position >= bytes.Length || buffer.IsEmpty)
			return ValueTask.FromResult(0);

		buffer.Span[0] = bytes[_position++];

		return ValueTask.FromResult(1);
	}

	public override int Read(byte[] buffer, int offset, int count)
		=> throw new NotSupportedException();

	public override void Write(byte[] buffer, int offset, int count)
		=> throw new NotSupportedException();

	public override void Flush()
	{
	}

	public override long Seek(long offset, SeekOrigin origin)
		=> throw new NotSupportedException();

	public override void SetLength(long value)
		=> throw new NotSupportedException();
}

/// <summary>A stream that gives what it was given and then fails (or waits for ever), as a connection that is reset or goes silent does.</summary>
internal sealed class FaultyStream(byte[] bytes, Exception? failure, bool silent = false) : Stream
{
	private int _position;

	public override bool CanRead => true;

	public override bool CanSeek => false;

	public override bool CanWrite => false;

	public override long Length => throw new NotSupportedException();

	public override long Position
	{
		get => throw new NotSupportedException();
		set => throw new NotSupportedException();
	}

	public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
	{
		if (_position < bytes.Length)
		{
			int count = Math.Min(buffer.Length, bytes.Length - _position);

			bytes.AsMemory(_position, count).CopyTo(buffer);
			_position += count;

			return count;
		}

		if (silent)
		{
			await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
		}

		throw failure ?? new IOException("reset");
	}

	public override int Read(byte[] buffer, int offset, int count)
		=> throw new NotSupportedException();

	public override void Write(byte[] buffer, int offset, int count)
		=> throw new NotSupportedException();

	public override void Flush()
	{
	}

	public override long Seek(long offset, SeekOrigin origin)
		=> throw new NotSupportedException();

	public override void SetLength(long value)
		=> throw new NotSupportedException();
}

/// <summary>The HTTP/1.1 that the probe speaks: what it writes, and how strictly it reads what comes back.</summary>
[TestClass]
public sealed class HttpWireTests
{
	public TestContext TestContext { get; set; } = null!;

	private static byte[] Bytes(string text)
		=> Encoding.Latin1.GetBytes(text);

	private static WireReader Reader(string wire)
		=> new(new MemoryStream(Bytes(wire)), TimeProvider.System);

	private static WireReader Trickled(string wire)
		=> new(new TrickleStream(Bytes(wire)), TimeProvider.System);

	private static string Header(IReadOnlyList<HttpHeader> headers)
		=> string.Join("|", headers.Select(static h => $"{h.Name}={h.Value}"));

	// ---- lines --------------------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task A_line_ends_at_a_line_feed_with_or_without_the_carriage_return_before_it()
	{
		WireReader reader = Reader("abc\r\ndef\n\r\n\nlast\r\n");
		List<string> lines = [];

		while (await reader.ReadLineAsync(100, TestContext.CancellationToken) is { } line)
			lines.Add(Encoding.Latin1.GetString(line));

		CollectionAssert.AreEqual(new[] { "abc", "def", string.Empty, string.Empty, "last" }, lines);
	}

	[TestMethod]
	public async Task The_end_of_the_stream_before_any_byte_is_no_line_and_in_the_middle_of_one_is_an_error()
	{
		Assert.IsNull(await Reader(string.Empty).ReadLineAsync(10, TestContext.CancellationToken));

		_ = await Assert.ThrowsAsync<EndOfStreamException>(async () => await Reader("abc").ReadLineAsync(10, TestContext.CancellationToken));
		_ = await Assert.ThrowsAsync<EndOfStreamException>(async () => await Reader("abc\r").ReadLineAsync(10, TestContext.CancellationToken));
		_ = await Assert.ThrowsAsync<EndOfStreamException>(async () => await Reader("a").ReadLineAsync(10, TestContext.CancellationToken));
		_ = await Assert.ThrowsAsync<EndOfStreamException>(async () => await Reader("\r").ReadLineAsync(10, TestContext.CancellationToken));
	}

	[TestMethod]
	public async Task A_line_may_be_as_long_as_the_limit_and_not_longer_whatever_ends_it()
	{
		string atLimit = new('a', 10);
		string over = new('a', 11);

		Assert.AreEqual(atLimit, Encoding.Latin1.GetString((await Reader(atLimit + "\r\n").ReadLineAsync(10, TestContext.CancellationToken))!));
		Assert.AreEqual(atLimit, Encoding.Latin1.GetString((await Reader(atLimit + "\n").ReadLineAsync(10, TestContext.CancellationToken))!));

		WireException crlf = await Assert.ThrowsAsync<WireException>(async () => await Reader(over + "\r\n").ReadLineAsync(10, TestContext.CancellationToken));
		WireException lf = await Assert.ThrowsAsync<WireException>(async () => await Reader(over + "\n").ReadLineAsync(10, TestContext.CancellationToken));

		// Without its end a line of 11 bytes may still be 10 and the carriage return that ends it, so only the end of the stream is known; one more byte is surely too long.
		WireException noEnd = await Assert.ThrowsAsync<WireException>(async () => await Reader(over + "a").ReadLineAsync(10, TestContext.CancellationToken));

		_ = await Assert.ThrowsAsync<EndOfStreamException>(async () => await Reader(over).ReadLineAsync(10, TestContext.CancellationToken));

		Assert.AreEqual("A line is longer than 10 bytes.", crlf.Message);
		Assert.AreEqual("A line is longer than 10 bytes.", lf.Message);
		Assert.AreEqual("A line is longer than 10 bytes.", noEnd.Message);
	}

	[TestMethod]
	public async Task A_line_that_is_longer_than_the_buffer_of_the_reader_is_read_whole()
	{
		string text = new('x', 40_000);
		WireReader reader = Reader(text + "\r\nnext\r\n");

		Assert.AreEqual(text, Encoding.Latin1.GetString((await reader.ReadLineAsync(50_000, TestContext.CancellationToken))!));
		Assert.AreEqual("next", Encoding.Latin1.GetString((await reader.ReadLineAsync(50_000, TestContext.CancellationToken))!));
	}

	[TestMethod]
	public async Task A_line_is_the_same_whether_the_bytes_come_together_or_one_at_a_time()
	{
		string wire = "first line\r\n\r\nthird: line\nlast\r\n";
		WireReader whole = Reader(wire);
		WireReader trickled = Trickled(wire);

		for (int i = 0; i < 4; i++)
		{
			byte[]? one = await whole.ReadLineAsync(100, TestContext.CancellationToken);
			byte[]? other = await trickled.ReadLineAsync(100, TestContext.CancellationToken);

			CollectionAssert.AreEqual(one, other);
		}

		Assert.IsNull(await trickled.ReadLineAsync(100, TestContext.CancellationToken));
	}

	[TestMethod]
	public async Task A_carriage_return_inside_a_line_is_part_of_it()
	{
		byte[] line = (await Reader("a\rb\r\n").ReadLineAsync(10, TestContext.CancellationToken))!;

		Assert.AreEqual("a\rb", Encoding.Latin1.GetString(line));
	}

	[TestMethod]
	public async Task Bytes_that_a_line_read_has_buffered_are_given_to_the_next_read_first()
	{
		WireReader reader = Reader("line\r\nBODYBYTES");
		byte[] buffer = new byte[4];

		Assert.AreEqual("line", Encoding.Latin1.GetString((await reader.ReadLineAsync(100, TestContext.CancellationToken))!));
		Assert.AreEqual(4, await reader.ReadAsync(buffer, TestContext.CancellationToken));
		Assert.AreEqual("BODY", Encoding.Latin1.GetString(buffer));
		Assert.AreEqual(4, await reader.ReadAsync(buffer, TestContext.CancellationToken));
		Assert.AreEqual("BYTE", Encoding.Latin1.GetString(buffer));
		Assert.AreEqual(1, await reader.ReadAsync(buffer, TestContext.CancellationToken));
		Assert.AreEqual("S", Encoding.Latin1.GetString(buffer, 0, 1));
		Assert.AreEqual(0, await reader.ReadAsync(buffer, TestContext.CancellationToken));
	}

	[TestMethod]
	public async Task A_read_of_nothing_reads_nothing_and_a_read_does_not_return_more_than_it_was_asked_for()
	{
		WireReader reader = Reader("abcdef");

		Assert.AreEqual(0, await reader.ReadAsync(Memory<byte>.Empty, TestContext.CancellationToken));
		Assert.IsNull(reader.FirstByteAt);
		Assert.AreEqual(2, await reader.ReadAsync(new byte[2], TestContext.CancellationToken));
		Assert.AreEqual(4, await reader.ReadAsync(new byte[10], TestContext.CancellationToken));
	}

	[TestMethod]
	public async Task The_time_of_the_first_byte_is_kept_from_the_first_read_that_brought_one()
	{
		SteppedClock clock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), TimeSpan.FromSeconds(1));
		WireReader reader = new(new TrickleStream(Bytes("abc\r\n")), clock);

		Assert.IsNull(reader.FirstByteAt);

		_ = await reader.ReadLineAsync(10, TestContext.CancellationToken);

		Assert.AreEqual(0L, reader.FirstByteAt);
	}

	[TestMethod]
	public async Task A_stream_that_ends_without_a_byte_has_no_first_byte()
	{
		WireReader reader = Reader(string.Empty);

		Assert.IsNull(await reader.ReadLineAsync(10, TestContext.CancellationToken));
		Assert.IsNull(reader.FirstByteAt);
	}

	// ---- the head of an answer ----------------------------------------------------------------------------------------------------------------------------------

	private async Task<WireHead> Head(string wire)
		=> await HttpWire.ReadHeadAsync(Reader(wire), TestContext.CancellationToken);

	private async Task<WireException> Refused(string wire)
		=> await Assert.ThrowsAsync<WireException>(async () => await HttpWire.ReadHeadAsync(Reader(wire), TestContext.CancellationToken));

	[TestMethod]
	public async Task A_status_line_and_headers_are_read_with_the_values_trimmed_and_the_order_and_duplicates_kept()
	{
		WireHead head = await Head("HTTP/1.1 200 OK\r\nContent-Type:text/plain\r\nX-A:   padded \t\r\nX-B:\r\nSet-Cookie: a=1\r\nSet-Cookie: b=2\r\nLocation: http://x/y:z\r\n\r\nbody");

		Assert.AreEqual(200, head.Status);
		Assert.AreEqual("OK", head.Reason);
		Assert.AreEqual("HTTP/1.1", head.Version);
		Assert.AreEqual("Content-Type=text/plain|X-A=padded|X-B=|Set-Cookie=a=1|Set-Cookie=b=2|Location=http://x/y:z", Header(head.Headers));
	}

	[TestMethod]
	[DataRow("HTTP/1.1 200 OK", 200, "OK", "HTTP/1.1")]
	[DataRow("HTTP/1.1 200", 200, "", "HTTP/1.1")]
	[DataRow("HTTP/1.1 200 ", 200, "", "HTTP/1.1")]
	[DataRow("HTTP/1.1 200 X", 200, "X", "HTTP/1.1")]
	[DataRow("HTTP/1.0 404 Not Found", 404, "Not Found", "HTTP/1.0")]
	[DataRow("HTTP/1.1 301 Moved Permanently", 301, "Moved Permanently", "HTTP/1.1")]
	[DataRow("HTTP/1.1 599 Edge", 599, "Edge", "HTTP/1.1")]
	[DataRow("HTTP/1.1 200 \u017dlu\u0165ou\u010dk\u00fd", 200, "\u017dlu\u0165ou\u010dk\u00fd", "HTTP/1.1")]
	[DataRow("HTTP/1.1 200 two  spaces", 200, "two  spaces", "HTTP/1.1")]
	public async Task A_status_line_has_a_version_a_three_digit_code_and_a_reason_that_may_be_empty(string statusLine, int status, string reason, string version)
	{
		byte[] bytes = [.. Encoding.UTF8.GetBytes(statusLine), .. "\r\n\r\n"u8.ToArray()];
		WireHead head = await HttpWire.ReadHeadAsync(new WireReader(new MemoryStream(bytes), TimeProvider.System), TestContext.CancellationToken);

		Assert.AreEqual(status, head.Status);
		Assert.AreEqual(reason, head.Reason);
		Assert.AreEqual(version, head.Version);
	}

	[TestMethod]
	public async Task Lines_that_end_in_a_line_feed_alone_are_accepted()
	{
		WireHead head = await Head("HTTP/1.1 204 No Content\nX-A: 1\n\n");

		Assert.AreEqual(204, head.Status);
		Assert.AreEqual("X-A=1", Header(head.Headers));
	}

	[TestMethod]
	[DataRow("HTTP/2 200\r\n\r\n")]
	[DataRow("HTTP/1.2 200 OK\r\n\r\n")]
	[DataRow("HTTP/0.9 200 OK\r\n\r\n")]
	[DataRow("HTTP/2.0 200 OK\r\n\r\n")]
	[DataRow("HTTP/0.1 200 OK\r\n\r\n")]
	[DataRow("HTTP/1x1 200 OK\r\n\r\n")]
	[DataRow("HTTP/1.1 20\r\n\r\n")]
	[DataRow("HTTP/1.1\t200 OK\r\n\r\n")]
	[DataRow("HTTP/1.1x200 OK\r\n\r\n")]
	[DataRow("HTTP/1.1  200 OK\r\n\r\n")]
	[DataRow("HTTP/1.1 20 OK\r\n\r\n")]
	[DataRow("HTTP/1.1 2000 OK\r\n\r\n")]
	[DataRow("HTTP/1.1 abc OK\r\n\r\n")]
	[DataRow("HTTP/1.1 2x0 OK\r\n\r\n")]
	[DataRow("HTTP/1.1 -20 OK\r\n\r\n")]
	[DataRow("HTTP/1.1 200OK\r\n\r\n")]
	[DataRow("http/1.1 200 OK\r\n\r\n")]
	[DataRow("HTTP/1.1\r\n\r\n")]
	[DataRow("HTTP/1.1 200\t OK\r\n\r\n")]
	[DataRow(" HTTP/1.1 200 OK\r\n\r\n")]
	[DataRow("ICY 200 OK\r\n\r\n")]
	[DataRow("SSH-2.0-OpenSSH_9.6\r\n")]
	[DataRow("220 smtp.example.com ESMTP\r\n")]
	[DataRow("\r\n\r\n")]
	[DataRow("GET / HTTP/1.1\r\n\r\n")]
	public async Task Anything_that_is_not_an_http_1_status_line_is_refused_as_not_http(string wire)
	{
		WireException ex = await Refused(wire);

		Assert.AreEqual("The server did not answer with HTTP.", ex.Message);
		Assert.IsNotNull(ex.Received);
	}

	[TestMethod]
	public async Task What_a_server_that_does_not_speak_http_sent_is_kept_in_a_form_that_is_safe_to_show()
	{
		WireException banner = await Refused("SSH-2.0-OpenSSH_9.6\r\nmore");
		WireException control = await Assert.ThrowsAsync<WireException>(async () => await HttpWire.ReadHeadAsync(new WireReader(new MemoryStream(Encoding.UTF8.GetBytes("\u001b[31mred\u0007\u202e evil\r\n")), TimeProvider.System), TestContext.CancellationToken));
		WireException cut = await Refused(new string('A', 500) + "\r\n");

		Assert.AreEqual("SSH-2.0-OpenSSH_9.6", banner.Received);
		Assert.AreEqual("?[31mred?? evil", control.Received);

		// Of a line that is not a status line the first 200 bytes are kept, and no more.
		Assert.AreEqual(new string('A', 200), cut.Received);
	}

	[TestMethod]
	[DataRow("HTTP/1.1 099 x\r\n\r\n")]
	[DataRow("HTTP/1.1 000 x\r\n\r\n")]
	[DataRow("HTTP/1.1 600 x\r\n\r\n")]
	[DataRow("HTTP/1.1 999 x\r\n\r\n")]
	public async Task A_status_code_outside_100_to_599_is_refused_but_is_not_called_not_http(string wire)
	{
		WireException ex = await Refused(wire);

		Assert.AreEqual("The status code of the answer is not from 100 to 599.", ex.Message);
		Assert.IsNull(ex.Received);
	}

	[TestMethod]
	public async Task A_binary_greeting_is_shown_with_its_unsafe_bytes_replaced()
	{
		byte[] tlsAlert = [0x15, 0x03, 0x03, 0x00, 0x02, 0x02, 0x46, (byte)'\n'];
		WireException ex = await Assert.ThrowsAsync<WireException>(async () => await HttpWire.ReadHeadAsync(new WireReader(new MemoryStream(tlsAlert), TimeProvider.System), TestContext.CancellationToken));

		Assert.AreEqual("The server did not answer with HTTP.", ex.Message);
		Assert.AreEqual("??????F", ex.Received);
	}

	[TestMethod]
	public async Task Interim_answers_are_skipped_up_to_a_limit_and_the_final_one_is_returned()
	{
		string interim = "HTTP/1.1 100 Continue\r\n\r\nHTTP/1.1 103 Early Hints\r\nLink: </a.css>; rel=preload\r\n\r\n";
		WireHead head = await Head(interim + "HTTP/1.1 200 OK\r\nX-A: 1\r\n\r\n");

		Assert.AreEqual(200, head.Status);
		Assert.AreEqual("X-A=1", Header(head.Headers));

		string eight = string.Concat(Enumerable.Repeat("HTTP/1.1 102 Processing\r\n\r\n", 8));
		string nine = eight + "HTTP/1.1 102 Processing\r\n\r\n";

		Assert.AreEqual(200, (await Head(eight + "HTTP/1.1 200 OK\r\n\r\n")).Status);

		WireException ex = await Refused(nine + "HTTP/1.1 200 OK\r\n\r\n");

		Assert.AreEqual("The server sent more than 8 interim answers.", ex.Message);
	}

	[TestMethod]
	public async Task A_switch_of_protocols_is_not_followed()
	{
		WireException ex = await Refused("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\n\r\n");

		Assert.AreEqual("The server switched protocols, which a probe does not follow.", ex.Message);
	}

	[TestMethod]
	[DataRow("HTTP/1.1 200 OK\r\n folded\r\n\r\n")]
	[DataRow("HTTP/1.1 200 OK\r\nX-A: 1\r\n\tfolded\r\n\r\n")]
	[DataRow("HTTP/1.1 200 OK\r\n X-A: 1\r\n\r\n")]
	public async Task A_folded_header_line_is_refused(string wire)
	{
		WireException ex = await Refused(wire);

		Assert.AreEqual("A header line is folded into the line before it, which HTTP no longer allows.", ex.Message);
	}

	[TestMethod]
	[DataRow("HTTP/1.1 200 OK\r\nno colon here\r\n\r\n")]
	[DataRow("HTTP/1.1 200 OK\r\n: value\r\n\r\n")]
	public async Task A_header_line_without_a_name_or_a_colon_is_refused(string wire)
	{
		WireException ex = await Refused(wire);

		Assert.AreEqual("A header line has no name or no colon.", ex.Message);
	}

	[TestMethod]
	[DataRow("HTTP/1.1 200 OK\r\nName : value\r\n\r\n")]
	[DataRow("HTTP/1.1 200 OK\r\nNa me: value\r\n\r\n")]
	[DataRow("HTTP/1.1 200 OK\r\nName\t: value\r\n\r\n")]
	[DataRow("HTTP/1.1 200 OK\r\nN@me: value\r\n\r\n")]
	[DataRow("HTTP/1.1 200 OK\r\nN\u00e4me: value\r\n\r\n")]
	public async Task A_header_name_that_is_not_a_token_is_refused_and_so_is_whitespace_before_the_colon(string wire)
	{
		WireException ex = await Refused(wire);

		Assert.AreEqual("A header name has a space or a character in it that a name cannot have.", ex.Message);
	}

	[TestMethod]
	public async Task The_status_line_and_the_headers_take_at_most_64_KiB_in_all()
	{
		string status = "HTTP/1.1 200 OK\r\n";
		string eight = string.Concat(Enumerable.Repeat("X: " + new string('v', 8000 - 3) + "\r\n", 8));

		// 17 + 8 * 8002 = 64033 bytes; a header whose line is 1501 bytes brings the sum to 65536, which is the limit, and 1502 bytes is over it.
		WireHead atLimit = await Head(status + eight + "Y: " + new string('v', 1501 - 3) + "\r\n\r\n");

		Assert.HasCount(9, atLimit.Headers);

		WireException over = await Refused(status + eight + "Y: " + new string('v', 1502 - 3) + "\r\n\r\n");

		Assert.AreEqual("The status line and the headers are longer than 64 KiB.", over.Message);
	}

	[TestMethod]
	public async Task A_header_line_is_at_most_8192_bytes()
	{
		string atLimit = "X: " + new string('v', 8192 - 3);
		string over = atLimit + "v";

		Assert.HasCount(1, (await Head($"HTTP/1.1 200 OK\r\n{atLimit}\r\n\r\n")).Headers);

		WireException ex = await Refused($"HTTP/1.1 200 OK\r\n{over}\r\n\r\n");

		Assert.AreEqual("A line is longer than 8192 bytes.", ex.Message);
	}

	[TestMethod]
	public async Task A_status_line_is_at_most_8192_bytes_like_any_other_line_of_the_head()
	{
		string atLimit = "HTTP/1.1 200 " + new string('r', 8192 - 13);

		Assert.AreEqual(200, (await Head($"{atLimit}\r\n\r\n")).Status);

		WireException ex = await Refused($"{atLimit}r\r\n\r\n");

		Assert.AreEqual("A line is longer than 8192 bytes.", ex.Message);
	}

	[TestMethod]
	public async Task A_server_that_hangs_up_before_the_head_is_complete_is_a_lost_connection_and_not_a_protocol_error()
	{
		_ = await Assert.ThrowsAsync<EndOfStreamException>(async () => await HttpWire.ReadHeadAsync(Reader(string.Empty), TestContext.CancellationToken));
		_ = await Assert.ThrowsAsync<EndOfStreamException>(async () => await HttpWire.ReadHeadAsync(Reader("HTTP/1.1 200 OK\r\nX-A: 1\r\n"), TestContext.CancellationToken));
		_ = await Assert.ThrowsAsync<EndOfStreamException>(async () => await HttpWire.ReadHeadAsync(Reader("HTTP/1.1 200 OK"), TestContext.CancellationToken));
		_ = await Assert.ThrowsAsync<EndOfStreamException>(async () => await HttpWire.ReadHeadAsync(Reader("HTTP/1.1 100 Continue\r\n\r\n"), TestContext.CancellationToken));
	}

	[TestMethod]
	public async Task The_head_is_read_the_same_when_the_bytes_come_one_at_a_time_and_what_follows_it_is_left()
	{
		WireReader reader = Trickled("HTTP/1.1 200 OK\r\nA: 1\r\n\r\nBODY");
		WireHead head = await HttpWire.ReadHeadAsync(reader, TestContext.CancellationToken);
		byte[] rest = new byte[10];

		Assert.AreEqual("A=1", Header(head.Headers));
		Assert.AreEqual(1, await reader.ReadAsync(rest, TestContext.CancellationToken));
		Assert.AreEqual((byte)'B', rest[0]);
	}

	// ---- how the body ends --------------------------------------------------------------------------------------------------------------------------------------

	private static IReadOnlyList<HttpHeader> Headers(params (string Name, string Value)[] headers)
		=> [.. headers.Select(static h => new HttpHeader(h.Name, h.Value))];

	[TestMethod]
	public void Without_a_length_or_chunks_the_body_ends_with_the_connection()
	{
		Assert.AreEqual((HttpBodyFraming.UntilClose, (long?)null, (string?)null), HttpWire.Frame([]));
		Assert.AreEqual((HttpBodyFraming.UntilClose, (long?)null, (string?)null), HttpWire.Frame(Headers(("Content-Type", "text/plain"))));
	}

	[TestMethod]
	[DataRow("5", 5L)]
	[DataRow("0", 0L)]
	[DataRow("  7  ", 7L)]
	[DataRow("5, 5", 5L)]
	[DataRow("5,5,5", 5L)]
	[DataRow("007", 7L)]
	[DataRow("123456789012345678", 123456789012345678L)]
	public void A_content_length_that_is_a_number_gives_the_length(string value, long length)
	{
		Assert.AreEqual((HttpBodyFraming.ContentLength, (long?)length, (string?)null), HttpWire.Frame(Headers(("Content-Length", value))));
		Assert.AreEqual((HttpBodyFraming.ContentLength, (long?)length, (string?)null), HttpWire.Frame(Headers(("content-length", value))));
	}

	[TestMethod]
	[DataRow("")]
	[DataRow(" ")]
	[DataRow("abc")]
	[DataRow("-1")]
	[DataRow("+5")]
	[DataRow("5.0")]
	[DataRow("0x10")]
	[DataRow("1e3")]
	[DataRow("5 5")]
	[DataRow("5,")]
	[DataRow(",5")]
	[DataRow("1234567890123456789")]
	[DataRow("99999999999999999999")]
	[DataRow("\u0665")]
	public void A_content_length_that_is_not_a_number_is_a_problem(string value)
	{
		(HttpBodyFraming framing, long? length, string? problem) = HttpWire.Frame(Headers(("Content-Length", value)));

		Assert.AreEqual(HttpBodyFraming.None, framing);
		Assert.IsNull(length);
		Assert.AreEqual("The Content-Length of the answer is not a number.", problem);
	}

	[TestMethod]
	[DataRow("5", "6")]
	[DataRow("5, 6", "")]
	[DataRow("0", "1")]
	public void Two_different_lengths_are_a_problem(string first, string second)
	{
		(HttpBodyFraming, long?, string?) result = string.IsNullOrEmpty(second)
			? HttpWire.Frame(Headers(("Content-Length", first)))
			: HttpWire.Frame(Headers(("Content-Length", first), ("Content-Length", second)));

		Assert.AreEqual(HttpBodyFraming.None, result.Item1);
		Assert.IsNull(result.Item2);
		Assert.AreEqual("The answer has two different Content-Length values.", result.Item3);
	}

	[TestMethod]
	public void The_same_length_twice_is_one_length()
	{
		Assert.AreEqual((HttpBodyFraming.ContentLength, (long?)5, (string?)null), HttpWire.Frame(Headers(("Content-Length", "5"), ("Content-Length", "5"))));
	}

	[TestMethod]
	[DataRow("chunked")]
	[DataRow("Chunked")]
	[DataRow("CHUNKED")]
	[DataRow(" chunked ")]
	[DataRow("chunked,")]
	public void A_single_chunked_coding_gives_chunks(string value)
	{
		Assert.AreEqual((HttpBodyFraming.Chunked, (long?)null, (string?)null), HttpWire.Frame(Headers(("Transfer-Encoding", value))));
		Assert.AreEqual((HttpBodyFraming.Chunked, (long?)null, (string?)null), HttpWire.Frame(Headers(("transfer-encoding", value))));
	}

	[TestMethod]
	[DataRow("gzip")]
	[DataRow("gzip, chunked")]
	[DataRow("chunked, gzip")]
	[DataRow("chunked, chunked")]
	[DataRow("identity")]
	[DataRow("")]
	[DataRow(" ")]
	[DataRow(",")]
	[DataRow("chunkedx")]
	public void Any_other_transfer_coding_and_an_empty_one_are_a_problem(string value)
	{
		(HttpBodyFraming framing, long? length, string? problem) = HttpWire.Frame(Headers(("Transfer-Encoding", value)));

		Assert.AreEqual(HttpBodyFraming.None, framing);
		Assert.IsNull(length);
		Assert.AreEqual("The answer has a Transfer-Encoding other than a single chunked, which the probe does not decode.", problem);
	}

	[TestMethod]
	public void Two_transfer_encoding_headers_are_two_codings()
	{
		(HttpBodyFraming framing, _, string? problem) = HttpWire.Frame(Headers(("Transfer-Encoding", "chunked"), ("Transfer-Encoding", "chunked")));

		Assert.AreEqual(HttpBodyFraming.None, framing);
		Assert.IsNotNull(problem);
	}

	[TestMethod]
	[DataRow("5", "chunked")]
	[DataRow("0", "chunked")]
	[DataRow("5", "gzip")]
	[DataRow("5", "")]
	[DataRow("abc", "chunked")]
	public void A_length_and_a_transfer_coding_together_are_a_problem_because_it_is_not_clear_where_the_body_ends(string length, string coding)
	{
		(HttpBodyFraming framing, long? parsed, string? problem) = HttpWire.Frame(Headers(("Content-Length", length), ("Transfer-Encoding", coding)));

		Assert.AreEqual(HttpBodyFraming.None, framing);
		Assert.IsNull(parsed);
		Assert.AreEqual("The answer has a Content-Length and a Transfer-Encoding, so it is not clear where the body ends.", problem);
	}

	// ---- reading the body ---------------------------------------------------------------------------------------------------------------------------------------

	private async Task<WireBody> Body(string wireAfterHead, string method = "GET", int status = 200, int limit = 1000, (string Name, string Value)[]? headers = null)
	{
		WireReader reader = Reader(wireAfterHead);
		WireHead head = new(status, "x", "HTTP/1.1", Headers(headers ?? []));

		return await HttpWire.ReadBodyAsync(reader, method, head, limit, TestContext.CancellationToken, TestContext.CancellationToken);
	}

	private static string Text(WireBody body)
		=> Encoding.Latin1.GetString(body.Bytes);

	[TestMethod]
	public async Task An_answer_to_a_head_request_and_a_status_that_has_no_body_are_read_without_reading()
	{
		foreach ((string method, int status) in new[] { ("HEAD", 200), ("GET", 204), ("GET", 304), ("HEAD", 404), ("GET", 100) })
		{
			MemoryStream stream = new(Bytes("leftover"));
			WireReader reader = new(stream, TimeProvider.System);
			WireBody body = await HttpWire.ReadBodyAsync(reader, method, new WireHead(status, "x", "HTTP/1.1", Headers(("Content-Length", "5"))), 100, TestContext.CancellationToken, TestContext.CancellationToken);

			Assert.AreEqual(HttpBodyFraming.None, body.Framing, $"{method} {status}");
			Assert.IsEmpty(body.Bytes);
			Assert.AreEqual(0L, body.Length);
			Assert.AreEqual(HttpBodyEnd.Complete, body.End);
			Assert.IsNull(body.Detail);
			Assert.AreEqual(0L, stream.Position, $"{method} {status} read the stream");
		}
	}

	[TestMethod]
	public async Task An_answer_of_status_205_is_read_by_its_length_like_any_other()
	{
		// A server must not send content with 205, but the length it states is what frames the answer: a body that is left unread would be taken for the start of the next one.
		WireBody body = await Body("abcEXTRA", status: 205, headers: [("Content-Length", "3")]);

		Assert.AreEqual(HttpBodyFraming.ContentLength, body.Framing);
		Assert.AreEqual("abc", Text(body));
	}

	[TestMethod]
	public async Task A_body_with_a_length_is_read_to_that_length_and_not_beyond()
	{
		WireBody body = await Body("helloEXTRA", headers: [("Content-Length", "5")]);

		Assert.AreEqual(HttpBodyFraming.ContentLength, body.Framing);
		Assert.AreEqual("hello", Text(body));
		Assert.AreEqual(5L, body.Length);
		Assert.AreEqual(HttpBodyEnd.Complete, body.End);
		Assert.IsNull(body.Detail);
	}

	[TestMethod]
	public async Task A_body_of_length_zero_is_complete_and_empty()
	{
		WireBody body = await Body("EXTRA", headers: [("Content-Length", "0")]);

		Assert.IsEmpty(body.Bytes);
		Assert.AreEqual(0L, body.Length);
		Assert.AreEqual(HttpBodyEnd.Complete, body.End);
	}

	[TestMethod]
	public async Task A_body_that_ends_before_its_length_is_a_lost_connection_with_what_came()
	{
		WireBody body = await Body("hel", headers: [("Content-Length", "5")]);

		Assert.AreEqual("hel", Text(body));
		Assert.AreEqual(5L, body.Length);
		Assert.AreEqual(HttpBodyEnd.ConnectionLost, body.End);
	}

	[TestMethod]
	public async Task A_body_longer_than_the_limit_is_cut_at_the_limit_and_says_how_long_it_is()
	{
		WireBody body = await Body("0123456789", limit: 4, headers: [("Content-Length", "10")]);

		Assert.AreEqual("0123", Text(body));
		Assert.AreEqual(10L, body.Length);
		Assert.AreEqual(HttpBodyEnd.LimitReached, body.End);
	}

	[TestMethod]
	public async Task A_body_that_is_as_long_as_the_limit_is_complete()
	{
		WireBody body = await Body("0123", limit: 4, headers: [("Content-Length", "4")]);

		Assert.AreEqual("0123", Text(body));
		Assert.AreEqual(HttpBodyEnd.Complete, body.End);
	}

	[TestMethod]
	public async Task A_huge_declared_length_does_not_make_the_probe_wait_for_or_keep_more_than_the_limit()
	{
		WireBody body = await Body("0123456789", limit: 4, headers: [("Content-Length", "123456789012345678")]);

		Assert.AreEqual("0123", Text(body));
		Assert.AreEqual(123456789012345678L, body.Length);
		Assert.AreEqual(HttpBodyEnd.LimitReached, body.End);
	}

	[TestMethod]
	public async Task A_body_is_read_to_its_length_when_the_bytes_come_one_at_a_time_and_a_length_reads_more_than_one_buffer()
	{
		string big = new('b', 40_000);
		WireBody trickled = await HttpWire.ReadBodyAsync(new WireReader(new TrickleStream(Bytes("hello")), TimeProvider.System), "GET", new WireHead(200, "x", "HTTP/1.1", Headers(("Content-Length", "5"))), 100, TestContext.CancellationToken, TestContext.CancellationToken);
		WireBody large = await Body(big, limit: 100_000, headers: [("Content-Length", "40000")]);

		Assert.AreEqual("hello", Text(trickled));
		Assert.AreEqual(HttpBodyEnd.Complete, trickled.End);
		Assert.AreEqual(big, Text(large));
		Assert.AreEqual(HttpBodyEnd.Complete, large.End);
	}

	// ---- chunks -------------------------------------------------------------------------------------------------------------------------------------------------

	private Task<WireBody> Chunked(string wire, int limit = 1000)
		=> Body(wire, limit: limit, headers: [("Transfer-Encoding", "chunked")]);

	[TestMethod]
	public async Task Chunks_are_joined_and_the_length_is_their_sum()
	{
		WireBody body = await Chunked("5\r\nhello\r\n6\r\n world\r\n0\r\n\r\n");

		Assert.AreEqual(HttpBodyFraming.Chunked, body.Framing);
		Assert.AreEqual("hello world", Text(body));
		Assert.AreEqual(11L, body.Length);
		Assert.AreEqual(HttpBodyEnd.Complete, body.End);
		Assert.IsNull(body.Detail);
	}

	[TestMethod]
	public async Task A_chunk_size_may_have_an_extension_upper_case_digits_and_spaces_around_it()
	{
		WireBody body = await Chunked("5;name=value\r\nhello\r\nA ; x=\"y;z\"\r\n0123456789\r\n  1  \r\n!\r\n0\r\n\r\n");

		Assert.AreEqual("hello0123456789!", Text(body));
		Assert.AreEqual(16L, body.Length);
		Assert.AreEqual(HttpBodyEnd.Complete, body.End);
	}

	[TestMethod]
	public async Task A_chunk_size_of_fifteen_digits_is_read_though_one_of_sixteen_is_refused()
	{
		WireBody body = await Chunked("000000000000003\r\nabc\r\n0\r\n\r\n");

		Assert.AreEqual("abc", Text(body));
		Assert.AreEqual(HttpBodyEnd.Complete, body.End);
	}

	[TestMethod]
	public async Task A_chunk_size_may_have_tabs_around_it_as_well_as_spaces()
	{
		WireBody body = await Chunked("\t3\t\r\nabc\r\n 2 \t;x\r\nde\r\n0\r\n\r\n");

		Assert.AreEqual("abcde", Text(body));
		Assert.AreEqual(HttpBodyEnd.Complete, body.End);
	}

	[TestMethod]
	public async Task The_trailer_after_the_last_chunk_is_read_and_dropped()
	{
		WireBody body = await Chunked("3\r\nabc\r\n0\r\nX-Trailer: 1\r\nX-Other: 2\r\n\r\nNEXT");

		Assert.AreEqual("abc", Text(body));
		Assert.AreEqual(3L, body.Length);
		Assert.AreEqual(HttpBodyEnd.Complete, body.End);
	}

	[TestMethod]
	public async Task A_trailer_of_more_than_64_KiB_is_refused()
	{
		string line = "X: " + new string('t', 8000) + "\r\n";
		string trailer = string.Concat(Enumerable.Repeat(line, 9));
		WireBody body = await Chunked("3\r\nabc\r\n0\r\n" + trailer + "\r\n");

		Assert.AreEqual(HttpBodyEnd.Malformed, body.End);
		Assert.AreEqual("The trailer fields after the body are longer than 64 KiB.", body.Detail);
		Assert.AreEqual("abc", Text(body));
	}

	[TestMethod]
	public async Task A_trailer_of_exactly_64_KiB_is_dropped_without_complaint()
	{
		// Each line counts its bytes and the two of its line break: 8 lines of 8190 + 2 = 65536.
		string line = "X: " + new string('t', 8190 - 3) + "\r\n";
		WireBody body = await Chunked("3\r\nabc\r\n0\r\n" + string.Concat(Enumerable.Repeat(line, 8)) + "\r\n");

		Assert.AreEqual(HttpBodyEnd.Complete, body.End);
	}

	[TestMethod]
	public async Task A_trailer_that_is_one_byte_longer_than_64_KiB_is_refused()
	{
		// Seven lines of 8190 + 2 bytes and one of 8191 + 2: 65537 in all.
		string line = "X: " + new string('t', 8190 - 3) + "\r\n";
		string last = "X: " + new string('t', 8191 - 3) + "\r\n";
		WireBody body = await Chunked("3\r\nabc\r\n0\r\n" + string.Concat(Enumerable.Repeat(line, 7)) + last + "\r\n");

		Assert.AreEqual(HttpBodyEnd.Malformed, body.End);
		Assert.AreEqual("The trailer fields after the body are longer than 64 KiB.", body.Detail);
		Assert.AreEqual("abc", Text(body));
	}

	[TestMethod]
	public async Task Chunks_that_go_beyond_the_limit_are_cut_at_it()
	{
		WireBody body = await Chunked("5\r\nhello\r\n5\r\nworld\r\n0\r\n\r\n", limit: 8);

		Assert.AreEqual("hellowor", Text(body));
		Assert.IsNull(body.Length);
		Assert.AreEqual(HttpBodyEnd.LimitReached, body.End);
	}

	[TestMethod]
	public async Task A_body_of_chunks_that_is_exactly_as_long_as_the_limit_is_complete()
	{
		WireBody body = await Chunked("5\r\nhello\r\n0\r\n\r\n", limit: 5);

		Assert.AreEqual("hello", Text(body));
		Assert.AreEqual(5L, body.Length);
		Assert.AreEqual(HttpBodyEnd.Complete, body.End);
	}

	[TestMethod]
	public async Task A_chunk_after_the_limit_has_been_filled_is_not_read()
	{
		WireBody body = await Chunked("5\r\nhello\r\n1\r\nX\r\n0\r\n\r\n", limit: 5);

		Assert.AreEqual("hello", Text(body));
		Assert.AreEqual(HttpBodyEnd.LimitReached, body.End);
	}

	[TestMethod]
	public async Task A_chunk_that_is_larger_than_the_limit_is_read_only_as_far_as_the_limit()
	{
		WireBody body = await Chunked("FFFFFFF\r\nabcdef", limit: 3);

		Assert.AreEqual("abc", Text(body));
		Assert.AreEqual(HttpBodyEnd.LimitReached, body.End);
	}

	[TestMethod]
	public async Task A_body_of_empty_chunks_only_is_empty_and_complete()
	{
		WireBody body = await Chunked("0\r\n\r\n");

		Assert.IsEmpty(body.Bytes);
		Assert.AreEqual(0L, body.Length);
		Assert.AreEqual(HttpBodyEnd.Complete, body.End);
	}

	[TestMethod]
	[DataRow("zz\r\nxx\r\n")]
	[DataRow("\r\n0\r\n\r\n")]
	[DataRow(" \r\n0\r\n\r\n")]
	[DataRow(";ext\r\n0\r\n\r\n")]
	[DataRow("-5\r\nhello\r\n")]
	[DataRow("+5\r\nhello\r\n")]
	[DataRow("0x5\r\nhello\r\n")]
	[DataRow("5 5\r\nhello\r\n")]
	[DataRow("0000000000000005\r\nhello\r\n")]
	[DataRow("FFFFFFFFFFFFFFFF\r\nx")]
	public async Task A_chunk_that_does_not_start_with_its_length_in_hexadecimal_is_malformed(string wire)
	{
		WireBody body = await Chunked(wire);

		Assert.AreEqual(HttpBodyEnd.Malformed, body.End);
		Assert.AreEqual("A chunk of the body does not start with its length in hexadecimal.", body.Detail);
	}

	[TestMethod]
	public async Task A_chunk_that_is_not_followed_by_a_line_break_is_malformed()
	{
		WireBody body = await Chunked("5\r\nhelloXX\r\n0\r\n\r\n");

		Assert.AreEqual(HttpBodyEnd.Malformed, body.End);
		Assert.AreEqual("A chunk of the body is not followed by a line break.", body.Detail);
		Assert.AreEqual("hello", Text(body));
	}

	[TestMethod]
	public async Task A_line_of_chunk_framing_that_is_longer_than_the_limit_of_a_line_is_malformed()
	{
		WireBody body = await Chunked("5;" + new string('x', 9000) + "\r\nhello\r\n0\r\n\r\n");

		Assert.AreEqual(HttpBodyEnd.Malformed, body.End);
		Assert.AreEqual("A line is longer than 8192 bytes.", body.Detail);
	}

	[TestMethod]
	[DataRow("5\r\nhel")]
	[DataRow("5\r\nhello")]
	[DataRow("5\r\nhello\r\n")]
	[DataRow("5\r\nhello\r\n5")]
	[DataRow("0\r\n")]
	[DataRow("0\r\nX: 1\r\n")]
	[DataRow("")]
	public async Task Chunks_that_end_before_the_last_one_is_complete_are_a_lost_connection(string wire)
	{
		WireBody body = await Chunked(wire);

		Assert.AreEqual(HttpBodyEnd.ConnectionLost, body.End, wire);
		Assert.IsNull(body.Detail);
	}

	[TestMethod]
	public async Task The_chunks_that_came_before_a_lost_connection_are_kept()
	{
		WireBody body = await Chunked("5\r\nhello\r\n3\r\nab");

		Assert.AreEqual("helloab", Text(body));
		Assert.AreEqual(HttpBodyEnd.ConnectionLost, body.End);
	}

	[TestMethod]
	public async Task Chunks_are_read_the_same_when_the_bytes_come_one_at_a_time()
	{
		WireBody body = await HttpWire.ReadBodyAsync(
			new WireReader(new TrickleStream(Bytes("5\r\nhello\r\n6\r\n world\r\n0\r\nT: 1\r\n\r\n")), TimeProvider.System),
			"GET",
			new WireHead(200, "x", "HTTP/1.1", Headers(("Transfer-Encoding", "chunked"))),
			100,
			TestContext.CancellationToken,
			TestContext.CancellationToken);

		Assert.AreEqual("hello world", Text(body));
		Assert.AreEqual(HttpBodyEnd.Complete, body.End);
	}

	// ---- a body that ends with the connection -------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task A_body_without_framing_is_read_to_the_end_of_the_connection()
	{
		WireBody body = await Body("everything until the end");

		Assert.AreEqual(HttpBodyFraming.UntilClose, body.Framing);
		Assert.AreEqual("everything until the end", Text(body));
		Assert.AreEqual(24L, body.Length);
		Assert.AreEqual(HttpBodyEnd.Complete, body.End);
	}

	[TestMethod]
	public async Task An_empty_body_without_framing_is_complete()
	{
		WireBody body = await Body(string.Empty);

		Assert.IsEmpty(body.Bytes);
		Assert.AreEqual(0L, body.Length);
		Assert.AreEqual(HttpBodyEnd.Complete, body.End);
	}

	[TestMethod]
	public async Task A_body_without_framing_that_is_as_long_as_the_limit_is_complete_when_the_connection_ends_there()
	{
		WireBody exact = await Body("abc", limit: 3);
		WireBody longer = await Body("abcd", limit: 3);
		WireBody much = await Body("abcdefghij", limit: 3);

		Assert.AreEqual("abc", Text(exact));
		Assert.AreEqual(3L, exact.Length);
		Assert.AreEqual(HttpBodyEnd.Complete, exact.End);

		Assert.AreEqual("abc", Text(longer));
		Assert.IsNull(longer.Length);
		Assert.AreEqual(HttpBodyEnd.LimitReached, longer.End);

		Assert.AreEqual("abc", Text(much));
		Assert.AreEqual(HttpBodyEnd.LimitReached, much.End);
	}

	[TestMethod]
	public async Task A_body_without_framing_is_read_to_the_end_when_the_bytes_come_one_at_a_time_and_across_more_than_one_buffer()
	{
		string big = new('c', 40_000);
		WireBody trickled = await HttpWire.ReadBodyAsync(new WireReader(new TrickleStream(Bytes("hello")), TimeProvider.System), "GET", new WireHead(200, "x", "HTTP/1.1", []), 100, TestContext.CancellationToken, TestContext.CancellationToken);
		WireBody large = await Body(big, limit: 100_000);

		Assert.AreEqual("hello", Text(trickled));
		Assert.AreEqual(HttpBodyEnd.Complete, trickled.End);
		Assert.AreEqual(big, Text(large));
		Assert.AreEqual(40_000L, large.Length);
	}

	// ---- a body that cannot be framed, and a connection that fails ----------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task A_body_that_cannot_be_framed_is_not_read_and_says_why()
	{
		WireBody both = await Body("hello", headers: [("Content-Length", "5"), ("Transfer-Encoding", "chunked")]);
		WireBody gzip = await Body("hello", headers: [("Transfer-Encoding", "gzip")]);
		WireBody mismatch = await Body("hello", headers: [("Content-Length", "5"), ("Content-Length", "6")]);

		foreach (WireBody body in new[] { both, gzip, mismatch })
		{
			Assert.AreEqual(HttpBodyEnd.Malformed, body.End);
			Assert.IsEmpty(body.Bytes);
			Assert.IsNull(body.Length);
			Assert.IsNotNull(body.Detail);
		}
	}

	[TestMethod]
	public async Task A_connection_that_fails_in_the_middle_of_a_body_is_a_lost_connection_with_what_came()
	{
		foreach (Exception failure in new Exception[] { new IOException("reset"), new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionReset), new ObjectDisposedException("stream") })
		{
			foreach (string framing in new[] { "Content-Length", "Transfer-Encoding", "none" })
			{
				WireHead head = new(200, "x", "HTTP/1.1", framing switch
				{
					"Content-Length" => Headers(("Content-Length", "100")),
					"Transfer-Encoding" => Headers(("Transfer-Encoding", "chunked")),
					_ => [],
				});

				string sent = framing is "Transfer-Encoding" ? "5\r\nhello\r\n" : "hello";
				WireBody body = await HttpWire.ReadBodyAsync(new WireReader(new FaultyStream(Bytes(sent), failure), TimeProvider.System), "GET", head, 1000, TestContext.CancellationToken, TestContext.CancellationToken);

				Assert.AreEqual(HttpBodyEnd.ConnectionLost, body.End, $"{failure.GetType().Name} {framing}");
				Assert.AreEqual("hello", Text(body));
			}
		}
	}

	[TestMethod]
	public async Task A_server_that_stops_in_the_middle_of_a_body_is_a_timeout_with_what_came_when_the_time_is_up_and_a_cancellation_when_the_caller_cancels()
	{
		foreach (string framing in new[] { "Content-Length", "Transfer-Encoding", "none" })
		{
			WireHead head = new(200, "x", "HTTP/1.1", framing switch
			{
				"Content-Length" => Headers(("Content-Length", "100")),
				"Transfer-Encoding" => Headers(("Transfer-Encoding", "chunked")),
				_ => [],
			});

			string sent = framing is "Transfer-Encoding" ? "5\r\nhello\r\n" : "hello";

			using CancellationTokenSource total = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
			total.CancelAfter(TimeSpan.FromMilliseconds(100));

			WireBody timedOut = await HttpWire.ReadBodyAsync(new WireReader(new FaultyStream(Bytes(sent), null, silent: true), TimeProvider.System), "GET", head, 1000, total.Token, TestContext.CancellationToken);

			Assert.AreEqual(HttpBodyEnd.TimedOut, timedOut.End, framing);
			Assert.AreEqual("hello", Text(timedOut));

			using CancellationTokenSource caller = new();
			using CancellationTokenSource both = CancellationTokenSource.CreateLinkedTokenSource(caller.Token, TestContext.CancellationToken);
			caller.CancelAfter(TimeSpan.FromMilliseconds(100));

			_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await HttpWire.ReadBodyAsync(new WireReader(new FaultyStream(Bytes(sent), null, silent: true), TimeProvider.System), "GET", head, 1000, both.Token, caller.Token));
		}
	}

	// ---- the request --------------------------------------------------------------------------------------------------------------------------------------------

	private static HttpUrl Url(string text)
	{
		Assert.IsTrue(HttpUrl.TryParse(text, out HttpUrl? url, out string? problem), problem);

		return url;
	}

	private static string Request(string url, string method = "GET", IReadOnlyList<HttpHeader>? headers = null, string body = "")
		=> Encoding.Latin1.GetString(HttpWire.BuildRequest(Url(url), method, headers ?? [], Encoding.Latin1.GetBytes(body)));

	[TestMethod]
	public void A_get_request_is_written_with_the_headers_that_a_probe_sends_and_no_length()
	{
		Assert.AreEqual(
			"GET /a?b=1 HTTP/1.1\r\nHost: example.com\r\nUser-Agent: FilenQ-Probe/1\r\nAccept: */*\r\nAccept-Encoding: identity\r\nConnection: close\r\n\r\n",
			Request("http://example.com/a?b=1"));
	}

	[TestMethod]
	public void The_host_has_the_port_when_it_is_not_the_default_and_an_ipv6_address_has_its_brackets()
	{
		StringAssert.Contains(Request("http://example.com:8080/"), "\r\nHost: example.com:8080\r\n");
		StringAssert.Contains(Request("https://example.com/"), "\r\nHost: example.com\r\n");
		StringAssert.Contains(Request("https://example.com:80/"), "\r\nHost: example.com:80\r\n");
		StringAssert.Contains(Request("http://[::1]:8080/"), "\r\nHost: [::1]:8080\r\n");
		StringAssert.Contains(Request("http://[::1]/"), "\r\nHost: [::1]\r\n");
	}

	[TestMethod]
	public void A_post_request_has_its_headers_in_order_the_defaults_after_them_and_the_length_of_its_body()
	{
		Assert.AreEqual(
			"POST /p HTTP/1.1\r\nHost: example.com:8080\r\nX-A: 1\r\nContent-Type: text/plain\r\nUser-Agent: FilenQ-Probe/1\r\nAccept: */*\r\nAccept-Encoding: identity\r\nConnection: close\r\nContent-Length: 5\r\n\r\nhello",
			Request("http://example.com:8080/p", "POST", [new HttpHeader("X-A", "1"), new HttpHeader("Content-Type", "text/plain")], "hello"));
	}

	[TestMethod]
	public void A_header_that_is_given_replaces_the_default_of_the_same_name_whatever_its_case()
	{
		string request = Request("http://example.com/", headers: [new HttpHeader("user-agent", "mine"), new HttpHeader("ACCEPT", "text/html"), new HttpHeader("accept-encoding", "gzip")]);

		Assert.AreEqual(
			"GET / HTTP/1.1\r\nHost: example.com\r\nuser-agent: mine\r\nACCEPT: text/html\r\naccept-encoding: gzip\r\nConnection: close\r\n\r\n",
			request);
	}

	[TestMethod]
	public void A_default_that_was_replaced_stays_replaced_whatever_header_comes_after_it()
	{
		string request = Request("http://example.com/", headers: [new HttpHeader("User-Agent", "mine"), new HttpHeader("Accept", "text/html"), new HttpHeader("Accept-Encoding", "gzip"), new HttpHeader("X-Last", "1")]);

		Assert.AreEqual(
			"GET / HTTP/1.1\r\nHost: example.com\r\nUser-Agent: mine\r\nAccept: text/html\r\nAccept-Encoding: gzip\r\nX-Last: 1\r\nConnection: close\r\n\r\n",
			request);
	}

	[TestMethod]
	public void A_header_that_only_begins_like_a_default_does_not_replace_it()
	{
		string request = Request("http://example.com/", headers: [new HttpHeader("Accept-Language", "de"), new HttpHeader("User-Agent-Extra", "x"), new HttpHeader("Accept-Charset", "utf-8"), new HttpHeader("Accept-Encoding-Extra", "y")]);

		Assert.AreEqual(
			"GET / HTTP/1.1\r\nHost: example.com\r\nAccept-Language: de\r\nUser-Agent-Extra: x\r\nAccept-Charset: utf-8\r\nAccept-Encoding-Extra: y\r\nUser-Agent: FilenQ-Probe/1\r\nAccept: */*\r\nAccept-Encoding: identity\r\nConnection: close\r\n\r\n",
			request);
	}

	[TestMethod]
	public void A_host_header_that_is_given_is_the_one_that_is_sent_and_is_sent_once_in_the_place_of_the_default()
	{
		string request = Request("http://192.0.2.1:8080/", headers: [new HttpHeader("X-A", "1"), new HttpHeader("host", "virtual.example"), new HttpHeader("X-B", "2")]);

		Assert.AreEqual(
			"GET / HTTP/1.1\r\nHost: virtual.example\r\nX-A: 1\r\nX-B: 2\r\nUser-Agent: FilenQ-Probe/1\r\nAccept: */*\r\nAccept-Encoding: identity\r\nConnection: close\r\n\r\n",
			request);
		Assert.AreEqual(1, request.Split("Host:", StringSplitOptions.None).Length - 1);
	}

	[TestMethod]
	public void A_length_is_sent_for_a_post_a_put_and_a_patch_even_when_the_body_is_empty_and_never_for_the_other_methods_without_a_body()
	{
		foreach (string method in new[] { "POST", "PUT", "PATCH" })
			StringAssert.Contains(Request("http://example.com/", method), "Connection: close\r\nContent-Length: 0\r\n\r\n");

		foreach (string method in new[] { "GET", "HEAD", "DELETE", "OPTIONS" })
			Assert.DoesNotContain("Content-Length", Request("http://example.com/", method), method);
	}

	[TestMethod]
	public void A_body_is_sent_after_the_headers_whatever_the_method_that_carries_it()
	{
		StringAssert.EndsWith(Request("http://example.com/", "DELETE", body: "x"), "Content-Length: 1\r\n\r\nx");
		StringAssert.EndsWith(Request("http://example.com/", "PUT", body: "\u00e9"), "Content-Length: 1\r\n\r\n\u00e9");
	}

	[TestMethod]
	public void The_request_line_has_the_path_and_the_query_as_the_address_wrote_them()
	{
		StringAssert.StartsWith(Request("http://example.com/a%20b?c=d%26e#frag"), "GET /a%20b?c=d%26e HTTP/1.1\r\n");
		StringAssert.StartsWith(Request("http://example.com"), "GET / HTTP/1.1\r\n");
		StringAssert.StartsWith(Request("http://example.com?x=1", "HEAD"), "HEAD /?x=1 HTTP/1.1\r\n");
	}

	[TestMethod]
	public void A_request_always_asks_for_the_connection_to_be_closed()
	{
		foreach (string method in new[] { "GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS" })
			StringAssert.Contains(Request("http://example.com/", method), "\r\nConnection: close\r\n");
	}
}
