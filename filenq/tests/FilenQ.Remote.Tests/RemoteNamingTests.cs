// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.Ftp;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.RemoteFiles;
using FilenQ.Sftp;
using FilenQ.TestSupport;

namespace FilenQ.Remote.Tests;

/// <summary>The names that new items get in a remote folder, and what happens when a name is taken: the counter, and the rules against a real server.</summary>
[TestClass]
public sealed class RemoteNamingTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	// ---- The counter: pure logic ----

	[TestMethod]
	[DataRow("a.txt", 1, "a (1).txt")]
	[DataRow("a.txt", 12, "a (12).txt")]
	[DataRow("a.txt", 1023, "a (1023).txt")]
	[DataRow("noextension", 2, "noextension (2)")]
	[DataRow(".bashrc", 1, ".bashrc (1)")]
	[DataRow("trailing.", 1, "trailing. (1)")]
	[DataRow("archive.tar.gz", 3, "archive.tar (3).gz")]
	[DataRow("my file.with spaces", 1, "my file (1).with spaces")]
	[DataRow("šedý.txt", 1, "šedý (1).txt")]
	[DataRow("100%.txt", 1, "100% (1).txt")]
	[DataRow("a.b.c.d", 1, "a.b.c (1).d")]
	[DataRow("x", 1, "x (1)")]
	public void The_counter_goes_in_front_of_the_extension(string name, int counter, string expected)
		=> Assert.AreEqual(expected, RemoteNaming.WithCounter(name, counter));

	// ---- Which names a protocol takes: pure logic ----

	[TestMethod]
	[DataRow("a.txt", true, true)]
	[DataRow("my file (1).txt", true, true)]
	[DataRow("šedý.txt", true, true)]
	[DataRow("", false, false)]
	[DataRow(".", false, false)]
	[DataRow("..", false, false)]
	[DataRow("a/b", false, false)]
	[DataRow("a\0b", false, false)]
	[DataRow("a\tb", true, false)]
	[DataRow("a\nb", true, false)]
	[DataRow("a\\b", true, false)]
	[DataRow("trailing ", true, false)]
	[DataRow(" leading", true, true)]
	public void A_name_is_checked_by_the_rules_of_its_protocol_without_a_session(string name, bool sftp, bool ftp)
	{
		Assert.AreEqual(sftp, RemoteNaming.IsValidName(RemoteProtocol.Sftp, name), "SFTP");
		Assert.AreEqual(ftp, RemoteNaming.IsValidName(RemoteProtocol.Ftp, name), "FTP");
	}

	[TestMethod]
	public void A_missing_name_and_an_unknown_protocol_are_not_valid()
	{
		Assert.IsFalse(RemoteNaming.IsValidName(RemoteProtocol.Sftp, null));
		Assert.IsFalse(RemoteNaming.IsValidName(RemoteProtocol.Ftp, null));
		Assert.IsFalse(RemoteNaming.IsValidName((RemoteProtocol)99, "a.txt"));
	}

	[TestMethod]
	public void The_answer_for_a_protocol_is_the_answer_of_its_path_helper_for_many_names()
	{
		string[] names = ["a", "a b", "a\tb", "a\\b", "a ", " a", "x\u2028y", new string('é', 128), new string('é', 127) + "ab", new string('x', 255), new string('x', 256)];

		foreach (string name in names)
		{
			Assert.AreEqual(SftpPath.IsValidName(name), RemoteNaming.IsValidName(RemoteProtocol.Sftp, name), $"SFTP: {name.Length} chars");
			Assert.AreEqual(FtpPath.IsValidName(name), RemoteNaming.IsValidName(RemoteProtocol.Ftp, name), $"FTP: {name.Length} chars");
		}
	}

	// ---- The label: pure logic ----

	[TestMethod]
	[DataRow("report.txt", "my changes", 1, "report (my changes).txt")]
	[DataRow("report.txt", "my changes", 2, "report (my changes 2).txt")]
	[DataRow("report.txt", "my changes", 100, "report (my changes 100).txt")]
	[DataRow("archive.tar.gz", "mine", 1, "archive.tar (mine).gz")]
	[DataRow("noextension", "mine", 3, "noextension (mine 3)")]
	[DataRow(".bashrc", "mine", 1, ".bashrc (mine)")]
	[DataRow("šedý.txt", "moje změny", 1, "šedý (moje změny).txt")]
	public void The_label_goes_in_front_of_the_extension_and_the_number_after_the_label(string name, string label, int attempt, string expected)
		=> Assert.AreEqual(expected, RemoteNaming.WithLabel(name, label, attempt));

	[TestMethod]
	public void A_labelled_name_is_the_first_attempt_by_default_and_is_kept_within_the_limit()
	{
		Assert.AreEqual("a (mine).txt", RemoteNaming.WithLabel("a.txt", "mine"));

		string name = new string('x', 251) + ".txt";
		string result = RemoteNaming.WithLabel(name, "my changes", 12);

		Assert.IsLessThanOrEqualTo(RemotePaths.MaxNameBytes, Encoding.UTF8.GetByteCount(result));
		Assert.IsTrue(RemotePaths.IsValidName(result));
		Assert.IsTrue(result.EndsWith(" (my changes 12).txt", StringComparison.Ordinal), "the label and the extension are kept, the stem is cut");
	}

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow(" ")]
	[DataRow("a/b")]
	[DataRow("..")]
	public void A_label_that_cannot_be_part_of_a_name_is_refused(string? label)
		=> Assert.Throws<ArgumentException>(() => RemoteNaming.WithLabel("a.txt", label!));

	[TestMethod]
	public void A_label_that_is_too_long_or_an_attempt_that_is_not_a_number_is_refused()
	{
		Assert.Throws<ArgumentException>(() => RemoteNaming.WithLabel("a.txt", new string('l', RemoteNaming.MaxLabelBytes + 1)));
		Assert.AreEqual("a (" + new string('l', RemoteNaming.MaxLabelBytes) + ").txt", RemoteNaming.WithLabel("a.txt", new string('l', RemoteNaming.MaxLabelBytes)));
		Assert.Throws<ArgumentException>(() => RemoteNaming.WithLabel("", "mine"));
		Assert.Throws<ArgumentOutOfRangeException>(() => RemoteNaming.WithLabel("a.txt", "mine", 0));
	}

	[TestMethod]
	public void A_name_that_would_grow_too_long_loses_characters_from_its_stem()
	{
		string name = new string('x', 251) + ".txt";

		string result = RemoteNaming.WithCounter(name, 1);

		Assert.AreEqual(RemotePaths.MaxNameBytes, Encoding.UTF8.GetByteCount(name), "the name is as long as a name may be");
		Assert.AreEqual(new string('x', 247) + " (1).txt", result);
		Assert.IsLessThanOrEqualTo(RemotePaths.MaxNameBytes, Encoding.UTF8.GetByteCount(result), "the result is a name the server accepts");
		Assert.IsTrue(RemotePaths.IsValidName(result));
	}

	[TestMethod]
	public void A_name_that_fits_with_the_counter_is_not_cut()
	{
		string name = new string('x', 247) + ".txt";

		Assert.AreEqual(new string('x', 247) + " (1).txt", RemoteNaming.WithCounter(name, 1), "251 bytes and the counter make 255");
		Assert.AreEqual(new string('x', 246) + " (10).txt", RemoteNaming.WithCounter(new string('x', 246) + ".txt", 10));
	}

	[TestMethod]
	public void A_name_is_cut_at_a_character_and_never_in_the_middle_of_one()
	{
		string twoBytes = new string('\u00E9', 126) + ".c";
		string fourBytes = string.Concat(Enumerable.Repeat("\U0001F600", 62)) + ".txt";

		string first = RemoteNaming.WithCounter(twoBytes, 1);
		string second = RemoteNaming.WithCounter(fourBytes, 1);

		Assert.AreEqual(254, Encoding.UTF8.GetByteCount(twoBytes));
		Assert.AreEqual(new string('\u00E9', 124) + " (1).c", first);
		Assert.AreEqual(252, Encoding.UTF8.GetByteCount(fourBytes));
		Assert.AreEqual(string.Concat(Enumerable.Repeat("\U0001F600", 61)) + " (1).txt", second, "the emoji that does not fit is left out as a whole");

		foreach (string result in new[] { first, second })
		{
			Assert.IsLessThanOrEqualTo(RemotePaths.MaxNameBytes, Encoding.UTF8.GetByteCount(result));
			Assert.IsTrue(RemotePaths.IsValidName(result));
			_ = new UTF8Encoding(false, true).GetBytes(result);
		}
	}

	[TestMethod]
	public void An_extension_that_takes_all_the_room_is_no_extension()
	{
		string name = "a." + new string('e', 253);

		string result = RemoteNaming.WithCounter(name, 1);

		Assert.AreEqual(RemotePaths.MaxNameBytes, Encoding.UTF8.GetByteCount(name));
		Assert.IsTrue(result.EndsWith(" (1)", StringComparison.Ordinal));
		Assert.IsLessThanOrEqualTo(RemotePaths.MaxNameBytes, Encoding.UTF8.GetByteCount(result));
		Assert.IsTrue(result.StartsWith("a.eeee", StringComparison.Ordinal), "what is cut is cut from the end of the whole name");
	}

	[TestMethod]
	public void An_extension_that_leaves_one_byte_for_the_stem_keeps_the_stem_and_one_that_leaves_none_loses_it()
	{
		// " (1)" is 4 bytes. An extension of 250 bytes leaves 1 byte for the stem, one of 251 bytes leaves none.
		string leavesOne = "a." + new string('e', 249);
		string leavesNone = "a." + new string('e', 250);

		Assert.AreEqual(251, Encoding.UTF8.GetByteCount(leavesOne));
		Assert.AreEqual(252, Encoding.UTF8.GetByteCount(leavesNone));
		Assert.AreEqual("a (1)." + new string('e', 249), RemoteNaming.WithCounter(leavesOne, 1), "the stem is kept and the extension stays an extension");
		Assert.AreEqual("a." + new string('e', 249) + " (1)", RemoteNaming.WithCounter(leavesNone, 1), "no room for the stem: the name is cut as a whole and gets the counter at its end");
	}

	[TestMethod]
	public void An_extension_is_counted_in_bytes_so_that_the_result_is_a_name_the_server_accepts()
	{
		// ".ééééééé" is 8 characters and 15 bytes: counted as characters, the stem would keep 7 bytes too many.
		string name = new string('a', 240) + ".ééééééé";
		Assert.AreEqual(RemotePaths.MaxNameBytes, Encoding.UTF8.GetByteCount(name), "setup: as long as a name may be");

		string result = RemoteNaming.WithCounter(name, 1);

		Assert.AreEqual(new string('a', 236) + " (1).ééééééé", result);
		Assert.AreEqual(RemotePaths.MaxNameBytes, Encoding.UTF8.GetByteCount(result));
		Assert.IsTrue(RemotePaths.IsValidName(result));
	}

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow(".")]
	[DataRow("..")]
	[DataRow("a/b")]
	[DataRow("a\0b")]
	public void The_counter_is_only_added_to_a_valid_name(string? name)
		=> Assert.Throws<ArgumentException>(() => RemoteNaming.WithCounter(name!, 1));

	[TestMethod]
	[DataRow(0)]
	[DataRow(-1)]
	[DataRow(int.MinValue)]
	public void The_counter_starts_at_one(int counter)
		=> Assert.Throws<ArgumentOutOfRangeException>(() => RemoteNaming.WithCounter("a.txt", counter));

	// ---- The decision: against a real server ----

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

	private static void Touch(TempDirectory directory, params string[] names)
	{
		foreach (string name in names)
			File.WriteAllText(directory.Combine(name), "x");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_free_name_is_kept_whatever_the_collision_option_is()
	{
		await using Connected server = await OpenAsync(Token);
		SftpSession session = server.Session;
		using TempDirectory directory = new("naming");

		foreach (RemoteCollision collision in Enum.GetValues<RemoteCollision>())
		{
			RemoteNameDecision decision = await RemoteNaming.ResolveAsync(session, directory.Path, "free.txt", collision, Token);

			Assert.AreEqual(new RemoteNameDecision("free.txt", Exists: false), decision, collision.ToString());
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_taken_name_is_refused_when_the_option_says_so()
	{
		await using Connected server = await OpenAsync(Token);
		SftpSession session = server.Session;
		using TempDirectory directory = new("naming");
		Touch(directory, "taken.txt");
		Directory.CreateDirectory(directory.Combine("folder"));

		foreach (string name in new[] { "taken.txt", "folder" })
		{
			RemoteFileException failure = await Assert.ThrowsAsync<RemoteFileException>(async () => await RemoteNaming.ResolveAsync(session, directory.Path, name, RemoteCollision.FailIfExists, Token));

			Assert.AreEqual(RemoteFailureReason.AlreadyExists, failure.Reason, name);
			Assert.AreEqual(RemotePaths.Combine(directory.Path, name), failure.Path, name);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_taken_name_is_kept_and_marked_when_the_option_replaces_or_opens()
	{
		await using Connected server = await OpenAsync(Token);
		SftpSession session = server.Session;
		using TempDirectory directory = new("naming");
		Touch(directory, "taken.txt");
		Directory.CreateDirectory(directory.Combine("folder"));

		foreach (RemoteCollision collision in new[] { RemoteCollision.ReplaceExisting, RemoteCollision.OpenIfExists })
		{
			foreach (string name in new[] { "taken.txt", "folder" })
				Assert.AreEqual(new RemoteNameDecision(name, Exists: true), await RemoteNaming.ResolveAsync(session, directory.Path, name, collision, Token), $"{collision} {name}");
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_taken_name_gets_the_first_counter_that_is_free()
	{
		await using Connected server = await OpenAsync(Token);
		SftpSession session = server.Session;
		using TempDirectory directory = new("naming");
		Touch(directory, "a.txt", "a (2).txt", "a (3).txt");

		RemoteNameDecision decision = await RemoteNaming.ResolveAsync(session, directory.Path, "a.txt", RemoteCollision.GenerateUniqueName, Token);

		Assert.AreEqual(new RemoteNameDecision("a (1).txt", Exists: false), decision, "the gap is filled");

		Touch(directory, "a (1).txt");

		decision = await RemoteNaming.ResolveAsync(session, directory.Path, "a.txt", RemoteCollision.GenerateUniqueName, Token);

		Assert.AreEqual(new RemoteNameDecision("a (4).txt", Exists: false), decision);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_takes_a_name_like_a_file_does_and_a_name_without_extension_gets_the_counter_at_its_end()
	{
		await using Connected server = await OpenAsync(Token);
		SftpSession session = server.Session;
		using TempDirectory directory = new("naming");
		Directory.CreateDirectory(directory.Combine("docs"));
		Touch(directory, ".bashrc");

		Assert.AreEqual("docs (1)", (await RemoteNaming.ResolveAsync(session, directory.Path, "docs", RemoteCollision.GenerateUniqueName, Token)).Name);
		Assert.AreEqual(".bashrc (1)", (await RemoteNaming.ResolveAsync(session, directory.Path, ".bashrc", RemoteCollision.GenerateUniqueName, Token)).Name);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_search_for_a_free_name_ends_after_the_last_try()
	{
		await using Connected server = await OpenAsync(Token);
		SftpSession session = server.Session;
		using TempDirectory directory = new("naming");
		Touch(directory, "x");

		for (int counter = 1; counter < RemoteNaming.MaxUniqueNameAttempts; counter++)
			Touch(directory, $"x ({counter})");

		RemoteNameDecision last = await RemoteNaming.ResolveAsync(session, directory.Path, "x", RemoteCollision.GenerateUniqueName, Token);

		Assert.AreEqual(new RemoteNameDecision($"x ({RemoteNaming.MaxUniqueNameAttempts})", Exists: false), last, "the last counter that is tried is found when it is free");

		Touch(directory, $"x ({RemoteNaming.MaxUniqueNameAttempts})");

		RemoteFileException failure = await Assert.ThrowsAsync<RemoteFileException>(async () => await RemoteNaming.ResolveAsync(session, directory.Path, "x", RemoteCollision.GenerateUniqueName, Token));

		Assert.AreEqual(RemoteFailureReason.AlreadyExists, failure.Reason);
		Assert.AreEqual(RemotePaths.Combine(directory.Path, "x"), failure.Path);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_name_that_is_not_valid_or_a_call_that_is_not_valid_is_refused_before_the_server_is_asked()
	{
		await using Connected server = await OpenAsync(Token);
		SftpSession session = server.Session;
		using TempDirectory directory = new("naming");

		foreach (string? name in new[] { null, string.Empty, ".", "..", "a/b", "a\0b", new string('n', RemotePaths.MaxNameBytes + 1) })
		{
			ArgumentException refusal = await Assert.ThrowsAsync<ArgumentException>(async () => await RemoteNaming.ResolveAsync(session, directory.Path, name!, RemoteCollision.FailIfExists, Token));

			Assert.AreEqual("desiredName", refusal.ParamName, "the caller is told about its own argument");
		}

		await Assert.ThrowsAsync<ArgumentException>(async () => await RemoteNaming.ResolveAsync(session, string.Empty, "a", RemoteCollision.FailIfExists, Token));
		await Assert.ThrowsAsync<ArgumentNullException>(async () => await RemoteNaming.ResolveAsync(session, null!, "a", RemoteCollision.FailIfExists, Token));
		await Assert.ThrowsAsync<ArgumentNullException>(async () => await RemoteNaming.ResolveAsync(null!, directory.Path, "a", RemoteCollision.FailIfExists, Token));
		await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await RemoteNaming.ResolveAsync(session, directory.Path, "a", (RemoteCollision)99, Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_canceled_search_stops_with_the_cancellation()
	{
		await using Connected server = await OpenAsync(Token);
		SftpSession session = server.Session;
		using TempDirectory directory = new("naming");
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(async () => await RemoteNaming.ResolveAsync(session, directory.Path, "a", RemoteCollision.GenerateUniqueName, canceled.Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_search_that_is_canceled_on_its_way_stops_with_the_cancellation_and_does_not_go_on_to_the_end()
	{
		await using Connected server = await OpenAsync(Token);
		SftpSession session = server.Session;
		using TempDirectory directory = new("naming");
		Touch(directory, "x");

		for (int counter = 1; counter <= RemoteNaming.MaxUniqueNameAttempts; counter++)
			Touch(directory, $"x ({counter})");

		// Every name is taken: the search asks the server a thousand times, which takes far longer than the 20 ms after which it is canceled.
		using CancellationTokenSource cancel = new(TimeSpan.FromMilliseconds(20));

		await Assert.ThrowsAsync<OperationCanceledException>(async () => await RemoteNaming.ResolveAsync(session, directory.Path, "x", RemoteCollision.GenerateUniqueName, cancel.Token));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_lost_connection_is_a_failure_and_not_a_free_name()
	{
		await using SshdFixture sshd = await Integration.StartSftpServerAsync();
		await using LinkSimulator link = LinkSimulator.Start(sshd.Port);
		Harness harness = new();
		harness.Interaction.OnHostKey = _ => true;
		(HostProfile profile, SshEndpoint endpoint) = TestProfiles.Make(sshd, context => context.Base with { Port = link.Port });
		await using SftpSession session = (await harness.Connector.ConnectSftpAsync(profile, endpoint, cancellationToken: Token)).Session;
		using TempDirectory directory = new("naming");
		Touch(directory, "taken.txt");

		link.CutConnections();

		RemoteFileException failure = await Assert.ThrowsAsync<RemoteFileException>(async () => await RemoteNaming.ResolveAsync(session, directory.Path, "taken.txt", RemoteCollision.GenerateUniqueName, Token));

		Assert.IsTrue(failure.Reason is RemoteFailureReason.ConnectionLost or RemoteFailureReason.OperationTimedOut, failure.Reason.ToString());
	}
}
