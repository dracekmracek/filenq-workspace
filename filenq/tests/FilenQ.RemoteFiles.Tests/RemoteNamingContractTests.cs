// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Remote;

namespace FilenQ.RemoteFiles.Tests;

/// <summary>What <see cref="RemoteNaming"/> decides on a real server of each protocol: the name a new item gets and whether something has that name already.</summary>
[TestClass]
public abstract class RemoteNamingContractTests : HelperContractTests
{
	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_free_name_is_kept_whatever_the_rule_says()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		foreach (RemoteCollision collision in Enum.GetValues<RemoteCollision>())
			Assert.AreEqual(new RemoteNameDecision("free.txt", Exists: false), await RemoteNaming.ResolveAsync(session, server.RemoteRoot, "free.txt", collision, Token), collision.ToString());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_taken_name_is_avoided_kept_or_refused_as_the_rule_says()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		File.WriteAllText(server.Local("taken.txt"), "x");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		Assert.AreEqual(new RemoteNameDecision("taken (1).txt", Exists: false), await RemoteNaming.ResolveAsync(session, server.RemoteRoot, "taken.txt", RemoteCollision.GenerateUniqueName, Token));

		File.WriteAllText(server.Local("taken (1).txt"), "x");

		Assert.AreEqual(new RemoteNameDecision("taken (2).txt", Exists: false), await RemoteNaming.ResolveAsync(session, server.RemoteRoot, "taken.txt", RemoteCollision.GenerateUniqueName, Token), "the counter goes on past a name that is taken too");
		Assert.AreEqual(new RemoteNameDecision("taken.txt", Exists: true), await RemoteNaming.ResolveAsync(session, server.RemoteRoot, "taken.txt", RemoteCollision.ReplaceExisting, Token));
		Assert.AreEqual(new RemoteNameDecision("taken.txt", Exists: true), await RemoteNaming.ResolveAsync(session, server.RemoteRoot, "taken.txt", RemoteCollision.OpenIfExists, Token));

		RemoteFileException refused = await Assert.ThrowsAsync<RemoteFileException>(async () => await RemoteNaming.ResolveAsync(session, server.RemoteRoot, "taken.txt", RemoteCollision.FailIfExists, Token));

		Assert.AreEqual(RemoteFailureReason.AlreadyExists, refused.Reason);
		Assert.AreEqual(server.Remote("taken.txt"), refused.Path);
		CollectionAssert.AreEqual(new[] { "taken (1).txt", "taken.txt" }, NamesIn(server.LocalRoot), "nothing is created: the caller creates the item");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_with_the_name_makes_it_taken_too()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		_ = Directory.CreateDirectory(server.Local("docs"));
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		Assert.AreEqual(new RemoteNameDecision("docs (1)", Exists: false), await RemoteNaming.ResolveAsync(session, server.RemoteRoot, "docs", RemoteCollision.GenerateUniqueName, Token));
		Assert.AreEqual(new RemoteNameDecision("docs", Exists: true), await RemoteNaming.ResolveAsync(session, server.RemoteRoot, "docs", RemoteCollision.ReplaceExisting, Token));

		RemoteFileException refused = await Assert.ThrowsAsync<RemoteFileException>(async () => await RemoteNaming.ResolveAsync(session, server.RemoteRoot, "docs", RemoteCollision.FailIfExists, Token));

		Assert.AreEqual(RemoteFailureReason.AlreadyExists, refused.Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_counter_goes_where_a_person_expects_it_whatever_the_name_looks_like()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);

		string[] names = [".bashrc", "archive.tar.gz", "Ünïcödé ✓.txt", "with space.txt", "no extension", "trailing.dot."];

		foreach (string name in names)
			File.WriteAllText(server.Local(name), "x");

		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		string[] expected = [".bashrc (1)", "archive.tar (1).gz", "Ünïcödé ✓ (1).txt", "with space (1).txt", "no extension (1)", "trailing.dot. (1)"];

		for (int i = 0; i < names.Length; i++)
			Assert.AreEqual(expected[i], (await RemoteNaming.ResolveAsync(session, server.RemoteRoot, names[i], RemoteCollision.GenerateUniqueName, Token)).Name, names[i]);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_name_that_is_not_a_name_is_refused_and_the_server_is_not_asked()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		foreach (string name in new[] { string.Empty, ".", "..", "a/b", "a\0b", new string('x', 256) })
		{
			ArgumentException refused = await Assert.ThrowsAsync<ArgumentException>(async () => await RemoteNaming.ResolveAsync(session, server.RemoteRoot, name, RemoteCollision.GenerateUniqueName, Token));

			Assert.AreEqual("desiredName", refused.ParamName, name);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_cannot_be_asked_is_reported_and_not_taken_for_a_free_name()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		await server.StopAsync();

		RemoteFileException lost = await Assert.ThrowsAsync<RemoteFileException>(async () => await RemoteNaming.ResolveAsync(session, server.RemoteRoot, "x.txt", RemoteCollision.GenerateUniqueName, Token));

		Assert.IsTrue(lost.Reason is RemoteFailureReason.ConnectionLost or RemoteFailureReason.OperationTimedOut or RemoteFailureReason.ConnectionFailed, lost.Reason.ToString());
	}
}

[TestClass]
public sealed class SftpRemoteNamingContractTests : RemoteNamingContractTests
{
	protected override async Task<ContractServer> StartServerAsync()
		=> await SftpContractServer.StartAsync();
}

[TestClass]
public sealed class FtpRemoteNamingContractTests : RemoteNamingContractTests
{
	protected override async Task<ContractServer> StartServerAsync()
		=> await FtpContractServer.StartAsync();
}
