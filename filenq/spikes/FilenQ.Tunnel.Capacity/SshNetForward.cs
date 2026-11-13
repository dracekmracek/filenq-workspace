// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Reflection;
using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using FilenQ.TestSupport;

/// <summary>The forward of <c>FilenQ.Connections.SshTunnel</c>, which is SSH.NET's <c>ForwardedPortLocal</c> behind FilenQ's host-key policy.</summary>
internal sealed class SshNetForward : ForwardUnderTest
{
	private readonly SshTunnel _tunnel;

	private SshNetForward(SshTunnel tunnel)
		=> _tunnel = tunnel;

	public override string Description { get; } = "SSH.NET "
		+ (typeof(Renci.SshNet.SshClient).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "(version unknown)")
		+ ", through FilenQ.Connections.SshTunnel (ForwardedPortLocal)";

	public override IPEndPoint LocalEndPoint => _tunnel.LocalEndPoint;

	public override string State => _tunnel.State.ToString();

	public static async Task<ForwardUnderTest> StartAsync(SshdFixture sshd, int destinationPort, CancellationToken cancellationToken)
	{
		InMemoryHostKeyStore store = new();
		await store.AddAsync(new TrustedHostKey(new HostEndpoint("127.0.0.1", sshd.Port), sshd.HostKey, DateTimeOffset.UtcNow), cancellationToken);

		SshTunnelOptions options = new()
		{
			Host = "127.0.0.1",
			Port = sshd.Port,
			UserName = sshd.UserName,
			Authentication = new PrivateKeyAuthentication(sshd.AuthorizedClientKeyPath),
			HostKeys = store,
			RemoteHost = "127.0.0.1",
			RemotePort = destinationPort,
			ConnectTimeout = TimeSpan.FromSeconds(10),
		};

		return new SshNetForward(await SshTunnel.StartAsync(options, cancellationToken));
	}

	public override ValueTask DisposeAsync()
		=> _tunnel.DisposeAsync();
}
