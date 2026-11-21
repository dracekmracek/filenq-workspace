// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using FilenQ.Connections.HostKeys;
using FilenQ.TestSupport;

namespace FilenQ.Connections.Tests;

/// <summary>
/// The file of trusted host keys between processes, which is where "safe for concurrent use" is proven or not: a lock inside one process does
/// not stop another one. The test starts the test program itself as the other processes.
/// </summary>
[TestClass]
public sealed class FileHostKeyStoreProcessTests
{
	private const string WorkerVariable = "FILENQ_TEST_HOSTKEY_WORKER";
	private const string TestName = nameof(Several_processes_changing_one_file_at_the_same_time_lose_nothing);
	private const int Workers = 4;
	private const int HostsPerWorker = 25;

	private static readonly HostEndpoint SharedHost = new("shared.example", 22);
	private static readonly HostEndpoint CommonHost = new("common.example", 22);

	public TestContext TestContext { get; set; } = null!;

	/// <summary>
	/// Plays two parts. Started by the test run it starts the workers; started by itself with the worker variable set it is a worker: every worker trusts keys of its
	/// own hosts, a key of its own type for one shared host, and the same key for another host that all of them trust, and reads in between.
	/// </summary>
	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Several_processes_changing_one_file_at_the_same_time_lose_nothing()
	{
		string? job = Environment.GetEnvironmentVariable(WorkerVariable);

		if (job is not null)
		{
			await WorkAsync(job);

			return;
		}

		using TempDirectory directory = new("hostkeys-processes");
		string path = directory.Combine("known.json");
		(string fileName, string[] arguments) = TestProgram();

		string[] outputs = await Task.WhenAll(Enumerable.Range(0, Workers).Select(index => ManagedProcess.RunAsync(
			fileName,
			arguments,
			TimeSpan.FromSeconds(80),
			environment: new Dictionary<string, string> { [WorkerVariable] = $"{path}|{index.ToString(CultureInfo.InvariantCulture)}" })));

		Assert.HasCount(Workers, outputs);

		FileHostKeyStore store = new(path);
		IReadOnlyList<TrustedHostKey> listed = await store.ListAsync(TestContext.CancellationToken);

		Assert.HasCount((Workers * HostsPerWorker) + Workers + 1, listed, "every key of every process is there, and the common one once");
		CollectionAssert.AreEquivalent(
			Enumerable.Range(0, Workers).Select(index => $"x-test-key-{index}").ToArray(),
			(await store.GetKeysAsync(SharedHost, TestContext.CancellationToken)).Select(key => key.KeyType).ToArray(),
			"each process added its own key type for the shared host");
		Assert.HasCount(1, await store.GetKeysAsync(CommonHost, TestContext.CancellationToken));
		CollectionAssert.AreEquivalent(
			new[] { "known.json", "known.json.bak", "known.json.lock" },
			Directory.GetFileSystemEntries(directory.Path).Select(Path.GetFileName).ToArray(),
			"no temporary file is left");
	}

	private static async Task WorkAsync(string job)
	{
		string[] parts = job.Split('|');
		FileHostKeyStore store = new(parts[0]) { LockTimeout = TimeSpan.FromSeconds(60) };
		int index = int.Parse(parts[1], CultureInfo.InvariantCulture);
		DateTimeOffset now = DateTimeOffset.UtcNow;

		for (int i = 0; i < HostsPerWorker; i++)
		{
			await store.AddAsync(new TrustedHostKey(new HostEndpoint($"host-{index}-{i}.example", 22), TestKeys.Key((byte)((index * HostsPerWorker) + i)), now), CancellationToken.None);
			await store.AddAsync(new TrustedHostKey(SharedHost, TestKeys.Key((byte)index, $"x-test-key-{index}"), now), CancellationToken.None);
			await store.AddAsync(new TrustedHostKey(CommonHost, TestKeys.Key(200), now), CancellationToken.None);

			_ = await store.GetKeysAsync(SharedHost, CancellationToken.None);
		}
	}

	/// <summary>The program that runs the tests, told to run only this test.</summary>
	private static (string FileName, string[] Arguments) TestProgram()
	{
		string program = Environment.ProcessPath ?? throw new InvalidOperationException("The path of the test program is not known.");
		string[] filter = ["--filter", $"FullyQualifiedName~{TestName}"];

		return Path.GetFileNameWithoutExtension(program).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
			? (program, [typeof(FileHostKeyStoreProcessTests).Assembly.Location, .. filter])
			: (program, filter);
	}
}
