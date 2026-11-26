// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace FilenQ.NetworkTools.Tests;

/// <summary>What the TLS stack of the machine that runs the tests can do. The tests state the difference and do not skip it: a platform that cannot speak a version must report that, and says how.</summary>
internal static class TlsPlatform
{
	private static readonly Lazy<Task<bool>> Tls13 = new(DetectTls13Async);

	/// <summary>True when a TLS 1.3 handshake between two .NET endpoints on this machine completes. The libraries of Linux and Windows 11 do it; the one of macOS does not.</summary>
	public static Task<bool> SupportsTls13Async()
		=> Tls13.Value;

	private static async Task<bool> DetectTls13Async()
	{
		using X509Certificate2 certificate = TlsTestCertificates.CreateSelfSignedServer("tls13.probe.test", ["tls13.probe.test"]);
		await using TlsTestServer server = new(certificate, protocols: SslProtocols.Tls13);

		using TcpClient client = new();
		using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));

		try
		{
			await client.ConnectAsync(IPAddress.Loopback, server.Port, timeout.Token).ConfigureAwait(false);

			await using SslStream tls = new(client.GetStream());

			await tls.AuthenticateAsClientAsync(
				new SslClientAuthenticationOptions
				{
					TargetHost = "tls13.probe.test",
					EnabledSslProtocols = SslProtocols.Tls13,
					RemoteCertificateValidationCallback = (_, presented, _, _) => presented is not null && presented.GetCertHash().AsSpan().SequenceEqual(certificate.GetCertHash()),
				},
				timeout.Token).ConfigureAwait(false);

			return tls.SslProtocol is SslProtocols.Tls13;
		}
		catch (Exception ex) when (ex is AuthenticationException or IOException or NotSupportedException or SocketException)
		{
			return false;
		}
	}
}
