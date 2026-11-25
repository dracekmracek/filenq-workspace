// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.RemoteFiles;
using FilenQ.Sftp;
using FilenQ.TestSupport;

namespace FilenQ.Remote.Tests;

/// <summary>Moving and renaming on a real server: the collision rules, the item's own place, links, and the rename that changes the case of a name only.</summary>
[TestClass]
public sealed class RemoteMoveTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	/// <summary>A server and a session to it; both end with the test.</summary>
	private sealed class Connected(SshdFixture sshd, SftpSession session) : IAsyncDisposable
	{
		public SftpSession Session { get; } = session;

		public async ValueTask DisposeAsync()
		{
			await Session.DisposeAsync();
			await sshd.DisposeAsync();
		}
	}

	private static async Task<Connected> OpenAsync(CancellationToken cancellationToken)
	{
		SshdFixture sshd = await Integration.StartSftpServerAsync();
		Harness harness = new();
		harness.Interaction.OnHostKey = _ => true;
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd);
		RemoteSftpConnection connection = await harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: cancellationToken);

		return new Connected(sshd, connection.Session);
	}

	/// <summary>The path on the server of a file or folder that is <paramref name="parts"/> below the test folder (the server sees the same file system).</summary>
	private static string Remote(TempDirectory directory, params string[] parts)
		=> parts.Aggregate(directory.Path, RemotePaths.Combine);

	private static string[] Names(string folder)
		=> [.. Directory.GetFileSystemEntries(folder).Select(entry => Path.GetFileName(entry)).Order(StringComparer.Ordinal)];

	private static string[] Names(TempDirectory directory)
		=> Names(directory.Path);

	/// <summary>True when the file system under the test server treats two names that differ in case as the same name (the default of macOS and Windows).</summary>
	private static bool IgnoresCase(TempDirectory directory)
	{
		File.WriteAllText(directory.Combine("CaseProbe.tmp"), "x");

		bool ignores = File.Exists(directory.Combine("caseprobe.tmp"));

		File.Delete(directory.Combine("CaseProbe.tmp"));

		return ignores;
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_item_moves_to_another_folder_and_can_get_another_name_on_the_way()
	{
		await using Connected server = await OpenAsync(Token);
		using TempDirectory directory = new("move");
		Directory.CreateDirectory(directory.Combine("from"));
		Directory.CreateDirectory(directory.Combine("to"));
		File.WriteAllText(directory.Combine("from/a.txt"), "A");

		string kept = await RemoteMove.MoveAsync(server.Session, Remote(directory, "from", "a.txt"), Remote(directory, "to"), "a.txt", RemoteCollision.FailIfExists, Token);
		string renamed = await RemoteMove.MoveAsync(server.Session, kept, Remote(directory, "to"), "b.txt", RemoteCollision.FailIfExists, Token);

		Assert.AreEqual(Remote(directory, "to", "a.txt"), kept);
		Assert.AreEqual(Remote(directory, "to", "b.txt"), renamed);
		Assert.IsFalse(File.Exists(directory.Combine("from/a.txt")));
		Assert.IsFalse(File.Exists(directory.Combine("to/a.txt")));
		Assert.AreEqual("A", File.ReadAllText(directory.Combine("to/b.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_moves_with_everything_in_it()
	{
		await using Connected server = await OpenAsync(Token);
		using TempDirectory directory = new("move");
		Directory.CreateDirectory(directory.Combine("docs/deep"));
		File.WriteAllText(directory.Combine("docs/deep/a.txt"), "A");
		File.WriteAllText(directory.Combine("docs/b.txt"), "B");

		string moved = await RemoteMove.MoveAsync(server.Session, RemotePaths.Combine(directory.Path, "docs"), directory.Path, "papers", RemoteCollision.FailIfExists, Token);

		Assert.AreEqual(RemotePaths.Combine(directory.Path, "papers"), moved);
		Assert.IsFalse(Directory.Exists(directory.Combine("docs")));
		Assert.AreEqual("A", File.ReadAllText(directory.Combine("papers/deep/a.txt")));
		Assert.AreEqual("B", File.ReadAllText(directory.Combine("papers/b.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_taken_name_is_refused_and_nothing_changes()
	{
		await using Connected server = await OpenAsync(Token);
		using TempDirectory directory = new("move");
		File.WriteAllText(directory.Combine("a.txt"), "A");
		File.WriteAllText(directory.Combine("b.txt"), "B");

		RemoteFileException failure = await Assert.ThrowsAsync<RemoteFileException>(async () =>
			await RemoteMove.MoveAsync(server.Session, RemotePaths.Combine(directory.Path, "a.txt"), directory.Path, "b.txt", RemoteCollision.FailIfExists, Token));

		Assert.AreEqual(RemoteFailureReason.AlreadyExists, failure.Reason);
		Assert.AreEqual("A", File.ReadAllText(directory.Combine("a.txt")));
		Assert.AreEqual("B", File.ReadAllText(directory.Combine("b.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_taken_name_is_avoided_with_a_counter_when_asked()
	{
		await using Connected server = await OpenAsync(Token);
		using TempDirectory directory = new("move");
		File.WriteAllText(directory.Combine("a.txt"), "A");
		File.WriteAllText(directory.Combine("b.txt"), "B");

		string moved = await RemoteMove.MoveAsync(server.Session, RemotePaths.Combine(directory.Path, "a.txt"), directory.Path, "b.txt", RemoteCollision.GenerateUniqueName, Token);

		Assert.AreEqual(RemotePaths.Combine(directory.Path, "b (1).txt"), moved);
		Assert.AreEqual("A", File.ReadAllText(directory.Combine("b (1).txt")));
		Assert.AreEqual("B", File.ReadAllText(directory.Combine("b.txt")), "what was there is untouched");
		Assert.IsFalse(File.Exists(directory.Combine("a.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_taken_name_is_replaced_when_asked()
	{
		await using Connected server = await OpenAsync(Token);
		using TempDirectory directory = new("move");
		File.WriteAllText(directory.Combine("a.txt"), "A");
		File.WriteAllText(directory.Combine("b.txt"), "B");

		string moved = await RemoteMove.MoveAsync(server.Session, RemotePaths.Combine(directory.Path, "a.txt"), directory.Path, "b.txt", RemoteCollision.ReplaceExisting, Token);

		Assert.AreEqual(RemotePaths.Combine(directory.Path, "b.txt"), moved);
		Assert.AreEqual("A", File.ReadAllText(directory.Combine("b.txt")));
		Assert.IsFalse(File.Exists(directory.Combine("a.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_move_to_the_items_own_place_does_nothing_whatever_the_collision_rule_is()
	{
		await using Connected server = await OpenAsync(Token);
		using TempDirectory directory = new("move");
		File.WriteAllText(directory.Combine("a.txt"), "A");

		foreach (RemoteCollision collision in Enum.GetValues<RemoteCollision>())
		{
			string result = await RemoteMove.MoveAsync(server.Session, RemotePaths.Combine(directory.Path, "a.txt"), directory.Path, "a.txt", collision, Token);

			Assert.AreEqual(RemotePaths.Combine(directory.Path, "a.txt"), result, collision.ToString());
		}

		CollectionAssert.AreEqual(new[] { "a.txt" }, Names(directory));
		Assert.AreEqual("A", File.ReadAllText(directory.Combine("a.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_link_is_moved_itself_and_what_it_points_to_stays()
	{
		await using Connected server = await OpenAsync(Token);
		using TempDirectory directory = new("move");
		File.WriteAllText(directory.Combine("target.txt"), "T");
		File.CreateSymbolicLink(directory.Combine("link"), "target.txt");

		string moved = await RemoteMove.MoveAsync(server.Session, RemotePaths.Combine(directory.Path, "link"), directory.Path, "renamed-link", RemoteCollision.FailIfExists, Token);

		Assert.AreEqual(RemotePaths.Combine(directory.Path, "renamed-link"), moved);
		Assert.IsNotNull(new FileInfo(directory.Combine("renamed-link")).LinkTarget, "still a link");
		Assert.AreEqual("T", File.ReadAllText(directory.Combine("target.txt")));
		Assert.IsNull(new FileInfo(directory.Combine("link")).LinkTarget);
		Assert.IsFalse(File.Exists(directory.Combine("link")) || Directory.Exists(directory.Combine("link")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_move_to_the_items_own_place_changes_nothing_so_it_needs_no_write_access()
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The modes of a folder that the test server sees are those of a Unix file system.");

			return;
		}

		await using Connected server = await OpenAsync(Token);
		using TempDirectory directory = new("move");
		File.WriteAllText(directory.Combine("a.txt"), "A");
		File.SetUnixFileMode(directory.Path, UnixFileMode.UserRead | UnixFileMode.UserExecute);

		try
		{
			try
			{
				File.WriteAllText(directory.Combine("probe.tmp"), "x");
				File.Delete(directory.Combine("probe.tmp"));
				Assert.Inconclusive("This account writes to a folder whatever its mode.");
			}
			catch (UnauthorizedAccessException)
			{
				// As it should be: the account is bound by the mode, like the server's.
			}

			foreach (RemoteCollision collision in Enum.GetValues<RemoteCollision>())
			{
				string result = await RemoteMove.MoveAsync(server.Session, RemotePaths.Combine(directory.Path, "a.txt"), directory.Path, "a.txt", collision, Token);

				Assert.AreEqual(RemotePaths.Combine(directory.Path, "a.txt"), result, collision.ToString());
			}
		}
		finally
		{
			File.SetUnixFileMode(directory.Path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_link_that_points_nowhere_changes_its_case_like_any_other_item()
	{
		await using Connected server = await OpenAsync(Token);
		using TempDirectory directory = new("move");
		File.CreateSymbolicLink(directory.Combine("pointer"), "nothing-is-here");

		string moved = await RemoteMove.MoveAsync(server.Session, RemotePaths.Combine(directory.Path, "pointer"), directory.Path, "POINTER", RemoteCollision.FailIfExists, Token);

		Assert.AreEqual(RemotePaths.Combine(directory.Path, "POINTER"), moved);
		CollectionAssert.AreEqual(new[] { "POINTER" }, Names(directory), "it has the new case exactly and nothing else is left");
		Assert.AreEqual("nothing-is-here", new FileInfo(directory.Combine("POINTER")).LinkTarget, "it is still the same link");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_move_into_another_folder_under_a_name_that_differs_in_case_follows_the_collision_rule()
	{
		await using Connected server = await OpenAsync(Token);
		using TempDirectory directory = new("move");
		Directory.CreateDirectory(directory.Combine("from"));
		Directory.CreateDirectory(directory.Combine("to"));
		File.WriteAllText(directory.Combine("from/a.txt"), "mine");
		File.WriteAllText(directory.Combine("to/A.txt"), "other");

		string moved = await RemoteMove.MoveAsync(server.Session, Remote(directory, "from", "a.txt"), Remote(directory, "to"), "A.txt", RemoteCollision.ReplaceExisting, Token);

		Assert.AreEqual(Remote(directory, "to", "A.txt"), moved, "it is another folder: the rule for a case-only rename does not apply, and the name that is taken is replaced");
		Assert.AreEqual("mine", File.ReadAllText(directory.Combine("to/A.txt")));
		CollectionAssert.AreEqual(new[] { "A.txt" }, Names(directory.Combine("to")));
		CollectionAssert.AreEqual(Array.Empty<string>(), Names(directory.Combine("from")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_name_that_differs_in_case_only_is_changed_and_the_content_stays_whatever_the_collision_rule_is()
	{
		await using Connected server = await OpenAsync(Token);
		using TempDirectory directory = new("move");

		foreach (RemoteCollision collision in Enum.GetValues<RemoteCollision>())
		{
			string from = $"{collision}-readme.txt";
			string to = $"{collision}-README.txt";
			File.WriteAllText(directory.Combine(from), $"content of {collision}");

			string moved = await RemoteMove.MoveAsync(server.Session, RemotePaths.Combine(directory.Path, from), directory.Path, to, collision, Token);

			Assert.AreEqual(RemotePaths.Combine(directory.Path, to), moved, collision.ToString());
			Assert.IsTrue(Names(directory).Contains(to, StringComparer.Ordinal), $"{collision}: the name has the new case exactly");
			Assert.IsFalse(Names(directory).Contains(from, StringComparer.Ordinal), $"{collision}: the old spelling is gone");
			Assert.AreEqual($"content of {collision}", File.ReadAllText(directory.Combine(to)), collision.ToString());
		}

		Assert.IsFalse(Names(directory).Any(name => name.StartsWith(RemoteMove.TemporaryNamePrefix, StringComparison.Ordinal)), "no temporary name is left behind");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_whose_name_differs_in_case_only_is_changed_with_its_content()
	{
		await using Connected server = await OpenAsync(Token);
		using TempDirectory directory = new("move");
		Directory.CreateDirectory(directory.Combine("photos"));
		File.WriteAllText(directory.Combine("photos/a.jpg"), "J");

		string moved = await RemoteMove.MoveAsync(server.Session, RemotePaths.Combine(directory.Path, "photos"), directory.Path, "Photos", RemoteCollision.ReplaceExisting, Token);

		Assert.AreEqual(RemotePaths.Combine(directory.Path, "Photos"), moved);
		CollectionAssert.AreEqual(new[] { "Photos" }, Names(directory));
		Assert.AreEqual("J", File.ReadAllText(directory.Combine("Photos/a.jpg")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_name_that_differs_in_case_only_never_replaces_another_item_and_the_item_is_put_back()
	{
		await using Connected server = await OpenAsync(Token);
		using TempDirectory directory = new("move");

		if (IgnoresCase(directory))
			Assert.Inconclusive("The file system of the test server ignores case, so there cannot be another item that differs in case only.");

		File.WriteAllText(directory.Combine("readme.txt"), "lower");
		File.WriteAllText(directory.Combine("README.txt"), "upper");

		foreach (RemoteCollision collision in new[] { RemoteCollision.FailIfExists, RemoteCollision.ReplaceExisting, RemoteCollision.GenerateUniqueName })
		{
			RemoteFileException failure = await Assert.ThrowsAsync<RemoteFileException>(async () =>
				await RemoteMove.MoveAsync(server.Session, RemotePaths.Combine(directory.Path, "readme.txt"), directory.Path, "README.txt", collision, Token));

			Assert.AreEqual(RemoteFailureReason.AlreadyExists, failure.Reason, collision.ToString());
		}

		CollectionAssert.AreEqual(new[] { "README.txt", "readme.txt" }, Names(directory), "both items are there under their own names and nothing else");
		Assert.AreEqual("lower", File.ReadAllText(directory.Combine("readme.txt")));
		Assert.AreEqual("upper", File.ReadAllText(directory.Combine("README.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_root_and_a_missing_item_and_a_bad_name_are_refused()
	{
		await using Connected server = await OpenAsync(Token);
		using TempDirectory directory = new("move");

		_ = await Assert.ThrowsAsync<ArgumentException>(async () =>
			await RemoteMove.MoveAsync(server.Session, "/", directory.Path, "x", RemoteCollision.FailIfExists, Token));

		foreach (string name in new[] { "", ".", "..", "a/b", "a\0b" })
		{
			string bad = name;

			_ = await Assert.ThrowsAsync<ArgumentException>(async () =>
				await RemoteMove.MoveAsync(server.Session, RemotePaths.Combine(directory.Path, "a.txt"), directory.Path, bad, RemoteCollision.FailIfExists, Token));
		}

		RemoteFileException missing = await Assert.ThrowsAsync<RemoteFileException>(async () =>
			await RemoteMove.MoveAsync(server.Session, RemotePaths.Combine(directory.Path, "nothing.txt"), directory.Path, "x.txt", RemoteCollision.FailIfExists, Token));

		Assert.AreEqual(RemoteFailureReason.NotFound, missing.Reason);
	}
}
