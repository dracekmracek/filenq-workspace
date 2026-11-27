// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using FilenQ.TestSupport;
using Microsoft.Extensions.Logging;
using Renci.SshNet;

namespace FilenQ.Connections.Tests;

/// <summary>What the tests of the login methods have in common: connecting to the throwaway SSH server of <see cref="SshOracleFixture"/>, which is pinned by its fingerprint.</summary>
internal static class SshOracleTestHelpers
{
	public static SshConnectionOptions Options(
		SshOracleFixture oracle,
		SshAuthentication authentication,
		ILogger? logger = null,
		TimeSpan? connectTimeout = null,
		TimeSpan? loginTimeout = null,
		string? userName = null,
		IReadOnlyCollection<string>? pins = null,
		SshJumpRoute? via = null)
	{
		return new SshConnectionOptions
		{
			Host = SshOracleFixture.Host,
			Port = oracle.Port,
			UserName = userName ?? SshOracleFixture.UserName,
			Authentication = authentication,
			HostKeys = new InMemoryHostKeyStore(),
			PinnedHostKeyFingerprints = pins ?? [oracle.HostKeyFingerprint],
			ConnectTimeout = connectTimeout ?? TimeSpan.FromSeconds(10),
			LoginTimeout = loginTimeout,
			JumpRoute = via,
			KeepAliveInterval = TimeSpan.Zero,
			Logger = logger,
		};
	}

	public static Task<SshConnection<SshClient>> ConnectAsync(SshConnectionOptions options, CancellationToken cancellationToken)
	{
		options.Validate();

		return SshConnector.ConnectAsync(options, static info => new SshClient(info), static _ => { }, cancellationToken);
	}

	/// <summary>Runs a command on the connection; the server answers <c>ran:&lt;command&gt;</c>.</summary>
	public static string Run(SshConnection<SshClient> connection, string command)
	{
		using SshCommand run = connection.Client.CreateCommand(command);

		return run.Execute();
	}

	/// <summary>A login whose responder gives the answers of each round (the list of a round is the answer to the questions of that round) and records what it was asked.</summary>
	public static KeyboardInteractiveAuthentication Responding(List<KeyboardInteractiveRequest> seen, params string[][] answersOfRounds)
	{
		return new KeyboardInteractiveAuthentication((request, _) =>
		{
			lock (seen)
				seen.Add(request);

			return ValueTask.FromResult<IReadOnlyList<string>?>(request.Round <= answersOfRounds.Length ? answersOfRounds[request.Round - 1] : null);
		});
	}

	public static SshOracleOptions KeyboardInteractive(params SshOracleRound[] rounds)
		=> new() { Steps = [["keyboard-interactive"]], KeyboardInteractive = rounds };

	public static SshOracleRound Round(string name, string instruction, params SshOraclePrompt[] prompts)
		=> new(name, instruction, prompts);
}
