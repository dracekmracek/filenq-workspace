// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Reflection;
using FilenQ.TestSupport;
using Tmds.Ssh;

/// <summary>
/// Tmds.Ssh's <c>StartForwardAsync</c>, used directly. The host key is trusted through a <c>known_hosts</c> file that holds exactly the
/// throwaway server's key and nothing else; the batch mode is on and no callback accepts unknown keys, so a key that does not match
/// fails the connection, as it does for the SSH.NET path.
/// </summary>
internal sealed class TmdsForward : ForwardUnderTest
{
	private readonly TempDirectory _directory;
	private readonly SshClient _client;
	private readonly LocalForward _forward;

	private TmdsForward(TempDirectory directory, SshClient client, LocalForward forward)
	{
		_directory = directory;
		_client = client;
		_forward = forward;
	}

	public override string Description { get; } = "Tmds.Ssh "
		+ (typeof(SshClient).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "(version unknown)")
		+ ", used directly (SshClient.StartForwardAsync)";

	public override IPEndPoint LocalEndPoint => (IPEndPoint)_forward.ListenEndPoint;

	public override string State
		=> _client.Disconnected.IsCancellationRequested ? "Disconnected"
		: _forward.Stopped.IsCancellationRequested ? "ForwardStopped"
		: "Running";

	public static async Task<ForwardUnderTest> StartAsync(SshdFixture sshd, int destinationPort, CancellationToken cancellationToken)
	{
		TempDirectory directory = new("filenq-tmds-capacity");
		SshClient? client = null;

		try
		{
			// OpenSSH's known_hosts line for a server on a port other than 22: [host]:port key-type base64-key.
			string knownHostsPath = directory.Combine("known_hosts");
			string line = $"[127.0.0.1]:{sshd.Port} {sshd.HostKey.KeyType} {Convert.ToBase64String(sshd.HostKey.AsSpan())}{Environment.NewLine}";
			await File.WriteAllTextAsync(knownHostsPath, line, cancellationToken);

			SshClientSettings settings = new()
			{
				HostName = "127.0.0.1",
				Port = sshd.Port,
				UserName = sshd.UserName,
				Credentials = [new PrivateKeyCredential(sshd.AuthorizedClientKeyPath)],
				UserKnownHostsFilePaths = [knownHostsPath],
				GlobalKnownHostsFilePaths = [],
				UpdateKnownHostsFileAfterAuthentication = false,
				BatchMode = true,
				AutoConnect = false,
				ConnectTimeout = TimeSpan.FromSeconds(10),
			};

			client = new SshClient(settings);
			await client.ConnectAsync(cancellationToken);

			LocalForward forward = await client.StartForwardAsync(new IPEndPoint(IPAddress.Loopback, 0), new RemoteIPEndPoint(IPAddress.Loopback, destinationPort), cancellationToken);

			return new TmdsForward(directory, client, forward);
		}
		catch
		{
			client?.Dispose();
			directory.Dispose();
			throw;
		}
	}

	public override ValueTask DisposeAsync()
	{
		_forward.Dispose();
		_client.Dispose();
		_directory.Dispose();
		return ValueTask.CompletedTask;
	}
}
