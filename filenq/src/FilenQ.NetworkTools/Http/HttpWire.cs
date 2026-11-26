// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Text;

namespace FilenQ.NetworkTools.Http;

/// <summary>An answer that is not valid HTTP, or that the probe does not accept. The message is written by the probe; <see cref="Received"/> is what a server that does not speak HTTP sent.</summary>
internal sealed class WireException : Exception
{
	public WireException(string message)
		: base(message)
	{
	}

	public WireException(string message, string? received)
		: base(message)
	{
		Received = received;
	}

	/// <summary>The first line that the server sent, made safe to show, when it was not a status line; otherwise <see langword="null"/>.</summary>
	public string? Received { get; }
}

/// <summary>A status line and the headers of an answer, as the server wrote them.</summary>
internal sealed record WireHead(int Status, string Reason, string Version, IReadOnlyList<HttpHeader> Headers);

/// <summary>What was read of a body, and why the reading ended.</summary>
internal sealed record WireBody(HttpBodyFraming Framing, byte[] Bytes, long? Length, HttpBodyEnd End, string? Detail);

/// <summary>Reads an answer from a stream, byte by byte where the format needs it, with a limit on every line and on the whole head.</summary>
internal sealed class WireReader
{
	private readonly Stream _stream;
	private readonly TimeProvider _time;
	private readonly byte[] _buffer = new byte[16 * 1024];
	private int _start;
	private int _end;

	public WireReader(Stream stream, TimeProvider time)
	{
		_stream = stream;
		_time = time;
	}

	/// <summary>The time stamp at which the first byte of the answer came, or <see langword="null"/> when none has.</summary>
	public long? FirstByteAt { get; private set; }

	/// <summary>Reads a line without its line break (a line feed, with or without the carriage return before it); <see langword="null"/> when the stream ends before the first byte of it.</summary>
	/// <exception cref="WireException">The line is longer than <paramref name="maxLength"/>.</exception>
	/// <exception cref="EndOfStreamException">The stream ends in the middle of a line.</exception>
	public async ValueTask<byte[]?> ReadLineAsync(int maxLength, CancellationToken token)
	{
		using MemoryStream line = new();

		while (true)
		{
			if (_start == _end && !await FillAsync(token).ConfigureAwait(false))
			{
				if (line.Length is 0)
					return null;

				throw new EndOfStreamException("The connection ended in the middle of a line.");
			}

			int index = Array.IndexOf(_buffer, (byte)'\n', _start, _end - _start);
			int count = (index < 0 ? _end : index) - _start;

			if (line.Length + count > maxLength + 1)
				throw new WireException($"A line is longer than {maxLength.ToString(CultureInfo.InvariantCulture)} bytes.");

			line.Write(_buffer, _start, count);
			_start += count;

			if (index >= 0)
			{
				_start++;

				break;
			}
		}

		byte[] bytes = line.ToArray();
		int length = bytes.Length > 0 && bytes[^1] is (byte)'\r' ? bytes.Length - 1 : bytes.Length;

		if (length > maxLength)
			throw new WireException($"A line is longer than {maxLength.ToString(CultureInfo.InvariantCulture)} bytes.");

		return bytes[..length];
	}

	/// <summary>Reads at most <paramref name="destination"/>.Length bytes; zero when the stream has ended.</summary>
	public async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken token)
	{
		if (destination.IsEmpty)
			return 0;

		if (_start == _end && !await FillAsync(token).ConfigureAwait(false))
			return 0;

		int count = Math.Min(destination.Length, _end - _start);

		_buffer.AsMemory(_start, count).CopyTo(destination);
		_start += count;

		return count;
	}

	private async ValueTask<bool> FillAsync(CancellationToken token)
	{
		_start = 0;
		_end = 0;

		int read = await _stream.ReadAsync(_buffer, token).ConfigureAwait(false);

		if (read is 0)
			return false;

		FirstByteAt ??= _time.GetTimestamp();
		_end = read;

		return true;
	}
}

/// <summary>
/// HTTP/1.1 as far as a probe needs it: one request that asks for the connection to be closed, one answer, framed by its length, by chunks or by the end of the connection. Everything an answer
/// can make the probe hold is bounded, and an answer whose framing is ambiguous (a length and chunks together, two different lengths) is not read as if it were not.
/// </summary>
internal static class HttpWire
{
	/// <summary>The longest line of an answer: the status line, a header, or a line of chunk framing.</summary>
	public const int MaxLineBytes = 8192;

	/// <summary>The most bytes that the status line and the headers of one answer may take.</summary>
	public const int MaxHeadBytes = 64 * 1024;

	/// <summary>The most interim answers (status 1xx) that are skipped before the final one.</summary>
	public const int MaxInterimAnswers = 8;

	/// <summary>The most bytes of trailer fields after the last chunk.</summary>
	public const int MaxTrailerBytes = 64 * 1024;

	public const string DefaultUserAgent = "FilenQ-Probe/1";

	/// <summary>Writes the request as it goes on the wire.</summary>
	public static byte[] BuildRequest(HttpUrl url, string method, IReadOnlyList<HttpHeader> headers, ReadOnlySpan<byte> body)
	{
		StringBuilder text = new();
		HttpHeader? host = null;
		bool hasUserAgent = false;
		bool hasAccept = false;
		bool hasEncoding = false;

		foreach (HttpHeader header in headers)
		{
			if (string.Equals(header.Name, "Host", StringComparison.OrdinalIgnoreCase))
				host = header;

			hasUserAgent |= string.Equals(header.Name, "User-Agent", StringComparison.OrdinalIgnoreCase);
			hasAccept |= string.Equals(header.Name, "Accept", StringComparison.OrdinalIgnoreCase);
			hasEncoding |= string.Equals(header.Name, "Accept-Encoding", StringComparison.OrdinalIgnoreCase);
		}

		_ = text.Append(method).Append(' ').Append(url.PathAndQuery).Append(" HTTP/1.1\r\n");
		_ = text.Append("Host: ").Append(host?.Value ?? url.Authority).Append("\r\n");

		foreach (HttpHeader header in headers)
		{
			if (!ReferenceEquals(header, host))
				_ = text.Append(header.Name).Append(": ").Append(header.Value).Append("\r\n");
		}

		if (!hasUserAgent)
			_ = text.Append("User-Agent: ").Append(DefaultUserAgent).Append("\r\n");

		if (!hasAccept)
			_ = text.Append("Accept: */*\r\n");

		if (!hasEncoding)
			_ = text.Append("Accept-Encoding: identity\r\n");

		_ = text.Append("Connection: close\r\n");

		if (!body.IsEmpty || method is "POST" or "PUT" or "PATCH")
			_ = text.Append("Content-Length: ").Append(body.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");

		_ = text.Append("\r\n");

		byte[] head = Encoding.ASCII.GetBytes(text.ToString());
		byte[] message = new byte[head.Length + body.Length];

		head.CopyTo(message, 0);
		body.CopyTo(message.AsSpan(head.Length));

		return message;
	}

	/// <summary>Reads the final answer's status line and headers, skipping interim answers.</summary>
	/// <exception cref="WireException">What came is not HTTP, or is not an answer that the probe accepts.</exception>
	/// <exception cref="EndOfStreamException">The stream ended before the headers did.</exception>
	public static async ValueTask<WireHead> ReadHeadAsync(WireReader reader, CancellationToken token)
	{
		for (int interim = 0; ; interim++)
		{
			WireHead head = await ReadOneHeadAsync(reader, token).ConfigureAwait(false);

			if (head.Status is >= 200)
				return head;

			if (head.Status is 101)
				throw new WireException("The server switched protocols, which a probe does not follow.");

			if (interim >= MaxInterimAnswers)
				throw new WireException($"The server sent more than {MaxInterimAnswers.ToString(CultureInfo.InvariantCulture)} interim answers.");
		}
	}

	/// <summary>Reads the body of an answer: how it ends is decided by the method, the status and the headers, and at most <paramref name="limit"/> bytes of it are kept.</summary>
	/// <param name="total">The token that is canceled when the time for the whole probe is used up.</param>
	/// <param name="caller">The token of the caller, whose cancellation is thrown.</param>
	public static async Task<WireBody> ReadBodyAsync(WireReader reader, string method, WireHead head, int limit, CancellationToken total, CancellationToken caller)
	{
		if (method is "HEAD" || head.Status is < 200 or 204 or 304)
			return new WireBody(HttpBodyFraming.None, [], 0, HttpBodyEnd.Complete, null);

		(HttpBodyFraming framing, long? declared, string? problem) = Frame(head.Headers);

		if (problem is not null)
			return new WireBody(framing, [], null, HttpBodyEnd.Malformed, problem);

		using MemoryStream kept = new();
		HttpBodyEnd end;
		long? length = declared;
		string? detail = null;

		try
		{
			switch (framing)
			{
				case HttpBodyFraming.ContentLength:
					end = await ReadExactAsync(reader, kept, declared!.Value, limit, total).ConfigureAwait(false);

					break;

				case HttpBodyFraming.Chunked:
					(end, length, detail) = await ReadChunksAsync(reader, kept, limit, total).ConfigureAwait(false);

					break;

				default:
					(end, length) = await ReadUntilCloseAsync(reader, kept, limit, total).ConfigureAwait(false);

					break;
			}
		}
		catch (OperationCanceledException) when (caller.IsCancellationRequested)
		{
			throw;
		}
		catch (OperationCanceledException)
		{
			end = HttpBodyEnd.TimedOut;
		}
		catch (WireException ex)
		{
			end = HttpBodyEnd.Malformed;
			detail = ex.Message;
		}
		catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or ObjectDisposedException)
		{
			end = HttpBodyEnd.ConnectionLost;
		}

		return new WireBody(framing, kept.ToArray(), length, end, detail);
	}

	/// <summary>How the body ends, from the headers: a problem (and no framing) when they say two things at once.</summary>
	internal static (HttpBodyFraming Framing, long? Length, string? Problem) Frame(IReadOnlyList<HttpHeader> headers)
	{
		List<string> codings = [];
		List<string> lengths = [];
		bool hasCoding = false;

		foreach (HttpHeader header in headers)
		{
			if (string.Equals(header.Name, "Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
			{
				hasCoding = true;
				codings.AddRange(header.Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
			}
			else if (string.Equals(header.Name, "Content-Length", StringComparison.OrdinalIgnoreCase))
			{
				lengths.AddRange(header.Value.Split(',', StringSplitOptions.TrimEntries));
			}
		}

		if (hasCoding)
		{
			if (lengths.Count > 0)
				return (HttpBodyFraming.None, null, "The answer has a Content-Length and a Transfer-Encoding, so it is not clear where the body ends.");

			if (codings.Count != 1 || !string.Equals(codings[0], "chunked", StringComparison.OrdinalIgnoreCase))
				return (HttpBodyFraming.None, null, "The answer has a Transfer-Encoding other than a single chunked, which the probe does not decode.");

			return (HttpBodyFraming.Chunked, null, null);
		}

		if (lengths.Count is 0)
			return (HttpBodyFraming.UntilClose, null, null);

		long? length = null;

		foreach (string text in lengths)
		{
			if (text.Length is 0 or > 18 || !text.All(char.IsAsciiDigit))
				return (HttpBodyFraming.None, null, "The Content-Length of the answer is not a number.");

			long value = long.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);

			if (length is not null && length != value)
				return (HttpBodyFraming.None, null, "The answer has two different Content-Length values.");

			length = value;
		}

		return (HttpBodyFraming.ContentLength, length, null);
	}

	private static async ValueTask<WireHead> ReadOneHeadAsync(WireReader reader, CancellationToken token)
	{
		byte[]? statusLine = await reader.ReadLineAsync(MaxLineBytes, token).ConfigureAwait(false) ?? throw new EndOfStreamException("The connection ended before the server answered.");
		int consumed = statusLine.Length + 2;

		(int status, string reason, string version) = ParseStatusLine(statusLine);
		List<HttpHeader> headers = [];

		while (true)
		{
			byte[]? line = await reader.ReadLineAsync(MaxLineBytes, token).ConfigureAwait(false) ?? throw new EndOfStreamException("The connection ended in the headers.");

			if (line.Length is 0)
				return new WireHead(status, reason, version, headers);

			consumed += line.Length + 2;

			if (consumed > MaxHeadBytes)
				throw new WireException($"The status line and the headers are longer than {(MaxHeadBytes / 1024).ToString(CultureInfo.InvariantCulture)} KiB.");

			headers.Add(ParseHeader(line));
		}
	}

	private static (int Status, string Reason, string Version) ParseStatusLine(byte[] line)
	{
		string text = Encoding.Latin1.GetString(line);

		bool valid = text.Length >= 12
			&& text.StartsWith("HTTP/1.", StringComparison.Ordinal)
			&& text[7] is '0' or '1'
			&& text[8] is ' '
			&& text.AsSpan(9, 3).ContainsAnyExceptInRange('0', '9') is false
			&& (text.Length is 12 || text[12] is ' ');

		if (!valid)
		{
			string received = ToolText.Sanitize(Encoding.UTF8.GetString(line, 0, Math.Min(line.Length, 200)), 200);

			throw new WireException("The server did not answer with HTTP.", received);
		}

		int status = int.Parse(text.AsSpan(9, 3), NumberStyles.None, CultureInfo.InvariantCulture);

		if (status is < 100 or > 599)
			throw new WireException("The status code of the answer is not from 100 to 599.");

		string reason = line.Length > 13 ? Encoding.UTF8.GetString(line, 13, line.Length - 13) : string.Empty;

		return (status, reason, text[..8]);
	}

	private static HttpHeader ParseHeader(byte[] line)
	{
		if (line[0] is (byte)' ' or (byte)'\t')
			throw new WireException("A header line is folded into the line before it, which HTTP no longer allows.");

		int colon = Array.IndexOf(line, (byte)':');

		if (colon <= 0)
			throw new WireException("A header line has no name or no colon.");

		string name = Encoding.Latin1.GetString(line, 0, colon);

		if (!HttpFields.IsToken(name))
			throw new WireException("A header name has a space or a character in it that a name cannot have.");

		return new HttpHeader(name, Encoding.UTF8.GetString(line, colon + 1, line.Length - colon - 1).Trim(' ', '\t'));
	}

	private static async Task<HttpBodyEnd> ReadExactAsync(WireReader reader, MemoryStream kept, long declared, int limit, CancellationToken token)
	{
		long wanted = Math.Min(declared, limit);

		while (kept.Length < wanted)
		{
			byte[] chunk = new byte[(int)Math.Min(16 * 1024, wanted - kept.Length)];
			int read = await reader.ReadAsync(chunk, token).ConfigureAwait(false);

			if (read is 0)
				return HttpBodyEnd.ConnectionLost;

			kept.Write(chunk, 0, read);
		}

		return declared > limit ? HttpBodyEnd.LimitReached : HttpBodyEnd.Complete;
	}

	private static async Task<(HttpBodyEnd End, long? Length)> ReadUntilCloseAsync(WireReader reader, MemoryStream kept, int limit, CancellationToken token)
	{
		byte[] chunk = new byte[16 * 1024];

		while (true)
		{
			int room = limit - (int)kept.Length;
			int read = await reader.ReadAsync(chunk.AsMemory(0, Math.Min(chunk.Length, room > 0 ? room : 1)), token).ConfigureAwait(false);

			if (read is 0)
				return (HttpBodyEnd.Complete, kept.Length);

			// Whatever arrives once the limit is reached shows that the body goes on; it is not kept.
			if (room <= 0)
				return (HttpBodyEnd.LimitReached, null);

			kept.Write(chunk, 0, read);
		}
	}

	private static async Task<(HttpBodyEnd End, long? Length, string? Detail)> ReadChunksAsync(WireReader reader, MemoryStream kept, int limit, CancellationToken token)
	{
		long total = 0;

		while (true)
		{
			byte[] sizeLine = await reader.ReadLineAsync(MaxLineBytes, token).ConfigureAwait(false) ?? throw new EndOfStreamException("The connection ended between chunks.");
			string text = Encoding.ASCII.GetString(sizeLine);
			int extension = text.IndexOf(';', StringComparison.Ordinal);
			string digits = (extension < 0 ? text : text[..extension]).Trim(' ', '\t');

			if (digits.Length is 0 or > 15 || !digits.All(char.IsAsciiHexDigit))
				return (HttpBodyEnd.Malformed, null, "A chunk of the body does not start with its length in hexadecimal.");

			long size = long.Parse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

			if (size is 0)
			{
				string? trailer = await SkipTrailersAsync(reader, token).ConfigureAwait(false);

				return trailer is null ? (HttpBodyEnd.Complete, total, null) : (HttpBodyEnd.Malformed, total, trailer);
			}

			if (kept.Length >= limit)
				return (HttpBodyEnd.LimitReached, null, null);

			long take = Math.Min(size, limit - kept.Length);
			long copied = 0;

			while (copied < take)
			{
				byte[] chunk = new byte[(int)Math.Min(16 * 1024, take - copied)];
				int read = await reader.ReadAsync(chunk, token).ConfigureAwait(false);

				if (read is 0)
					return (HttpBodyEnd.ConnectionLost, null, null);

				kept.Write(chunk, 0, read);
				copied += read;
			}

			if (size > take)
				return (HttpBodyEnd.LimitReached, null, null);

			total += size;

			byte[]? lineBreak = await reader.ReadLineAsync(MaxLineBytes, token).ConfigureAwait(false) ?? throw new EndOfStreamException("The connection ended after a chunk.");

			if (lineBreak.Length is not 0)
				return (HttpBodyEnd.Malformed, null, "A chunk of the body is not followed by a line break.");
		}
	}

	/// <summary>Reads the trailer fields after the last chunk and drops them; null when they end as they should.</summary>
	private static async Task<string?> SkipTrailersAsync(WireReader reader, CancellationToken token)
	{
		int consumed = 0;

		while (true)
		{
			byte[]? line = await reader.ReadLineAsync(MaxLineBytes, token).ConfigureAwait(false) ?? throw new EndOfStreamException("The connection ended before the end of the body was confirmed.");

			if (line.Length is 0)
				return null;

			consumed += line.Length + 2;

			if (consumed > MaxTrailerBytes)
				return "The trailer fields after the body are longer than 64 KiB.";
		}
	}
}
