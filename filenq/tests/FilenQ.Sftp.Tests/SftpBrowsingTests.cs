// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.TestSupport;

namespace FilenQ.Sftp.Tests;

/// <summary>Looking at folders and files on a real SFTP server. The server serves the local file system, which is the independent witness.</summary>
[TestClass]
public sealed class SftpBrowsingTests
{
	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_is_listed_with_kinds_sizes_times_and_permissions_as_the_file_system_has_them()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());

		string file = server.Path("a.txt");
		await File.WriteAllTextAsync(file, "hello", TestContext.CancellationToken);
		File.SetUnixFileMode(file, (UnixFileMode)Convert.ToInt32("640", 8));
		DateTime written = new(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
		File.SetLastWriteTimeUtc(file, written);

		Directory.CreateDirectory(server.Path("sub"));
		File.CreateSymbolicLink(server.Path("link"), "a.txt");
		File.CreateSymbolicLink(server.Path("dirlink"), "sub");
		File.CreateSymbolicLink(server.Path("dangling"), "does-not-exist");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		List<SftpEntry> entries = await ToListAsync(session.ListAsync(server.Remote(""), TestContext.CancellationToken));
		Dictionary<string, SftpEntry> byName = entries.ToDictionary(static e => e.Name);

		CollectionAssert.AreEquivalent(new[] { "a.txt", "sub", "link", "dirlink", "dangling" }, byName.Keys.ToArray(), "no . or .. and nothing else");

		SftpEntry a = byName["a.txt"];
		Assert.AreEqual(SftpEntryKind.File, a.Kind);
		Assert.AreEqual(5L, a.Size);
		Assert.AreEqual(Convert.ToInt32("640", 8), a.Mode);
		Assert.AreEqual(new DateTimeOffset(written), a.Modified);
		Assert.AreEqual(server.Remote("a.txt"), a.FullPath);

		Assert.AreEqual(SftpEntryKind.Directory, byName["sub"].Kind);
		Assert.AreEqual(SftpEntryKind.SymbolicLink, byName["link"].Kind, "a link is described as a link, not as its target");
		Assert.AreEqual(SftpEntryKind.SymbolicLink, byName["dirlink"].Kind);
		Assert.AreEqual(SftpEntryKind.SymbolicLink, byName["dangling"].Kind);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Stat_describes_what_is_at_a_path_and_reports_a_missing_path_as_not_found()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await File.WriteAllBytesAsync(server.Path("data.bin"), new byte[1234], TestContext.CancellationToken);
		Directory.CreateDirectory(server.Path("folder"));
		File.CreateSymbolicLink(server.Path("link"), "data.bin");
		File.CreateSymbolicLink(server.Path("folderlink"), "folder");
		File.CreateSymbolicLink(server.Path("dangling"), "does-not-exist");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpEntry data = await session.StatAsync(server.Remote("data.bin"), TestContext.CancellationToken);
		Assert.AreEqual("data.bin", data.Name);
		Assert.AreEqual(SftpEntryKind.File, data.Kind);
		Assert.AreEqual(1234L, data.Size);

		Assert.AreEqual(SftpEntryKind.Directory, (await session.StatAsync(server.Remote("folder"), TestContext.CancellationToken)).Kind);

		// Stat follows links (the listing does not): a link to a file is a file, a link to a folder is a folder.
		SftpEntry throughLink = await session.StatAsync(server.Remote("link"), TestContext.CancellationToken);
		Assert.AreEqual(SftpEntryKind.File, throughLink.Kind);
		Assert.AreEqual(1234L, throughLink.Size);
		Assert.AreEqual(SftpEntryKind.Directory, (await session.StatAsync(server.Remote("folderlink"), TestContext.CancellationToken)).Kind);

		// A link that points nowhere is nothing.
		Assert.IsFalse(await session.ExistsAsync(server.Remote("dangling"), TestContext.CancellationToken));
		Assert.AreEqual(
			SftpFailureReason.NotFound,
			(await Assert.ThrowsAsync<SftpOperationException>(() => session.StatAsync(server.Remote("dangling"), TestContext.CancellationToken))).Reason);

		Assert.IsTrue(await session.ExistsAsync(server.Remote("data.bin"), TestContext.CancellationToken));
		Assert.IsFalse(await session.ExistsAsync(server.Remote("missing"), TestContext.CancellationToken));

		SftpOperationException missing = await Assert.ThrowsAsync<SftpOperationException>(
			() => session.StatAsync(server.Remote("missing"), TestContext.CancellationToken));
		Assert.AreEqual(SftpFailureReason.NotFound, missing.Reason);
		Assert.AreEqual(server.Remote("missing"), missing.Path);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Listing_a_folder_that_does_not_exist_fails_with_not_found()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpOperationException failure = await Assert.ThrowsAsync<SftpOperationException>(
			async () => await ToListAsync(session.ListAsync(server.Remote("nope"), TestContext.CancellationToken)));

		Assert.AreEqual(SftpFailureReason.NotFound, failure.Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_session_starts_in_the_folder_the_server_chooses_and_says_which_algorithms_it_uses()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		Assert.IsTrue(SftpPath.IsAbsolute(session.InitialDirectory), session.InitialDirectory);
		Assert.IsTrue(Directory.Exists(session.InitialDirectory), "the initial folder must exist on the machine that serves it");
		Assert.AreEqual(SftpSessionState.Connected, session.State);
		Assert.IsNotEmpty(session.Negotiated.KeyExchange);
		Assert.IsEmpty(session.Negotiated.LegacyInUse);
	}

	private static Task<List<SftpEntry>> ToListAsync(IAsyncEnumerable<SftpEntry> entries)
		=> SftpTestHelpers.ToListAsync(entries);
}
