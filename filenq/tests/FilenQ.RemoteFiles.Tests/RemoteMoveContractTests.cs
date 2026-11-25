// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote;

namespace FilenQ.RemoteFiles.Tests;

/// <summary>What <see cref="RemoteMove"/> does on a real server of each protocol: moving and renaming with the collision rules of a file manager, and the rename that differs in letter case only.</summary>
[TestClass]
public abstract class RemoteMoveContractTests : HelperContractTests
{
	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_item_is_renamed_in_its_folder_and_keeps_its_content()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		File.WriteAllText(server.Local("a.txt"), "content");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		string target = await RemoteMove.MoveAsync(session, server.Remote("a.txt"), server.RemoteRoot, "b.txt", RemoteCollision.FailIfExists, Token);

		Assert.AreEqual(server.Remote("b.txt"), target);
		CollectionAssert.AreEqual(new[] { "b.txt" }, NamesIn(server.LocalRoot));
		Assert.AreEqual("content", File.ReadAllText(server.Local("b.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_item_is_moved_into_another_folder_with_or_without_a_new_name()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		File.WriteAllText(server.Local("a.txt"), "one");
		File.WriteAllText(server.Local("b.txt"), "two");
		_ = Directory.CreateDirectory(server.Local("sub"));
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		Assert.AreEqual(server.Remote("sub/a.txt"), await RemoteMove.MoveAsync(session, server.Remote("a.txt"), server.Remote("sub"), "a.txt", RemoteCollision.FailIfExists, Token));
		Assert.AreEqual(server.Remote("sub/c.txt"), await RemoteMove.MoveAsync(session, server.Remote("b.txt"), server.Remote("sub"), "c.txt", RemoteCollision.FailIfExists, Token));

		CollectionAssert.AreEqual(new[] { "sub" }, NamesIn(server.LocalRoot));
		CollectionAssert.AreEqual(new[] { "a.txt", "c.txt" }, NamesIn(server.Local("sub")));
		Assert.AreEqual("one", File.ReadAllText(server.Local("sub/a.txt")));
		Assert.AreEqual("two", File.ReadAllText(server.Local("sub/c.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_move_to_the_items_own_place_changes_nothing()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		File.WriteAllText(server.Local("a.txt"), "content");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		foreach (RemoteCollision collision in Enum.GetValues<RemoteCollision>())
			Assert.AreEqual(server.Remote("a.txt"), await RemoteMove.MoveAsync(session, server.Remote("a.txt"), server.RemoteRoot, "a.txt", collision, Token), collision.ToString());

		CollectionAssert.AreEqual(new[] { "a.txt" }, NamesIn(server.LocalRoot));
		Assert.AreEqual("content", File.ReadAllText(server.Local("a.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_taken_name_is_refused_and_nothing_is_touched()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		File.WriteAllText(server.Local("a.txt"), "source");
		File.WriteAllText(server.Local("b.txt"), "target");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		RemoteFileException refused = await Assert.ThrowsAsync<RemoteFileException>(async () => await RemoteMove.MoveAsync(session, server.Remote("a.txt"), server.RemoteRoot, "b.txt", RemoteCollision.FailIfExists, Token));

		Assert.AreEqual(RemoteFailureReason.AlreadyExists, refused.Reason);
		Assert.AreEqual("source", File.ReadAllText(server.Local("a.txt")));
		Assert.AreEqual("target", File.ReadAllText(server.Local("b.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_taken_name_is_avoided_when_the_rule_says_so()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		File.WriteAllText(server.Local("a.txt"), "source");
		File.WriteAllText(server.Local("b.txt"), "target");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		string target = await RemoteMove.MoveAsync(session, server.Remote("a.txt"), server.RemoteRoot, "b.txt", RemoteCollision.GenerateUniqueName, Token);

		Assert.AreEqual(server.Remote("b (1).txt"), target);
		CollectionAssert.AreEqual(new[] { "b (1).txt", "b.txt" }, NamesIn(server.LocalRoot));
		Assert.AreEqual("source", File.ReadAllText(server.Local("b (1).txt")));
		Assert.AreEqual("target", File.ReadAllText(server.Local("b.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_taken_name_is_replaced_when_the_rule_says_so_and_a_folder_is_never_replaced()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		File.WriteAllText(server.Local("a.txt"), "source");
		File.WriteAllText(server.Local("b.txt"), "target");
		File.WriteAllText(server.Local("c.txt"), "other");
		_ = Directory.CreateDirectory(server.Local("folder"));
		File.WriteAllText(server.Local("folder/inside.txt"), "inside");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		Assert.AreEqual(server.Remote("b.txt"), await RemoteMove.MoveAsync(session, server.Remote("a.txt"), server.RemoteRoot, "b.txt", RemoteCollision.ReplaceExisting, Token));
		Assert.AreEqual("source", File.ReadAllText(server.Local("b.txt")));
		Assert.IsFalse(File.Exists(server.Local("a.txt")));

		_ = await Assert.ThrowsAsync<RemoteFileException>(async () => await RemoteMove.MoveAsync(session, server.Remote("c.txt"), server.RemoteRoot, "folder", RemoteCollision.ReplaceExisting, Token));

		Assert.AreEqual("other", File.ReadAllText(server.Local("c.txt")));
		Assert.AreEqual("inside", File.ReadAllText(server.Local("folder/inside.txt")), "what is inside the folder is still there");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_is_moved_with_everything_in_it()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		_ = Directory.CreateDirectory(server.Local("one/deeper"));
		File.WriteAllText(server.Local("one/a.txt"), "a");
		File.WriteAllText(server.Local("one/deeper/b.txt"), "b");
		_ = Directory.CreateDirectory(server.Local("target"));
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		Assert.AreEqual(server.Remote("target/one"), await RemoteMove.MoveAsync(session, server.Remote("one"), server.Remote("target"), "one", RemoteCollision.FailIfExists, Token));

		CollectionAssert.AreEqual(new[] { "target" }, NamesIn(server.LocalRoot));
		Assert.AreEqual("a", File.ReadAllText(server.Local("target/one/a.txt")));
		Assert.AreEqual("b", File.ReadAllText(server.Local("target/one/deeper/b.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_item_that_is_not_there_is_reported_and_nothing_is_created()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		RemoteFileException missing = await Assert.ThrowsAsync<RemoteFileException>(async () => await RemoteMove.MoveAsync(session, server.Remote("nothing.txt"), server.RemoteRoot, "else.txt", RemoteCollision.FailIfExists, Token));

		Assert.AreEqual(RemoteFailureReason.NotFound, missing.Reason);
		Assert.IsEmpty(NamesIn(server.LocalRoot));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_name_that_differs_in_letter_case_only_changes_the_case_and_loses_nothing()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		File.WriteAllText(server.Local("readme.txt"), "content");
		File.WriteAllText(server.Local("other.txt"), "other");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		Assert.AreEqual(server.Remote("README.txt"), await RemoteMove.MoveAsync(session, server.Remote("readme.txt"), server.RemoteRoot, "README.txt", RemoteCollision.ReplaceExisting, Token));

		// On a file system that ignores case the item stepped aside to a temporary name and back; on one that does not it was renamed at once. Either way this is what is left.
		CollectionAssert.AreEqual(new[] { "README.txt", "other.txt" }, NamesIn(server.LocalRoot));
		Assert.AreEqual("content", File.ReadAllText(server.Local("README.txt")));
		Assert.AreEqual("other", File.ReadAllText(server.Local("other.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_name_that_is_not_a_name_and_the_root_are_refused_before_the_server_is_asked()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		File.WriteAllText(server.Local("a.txt"), "content");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		foreach (string name in new[] { string.Empty, ".", "..", "a/b", "a\0b" })
		{
			ArgumentException refused = await Assert.ThrowsAsync<ArgumentException>(async () => await RemoteMove.MoveAsync(session, server.Remote("a.txt"), server.RemoteRoot, name, RemoteCollision.FailIfExists, Token));

			Assert.AreEqual("targetName", refused.ParamName, name);
		}

		_ = await Assert.ThrowsAsync<ArgumentException>(async () => await RemoteMove.MoveAsync(session, RemotePaths.Root, server.RemoteRoot, "x", RemoteCollision.FailIfExists, Token));

		CollectionAssert.AreEqual(new[] { "a.txt" }, NamesIn(server.LocalRoot));
	}
}

[TestClass]
public sealed class SftpRemoteMoveContractTests : RemoteMoveContractTests
{
	protected override async Task<ContractServer> StartServerAsync()
		=> await SftpContractServer.StartAsync();
}

[TestClass]
public sealed class FtpRemoteMoveContractTests : RemoteMoveContractTests
{
	protected override async Task<ContractServer> StartServerAsync()
		=> await FtpContractServer.StartAsync();
}
