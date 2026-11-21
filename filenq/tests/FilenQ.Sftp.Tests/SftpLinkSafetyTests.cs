// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using static FilenQ.Sftp.Tests.SftpTestHelpers;

namespace FilenQ.Sftp.Tests;

/// <summary>
/// Deleting or renaming a symbolic link must act on the link and never on what it points to. SSH.NET's own by-path methods do the opposite (the
/// first two tests pin that down, so that the reason for the library's detour is on record and an upgrade that fixes it is noticed); everything the
/// library offers must be safe.
/// </summary>
[TestClass]
public sealed class SftpLinkSafetyTests
{
	public TestContext TestContext { get; set; } = null!;

	private static bool IsLink(string path)
		=> new FileInfo(path).LinkTarget is not null;

	// ------------------------------------------------------------------ what SSH.NET does by itself (characterization)

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Characterization_SshNet_given_a_link_by_path_deletes_the_file_behind_it_and_not_the_link()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await File.WriteAllTextAsync(server.Path("data.txt"), "precious", TestContext.CancellationToken);
		File.CreateSymbolicLink(server.Path("link"), "data.txt");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		session.RawClient.DeleteFile(server.Remote("link"));

		Assert.IsFalse(File.Exists(server.Path("data.txt")), "SSH.NET resolved the link and deleted the file behind it");
		Assert.IsTrue(IsLink(server.Path("link")), "and left the link, which now points nowhere");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Characterization_SshNet_given_a_link_to_a_folder_by_path_deletes_the_folder_and_not_the_link()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		Directory.CreateDirectory(server.Path("realdir"));
		Directory.CreateSymbolicLink(server.Path("dirlink"), "realdir");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		session.RawClient.DeleteDirectory(server.Remote("dirlink"));

		Assert.IsFalse(Directory.Exists(server.Path("realdir")), "SSH.NET resolved the link and removed the folder behind it");
		Assert.IsTrue(IsLink(server.Path("dirlink")));
	}

	// ------------------------------------------------------------------ what the library does

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Deleting_a_link_to_a_file_removes_the_link_and_not_the_file()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await File.WriteAllTextAsync(server.Path("data.txt"), "precious", TestContext.CancellationToken);
		File.CreateSymbolicLink(server.Path("link"), "data.txt");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		await session.DeleteAsync(server.Remote("link"), cancellationToken: TestContext.CancellationToken);

		Assert.IsFalse(IsLink(server.Path("link")));
		Assert.AreEqual("precious", await File.ReadAllTextAsync(server.Path("data.txt"), TestContext.CancellationToken));
		CollectionAssert.AreEqual(new[] { "data.txt" }, LocalNames(server.Root));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	[DataRow(false)]
	[DataRow(true)]
	public async Task Deleting_a_link_to_a_folder_removes_the_link_and_not_the_folder_or_its_content(bool recursive)
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		Directory.CreateDirectory(server.Path("realdir/sub"));
		await File.WriteAllTextAsync(server.Path("realdir/inner.txt"), "precious", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("realdir/sub/deeper.txt"), "precious too", TestContext.CancellationToken);
		Directory.CreateSymbolicLink(server.Path("dirlink"), "realdir");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		await session.DeleteAsync(server.Remote("dirlink"), recursive, TestContext.CancellationToken);

		Assert.IsFalse(IsLink(server.Path("dirlink")));
		Assert.AreEqual("precious", await File.ReadAllTextAsync(server.Path("realdir/inner.txt"), TestContext.CancellationToken));
		Assert.AreEqual("precious too", await File.ReadAllTextAsync(server.Path("realdir/sub/deeper.txt"), TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_link_that_points_nowhere_can_be_deleted()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		File.CreateSymbolicLink(server.Path("dangling"), "does-not-exist");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		await session.DeleteAsync(server.Remote("dangling"), cancellationToken: TestContext.CancellationToken);

		Assert.IsEmpty(LocalNames(server.Root));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Deleting_a_link_to_a_link_removes_only_the_outer_link()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await File.WriteAllTextAsync(server.Path("data.txt"), "precious", TestContext.CancellationToken);
		File.CreateSymbolicLink(server.Path("inner"), "data.txt");
		File.CreateSymbolicLink(server.Path("outer"), "inner");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		await session.DeleteAsync(server.Remote("outer"), cancellationToken: TestContext.CancellationToken);

		CollectionAssert.AreEquivalent(new[] { "data.txt", "inner" }, LocalNames(server.Root));
		Assert.IsTrue(IsLink(server.Path("inner")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_link_with_the_same_name_as_its_target_in_another_folder_is_still_a_link()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		Directory.CreateDirectory(server.Path("x"));
		Directory.CreateDirectory(server.Path("y"));
		await File.WriteAllTextAsync(server.Path("y/foo"), "precious", TestContext.CancellationToken);
		File.CreateSymbolicLink(server.Path("x/foo"), "../y/foo");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		await session.DeleteAsync(server.Remote("x/foo"), cancellationToken: TestContext.CancellationToken);

		Assert.IsEmpty(LocalNames(server.Path("x")));
		Assert.AreEqual("precious", await File.ReadAllTextAsync(server.Path("y/foo"), TestContext.CancellationToken));

		// And the other way round: the plain file is deleted by its own name, the link to it stays.
		File.CreateSymbolicLink(server.Path("x/foo"), "../y/foo");
		await session.DeleteAsync(server.Remote("y/foo"), cancellationToken: TestContext.CancellationToken);

		Assert.IsEmpty(LocalNames(server.Path("y")));
		Assert.IsTrue(IsLink(server.Path("x/foo")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_in_a_linked_folder_is_deleted_by_its_own_name()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		Directory.CreateDirectory(server.Path("real"));
		await File.WriteAllTextAsync(server.Path("real/inner.txt"), "x", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("real/other.txt"), "keep", TestContext.CancellationToken);
		Directory.CreateSymbolicLink(server.Path("dirlink"), "real");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		await session.DeleteAsync(server.Remote("dirlink/inner.txt"), cancellationToken: TestContext.CancellationToken);

		CollectionAssert.AreEqual(new[] { "other.txt" }, LocalNames(server.Path("real")));
		Assert.IsTrue(IsLink(server.Path("dirlink")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_recursive_delete_removes_the_links_inside_the_folder_and_never_follows_them()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		Directory.CreateDirectory(server.Path("outside"));
		await File.WriteAllTextAsync(server.Path("outside/keep.txt"), "precious", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("outsidefile.txt"), "precious too", TestContext.CancellationToken);

		Directory.CreateDirectory(server.Path("tree/sub"));
		await File.WriteAllTextAsync(server.Path("tree/a.txt"), "a", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("tree/sub/b.txt"), "b", TestContext.CancellationToken);
		Directory.CreateSymbolicLink(server.Path("tree/linkdir"), "../outside");
		File.CreateSymbolicLink(server.Path("tree/sub/linkfile"), "../../outsidefile.txt");
		File.CreateSymbolicLink(server.Path("tree/dangling"), "nope");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		await session.DeleteAsync(server.Remote("tree"), recursive: true, TestContext.CancellationToken);

		CollectionAssert.AreEquivalent(new[] { "outside", "outsidefile.txt" }, LocalNames(server.Root), "the tree is gone and nothing else");
		Assert.AreEqual("precious", await File.ReadAllTextAsync(server.Path("outside/keep.txt"), TestContext.CancellationToken));
		Assert.AreEqual("precious too", await File.ReadAllTextAsync(server.Path("outsidefile.txt"), TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Renaming_a_link_renames_the_link_and_not_the_file_behind_it()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await File.WriteAllTextAsync(server.Path("data.txt"), "precious", TestContext.CancellationToken);
		File.CreateSymbolicLink(server.Path("link"), "data.txt");
		Directory.CreateDirectory(server.Path("realdir"));
		Directory.CreateSymbolicLink(server.Path("dirlink"), "realdir");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		await session.RenameAsync(server.Remote("link"), server.Remote("link-renamed"), cancellationToken: TestContext.CancellationToken);
		await session.RenameAsync(server.Remote("dirlink"), server.Remote("dirlink-renamed"), cancellationToken: TestContext.CancellationToken);

		CollectionAssert.AreEquivalent(new[] { "data.txt", "link-renamed", "realdir", "dirlink-renamed" }, LocalNames(server.Root));
		Assert.AreEqual("data.txt", new FileInfo(server.Path("link-renamed")).LinkTarget);
		Assert.AreEqual("realdir", new FileInfo(server.Path("dirlink-renamed")).LinkTarget);
		Assert.AreEqual("precious", await File.ReadAllTextAsync(server.Path("data.txt"), TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Moving_a_link_over_an_existing_file_is_refused_because_it_cannot_be_done_safely()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await File.WriteAllTextAsync(server.Path("data.txt"), "precious", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("victim.txt"), "also precious", TestContext.CancellationToken);
		File.CreateSymbolicLink(server.Path("link"), "data.txt");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpOperationException refused = await Assert.ThrowsAsync<SftpOperationException>(
			() => session.RenameAsync(server.Remote("link"), server.Remote("victim.txt"), overwrite: true, TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.Unsupported, refused.Reason);
		Assert.AreEqual("precious", await File.ReadAllTextAsync(server.Path("data.txt"), TestContext.CancellationToken));
		Assert.AreEqual("also precious", await File.ReadAllTextAsync(server.Path("victim.txt"), TestContext.CancellationToken));
		Assert.IsTrue(IsLink(server.Path("link")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Deleting_one_file_in_a_large_folder_does_not_read_the_whole_folder()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		const int count = 10_000;

		for (int i = 0; i < count; i++)
			File.WriteAllBytes(server.Path($"file-{i:D6}.txt"), []);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
		int listed = 0;

		await foreach (SftpEntry _ in session.ListAsync(server.Remote(""), TestContext.CancellationToken))
			listed++;

		long listing = watch.ElapsedMilliseconds;
		Assert.AreEqual(count, listed);

		// A plain file: one check of the last segment is enough, the folder is not read.
		watch.Restart();
		await session.DeleteAsync(server.Remote("file-009999.txt"), cancellationToken: TestContext.CancellationToken);
		long single = watch.ElapsedMilliseconds;

		Assert.IsFalse(File.Exists(server.Path("file-009999.txt")));
		Assert.IsLessThan(Math.Max(listing / 3, 50), single, $"deleting one file took {single} ms, listing the folder takes {listing} ms: the whole folder must not be read for it");
	}
}
