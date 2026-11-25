// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilenQ.Ftp;

/// <summary>
/// Finds out whether an FTP server's certificate is accepted without logging in: the control connection is opened, encrypted and checked the way a session checks it, and then closed.
/// Neither a user name nor a password is sent, so a person can be asked whether to trust a certificate before they are asked for a password, as they are for the key of an SSH server.
/// </summary>
/// <remarks>
/// The same <see cref="FtpConnectionOptions"/> as for <see cref="FtpSession.ConnectAsync"/> decide what is accepted (the names, the authorities, the pins), and the check is the one of the
/// session. A server that shows another certificate to the connection that follows still fails that connection with an <see cref="FtpCertificateException"/>.
/// </remarks>
public static class FtpCertificateProbe
{
	private const int MaxReplyLines = 64;
	private const int MaxReplyLineBytes = 4096;

	private static readonly TimeSpan GoodbyeTimeout = TimeSpan.FromSeconds(2);
	private static readonly byte[] AuthTls = "AUTH TLS\r\n"u8.ToArray();
	private static readonly byte[] Quit = "QUIT\r\n"u8.ToArray();

	/// <summary>
	/// Connects, encrypts the connection and checks the certificate, then ends the connection without a login. <see cref="FtpConnectionOptions.UserName"/> and
	/// <see cref="FtpConnectionOptions.Password"/> are required by the type and never sent: a caller that has none yet gives placeholders.
	/// </summary>
	/// <returns>The certificate that the server presented and that is accepted, or <see langword="null"/> when the connection is not encrypted and there is no certificate to check (nothing is connected then).</returns>
	/// <exception cref="FtpCertificateException">The certificate was refused (or the server presented none).</exception>
	/// <exception cref="FtpOperationException">
	/// No connection could be made (<see cref="FtpFailureReason.ConnectionFailed"/>), the server did not answer in time (<see cref="FtpFailureReason.OperationTimedOut"/>), it does not take connections
	/// now (<see cref="FtpFailureReason.ServiceUnavailable"/>) or it does not offer the encryption that was asked for (<see cref="FtpFailureReason.EncryptionNotAvailable"/>).
	/// </exception>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
	public static async Task<FtpCertificateInfo?> CheckAsync(FtpConnectionOptions connection, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(connection);
		connection.Validate();

		if (connection.Encryption is FtpEncryption.None)
			return null;

		ILogger logger = connection.Logger ?? NullLogger.Instance;
		string endpoint = FtpSession.FormatEndpoint(connection.Host, connection.EffectivePort);
		FtpCertificateValidator validator = new(connection.CertificateName, connection.RootCertificates, connection.TrustedCertificateFingerprints, requirePinned: connection.RequirePinnedCertificate);
		FtpCertificateInfo? accepted = null;

		using CancellationTokenSource connecting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		connecting.CancelAfter(connection.ConnectTimeout);

		using Socket socket = new(SocketType.Stream, ProtocolType.Tcp);

		try
		{
			await socket.ConnectAsync(connection.Host, connection.EffectivePort, connecting.Token).ConfigureAwait(false);

			await using NetworkStream network = new(socket, ownsSocket: false);

			if (connection.Encryption is FtpEncryption.Explicit)
				await AskForEncryptionAsync(network, endpoint, logger, connecting.Token).ConfigureAwait(false);

			await using SslStream tls = new(network, leaveInnerStreamOpen: true);

			await tls.AuthenticateAsClientAsync(
				new SslClientAuthenticationOptions
				{
					TargetHost = connection.Host,
					EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
					CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
					RemoteCertificateValidationCallback = (_, certificate, chain, _) =>
					{
						FtpCertificateVerdict verdict = validator.Evaluate(certificate, chain, isDataConnection: false);
						accepted = verdict.Accepted ? verdict.Certificate : null;

						return verdict.Accepted;
					},
				},
				connecting.Token).ConfigureAwait(false);

			await SayGoodbyeAsync(tls, endpoint, cancellationToken).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
		{
			throw new FtpOperationException(FtpFailureReason.OperationTimedOut, $"FTP server {endpoint} did not answer in time while its certificate was being checked.");
		}
		catch (AuthenticationException ex) when (validator.LastRejected is { } rejected)
		{
			if (rejected.Certificate is { } certificate)
				FtpLog.CertificateRefused(logger, endpoint, certificate.FingerprintSha256, rejected.Problems);

			throw new FtpCertificateException(rejected.Certificate, rejected.Problems, $"The certificate of FTP server {endpoint} was not accepted ({rejected.Problems}).", ex);
		}
		catch (AuthenticationException ex)
		{
			FtpLog.EncryptionNotOffered(logger, endpoint);

			throw new FtpOperationException(FtpFailureReason.EncryptionNotAvailable, $"The encryption with FTP server {endpoint} could not be set up.", null, ex);
		}
		catch (Exception ex) when (ex is SocketException or IOException)
		{
			throw new FtpOperationException(FtpFailureReason.ConnectionFailed, $"No connection to FTP server {endpoint} could be made.", null, ex);
		}

		FtpLog.CertificateChecked(logger, endpoint, accepted?.FingerprintSha256 ?? string.Empty);

		return accepted;
	}

	/// <summary>Reads the greeting of the server and asks to encrypt the control connection; the reply of the server says whether it will.</summary>
	private static async Task AskForEncryptionAsync(Stream stream, string endpoint, ILogger logger, CancellationToken cancellationToken)
	{
		int greeting = await ReadReplyAsync(stream, endpoint, cancellationToken).ConfigureAwait(false);

		if (greeting is not 220)
		{
			FtpFailureReason reason = greeting / 100 is 4 ? FtpFailureReason.ServiceUnavailable : FtpFailureReason.ConnectionFailed;

			throw new FtpOperationException(reason, $"FTP server {endpoint} is not ready to take a connection.", null, null, greeting);
		}

		await stream.WriteAsync(AuthTls, cancellationToken).ConfigureAwait(false);
		await stream.FlushAsync(cancellationToken).ConfigureAwait(false);

		int reply = await ReadReplyAsync(stream, endpoint, cancellationToken).ConfigureAwait(false);

		if (reply is not 234)
		{
			// Whatever the code, a server that does not agree to encrypt is a server that does not offer it, as for a session.
			FtpLog.EncryptionNotOffered(logger, endpoint);

			throw new FtpOperationException(FtpFailureReason.EncryptionNotAvailable, $"FTP server {endpoint} does not offer the encryption that was asked for.", null, null, reply);
		}
	}

	/// <summary>Ends the conversation politely. Nothing of it matters: the certificate is decided, and a server that does not answer is not waited for.</summary>
	private static async Task SayGoodbyeAsync(Stream stream, string endpoint, CancellationToken cancellationToken)
	{
		using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		limit.CancelAfter(GoodbyeTimeout);

		try
		{
			await stream.WriteAsync(Quit, limit.Token).ConfigureAwait(false);
			await stream.FlushAsync(limit.Token).ConfigureAwait(false);
			_ = await ReadReplyAsync(stream, endpoint, limit.Token).ConfigureAwait(false);
		}
		catch (Exception ex) when ((ex is IOException or SocketException or OperationCanceledException or FtpOperationException) && !cancellationToken.IsCancellationRequested)
		{
			// The server did not say goodbye in the time it was given, or it hung up: the check is done either way.
		}
	}

	/// <summary>Reads one reply of the control connection (several lines when the code is followed by a dash) and returns its code.</summary>
	private static async Task<int> ReadReplyAsync(Stream stream, string endpoint, CancellationToken cancellationToken)
	{
		int code = -1;

		for (int count = 0; count < MaxReplyLines; count++)
		{
			string line = await ReadLineAsync(stream, endpoint, cancellationToken).ConfigureAwait(false);

			if (code < 0)
			{
				if (!TryReadCode(line, out code))
					throw NotAnFtpServer(endpoint);

				if (line.Length is 3 || line[3] is ' ')
					return code;

				if (line[3] is not '-')
					throw NotAnFtpServer(endpoint);
			}
			else if (TryReadCode(line, out int last) && last == code && (line.Length is 3 || line[3] is ' '))
			{
				return code;
			}
		}

		throw NotAnFtpServer(endpoint);
	}

	private static async Task<string> ReadLineAsync(Stream stream, string endpoint, CancellationToken cancellationToken)
	{
		byte[] one = new byte[1];
		List<byte> line = [];

		while (true)
		{
			if (await stream.ReadAsync(one, cancellationToken).ConfigureAwait(false) is 0)
				throw new FtpOperationException(FtpFailureReason.ConnectionFailed, $"FTP server {endpoint} closed the connection.");

			if (one[0] is (byte)'\n')
				break;

			if (line.Count >= MaxReplyLineBytes)
				throw NotAnFtpServer(endpoint);

			line.Add(one[0]);
		}

		if (line.Count > 0 && line[^1] is (byte)'\r')
			line.RemoveAt(line.Count - 1);

		return Encoding.Latin1.GetString([.. line]);
	}

	private static bool TryReadCode(string line, out int code)
	{
		code = 0;

		return line.Length >= 3 && int.TryParse(line.AsSpan(0, 3), NumberStyles.None, CultureInfo.InvariantCulture, out code) && code is >= 100 and <= 599;
	}

	private static FtpOperationException NotAnFtpServer(string endpoint)
		=> new(FtpFailureReason.ConnectionFailed, $"{endpoint} did not answer like an FTP server.");
}
