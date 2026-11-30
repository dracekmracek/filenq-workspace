// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers.Binary;
using System.Text;
using FilenQ.Connections.Agent;
using FilenQ.Connections.Certificates;
using FilenQ.Connections.HostKeys;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Secrets;
using FilenQ.TestSupport;
using Microsoft.Extensions.Logging;

namespace FilenQ.Remote.Tests;

internal static class Integration
{
	/// <summary>Upper bound for any integration test (milliseconds). A hung network test must fail, never block CI until the job timeout.</summary>
	public const int TimeoutMilliseconds = 90_000;

	/// <summary>
	/// Starts an integration fixture. A missing external tool is inconclusive locally but a hard failure when
	/// FILENQ_REQUIRE_INTEGRATION is set (CI), so skipped coverage can never pass silently.
	/// </summary>
	public static async Task<T> RequireAsync<T>(Func<Task<T>> start)
	{
		try
		{
			return await start().ConfigureAwait(false);
		}
		catch (IntegrationPrerequisiteMissingException ex)
		{
			if (ToolLocator.RequireIntegration)
				Assert.Fail($"A required integration prerequisite is missing: {ex.Message}");

			Assert.Inconclusive(ex.Message);
			throw;
		}
	}

	/// <summary>A key made with ssh-keygen. A test that makes its key before it starts a server needs it: a machine without ssh-keygen (or a Windows run) is not told by a failure.</summary>
	public static Task<AgentTestKey> GenerateKeyAsync(string folder, string name, string type, int bits = 0)
		=> RequireAsync(() => AgentKeys.GenerateAsync(folder, name, type, bits));

	public static Task<SshdFixture> StartSftpServerAsync(SshdFixtureOptions? options = null)
		=> RequireAsync(() => SshdFixture.StartAsync(options ?? new SshdFixtureOptions { EnableSftp = true }));
}

/// <summary>Synthetic, well-formed SSH public key blobs. They are not keys of any real server.</summary>
internal static class TestKeys
{
	public static HostPublicKey Key(byte seed = 1, string keyType = "ssh-ed25519")
	{
		byte[] type = Encoding.ASCII.GetBytes(keyType);
		byte[] blob = new byte[4 + type.Length + 4 + 32];

		BinaryPrimitives.WriteUInt32BigEndian(blob, (uint)type.Length);
		type.CopyTo(blob, 4);
		BinaryPrimitives.WriteUInt32BigEndian(blob.AsSpan(4 + type.Length), 32);

		for (int i = 0; i < 32; i++)
			blob[4 + type.Length + 4 + i] = unchecked((byte)(seed + i));

		return new HostPublicKey(blob);
	}
}

/// <summary>Records every message (and exception text) so tests can assert that nothing sensitive is logged.</summary>
internal sealed class CapturingLogger : ILogger
{
	private readonly List<string> _messages = [];

	public IReadOnlyList<string> Messages
	{
		get
		{
			lock (_messages)
				return _messages.ToArray();
		}
	}

	/// <summary>Runs inside every call that logs, on the thread that logs and after the message was kept, so that a test can see what the caller is in the middle of.</summary>
	public Action<string>? OnLog { get; set; }

	public string All
		=> string.Join('\n', Messages);

	public IDisposable? BeginScope<TState>(TState state)
		where TState : notnull
		=> null;

	public bool IsEnabled(LogLevel logLevel)
		=> true;

	public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
	{
		string text = formatter(state, exception) + (exception is null ? string.Empty : Environment.NewLine + exception);

		lock (_messages)
			_messages.Add(text);

		OnLog?.Invoke(text);
	}
}

internal sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
	public override DateTimeOffset GetUtcNow()
		=> now;
}

/// <summary>Answers the connector's questions as the test scripts them. A question that a test did not expect fails the test.</summary>
internal sealed class ScriptedInteraction : IRemoteInteraction
{
	private readonly object _gate = new();

	public Func<HostKeyPrompt, bool> OnHostKey { get; set; } = static prompt => throw Unexpected("whether to trust the key of " + prompt.Endpoint);

	public Func<CertificatePrompt, bool> OnCertificate { get; set; } = static prompt => throw Unexpected("whether to trust the certificate of " + prompt.Endpoint);

	public Func<UserNamePrompt, string?> OnUserName { get; set; } = static prompt => throw Unexpected("a user name for " + prompt.Endpoint);

	public Func<PasswordPrompt, string?> OnPassword { get; set; } = static prompt => throw Unexpected("a password for " + prompt.Endpoint);

	public Func<PassphrasePrompt, string?> OnPassphrase { get; set; } = static prompt => throw Unexpected("a passphrase for " + prompt.KeyFileName);

	public Func<QuestionsPrompt, IReadOnlyList<string>?> OnQuestions { get; set; } = static prompt => throw Unexpected("the questions of the SSH server " + prompt.Endpoint);

	public List<HostKeyPrompt> HostKeyPrompts { get; } = [];

	public List<CertificatePrompt> CertificatePrompts { get; } = [];

	public List<UserNamePrompt> UserNamePrompts { get; } = [];

	public List<PasswordPrompt> PasswordPrompts { get; } = [];

	public List<PassphrasePrompt> PassphrasePrompts { get; } = [];

	public List<QuestionsPrompt> QuestionsPrompts { get; } = [];

	public int Questions
	{
		get
		{
			lock (_gate)
				return HostKeyPrompts.Count + CertificatePrompts.Count + UserNamePrompts.Count + PasswordPrompts.Count + PassphrasePrompts.Count + QuestionsPrompts.Count;
		}
	}

	public ValueTask<bool> ConfirmHostKeyAsync(HostKeyPrompt prompt, CancellationToken cancellationToken)
	{
		lock (_gate)
			HostKeyPrompts.Add(prompt);

		return ValueTask.FromResult(OnHostKey(prompt));
	}

	public ValueTask<bool> ConfirmCertificateAsync(CertificatePrompt prompt, CancellationToken cancellationToken)
	{
		lock (_gate)
			CertificatePrompts.Add(prompt);

		return ValueTask.FromResult(OnCertificate(prompt));
	}

	public ValueTask<string?> RequestUserNameAsync(UserNamePrompt prompt, CancellationToken cancellationToken)
	{
		lock (_gate)
			UserNamePrompts.Add(prompt);

		return ValueTask.FromResult(OnUserName(prompt));
	}

	public ValueTask<string?> RequestPasswordAsync(PasswordPrompt prompt, CancellationToken cancellationToken)
	{
		lock (_gate)
			PasswordPrompts.Add(prompt);

		return ValueTask.FromResult(OnPassword(prompt));
	}

	public ValueTask<string?> RequestKeyPassphraseAsync(PassphrasePrompt prompt, CancellationToken cancellationToken)
	{
		lock (_gate)
			PassphrasePrompts.Add(prompt);

		return ValueTask.FromResult(OnPassphrase(prompt));
	}

	public ValueTask<IReadOnlyList<string>?> AnswerQuestionsAsync(QuestionsPrompt prompt, CancellationToken cancellationToken)
	{
		lock (_gate)
			QuestionsPrompts.Add(prompt);

		return ValueTask.FromResult(OnQuestions(prompt));
	}

	private static AssertFailedException Unexpected(string question)
		=> new("The person was asked " + question + ", which this test did not expect.");
}

/// <summary>Passes everything on to a scripted interaction and shows the test the token that the questions of a server were asked with.</summary>
internal sealed class ScriptedTokenInteraction(ScriptedInteraction inner, Action<CancellationToken> onToken) : IRemoteInteraction
{
	public ValueTask<bool> ConfirmHostKeyAsync(HostKeyPrompt prompt, CancellationToken cancellationToken)
		=> inner.ConfirmHostKeyAsync(prompt, cancellationToken);

	public ValueTask<bool> ConfirmCertificateAsync(CertificatePrompt prompt, CancellationToken cancellationToken)
		=> inner.ConfirmCertificateAsync(prompt, cancellationToken);

	public ValueTask<string?> RequestUserNameAsync(UserNamePrompt prompt, CancellationToken cancellationToken)
		=> inner.RequestUserNameAsync(prompt, cancellationToken);

	public ValueTask<string?> RequestPasswordAsync(PasswordPrompt prompt, CancellationToken cancellationToken)
		=> inner.RequestPasswordAsync(prompt, cancellationToken);

	public ValueTask<string?> RequestKeyPassphraseAsync(PassphrasePrompt prompt, CancellationToken cancellationToken)
		=> inner.RequestKeyPassphraseAsync(prompt, cancellationToken);

	public ValueTask<IReadOnlyList<string>?> AnswerQuestionsAsync(QuestionsPrompt prompt, CancellationToken cancellationToken)
	{
		onToken(cancellationToken);

		return inner.AnswerQuestionsAsync(prompt, cancellationToken);
	}
}

/// <summary>An in-memory secret store that counts how often a secret is read.</summary>
internal sealed class CountingSecretStore : ISecretStore
{
	private readonly InMemorySecretStore _inner = new();
	private int _reads;

	public int Reads
		=> Volatile.Read(ref _reads);

	public ValueTask<string?> GetAsync(SecretRef reference, CancellationToken cancellationToken)
	{
		Interlocked.Increment(ref _reads);

		return _inner.GetAsync(reference, cancellationToken);
	}

	public ValueTask SetAsync(SecretRef reference, string secret, CancellationToken cancellationToken)
		=> _inner.SetAsync(reference, secret, cancellationToken);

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

/// <summary>Everything a connection test needs, with a fixed clock and no question that the test did not script.</summary>
internal sealed class Harness
{
	public static readonly DateTimeOffset Now = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

	/// <param name="hostKeys">The trusted host keys; none are trusted by default.</param>
	/// <param name="secrets">The saved secrets.</param>
	/// <param name="agent">How a login that signs in with an SSH agent reaches it: a test that uses one gives the agent that it started, never the agent of the person who runs the test.</param>
	/// <param name="certificates">The trusted certificates of FTPS servers; none are trusted by default.</param>
	public Harness(IHostKeyStore? hostKeys = null, ISecretStore? secrets = null, ISshAgentTransport? agent = null, ICertificateStore? certificates = null)
	{
		HostKeys = hostKeys ?? new InMemoryHostKeyStore();
		Certificates = certificates ?? new InMemoryCertificateStore();
		Secrets = secrets ?? new CountingSecretStore();
		Connector = new RemoteConnector(
			HostKeys,
			Secrets,
			Interaction,
			Logger,
			new FixedTimeProvider(Now),
			_ => ValueTask.FromResult<IReadOnlyList<HostProfile>>([.. Saved]),
			agent,
			Certificates);
	}

	/// <summary>The saved hosts that the connector finds jump hosts in: a test adds the profiles that its logins refer to.</summary>
	public List<HostProfile> Saved { get; } = [];

	public IHostKeyStore HostKeys { get; }

	public ICertificateStore Certificates { get; }

	public ISecretStore Secrets { get; }

	public ScriptedInteraction Interaction { get; } = new();

	public CapturingLogger Logger { get; } = new();

	public RemoteConnector Connector { get; }

	public CountingSecretStore CountingSecrets
		=> (CountingSecretStore)Secrets;

	/// <summary>Records the person's earlier approval of the server's key.</summary>
	public ValueTask TrustAsync(SshdFixture sshd, CancellationToken cancellationToken)
		=> HostKeys.AddAsync(new TrustedHostKey(TestProfiles.EndpointOf(sshd), sshd.HostKey, Now), cancellationToken);
}

internal sealed record ProfileContext(Guid ProfileId, Guid EndpointId, SshEndpoint Base)
{
	public SecretRef Secret(SecretPurpose purpose)
		=> new(ProfileId, EndpointId, purpose);
}

internal static class TestProfiles
{
	public const string ProfileName = "test-server";

	public static HostEndpoint EndpointOf(SshdFixture sshd)
		=> new("127.0.0.1", sshd.Port);

	public static HostEndpoint EndpointOf(SshOracleFixture oracle)
		=> new(SshOracleFixture.Host, oracle.Port);

	/// <summary>
	/// A profile with one SSH endpoint that logs in to the throwaway server <paramref name="oracle"/> by answering its questions (keyboard-interactive). The server is pinned by its fingerprint unless
	/// <paramref name="pinned"/> is false, so that no question about its key is asked; <paramref name="customize"/> changes the endpoint.
	/// </summary>
	public static (HostProfile Profile, SshEndpoint Endpoint) Make(SshOracleFixture oracle, bool pinned = true, string profileName = ProfileName, Func<ProfileContext, SshEndpoint>? customize = null)
	{
		Guid profileId = Guid.NewGuid();
		Guid endpointId = Guid.NewGuid();

		SshEndpoint baseEndpoint = new()
		{
			Id = endpointId,
			Name = "main",
			Host = SshOracleFixture.Host,
			Port = oracle.Port,
			UserName = SshOracleFixture.UserName,
			Authentication = SshAuthMethod.KeyboardInteractive,
			HostKeyPin = pinned ? oracle.HostKeyFingerprint : null,
		};

		SshEndpoint endpoint = customize?.Invoke(new ProfileContext(profileId, endpointId, baseEndpoint)) ?? baseEndpoint;

		HostProfile profile = new()
		{
			Id = profileId,
			Name = profileName,
			Address = SshOracleFixture.Host,
			Endpoints = [endpoint],
		};

		return (profile, endpoint);
	}

	/// <summary>A profile with one SSH endpoint that logs in to <paramref name="sshd"/> with the key it accepts; <paramref name="customize"/> changes the endpoint.</summary>
	public static (HostProfile Profile, SshEndpoint Endpoint) Make(SshdFixture sshd, Func<ProfileContext, SshEndpoint>? customize = null)
	{
		Guid profileId = Guid.NewGuid();
		Guid endpointId = Guid.NewGuid();

		SshEndpoint baseEndpoint = new()
		{
			Id = endpointId,
			Name = "main",
			Host = "127.0.0.1",
			Port = sshd.Port,
			UserName = sshd.UserName,
			Authentication = SshAuthMethod.PrivateKey,
			PrivateKeyPath = sshd.AuthorizedClientKeyPath,
		};

		SshEndpoint endpoint = customize?.Invoke(new ProfileContext(profileId, endpointId, baseEndpoint)) ?? baseEndpoint;

		HostProfile profile = new()
		{
			Id = profileId,
			Name = ProfileName,
			Address = "127.0.0.1",
			Endpoints = [endpoint],
		};

		return (profile, endpoint);
	}
}
