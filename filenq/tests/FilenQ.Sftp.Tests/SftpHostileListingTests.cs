// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Renci.SshNet.Sftp;
using static FilenQ.Sftp.Tests.SftpTestHelpers;

namespace FilenQ.Sftp.Tests;

/// <summary>
/// What the library does with a listing that no honest server sends. A real server cannot be made to produce these names (the file system refuses
/// a slash or a NUL in a name), so the listing is replaced after the session was opened against a real server.
/// </summary>
[TestClass]
public sealed class SftpHostileListingTests
{
	private static readonly string[] HostileNames =
	[
		".",
		"..",
		"../escape",
		"a/b",
		"/etc/passwd",
		"name\0after-nul",
		"",
		"ok.txt",
		new string('x', 300),
		"second ok",
	];

	public TestContext TestContext { get; set; } = null!;

	private static async IAsyncEnumerable<ISftpFile> AsAsync(IEnumerable<ISftpFile> files)
	{
		foreach (ISftpFile file in files)
		{
			await Task.Yield();
			yield return file;
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Names_that_could_lead_out_of_the_folder_are_dropped_before_any_path_is_made_and_only_their_number_is_logged()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await File.WriteAllTextAsync(server.Path("real.txt"), "x", TestContext.CancellationToken);
		CapturingLogger logger = new();

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken, logger: logger);
		SftpFileAttributes real = session.RawClient.Get(server.Remote("real.txt")).Attributes;
		List<string> deleted = [];
		session.ListingSource = (directory, _) => AsAsync(HostileNames.Select(n => new FakeSftpFile(n, directory, real, deleted)));

		List<SftpEntry> entries = await ToListAsync(session.ListAsync(server.Remote(""), TestContext.CancellationToken));

		CollectionAssert.AreEqual(new[] { "ok.txt", "second ok" }, entries.Select(static e => e.Name).ToArray());
		Assert.IsTrue(entries.All(e => e.FullPath == SftpPath.Combine(server.Remote(""), e.Name)), "every path is the folder plus one safe name");

		// "." and ".." are normal in a listing; the six others (traversal, slash, absolute, NUL, empty, 300 characters) are counted.
		Assert.IsTrue(logger.Entries.Any(static e => e.Text.Contains("Skipped 6 entries", StringComparison.Ordinal)), string.Join(" | ", logger.Entries.Select(static e => e.Text)));

		foreach ((_, string text) in logger.Entries)
		{
			Assert.DoesNotContain("escape", text, StringComparison.Ordinal);
			Assert.DoesNotContain("passwd", text, StringComparison.Ordinal);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_recursive_delete_touches_only_the_safe_names_of_a_hostile_listing()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		Directory.CreateDirectory(server.Path("victim-folder"));
		await File.WriteAllTextAsync(server.Path("real.txt"), "x", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("escape"), "must survive", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		SftpFileAttributes real = session.RawClient.Get(server.Remote("real.txt")).Attributes;
		List<string> deleted = [];
		session.ListingSource = (directory, _) => AsAsync(HostileNames.Select(n => new FakeSftpFile(n, directory, real, deleted)));

		await session.DeleteAsync(server.Remote("victim-folder"), recursive: true, TestContext.CancellationToken);

		CollectionAssert.AreEqual(new[] { "ok.txt", "second ok" }, deleted, "only the two safe names were handed to a delete");
		Assert.IsFalse(Directory.Exists(server.Path("victim-folder")), "the real folder itself was removed at the end");
		Assert.AreEqual("must survive", await File.ReadAllTextAsync(server.Path("escape"), TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_path_that_names_no_file_cannot_be_deleted_or_renamed_at_all()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		Directory.CreateDirectory(server.Path("folder"));
		await File.WriteAllTextAsync(server.Path("folder/a.txt"), "x", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		await Assert.ThrowsAsync<ArgumentException>(() => session.DeleteAsync(server.Remote("folder/.."), recursive: true, TestContext.CancellationToken));
		await Assert.ThrowsAsync<ArgumentException>(() => session.DeleteAsync(server.Remote("folder/."), recursive: true, TestContext.CancellationToken));
		await Assert.ThrowsAsync<ArgumentException>(() => session.DeleteAsync("/", recursive: true, TestContext.CancellationToken));
		await Assert.ThrowsAsync<ArgumentException>(() => session.RenameAsync(server.Remote("folder/a.txt"), server.Remote("folder/.."), cancellationToken: TestContext.CancellationToken));
		await Assert.ThrowsAsync<ArgumentException>(() => session.RenameAsync(server.Remote("folder/.."), server.Remote("elsewhere"), cancellationToken: TestContext.CancellationToken));

		Assert.IsTrue(File.Exists(server.Path("folder/a.txt")));
	}
}
