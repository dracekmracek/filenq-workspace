// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using FilenQ.TestSupport;
using Microsoft.Extensions.Logging;

namespace FilenQ.Connections.Tests;

internal static class TunnelTestHelpers
{
	public static HostEndpoint EndpointOf(SshdFixture sshd)
		=> new("127.0.0.1", sshd.Port);

	public static SshTunnelOptions Options(
		SshdFixture sshd,
		IHostKeyStore store,
		int remotePort,
		string? privateKeyPath = null,
		Func<CancellationToken, ValueTask<string?>>? passphraseProvider = null,
		IReadOnlyCollection<string>? pins = null,
		ILogger? logger = null,
		TimeSpan? keepAlive = null,
		int localPort = 0)
	{
		return new SshTunnelOptions
		{
			LocalPort = localPort,
			Host = "127.0.0.1",
			Port = sshd.Port,
			UserName = sshd.UserName,
			Authentication = new PrivateKeyAuthentication(privateKeyPath ?? sshd.AuthorizedClientKeyPath, passphraseProvider),
			HostKeys = store,
			PinnedHostKeyFingerprints = pins,
			RemoteHost = "127.0.0.1",
			RemotePort = remotePort,
			ConnectTimeout = TimeSpan.FromSeconds(10),
			KeepAliveInterval = keepAlive ?? TimeSpan.FromSeconds(30),
			Logger = logger,
		};
	}

	/// <summary>Records the user's approval of the server's host key, exactly as an application would after showing the fingerprint.</summary>
	public static ValueTask TrustAsync(IHostKeyStore store, SshdFixture sshd, CancellationToken cancellationToken)
		=> store.AddAsync(new TrustedHostKey(EndpointOf(sshd), sshd.HostKey, DateTimeOffset.UtcNow), cancellationToken);

	/// <summary>Sends random bytes through <paramref name="endpoint"/> and requires the identical bytes back.</summary>
	public static async Task AssertEchoAsync(IPEndPoint endpoint, int length, CancellationToken cancellationToken)
	{
		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(20));

		using TcpClient client = new();
		await client.ConnectAsync(endpoint, timeout.Token);
		NetworkStream stream = client.GetStream();

		byte[] payload = RandomNumberGenerator.GetBytes(length);
		byte[] echoed = new byte[length];

		// Write and read concurrently so large payloads cannot deadlock on full socket buffers.
		Task write = stream.WriteAsync(payload, timeout.Token).AsTask();
		await stream.ReadExactlyAsync(echoed, timeout.Token);
		await write;

		Assert.IsTrue(payload.AsSpan().SequenceEqual(echoed), "the bytes that came back through the tunnel differ from the bytes sent");
	}

	/// <summary>Waits until the SSH server has logged the end of a connection so a following "never happened" assertion is meaningful.</summary>
	public static async Task AssertNoAuthenticationAttemptAsync(SshdFixture sshd)
	{
		Assert.IsTrue(
			await sshd.WaitForLogAsync("[preauth]", TimeSpan.FromSeconds(10)),
			"the server never logged the end of the pre-authentication connection. Log:" + Environment.NewLine + sshd.Log);

		foreach (string marker in new[] { "Accepted publickey", "Failed publickey", "Postponed publickey", "Accepted password", "Failed password" })
			Assert.DoesNotContain(marker, sshd.Log, StringComparison.Ordinal, "the server saw an authentication attempt although the host key was not trusted");
	}
}
