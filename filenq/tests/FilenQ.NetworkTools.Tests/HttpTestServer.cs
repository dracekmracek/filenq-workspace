// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using FilenQ.TestSupport;

namespace FilenQ.NetworkTools.Tests;

/// <summary>What the server does with a connection once it has said what a test scripted.</summary>
internal enum HttpTestEnd
{
	/// <summary>Closes it in an orderly way (after the closing message of TLS, if there is TLS).</summary>
	Close,

	/// <summary>Keeps it open and silent until the client ends it.</summary>
	Hang,

	/// <summary>Resets it.</summary>
	Reset,
}

/// <summary>A request as the server read it: what came on the wire, and nothing the client library made of it.</summary>
internal sealed record HttpTestRequest(string Method, string Target, IReadOnlyList<(string Name, string Value)> Headers, byte[] Body, string Head)
{
	public string? Header(string name)
		=> Headers.Where(h => string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase)).Select(static h => h.Value).FirstOrDefault();

	public IReadOnlyList<string> HeaderValues(string name)
		=> [.. Headers.Where(h => string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase)).Select(static h => h.Value)];

	public IReadOnlyList<string> HeaderNames
		=> [.. Headers.Select(static h => h.Name)];

	public string BodyText
		=> Encoding.UTF8.GetString(Body);
}

/// <summary>What the server sends back: pieces of bytes with pauses between them, and what it does with the connection afterwards.</summary>
internal sealed record HttpTestReply(IReadOnlyList<(TimeSpan Delay, byte[] Data)> Pieces, HttpTestEnd End = HttpTestEnd.Close)
{
	public static HttpTestReply Raw(string text, HttpTestEnd end = HttpTestEnd.Close)
		=> new([(TimeSpan.Zero, Encoding.Latin1.GetBytes(text))], end);

	public static HttpTestReply Binary(byte[] data, HttpTestEnd end = HttpTestEnd.Close)
		=> new([(TimeSpan.Zero, data)], end);

	public static HttpTestReply Nothing(HttpTestEnd end = HttpTestEnd.Close)
		=> new([], end);

	/// <summary>The pieces are sent one after the other, each after its pause.</summary>
	public static HttpTestReply Paced(HttpTestEnd end, params (TimeSpan Delay, string Text)[] pieces)
		=> new([.. pieces.Select(static p => (p.Delay, Encoding.Latin1.GetBytes(p.Text)))], end);

	/// <summary>An answer with a length, a content type and the headers that a test adds. The body is UTF-8.</summary>
	public static HttpTestReply Status(int status, string reason, string body = "", string contentType = "text/plain; charset=utf-8", params string[] headers)
	{
		byte[] bytes = Encoding.UTF8.GetBytes(body);
		StringBuilder head = new();

		_ = head.Append("HTTP/1.1 ").Append(status).Append(' ').Append(reason).Append("\r\n");
		_ = head.Append("Content-Type: ").Append(contentType).Append("\r\n");
		_ = head.Append("Content-Length: ").Append(bytes.Length).Append("\r\n");

		foreach (string header in headers)
			_ = head.Append(header).Append("\r\n");

		_ = head.Append("\r\n");

		return Binary([.. Encoding.Latin1.GetBytes(head.ToString()), .. bytes]);
	}

	public static HttpTestReply Ok(string body = "", params string[] headers)
		=> Status(200, "OK", body, "text/plain; charset=utf-8", headers);

	public static HttpTestReply Redirect(int status, string? location, params string[] headers)
		=> Status(status, status switch { 301 => "Moved Permanently", 302 => "Found", 303 => "See Other", 307 => "Temporary Redirect", 308 => "Permanent Redirect", _ => "Redirect" }, string.Empty, "text/plain", location is null ? headers : [$"Location: {location}", .. headers]);

	/// <summary>A chunked answer: each text is a chunk.</summary>
	public static HttpTestReply Chunked(params string[] chunks)
	{
		StringBuilder text = new("HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nTransfer-Encoding: chunked\r\n\r\n");

		foreach (string chunk in chunks)
			_ = text.Append(Encoding.UTF8.GetByteCount(chunk).ToString("X", System.Globalization.CultureInfo.InvariantCulture)).Append("\r\n").Append(chunk).Append("\r\n");

		_ = text.Append("0\r\n\r\n");

		return Binary(Encoding.UTF8.GetBytes(text.ToString()));
	}
}

/// <summary>
/// An HTTP server on a loopback port, with or without TLS, that answers as a test scripts and keeps every request exactly as it came. It is a server of the test and speaks only as much HTTP as the
/// tests need: one request per connection.
/// </summary>
internal sealed class HttpTestServer : IAsyncDisposable
{
	private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
	private readonly CancellationTokenSource _stop = new();
	private readonly Func<HttpTestRequest, int, HttpTestReply> _script;
	private readonly SslServerAuthenticationOptions? _tls;
	private readonly Task _accepting;
	private readonly Lock _gate = new();
	private readonly List<HttpTestRequest> _requests = [];
	private readonly List<string> _serverNames = [];
	private readonly List<byte> _recordTypes = [];
	private readonly IReadOnlyList<X509Certificate2>? _intermediates;
	private int _accepted;
	private int _handshakes;
	private int _handshakeFailures;
	private int _endedByClient;

	public HttpTestServer(Func<HttpTestRequest, int, HttpTestReply> script, X509Certificate2? certificate = null, IReadOnlyList<X509Certificate2>? chain = null, SslProtocols protocols = SslProtocols.Tls12 | SslProtocols.Tls13, IReadOnlyList<string>? applicationProtocols = null)
	{
		_script = script;
		_intermediates = chain;

		if (certificate is not null)
		{
			_tls = new SslServerAuthenticationOptions
			{
				ServerCertificateContext = SslStreamCertificateContext.Create(certificate, chain is null ? null : new X509Certificate2Collection(chain.ToArray()), offline: true),
				EnabledSslProtocols = protocols,
				ClientCertificateRequired = false,
				ApplicationProtocols = applicationProtocols is { Count: > 0 } ? [.. applicationProtocols.Select(static protocol => new SslApplicationProtocol(protocol))] : null,
			};
		}

		_listener.Start();
		Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
		_accepting = Task.Run(AcceptAsync);
	}

	public HttpTestServer(HttpTestReply reply, X509Certificate2? certificate = null, IReadOnlyList<X509Certificate2>? chain = null, SslProtocols protocols = SslProtocols.Tls12 | SslProtocols.Tls13, IReadOnlyList<string>? applicationProtocols = null)
		: this((_, _) => reply, certificate, chain, protocols, applicationProtocols)
	{
	}

	public int Port { get; }

	public int Accepted
		=> Volatile.Read(ref _accepted);

	/// <summary>How many TLS handshakes completed.</summary>
	public int Handshakes
		=> Volatile.Read(ref _handshakes);

	public int HandshakeFailures
		=> Volatile.Read(ref _handshakeFailures);

	/// <summary>How many connections the client ended (or dropped) after the handshake without a complete request, or while the server waited for it to end.</summary>
	public int EndedByClient
		=> Volatile.Read(ref _endedByClient);

	/// <summary>The requests that were read, in the order they came.</summary>
	public IReadOnlyList<HttpTestRequest> Requests
	{
		get
		{
			lock (_gate)
				return [.. _requests];
		}
	}

	/// <summary>The type of every TLS record that the clients sent, in the order they came (0x16 handshake, 0x14 change of cipher, 0x15 alert, 0x17 application data; with TLS 1.3 all that follows the handshake looks like 0x17).</summary>
	public IReadOnlyList<byte> RecordTypes
	{
		get
		{
			lock (_gate)
				return [.. _recordTypes];
		}
	}

	/// <summary>The server name that each client asked for in the handshake (SNI); empty when it asked for none.</summary>
	public IReadOnlyList<string> ServerNames
	{
		get
		{
			lock (_gate)
				return [.. _serverNames];
		}
	}

	public string AuthorityText
		=> $"127.0.0.1:{Port.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

	public Task<bool> WaitForEndedAsync(int count, TimeSpan timeout, CancellationToken cancellationToken)
		=> TestWait.UntilAsync(() => EndedByClient >= count, timeout, cancellationToken);

	public Task<bool> WaitForRequestsAsync(int count, TimeSpan timeout, CancellationToken cancellationToken)
		=> TestWait.UntilAsync(() => Requests.Count >= count, timeout, cancellationToken);

	public async ValueTask DisposeAsync()
	{
		await _stop.CancelAsync().ConfigureAwait(false);
		_listener.Stop();

		try
		{
			await _accepting.ConfigureAwait(false);
		}
		catch (OperationCanceledException)
		{
		}

		_stop.Dispose();
		TestCertificateStores.RemoveIntermediates(_intermediates);
	}

	private async Task AcceptAsync()
	{
		List<Task> handlers = [];

		try
		{
			while (!_stop.IsCancellationRequested)
			{
				Socket socket = await _listener.AcceptSocketAsync(_stop.Token).ConfigureAwait(false);

				_ = Interlocked.Increment(ref _accepted);
				handlers.Add(HandleAsync(socket));
			}
		}
		catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
		{
		}

		await Task.WhenAll(handlers).ConfigureAwait(false);
	}

	private async Task HandleAsync(Socket socket)
	{
		using (socket)
		{
			await using NetworkStream network = new(socket, ownsSocket: false);

			try
			{
				Stream stream = network;
				SslStream? tls = null;

				if (_tls is not null)
				{
					tls = new SslStream(new RecordSpyStream(network, type =>
					{
						lock (_gate)
							_recordTypes.Add(type);
					}), leaveInnerStreamOpen: true);

					try
					{
						await tls.AuthenticateAsServerAsync(_tls, _stop.Token).ConfigureAwait(false);
					}
					catch (Exception ex) when (ex is AuthenticationException or IOException or NotSupportedException)
					{
						_ = Interlocked.Increment(ref _handshakeFailures);
						await tls.DisposeAsync().ConfigureAwait(false);

						return;
					}

					lock (_gate)
						_serverNames.Add(tls.TargetHostName ?? string.Empty);

					_ = Interlocked.Increment(ref _handshakes);
					stream = tls;
				}

				try
				{
					await ServeAsync(socket, stream, tls).ConfigureAwait(false);
				}
				finally
				{
					if (tls is not null)
						await tls.DisposeAsync().ConfigureAwait(false);
				}
			}
			catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
			{
			}
		}
	}

	private async Task ServeAsync(Socket socket, Stream stream, SslStream? tls)
	{
		HttpTestRequest? request = await ReadRequestAsync(stream).ConfigureAwait(false);

		if (request is null)
		{
			_ = Interlocked.Increment(ref _endedByClient);

			return;
		}

		int index;

		lock (_gate)
		{
			index = _requests.Count;
			_requests.Add(request);
		}

		HttpTestReply reply = _script(request, index);

		foreach ((TimeSpan delay, byte[] data) in reply.Pieces)
		{
			if (delay > TimeSpan.Zero)
				await Task.Delay(delay, _stop.Token).ConfigureAwait(false);

			await stream.WriteAsync(data, _stop.Token).ConfigureAwait(false);
			await stream.FlushAsync(_stop.Token).ConfigureAwait(false);
		}

		switch (reply.End)
		{
			case HttpTestEnd.Reset:
				socket.LingerState = new LingerOption(enable: true, seconds: 0);

				return;

			case HttpTestEnd.Hang:
				byte[] buffer = new byte[256];

				try
				{
					while (await stream.ReadAsync(buffer, _stop.Token).ConfigureAwait(false) > 0)
					{
					}
				}
				catch (IOException)
				{
					// A client that drops the connection without the closing message of TLS has ended it too.
				}

				_ = Interlocked.Increment(ref _endedByClient);

				return;

			default:
				if (tls is not null)
					await tls.ShutdownAsync().ConfigureAwait(false);

				return;
		}
	}

	private async Task<HttpTestRequest?> ReadRequestAsync(Stream stream)
	{
		List<byte> head = [];
		byte[] one = new byte[1];

		while (!EndsWithBlankLine(head))
		{
			int read;

			try
			{
				read = head.Count > 128 * 1024 ? 0 : await stream.ReadAsync(one, _stop.Token).ConfigureAwait(false);
			}
			catch (IOException)
			{
				// A client that drops the connection without the closing message of TLS has ended it too.
				return null;
			}

			if (read is 0)
				return null;

			head.Add(one[0]);
		}

		string text = Encoding.Latin1.GetString([.. head]);
		string[] lines = text.Split("\r\n", StringSplitOptions.None);
		string[] first = lines[0].Split(' ');
		List<(string, string)> headers = [];

		foreach (string line in lines.Skip(1).TakeWhile(static l => l.Length > 0))
		{
			int colon = line.IndexOf(':', StringComparison.Ordinal);

			headers.Add((line[..colon], line[(colon + 1)..].Trim()));
		}

		int length = headers.Where(static h => string.Equals(h.Item1, "Content-Length", StringComparison.OrdinalIgnoreCase)).Select(static h => int.Parse(h.Item2, System.Globalization.CultureInfo.InvariantCulture)).FirstOrDefault();
		byte[] body = new byte[length];

		await stream.ReadExactlyAsync(body, _stop.Token).ConfigureAwait(false);

		return new HttpTestRequest(first[0], first[1], headers, body, text);
	}

	private static bool EndsWithBlankLine(List<byte> bytes)
		=> bytes.Count >= 4 && bytes[^4] is (byte)'\r' && bytes[^3] is (byte)'\n' && bytes[^2] is (byte)'\r' && bytes[^1] is (byte)'\n';
}

/// <summary>
/// What a probe needs in order to meet a server "on the internet" without going there: names that resolve to addresses of the public ranges, and a connector that takes every connection to
/// the server of the test on the loopback address. The addresses are never contacted.
/// </summary>
internal static class HttpTestNetwork
{
	public static async ValueTask<Stream> ConnectAsync(int port, CancellationToken token)
	{
		Socket socket = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };

		try
		{
			await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, port), token).ConfigureAwait(false);

			return new NetworkStream(socket, ownsSocket: true);
		}
		catch
		{
			socket.Dispose();

			throw;
		}
	}

	public static ScriptedConnector ConnectorTo(HttpTestServer server)
		=> new((_, token) => ConnectAsync(server.Port, token));

	/// <summary>A resolver that knows the names it is given (each with its addresses) and answers every other name with <see cref="NameResolution.NotFound"/>.</summary>
	public static ScriptedResolver Resolver(params (string Host, string[] Addresses)[] hosts)
	{
		Dictionary<string, IPAddress[]> known = hosts.ToDictionary(static h => h.Host, static h => h.Addresses.Select(IPAddress.Parse).ToArray(), StringComparer.Ordinal);

		return new((host, _) => ValueTask.FromResult(known.TryGetValue(host, out IPAddress[]? addresses) ? new Resolution(NameResolution.Resolved, addresses, null) : Resolution.Of(NameResolution.NotFound)));
	}
}
