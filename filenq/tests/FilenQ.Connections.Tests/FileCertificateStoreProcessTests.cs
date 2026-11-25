// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using FilenQ.Connections.Certificates;
using FilenQ.Connections.HostKeys;
using FilenQ.TestSupport;

namespace FilenQ.Connections.Tests;

/// <summary>
/// The file of trusted certificates between processes, which is where "safe for concurrent use" is proven or not: a lock inside one process does not stop another one.
/// The test starts the test program itself as the other processes.
/// </summary>
[TestClass]
public sealed class FileCertificateStoreProcessTests
{
	private const string WorkerVariable = "FILENQ_TEST_CERTIFICATE_WORKER";
	private const string TestName = nameof(Processes_that_change_the_file_of_certificates_at_the_same_time_lose_nothing_and_trust_one_certificate_for_a_server);
	private const int Workers = 4;
	private const int HostsPerWorker = 25;
	private const int CommonSeed = 900;

	private static readonly HostEndpoint CommonHost = new("common.example", 21);
	private static readonly HostEndpoint ContestedHost = new("contested.example", 21);

	public TestContext TestContext { get; set; } = null!;

	/// <summary>
	/// Plays two parts. Started by the test run it starts the workers; started by itself with the worker variable set it is a worker: every worker trusts certificates of its own
	/// servers, the same certificate for one server that all of them trust, and a certificate of its own for one server that all of them want, and reads in between.
	/// </summary>
	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Processes_that_change_the_file_of_certificates_at_the_same_time_lose_nothing_and_trust_one_certificate_for_a_server()
	{
		string? job = Environment.GetEnvironmentVariable(WorkerVariable);

		if (job is not null)
		{
			await WorkAsync(job);

			return;
		}

		using TempDirectory directory = new("certificates-processes");
		string path = directory.Combine("trusted.json");
		(string fileName, string[] arguments) = TestProgram();

		string[] outputs = await Task.WhenAll(Enumerable.Range(0, Workers).Select(index => ManagedProcess.RunAsync(
			fileName,
			arguments,
			TimeSpan.FromSeconds(80),
			environment: new Dictionary<string, string> { [WorkerVariable] = $"{path}|{index.ToString(CultureInfo.InvariantCulture)}" })));

		Assert.HasCount(Workers, outputs);

		FileCertificateStore store = new(path);
		IReadOnlyList<TrustedCertificate> listed = await store.ListAsync(TestContext.CancellationToken);

		Assert.HasCount((Workers * HostsPerWorker) + 2, listed, "every certificate of every process is there, the common one once and the contested server with one certificate");
		Assert.AreEqual(TestCertificateData.Fingerprint(CommonSeed), (await store.FindAsync(CommonHost, TestContext.CancellationToken))!.FingerprintSha256);

		string contested = (await store.FindAsync(ContestedHost, TestContext.CancellationToken))!.FingerprintSha256;
		Assert.IsTrue(Enumerable.Range(0, Workers).Any(index => TestCertificateData.Fingerprint(1000 + index) == contested), "the one that got in is one that a process offered");

		CollectionAssert.AreEquivalent(
			new[] { "trusted.json", "trusted.json.bak", "trusted.json.lock" },
			Directory.GetFileSystemEntries(directory.Path).Select(Path.GetFileName).ToArray(),
			"no temporary file is left");
	}

	private static async Task WorkAsync(string job)
	{
		string[] parts = job.Split('|');
		FileCertificateStore store = new(parts[0]) { LockTimeout = TimeSpan.FromSeconds(60) };
		int index = int.Parse(parts[1], CultureInfo.InvariantCulture);

		for (int i = 0; i < HostsPerWorker; i++)
		{
			await store.AddAsync(TestCertificateData.Trusted(new HostEndpoint($"host-{index}-{i}.example", 21), (index * HostsPerWorker) + i), CancellationToken.None);
			await store.AddAsync(TestCertificateData.Trusted(CommonHost, CommonSeed), CancellationToken.None);

			try
			{
				await store.AddAsync(TestCertificateData.Trusted(ContestedHost, 1000 + index), CancellationToken.None);
			}
			catch (CertificateConflictException)
			{
				// Another process got there first with its own certificate: that is the rule, not a failure.
			}

			_ = await store.FindAsync(ContestedHost, CancellationToken.None);
		}
	}

	/// <summary>The program that runs the tests, told to run only this test.</summary>
	private static (string FileName, string[] Arguments) TestProgram()
	{
		string program = Environment.ProcessPath ?? throw new InvalidOperationException("The path of the test program is not known.");
		string[] filter = ["--filter", $"FullyQualifiedName~{TestName}"];

		return Path.GetFileNameWithoutExtension(program).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
			? (program, [typeof(FileCertificateStoreProcessTests).Assembly.Location, .. filter])
			: (program, filter);
	}
}
