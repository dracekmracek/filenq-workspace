// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.RemoteFiles.Tests;

/// <summary>
/// The base of the tests of the helpers that sit on top of <see cref="IRemoteFileSession"/> (naming, moving, copying). They run once against a real OpenSSH server and once against a real FTP
/// server over explicit TLS, both as the current user on the local file system, and check what was done with ordinary file APIs. A test that passes for one protocol and fails for the
/// other found a difference that the file manager on top of the helpers would have to know about.
/// </summary>
[TestClass]
public abstract class HelperContractTests
{
	public TestContext TestContext { get; set; } = null!;

	protected CancellationToken Token => TestContext.CancellationToken;

	protected abstract Task<ContractServer> StartServerAsync();

	/// <summary>The names in a local folder, in a fixed order.</summary>
	protected static string[] NamesIn(string localFolder)
		=> [.. Directory.EnumerateFileSystemEntries(localFolder).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal)];
}
