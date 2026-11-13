// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace FilenQ.UpstreamCharacterization.Tests;

/// <summary>How the fake server behaves towards a client.</summary>
public enum FakeFtpMode
{
	/// <summary>Plain FTP. <c>AUTH</c> is answered with 534 (TLS not available).</summary>
	PlainOnly,

	/// <summary>Plain FTP that upgrades after <c>AUTH TLS</c> (explicit FTPS), using a self-signed certificate.</summary>
	ExplicitTlsOffered,

	/// <summary>TLS from the first byte (implicit FTPS, normally port 990), using a self-signed certificate.</summary>
	ImplicitTls,
}

/// <summary>
/// A synthetic, in-process FTP server on the loopback interface, serving exactly one connection. It exists to observe what an
/// FTP client really puts on the wire. It records two independent things:
/// <list type="bullet">
/// <item><see cref="Commands"/>: the commands the server could read, after any TLS decryption.</item>
/// <item><see cref="WireContains"/>: the raw bytes received from the socket, before any TLS decryption.</item>
/// </list>
/// Together they prove cleartext (the secret is in the wire bytes) and encryption (it is in the commands but not in the wire
/// bytes). Nothing about the server-side TLS handshake is ever used as evidence: with TLS 1.3 the server finishes its handshake
/// call before it learns that the client rejected the certificate, so "the server handshake returned" means nothing.
/// It speaks just enough FTP for a client to log in and say goodbye. It serves no files and holds no real secrets.
/// </summary>
internal sealed class FakeFtpServer : IAsyncDisposable
{
	private static readonly Lazy<X509Certificate2> SharedCertificate = new(CreateSelfSignedCertificate);

	private readonly TcpListener _listener;
	private readonly FakeFtpMode _mode;
	private readonly CancellationTokenSource _stop = new();
	private readonly MemoryStream _wire = new();
	private readonly List<string> _commands = [];
	private readonly TaskCompletionSource _sessionEnded = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly Task _serving;

	private FakeFtpServer(FakeFtpMode mode)
	{
		_mode = mode;
		_listener = new TcpListener(IPAddress.Loopback, 0);
		_listener.Start();
		Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
		_serving = Task.Run(ServeAsync);
	}

	public int Port { get; }

	/// <summary>Commands as the server read them (decrypted if the session was upgraded to TLS).</summary>
	public IReadOnlyList<string> Commands
	{
		get
		{
			lock (_commands)
			{
				return [.. _commands];
			}
		}
	}

	public static FakeFtpServer Start(FakeFtpMode mode) => new(mode);

	/// <summary>True if the ASCII text appears in the raw bytes the socket delivered, i.e. it travelled unencrypted.</summary>
	public bool WireContains(string asciiText)
	{
		byte[] needle = Encoding.ASCII.GetBytes(asciiText);
		byte[] haystack;
		lock (_wire)
		{
			haystack = _wire.ToArray();
		}

		return haystack.AsSpan().IndexOf(needle) >= 0;
	}

	/// <summary>Completes when the connection ended for any reason (QUIT, client closed it, client aborted the TLS handshake).</summary>
	public Task WaitForSessionEndAsync(CancellationToken cancellationToken)
		=> _sessionEnded.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);

	public async ValueTask DisposeAsync()
	{
		await _stop.CancelAsync();
		_listener.Stop();
		try
		{
			await _serving.WaitAsync(TimeSpan.FromSeconds(10));
		}
		catch (TimeoutException)
		{
			// The test that owns this server has already finished; an unresponsive session must not hang the run.
		}

		_stop.Dispose();
		_wire.Dispose();
	}

	private async Task ServeAsync()
	{
		try
		{
			CancellationToken token = _stop.Token;
			using TcpClient client = await _listener.AcceptTcpClientAsync(token);
			Stream stream = new WireRecorder(client.GetStream(), _wire);

			if (_mode == FakeFtpMode.ImplicitTls)
			{
				stream = await UpgradeToTlsAsync(stream, token);
			}

			await SendAsync(stream, "220 fake ftp ready\r\n", token);

			while (await ReadLineAsync(stream, token) is { } line)
			{
				lock (_commands)
				{
					_commands.Add(line);
				}

				string verb = line.Split(' ', 2)[0].ToUpperInvariant();
				if (verb == "AUTH" && _mode == FakeFtpMode.ExplicitTlsOffered)
				{
					await SendAsync(stream, "234 proceed with TLS\r\n", token);
					stream = await UpgradeToTlsAsync(stream, token);
					continue;
				}

				string reply = verb switch
				{
					"AUTH" => "534 TLS not available\r\n",
					"USER" => "331 password please\r\n",
					"PASS" => "230 logged in\r\n",
					"FEAT" => "211-features\r\n PBSZ\r\n PROT\r\n211 end\r\n",
					"PBSZ" or "PROT" or "TYPE" or "OPTS" => "200 ok\r\n",
					"PWD" => "257 \"/\" is the current directory\r\n",
					"SYST" => "215 UNIX Type: L8\r\n",
					"QUIT" => "221 goodbye\r\n",
					_ => "502 not implemented\r\n",
				};
				await SendAsync(stream, reply, token);
				if (verb == "QUIT")
				{
					return;
				}
			}
		}
		catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException or AuthenticationException or ObjectDisposedException)
		{
			// Expected end of a session: the client closed the socket or aborted the handshake, or the test is over.
		}
		finally
		{
			_sessionEnded.TrySetResult();
		}
	}

	private static async Task<Stream> UpgradeToTlsAsync(Stream inner, CancellationToken cancellationToken)
	{
		SslStream tls = new(inner, leaveInnerStreamOpen: false);
		await tls.AuthenticateAsServerAsync(
			new SslServerAuthenticationOptions
			{
				ServerCertificate = SharedCertificate.Value,
				ClientCertificateRequired = false,
				EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
			},
			cancellationToken);
		return tls;
	}

	private static async Task SendAsync(Stream stream, string text, CancellationToken cancellationToken)
	{
		await stream.WriteAsync(Encoding.ASCII.GetBytes(text), cancellationToken);
		await stream.FlushAsync(cancellationToken);
	}

	/// <summary>Reads one line byte by byte, so nothing beyond the line is consumed before a possible TLS upgrade.</summary>
	private static async Task<string?> ReadLineAsync(Stream stream, CancellationToken cancellationToken)
	{
		StringBuilder line = new();
		byte[] one = new byte[1];
		while (true)
		{
			if (await stream.ReadAsync(one, cancellationToken) == 0)
			{
				return line.Length == 0 ? null : line.ToString();
			}

			if (one[0] == (byte)'\n')
			{
				return line.ToString().TrimEnd('\r');
			}

			line.Append((char)one[0]);
		}
	}

	private static X509Certificate2 CreateSelfSignedCertificate()
	{
		using RSA key = RSA.Create(2048);
		CertificateRequest request = new("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
		SubjectAlternativeNameBuilder names = new();
		names.AddIpAddress(IPAddress.Loopback);
		names.AddDnsName("localhost");
		request.CertificateExtensions.Add(names.Build());
		using X509Certificate2 ephemeral = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));

		// A server-side SslStream needs a key that the OS security package can use; round-tripping through PKCS#12 provides one on every platform.
		return X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), password: null);
	}

	/// <summary>Passes everything through and keeps a copy of every byte read from the inner stream.</summary>
	private sealed class WireRecorder(Stream inner, MemoryStream received) : Stream
	{
		public override bool CanRead => inner.CanRead;

		public override bool CanSeek => false;

		public override bool CanWrite => inner.CanWrite;

		public override long Length => throw new NotSupportedException();

		public override long Position
		{
			get => throw new NotSupportedException();
			set => throw new NotSupportedException();
		}

		public override void Flush() => inner.Flush();

		public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

		public override int Read(byte[] buffer, int offset, int count)
		{
			int read = inner.Read(buffer, offset, count);
			Record(buffer.AsSpan(offset, read));
			return read;
		}

		public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
		{
			int read = await inner.ReadAsync(buffer, cancellationToken);
			Record(buffer.Span[..read]);
			return read;
		}

		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

		public override void SetLength(long value) => throw new NotSupportedException();

		public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);

		public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
			=> inner.WriteAsync(buffer, cancellationToken);

		protected override void Dispose(bool disposing)
		{
			if (disposing)
			{
				inner.Dispose();
			}

			base.Dispose(disposing);
		}

		private void Record(ReadOnlySpan<byte> bytes)
		{
			lock (received)
			{
				received.Write(bytes);
			}
		}
	}
}
