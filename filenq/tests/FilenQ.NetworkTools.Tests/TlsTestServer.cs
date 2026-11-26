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
	private int _accepted;
	private int _handshakes;
	private int _handshakeFailures;
	private int _endedByClient;
	private int _endedAbruptly;
	private long _applicationBytes;

	public TlsTestServer(X509Certificate2 certificate, IReadOnlyList<X509Certificate2>? chain = null, SslProtocols protocols = SslProtocols.Tls12 | SslProtocols.Tls13, IReadOnlyList<string>? applicationProtocols = null, TlsServerBehavior behavior = TlsServerBehavior.Handshake)
	{
		_behavior = behavior;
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

	/// <summary>How many connections the client ended, after a handshake, with the message that closes TLS.</summary>
	public int EndedByClient
		=> Volatile.Read(ref _endedByClient);

	/// <summary>How many connections the client dropped, after a handshake, without that message.</summary>
	public int EndedAbruptly
		=> Volatile.Read(ref _endedAbruptly);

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

				await using SslStream tls = new(network, leaveInnerStreamOpen: true);

				try
				{
					await tls.AuthenticateAsServerAsync(_options, _stop.Token).ConfigureAwait(false);
				}
				catch (Exception ex) when (ex is AuthenticationException or IOException or NotSupportedException)
				{
					_ = Interlocked.Increment(ref _handshakeFailures);

					return;
				}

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
