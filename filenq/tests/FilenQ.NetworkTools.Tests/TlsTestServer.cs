// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using FilenQ.TestSupport;

namespace FilenQ.NetworkTools.Tests;

/// <summary>What a <see cref="TlsTestServer"/> does with a connection.</summary>
internal enum TlsServerBehavior
{
	/// <summary>A TLS handshake, and then it reads (and counts) whatever the client sends until the client ends the connection.</summary>
	Handshake,

	/// <summary>Answers a TLS hello with plain text, as a server that does not speak TLS does.</summary>
	PlainText,

	/// <summary>Accepts the connection and never says anything.</summary>
	Silent,

	/// <summary>Closes the connection at once.</summary>
	CloseAtOnce,
}

/// <summary>A TLS server on a loopback port, with the certificate and the protocols that a test gives it, that counts what clients send after the handshake.</summary>
internal sealed class TlsTestServer : IAsyncDisposable
{
	private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
	private readonly CancellationTokenSource _stop = new();
	private readonly SslServerAuthenticationOptions _options;
	private readonly TlsServerBehavior _behavior;
	private readonly Task _accepting;
	private readonly Lock _gate = new();
	private readonly List<string> _serverNames = [];
	private readonly List<byte> _recordTypes = [];
	private readonly IReadOnlyList<X509Certificate2>? _intermediates;
	private int _accepted;
	private int _handshakes;
	private int _handshakeFailures;
	private int _endedByClient;
	private int _endedAbruptly;
	private long _applicationBytes;
	private string? _lastFailure;

	public TlsTestServer(X509Certificate2 certificate, IReadOnlyList<X509Certificate2>? chain = null, SslProtocols protocols = SslProtocols.Tls12 | SslProtocols.Tls13, IReadOnlyList<string>? applicationProtocols = null, TlsServerBehavior behavior = TlsServerBehavior.Handshake)
	{
		_behavior = behavior;
		_intermediates = chain;
		_options = new SslServerAuthenticationOptions
		{
			ServerCertificateContext = SslStreamCertificateContext.Create(certificate, chain is null ? null : new X509Certificate2Collection(chain.ToArray()), offline: true),
			EnabledSslProtocols = protocols,
			ClientCertificateRequired = false,
			ApplicationProtocols = applicationProtocols is { Count: > 0 } ? [.. applicationProtocols.Select(static protocol => new SslApplicationProtocol(protocol))] : null,
		};

		_listener.Start();
		Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
		_accepting = Task.Run(AcceptAsync);
	}

	public int Port { get; }

	public int Accepted
		=> Volatile.Read(ref _accepted);

	/// <summary>How many handshakes completed.</summary>
	public int Handshakes
		=> Volatile.Read(ref _handshakes);

	/// <summary>How many handshakes the server saw fail.</summary>
	public int HandshakeFailures
		=> Volatile.Read(ref _handshakeFailures);

	/// <summary>What the last failed handshake of the server was, with the exception inside; for the message of a test that expected a handshake to complete.</summary>
	public string? LastHandshakeFailure
		=> Volatile.Read(ref _lastFailure);

	/// <summary>How many connections the client ended, after a handshake, with the message that closes TLS.</summary>
	public int EndedByClient
		=> Volatile.Read(ref _endedByClient);

	/// <summary>How many connections the client dropped, after a handshake, without that message.</summary>
	public int EndedAbruptly
		=> Volatile.Read(ref _endedAbruptly);

	/// <summary>The server name that each client asked for in the handshake (SNI); empty when it asked for none, as a client that connects to an address does.</summary>
	public IReadOnlyList<string> ServerNames
	{
		get
		{
			lock (_gate)
				return [.. _serverNames];
		}
	}

	/// <summary>The type of every TLS record that the clients sent, in the order they came (0x16 handshake, 0x14 change of cipher, 0x15 alert, 0x17 application data; with TLS 1.3 all that follows the hello is 0x17).</summary>
	public IReadOnlyList<byte> RecordTypes
	{
		get
		{
			lock (_gate)
				return [.. _recordTypes];
		}
	}

	/// <summary>How many bytes of application data the clients sent after the handshake.</summary>
	public long ApplicationBytes
		=> Interlocked.Read(ref _applicationBytes);

	public Task<bool> WaitForEndedAsync(int count, TimeSpan timeout, CancellationToken cancellationToken)
		=> TestWait.UntilAsync(() => EndedByClient >= count, timeout, cancellationToken);

	public Task<bool> WaitForAcceptedAsync(int count, TimeSpan timeout, CancellationToken cancellationToken)
		=> TestWait.UntilAsync(() => Accepted >= count, timeout, cancellationToken);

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
				switch (_behavior)
				{
					case TlsServerBehavior.CloseAtOnce:
						return;

					case TlsServerBehavior.Silent:
						await Task.Delay(Timeout.Infinite, _stop.Token).ConfigureAwait(false);

						return;

					case TlsServerBehavior.PlainText:
						await network.WriteAsync("SSH-2.0-NotTls_1.0\r\n"u8.ToArray(), _stop.Token).ConfigureAwait(false);
						await Task.Delay(Timeout.Infinite, _stop.Token).ConfigureAwait(false);

						return;
				}

				await using RecordSpyStream spied = new(network, type =>
				{
					lock (_gate)
						_recordTypes.Add(type);
				});
				await using SslStream tls = new(spied, leaveInnerStreamOpen: true);

				try
				{
					await tls.AuthenticateAsServerAsync(_options, _stop.Token).ConfigureAwait(false);
				}
				catch (Exception ex) when (ex is AuthenticationException or IOException or NotSupportedException)
				{
					_ = Interlocked.Increment(ref _handshakeFailures);
					Volatile.Write(ref _lastFailure, $"{ex.GetType().Name} 0x{ex.HResult:X8}: {ex.Message}" + (ex.InnerException is { } inner ? $" <- {inner.GetType().Name} 0x{inner.HResult:X8}: {inner.Message}" : string.Empty));

					return;
				}

				lock (_gate)
					_serverNames.Add(tls.TargetHostName ?? string.Empty);

				_ = Interlocked.Increment(ref _handshakes);

				byte[] buffer = new byte[1024];

				while (true)
				{
					int read = await tls.ReadAsync(buffer, _stop.Token).ConfigureAwait(false);

					if (read is 0)
					{
						_ = Interlocked.Increment(ref _endedByClient);

						return;
					}

					_ = Interlocked.Add(ref _applicationBytes, read);
				}
			}
			catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
			{
				if (_behavior is TlsServerBehavior.Handshake && ex is IOException or SocketException)
					_ = Interlocked.Increment(ref _endedAbruptly);
			}
		}
	}
}

/// <summary>
/// A stream that passes everything through and reads the headers of the TLS records in what was read from it, so that a test can see what kind of record a client sent (the type of a record is
/// not encrypted in TLS 1.2, so that an alert can be told from application data without keys).
/// </summary>
internal sealed class RecordSpyStream(Stream inner, Action<byte> onRecord) : Stream
{
	private int _headerLength;
	private byte _type;
	private int _lengthHigh;
	private int _bodyLeft;

	public override bool CanRead => true;

	public override bool CanSeek => false;

	public override bool CanWrite => true;

	public override long Length => throw new NotSupportedException();

	public override long Position
	{
		get => throw new NotSupportedException();
		set => throw new NotSupportedException();
	}

	public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
	{
		int read = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);

		Observe(buffer.Span[..read]);

		return read;
	}

	public override int Read(byte[] buffer, int offset, int count)
	{
		int read = inner.Read(buffer, offset, count);

		Observe(buffer.AsSpan(offset, read));

		return read;
	}

	public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
		=> inner.WriteAsync(buffer, cancellationToken);

	public override void Write(byte[] buffer, int offset, int count)
		=> inner.Write(buffer, offset, count);

	public override void Flush()
		=> inner.Flush();

	public override Task FlushAsync(CancellationToken cancellationToken)
		=> inner.FlushAsync(cancellationToken);

	public override long Seek(long offset, SeekOrigin origin)
		=> throw new NotSupportedException();

	public override void SetLength(long value)
		=> throw new NotSupportedException();

	private void Observe(ReadOnlySpan<byte> data)
	{
		foreach (byte value in data)
		{
			if (_bodyLeft > 0)
			{
				_bodyLeft--;

				continue;
			}

			switch (_headerLength)
			{
				case 0:
					_type = value;
					_headerLength = 1;

					break;

				case 3:
					_lengthHigh = value;
					_headerLength = 4;

					break;

				case 4:
					_bodyLeft = (_lengthHigh << 8) | value;
					_headerLength = 0;
					onRecord(_type);

					break;

				default:
					_headerLength++;

					break;
			}
		}
	}
}
