// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using FilenQ.Connections.HostKeys;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Secrets;
using FilenQ.Remote;
using FilenQ.TestSupport;

namespace FilenQ.Databases.Tests;

/// <summary>Answers the questions about the SSH server as the test scripts them. A question that a test did not expect fails the test.</summary>
internal sealed class ScriptedSshInteraction : IRemoteInteraction
{
	private readonly object _gate = new();

	public Func<HostKeyPrompt, bool> OnHostKey { get; set; } = static prompt => throw Unexpected("whether to trust the key of " + prompt.Endpoint);

	public List<HostKeyPrompt> HostKeyPrompts { get; } = [];

	public int Questions
	{
		get
		{
			lock (_gate)
				return HostKeyPrompts.Count;
		}
	}

	public ValueTask<bool> ConfirmHostKeyAsync(HostKeyPrompt prompt, CancellationToken cancellationToken)
	{
		lock (_gate)
			HostKeyPrompts.Add(prompt);

		return ValueTask.FromResult(OnHostKey(prompt));
	}

	public ValueTask<bool> ConfirmCertificateAsync(CertificatePrompt prompt, CancellationToken cancellationToken)
		=> throw Unexpected("whether to trust the certificate of " + prompt.Endpoint + ", which an SSH connection has none of");

	public ValueTask<string?> RequestUserNameAsync(UserNamePrompt prompt, CancellationToken cancellationToken)
		=> throw Unexpected("a user name for " + prompt.Endpoint);

	public ValueTask<string?> RequestPasswordAsync(PasswordPrompt prompt, CancellationToken cancellationToken)
		=> throw Unexpected("a password for " + prompt.Endpoint);

	public ValueTask<string?> RequestKeyPassphraseAsync(PassphrasePrompt prompt, CancellationToken cancellationToken)
		=> throw Unexpected("a passphrase for " + prompt.KeyFileName);

	public ValueTask<IReadOnlyList<string>?> AnswerQuestionsAsync(QuestionsPrompt prompt, CancellationToken cancellationToken)
		=> throw Unexpected("the questions of the SSH server " + prompt.Endpoint);

	private static AssertFailedException Unexpected(string question)
		=> new("The person was asked " + question + ", which this test did not expect.");
}

/// <summary>Answers the question for a database password as the test scripts it. A question that a test did not expect fails the test.</summary>
internal sealed class ScriptedDatabaseInteraction : IDatabaseInteraction
{
	private readonly object _gate = new();

	public Func<DatabasePasswordPrompt, CancellationToken, ValueTask<string?>> OnPassword { get; set; } = static (prompt, _) => throw new AssertFailedException($"The person was asked for the password of {prompt.UserName} on {prompt.Host}, which this test did not expect.");

	public List<DatabasePasswordPrompt> Prompts { get; } = [];

	public int Questions
	{
		get
		{
			lock (_gate)
				return Prompts.Count;
		}
	}

	public ValueTask<string?> RequestPasswordAsync(DatabasePasswordPrompt prompt, CancellationToken cancellationToken)
	{
		lock (_gate)
			Prompts.Add(prompt);

		return OnPassword(prompt, cancellationToken);
	}

	/// <summary>Answers the questions one after the other with these passwords, and fails the test when more are asked.</summary>
	public void Answer(params string?[] passwords)
	{
		int next = -1;

		OnPassword = (prompt, _) =>
		{
			int index = Interlocked.Increment(ref next);

			return index < passwords.Length
				? ValueTask.FromResult(passwords[index])
				: throw new AssertFailedException($"The person was asked a {index + 1}. time for the password of {prompt.UserName}, and this test gave {passwords.Length} answer(s).");
		};
	}
}

/// <summary>An in-memory secret store that counts how often a secret is read and written.</summary>
internal sealed class CountingSecretStore : ISecretStore
{
	private readonly InMemorySecretStore _inner = new();
	private int _reads;
	private int _writes;

	public int Reads
		=> Volatile.Read(ref _reads);

	public int Writes
		=> Volatile.Read(ref _writes);

	public ValueTask<string?> GetAsync(SecretRef reference, CancellationToken cancellationToken)
	{
		Interlocked.Increment(ref _reads);

		return _inner.GetAsync(reference, cancellationToken);
	}

	public ValueTask SetAsync(SecretRef reference, string secret, CancellationToken cancellationToken)
	{
		Interlocked.Increment(ref _writes);

		return _inner.SetAsync(reference, secret, cancellationToken);
	}

	/// <summary>Puts a secret in the store the way the person saved it earlier, and starts counting from there.</summary>
	public async ValueTask SaveAsync(SecretRef reference, string secret, CancellationToken cancellationToken)
	{
		await _inner.SetAsync(reference, secret, cancellationToken).ConfigureAwait(false);

		Volatile.Write(ref _reads, 0);
		Volatile.Write(ref _writes, 0);
	}

	public ValueTask<bool> DeleteAsync(SecretRef reference, CancellationToken cancellationToken)
		=> _inner.DeleteAsync(reference, cancellationToken);
}

/// <summary>A secret store that cannot be read, like a locked vault.</summary>
internal sealed class BrokenSecretStore : ISecretStore
{
	public ValueTask<string?> GetAsync(SecretRef reference, CancellationToken cancellationToken)
		=> throw new SecretStoreException(SecretStoreFailure.Unavailable, "The vault is locked.");

	public ValueTask SetAsync(SecretRef reference, string secret, CancellationToken cancellationToken)
		=> throw new SecretStoreException(SecretStoreFailure.Unavailable, "The vault is locked.");

	public ValueTask<bool> DeleteAsync(SecretRef reference, CancellationToken cancellationToken)
		=> throw new SecretStoreException(SecretStoreFailure.Unavailable, "The vault is locked.");
}

internal sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
	public override DateTimeOffset GetUtcNow()
		=> now;
}

/// <summary>Everything a connection to a database needs, with no question that the test did not script.</summary>
internal sealed class DbHarness
{
	public static readonly DateTimeOffset Now = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

	private readonly Dictionary<Guid, HostProfile> _known = [];

	public DbHarness(ISecretStore? secrets = null, IHostKeyStore? hostKeys = null)
	{
		HostKeys = hostKeys ?? new InMemoryHostKeyStore();
		Secrets = secrets ?? new CountingSecretStore();

		Remote = new RemoteConnector(HostKeys, Secrets, Ssh, Logger, new FixedTimeProvider(Now));
		Connector = new DatabaseConnector(Remote, Secrets, Interaction, FindProfile, Logger);
	}

	public IHostKeyStore HostKeys { get; }

	public ISecretStore Secrets { get; }

	public ScriptedSshInteraction Ssh { get; } = new();

	public ScriptedDatabaseInteraction Interaction { get; } = new();

	public CapturingLogger Logger { get; } = new();

	public RemoteConnector Remote { get; }

	public DatabaseConnector Connector { get; }

	public CountingSecretStore CountingSecrets
		=> (CountingSecretStore)Secrets;

	/// <summary>Makes a profile findable by the identity that an endpoint refers to it by, as the saved profiles are.</summary>
	public HostProfile Know(HostProfile profile)
	{
		_known[profile.Id] = profile;

		return profile;
	}

	/// <summary>Records the person's earlier approval of the server's key.</summary>
	public ValueTask TrustAsync(SshdFixture sshd, CancellationToken cancellationToken)
		=> HostKeys.AddAsync(new TrustedHostKey(new HostEndpoint("127.0.0.1", sshd.Port), sshd.HostKey, Now), cancellationToken);

	private HostProfile? FindProfile(Guid id)
		=> _known.GetValueOrDefault(id);
}

/// <summary>A temporary file with the certificate authority, written the way a person would have it on disk.</summary>
internal sealed class AuthorityFile : IDisposable
{
	private readonly TempDirectory _directory = new("filenq-db-authority");

	public AuthorityFile(string pem, string name = "database-authority.pem")
	{
		Path = _directory.Combine(name);
		File.WriteAllText(Path, pem);
	}

	public string Path { get; }

	public void Dispose()
		=> _directory.Dispose();
}

internal static class TestDatabases
{
	public const string ProfileName = "db-test";

	/// <summary>
	/// A profile with one PostgreSQL endpoint that is dialed directly: the address is the loopback address, and the certificate must carry
	/// <see cref="PostgreSqlFixture.ServerName"/>, which is not an address of the server, exactly like a server that is reached by its address.
	/// </summary>
	public static (HostProfile Profile, PostgreSqlEndpoint Endpoint) Direct(PostgreSqlFixture pg, string? authorityPath, Func<PostgreSqlEndpoint, PostgreSqlEndpoint>? customize = null, HostEnvironment environment = HostEnvironment.Development, bool withSavedPassword = false)
	{
		Guid profileId = Guid.NewGuid();
		Guid endpointId = Guid.NewGuid();

		PostgreSqlEndpoint baseEndpoint = new()
		{
			Id = endpointId,
			Password = withSavedPassword ? new SecretRef(profileId, endpointId, SecretPurpose.Password) : null,
			Name = "app",
			Host = "127.0.0.1",
			Port = pg.Port,
			UserName = PostgreSqlFixture.AppUser,
			Database = PostgreSqlFixture.DatabaseName,
			ServerName = PostgreSqlFixture.ServerName,
			RootCertificatePath = authorityPath,
		};

		PostgreSqlEndpoint endpoint = customize?.Invoke(baseEndpoint) ?? baseEndpoint;

		HostProfile profile = new()
		{
			Id = profileId,
			Name = ProfileName,
			Address = "127.0.0.1",
			Environment = environment,
			Endpoints = [endpoint],
		};

		return (profile, endpoint);
	}

	/// <summary>The same database, reached through the SSH login of <paramref name="sshd"/> that sits in the same profile.</summary>
	public static (HostProfile Profile, PostgreSqlEndpoint Endpoint, SshEndpoint Ssh) Tunneled(PostgreSqlFixture pg, SshdFixture sshd, string? authorityPath, Func<PostgreSqlEndpoint, PostgreSqlEndpoint>? customize = null, bool withSavedPassword = false)
	{
		Guid profileId = Guid.NewGuid();
		Guid endpointId = Guid.NewGuid();
		SshEndpoint ssh = SshLogin(sshd);

		PostgreSqlEndpoint baseEndpoint = new()
		{
			Id = endpointId,
			Password = withSavedPassword ? new SecretRef(profileId, endpointId, SecretPurpose.Password) : null,
			Name = "app",
			Host = "127.0.0.1",
			Port = pg.Port,
			UserName = PostgreSqlFixture.AppUser,
			Database = PostgreSqlFixture.DatabaseName,
			ServerName = PostgreSqlFixture.ServerName,
			RootCertificatePath = authorityPath,
			Tunnel = new EndpointRef(profileId, ssh.Id),
		};

		PostgreSqlEndpoint endpoint = customize?.Invoke(baseEndpoint) ?? baseEndpoint;

		HostProfile profile = new()
		{
			Id = profileId,
			Name = ProfileName,
			Address = "127.0.0.1",
			Endpoints = [ssh, endpoint],
		};

		return (profile, endpoint, ssh);
	}

	public static SshEndpoint SshLogin(SshdFixture sshd)
		=> new()
		{
			Id = Guid.NewGuid(),
			Name = "jump",
			Host = "127.0.0.1",
			Port = sshd.Port,
			UserName = sshd.UserName,
			Authentication = SshAuthMethod.PrivateKey,
			PrivateKeyPath = sshd.AuthorizedClientKeyPath,
		};

	public static SecretRef PasswordOf(HostProfile profile, PostgreSqlEndpoint endpoint)
		=> new(profile.Id, endpoint.Id, SecretPurpose.Password);

	/// <summary>A TCP port on which nothing listens: it was free a moment ago.</summary>
	public static int ClosedPort()
	{
		using TcpListener listener = new(IPAddress.Loopback, 0);

		listener.Start();

		return ((IPEndPoint)listener.LocalEndpoint).Port;
	}
}

/// <summary>Synthetic, well-formed SSH public key blobs. They are not keys of any real server.</summary>
internal static class TestKeys
{
	public static HostPublicKey Key(byte seed = 1)
	{
		byte[] type = Encoding.ASCII.GetBytes("ssh-ed25519");
		byte[] blob = new byte[4 + type.Length + 4 + 32];

		BinaryPrimitives.WriteUInt32BigEndian(blob, (uint)type.Length);
		type.CopyTo(blob, 4);
		BinaryPrimitives.WriteUInt32BigEndian(blob.AsSpan(4 + type.Length), 32);

		for (int i = 0; i < 32; i++)
			blob[4 + type.Length + 4 + i] = unchecked((byte)(seed + i));

		return new HostPublicKey(blob);
	}
}

internal static partial class Forwards
{
	/// <summary>The local port of the forward that the connection runs through, as the SSH layer logged it. Several forwards give the last one.</summary>
	public static int PortOf(CapturingLogger logger)
	{
		MatchCollection matches = LocalEndPoint().Matches(logger.AllText);

		Assert.IsGreaterThan(0, matches.Count, "the SSH layer did not log the local end of the forward. Log:" + Environment.NewLine + logger.AllText);

		return int.Parse(matches[^1].Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
	}

	/// <summary>Requires that nothing listens on the port any more: the forward is closed.</summary>
	public static async Task AssertClosedAsync(int port, CancellationToken cancellationToken)
	{
		using Socket socket = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);

		await Assert.ThrowsAsync<SocketException>(async () => await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, port), cancellationToken));
	}

	[GeneratedRegex(@"is running on 127\.0\.0\.1:(\d+)")]
	private static partial Regex LocalEndPoint();
}

internal static class SshServerAssert
{
	/// <summary>
	/// Waits until the server has logged a connection of the connector (besides the one of the fixture, which checks that the port is open) so that "nothing was
	/// sent" is meaningful, and checks that the server saw no login attempt and no user name.
	/// </summary>
	public static async Task NothingWasSentAsync(SshdFixture sshd)
	{
		for (int attempt = 0; attempt < 100 && CountConnections(sshd.Log) < 2; attempt++)
			await Task.Delay(100);

		Assert.IsGreaterThanOrEqualTo(2, CountConnections(sshd.Log), "the server never logged the connection of the connector. Log:" + Environment.NewLine + sshd.Log);
		await Task.Delay(300);

		foreach (string marker in new[] { "Accepted publickey", "Failed publickey", "Postponed publickey", "Accepted password", "Failed password", "Invalid user" })
			Assert.DoesNotContain(marker, sshd.Log, StringComparison.Ordinal, "the server saw a login attempt although the host key was not trusted");
	}

	private static int CountConnections(string log)
		=> log.Split("Connection from", StringSplitOptions.None).Length - 1;
}
