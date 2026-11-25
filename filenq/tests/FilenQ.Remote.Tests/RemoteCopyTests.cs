// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Security.Cryptography;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.RemoteFiles;
using FilenQ.Sftp;
using FilenQ.TestSupport;

namespace FilenQ.Remote.Tests;

/// <summary>The work area, and the content of files moving between a server and the local side: collision rules, names, nothing left behind.</summary>
[TestClass]
public sealed class RemoteCopyTests
{
	private static readonly DateTime LongAgo = new(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);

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

	/// <summary>Keeps what a transfer reports, in the order it reports it: unlike <see cref="Progress{T}"/> it does not hand the reports to another thread.</summary>
	private sealed class CollectedProgress(List<RemoteTransferProgress> reports) : IProgress<RemoteTransferProgress>
	{
		public void Report(RemoteTransferProgress value)
		{
			lock (reports)
				reports.Add(value);
		}
	}

	/// <summary>A stream of known content that counts what is asked of it, can fail after some bytes and can run an action when it is first read.</summary>
	private sealed class ProbeStream(byte[] data, int failAfter = -1, Action? onFirstRead = null) : Stream
	{
		private int _position;

		public int ReadCalls { get; private set; }

		public override bool CanRead => true;

		public override bool CanSeek => false;

		public override bool CanWrite => false;

		public override long Length => throw new NotSupportedException();

		public override long Position
		{
			get => throw new NotSupportedException();
			set => throw new NotSupportedException();
		}

		public override void Flush()
		{
		}

		public override int Read(byte[] buffer, int offset, int count)
			=> Read(buffer.AsSpan(offset, count));

		public override int Read(Span<byte> buffer)
		{
			if (ReadCalls++ == 0)
				onFirstRead?.Invoke();

			if (failAfter >= 0 && _position >= failAfter)
				throw new IOException("The source failed.");

			int count = Math.Min(Math.Min(buffer.Length, 64 * 1024), data.Length - _position);
			data.AsSpan(_position, count).CopyTo(buffer);
			_position += count;

			return count;
		}

		public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
			=> ValueTask.FromResult(Read(buffer.Span));

		public override long Seek(long offset, SeekOrigin origin)
			=> throw new NotSupportedException();

		public override void SetLength(long value)
			=> throw new NotSupportedException();

		public override void Write(byte[] buffer, int offset, int count)
			=> throw new NotSupportedException();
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

	private static string[] Names(string folder)
		=> [.. Directory.GetFileSystemEntries(folder).Select(entry => Path.GetFileName(entry)).Order(StringComparer.Ordinal)];

	// ---- The work area: no server ----

	[TestMethod]
	public void A_work_folder_is_private_and_goes_with_everything_in_it()
	{
		using TempDirectory root = new("area");
		WorkArea area = new(root.Combine("work"));

		string path;

		using (WorkFolder folder = area.CreateFolder())
		{
			path = folder.Path;
			File.WriteAllText(folder.FilePath("a.txt"), "x");

			Assert.IsTrue(Directory.Exists(path));
			Assert.AreEqual(area.Root, Path.GetDirectoryName(path));

			if (!OperatingSystem.IsWindows())
			{
				Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(path), "only its owner may enter it");
				Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(area.Root));
			}
		}

		Assert.IsFalse(Directory.Exists(path));
		Assert.IsTrue(Directory.Exists(area.Root), "the root stays");
	}

	[TestMethod]
	public void Disposing_a_work_folder_twice_is_harmless_and_so_is_a_folder_that_is_gone()
	{
		using TempDirectory root = new("area");
		WorkArea area = new(root.Path);
		WorkFolder folder = area.CreateFolder();

		Directory.Delete(folder.Path, recursive: true);

		folder.Dispose();
		folder.Dispose();
	}

	[TestMethod]
	public void Work_folders_never_share_a_path()
	{
		using TempDirectory root = new("area");
		WorkArea area = new(root.Path);
		List<WorkFolder> folders = [];

		try
		{
			for (int i = 0; i < 50; i++)
				folders.Add(area.CreateFolder());

			Assert.HasCount(50, folders.Select(folder => folder.Path).Distinct(StringComparer.Ordinal).ToList());
		}
		finally
		{
			foreach (WorkFolder folder in folders)
				folder.Dispose();
		}
	}

	[TestMethod]
	[DataRow("a/b")]
	[DataRow("..")]
	[DataRow(".")]
	[DataRow("")]
	public void A_file_of_a_work_folder_has_a_plain_name(string name)
	{
		using TempDirectory root = new("area");
		using WorkFolder folder = new WorkArea(root.Path).CreateFolder();

		Assert.AreEqual(Path.Combine(folder.Path, "ok.txt"), folder.FilePath("ok.txt"));
		_ = Assert.Throws<ArgumentException>(() => folder.FilePath(name));
	}

	[TestMethod]
	public void A_sweep_removes_the_old_work_folders_and_nothing_else()
	{
		using TempDirectory root = new("area");
		using TempDirectory outside = new("outside");
		WorkArea area = new(root.Path);
		DateTime now = DateTime.UtcNow;

		WorkFolder old = area.CreateFolder();
		File.WriteAllText(old.FilePath("a.txt"), "old");
		File.SetLastWriteTimeUtc(old.FilePath("a.txt"), now.AddDays(-2));
		Directory.SetLastWriteTimeUtc(old.Path, now.AddDays(-2));

		WorkFolder young = area.CreateFolder();
		File.WriteAllText(young.FilePath("a.txt"), "young");

		Directory.CreateDirectory(root.Combine("keep-me"));
		Directory.SetLastWriteTimeUtc(root.Combine("keep-me"), now.AddDays(-9));
		File.WriteAllText(root.Combine("fedcba987654"), "a file with the name of a work folder");
		File.SetLastWriteTimeUtc(root.Combine("fedcba987654"), now.AddDays(-9));
		Directory.CreateDirectory(root.Combine("0123456789AB"));
		Directory.SetLastWriteTimeUtc(root.Combine("0123456789AB"), now.AddDays(-9));
		File.WriteAllText(outside.Combine("precious.txt"), "precious");
		File.SetLastWriteTimeUtc(outside.Combine("precious.txt"), now.AddDays(-9));
		Directory.SetLastWriteTimeUtc(outside.Path, now.AddDays(-9));
		bool linked = TryCreateLink(root.Combine("abcdef012345"), outside.Path);

		int removed = area.Sweep(TimeSpan.FromDays(1));

		Assert.AreEqual(1, removed);
		Assert.IsFalse(Directory.Exists(old.Path));
		Assert.IsTrue(Directory.Exists(young.Path));
		Assert.IsTrue(Directory.Exists(root.Combine("keep-me")), "not named like a work folder");
		Assert.IsTrue(File.Exists(root.Combine("fedcba987654")), "not a folder");
		Assert.IsTrue(Directory.Exists(root.Combine("0123456789AB")), "work folders have lower-case names");
		Assert.IsTrue(File.Exists(outside.Combine("precious.txt")), "a link is never followed");
		Assert.IsTrue(!linked || Directory.Exists(root.Combine("abcdef012345")), "a link is not removed either");

		young.Dispose();
	}

	[TestMethod]
	public void A_link_named_like_a_work_folder_is_left_alone_however_old_everything_looks()
	{
		using TempDirectory root = new("area");
		using TempDirectory outside = new("outside");
		File.WriteAllText(outside.Combine("precious.txt"), "precious");

		if (!TryCreateLink(root.Combine("abcdef012345"), outside.Path))
			Assert.Inconclusive("This machine does not allow the test to create a link.");

		// A link has the time of its own creation, so that only a clock far ahead makes it look old enough to be swept.
		WorkArea area = new(root.Path, new ClockAhead(TimeSpan.FromDays(30)));
		using WorkFolder real = area.CreateFolder();
		File.WriteAllText(real.FilePath("a.txt"), "waiting");

		int removed = area.Sweep(TimeSpan.FromDays(1));

		Assert.AreEqual(1, removed, "the clock made the real folder old enough, and only that one");
		Assert.IsFalse(Directory.Exists(real.Path));
		Assert.IsTrue(Directory.Exists(root.Combine("abcdef012345")), "the link is not removed");
		Assert.IsTrue(File.Exists(outside.Combine("precious.txt")), "what the link points to is not touched");
	}

	private sealed class ClockAhead(TimeSpan ahead) : TimeProvider
	{
		public override DateTimeOffset GetUtcNow()
			=> DateTimeOffset.UtcNow + ahead;
	}

	/// <summary>Creates a link to a folder, or says that this machine does not let the test (Windows without the privilege).</summary>
	private static bool TryCreateLink(string link, string target)
	{
		try
		{
			_ = Directory.CreateSymbolicLink(link, target);

			return true;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && OperatingSystem.IsWindows())
		{
			return false;
		}
	}

	[TestMethod]
	public void A_work_folder_that_a_file_in_it_keeps_young_is_not_swept()
	{
		using TempDirectory root = new("area");
		WorkArea area = new(root.Path);

		using WorkFolder folder = area.CreateFolder();
		File.WriteAllText(folder.FilePath("being-written.bin"), "recent");
		Directory.SetLastWriteTimeUtc(folder.Path, DateTime.UtcNow.AddDays(-5));

		Assert.AreEqual(0, area.Sweep(TimeSpan.FromDays(1)));
		Assert.IsTrue(Directory.Exists(folder.Path));
	}

	[TestMethod]
	public void A_sweep_needs_no_root_and_no_negative_age()
	{
		using TempDirectory root = new("area");
		WorkArea area = new(root.Combine("never-created"));

		Assert.AreEqual(0, area.Sweep(TimeSpan.FromDays(1)));
		Assert.IsFalse(Directory.Exists(area.Root), "a sweep creates nothing");
		_ = Assert.Throws<ArgumentOutOfRangeException>(() => area.Sweep(TimeSpan.FromSeconds(-1)));
	}

	// ---- Download to a folder ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_is_downloaded_into_a_folder_with_its_content_and_its_time()
	{
		await using Connected server = await OpenAsync(Token);
		using TempDirectory remote = new("remote");
		using TempDirectory local = new("local");
		File.WriteAllText(remote.Combine("a.txt"), "content");
		File.SetLastWriteTimeUtc(remote.Combine("a.txt"), LongAgo);

		string path = await RemoteCopy.DownloadToFolderAsync(server.Session, RemotePaths.Combine(remote.Path, "a.txt"), local.Path, "a.txt", RemoteCollision.FailIfExists, cancellationToken: Token);

		Assert.AreEqual(Path.Combine(local.Path, "a.txt"), path);
		Assert.AreEqual("content", File.ReadAllText(path));
		Assert.AreEqual(LongAgo, File.GetLastWriteTimeUtc(path));
		CollectionAssert.AreEqual(new[] { "a.txt" }, Names(local.Path), "no part file is left");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_download_follows_the_collision_rule_when_the_name_is_taken()
	{
		await using Connected server = await OpenAsync(Token);
		using TempDirectory remote = new("remote");
		using TempDirectory local = new("local");
		File.WriteAllText(remote.Combine("a.txt"), "new");
		File.WriteAllText(local.Combine("a.txt"), "old");
		string source = RemotePaths.Combine(remote.Path, "a.txt");

		IOException refused = await Assert.ThrowsAsync<IOException>(async () => await RemoteCopy.DownloadToFolderAsync(server.Session, source, local.Path, "a.txt", RemoteCollision.FailIfExists, cancellationToken: Token));
		Assert.AreEqual(unchecked((int)0x800700B7), refused.HResult, "the code a file manager recognizes");
		Assert.AreEqual("old", File.ReadAllText(local.Combine("a.txt")));

		string kept = await RemoteCopy.DownloadToFolderAsync(server.Session, source, local.Path, "a.txt", RemoteCollision.OpenIfExists, cancellationToken: Token);
		Assert.AreEqual(Path.Combine(local.Path, "a.txt"), kept);
		Assert.AreEqual("old", File.ReadAllText(kept), "what is there is used and nothing is downloaded");

		string unique = await RemoteCopy.DownloadToFolderAsync(server.Session, source, local.Path, "a.txt", RemoteCollision.GenerateUniqueName, cancellationToken: Token);
		Assert.AreEqual(Path.Combine(local.Path, "a (2).txt"), unique);
		Assert.AreEqual("new", File.ReadAllText(unique));
		Assert.AreEqual("old", File.ReadAllText(local.Combine("a.txt")));

		string replaced = await RemoteCopy.DownloadToFolderAsync(server.Session, source, local.Path, "a.txt", RemoteCollision.ReplaceExisting, cancellationToken: Token);
		Assert.AreEqual(Path.Combine(local.Path, "a.txt"), replaced);
		Assert.AreEqual("new", File.ReadAllText(replaced));
		CollectionAssert.AreEqual(new[] { "a (2).txt", "a.txt" }, Names(local.Path));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_in_the_way_is_never_replaced_or_used()
	{
		await using Connected server = await OpenAsync(Token);
		using TempDirectory remote = new("remote");
		using TempDirectory local = new("local");
		File.WriteAllText(remote.Combine("a.txt"), "new");
		Directory.CreateDirectory(local.Combine("a.txt"));
		File.WriteAllText(local.Combine("a.txt/inside.txt"), "inside");
		string source = RemotePaths.Combine(remote.Path, "a.txt");

		foreach (RemoteCollision collision in new[] { RemoteCollision.ReplaceExisting, RemoteCollision.OpenIfExists, RemoteCollision.FailIfExists })
			_ = await Assert.ThrowsAsync<IOException>(async () => await RemoteCopy.DownloadToFolderAsync(server.Session, source, local.Path, "a.txt", collision, cancellationToken: Token), collision.ToString());

		Assert.AreEqual("inside", File.ReadAllText(local.Combine("a.txt/inside.txt")));

		string unique = await RemoteCopy.DownloadToFolderAsync(server.Session, source, local.Path, "a.txt", RemoteCollision.GenerateUniqueName, cancellationToken: Token);
		Assert.AreEqual(Path.Combine(local.Path, "a (2).txt"), unique, "a generated name goes around a folder as around a file");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_name_that_is_not_safe_locally_is_mapped_and_cannot_leave_the_folder()
	{
		await using Connected server = await OpenAsync(Token);
		using TempDirectory remote = new("remote");
		using TempDirectory local = new("local");
		File.WriteAllText(remote.Combine("a:b.txt"), "colon");
		File.WriteAllText(remote.Combine("CON"), "device");
		File.WriteAllText(remote.Combine("x"), "plain");

		string colon = await RemoteCopy.DownloadToFolderAsync(server.Session, RemotePaths.Combine(remote.Path, "a:b.txt"), local.Path, "a:b.txt", RemoteCollision.FailIfExists, cancellationToken: Token);
		string device = await RemoteCopy.DownloadToFolderAsync(server.Session, RemotePaths.Combine(remote.Path, "CON"), local.Path, "CON", RemoteCollision.FailIfExists, cancellationToken: Token);

		Assert.AreEqual(Path.Combine(local.Path, "a_b.txt"), colon);
		Assert.AreEqual(Path.Combine(local.Path, "_CON"), device);
		Assert.AreEqual("colon", File.ReadAllText(colon));
		Assert.AreEqual("device", File.ReadAllText(device));

		string escaped = await RemoteCopy.DownloadToFolderAsync(server.Session, RemotePaths.Combine(remote.Path, "x"), local.Path, "..\\..\\escape.txt", RemoteCollision.FailIfExists, cancellationToken: Token);

		Assert.AreEqual(local.Path, Path.GetDirectoryName(escaped), "the backslashes are characters of the name, mapped, and never a path");
		Assert.AreEqual("plain", File.ReadAllText(escaped));
		Assert.AreEqual(3, Names(local.Path).Length);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_download_needs_a_folder_a_valid_name_and_a_file()
	{
		await using Connected server = await OpenAsync(Token);
		using TempDirectory remote = new("remote");
		using TempDirectory local = new("local");
		File.WriteAllText(remote.Combine("a.txt"), "x");
		Directory.CreateDirectory(remote.Combine("folder"));

		_ = await Assert.ThrowsAsync<DirectoryNotFoundException>(async () => await RemoteCopy.DownloadToFolderAsync(server.Session, RemotePaths.Combine(remote.Path, "a.txt"), local.Combine("missing"), "a.txt", RemoteCollision.FailIfExists, cancellationToken: Token));
		_ = await Assert.ThrowsAsync<ArgumentException>(async () => await RemoteCopy.DownloadToFolderAsync(server.Session, RemotePaths.Combine(remote.Path, "a.txt"), local.Path, "a/b", RemoteCollision.FailIfExists, cancellationToken: Token));

		RemoteFileException notAFile = await Assert.ThrowsAsync<RemoteFileException>(async () => await RemoteCopy.DownloadToFolderAsync(server.Session, RemotePaths.Combine(remote.Path, "folder"), local.Path, "folder", RemoteCollision.FailIfExists, cancellationToken: Token));
		Assert.AreEqual(RemoteFailureReason.NotAFile, notAFile.Reason);

		RemoteFileException missing = await Assert.ThrowsAsync<RemoteFileException>(async () => await RemoteCopy.DownloadToFolderAsync(server.Session, RemotePaths.Combine(remote.Path, "nothing"), local.Path, "nothing", RemoteCollision.FailIfExists, cancellationToken: Token));
		Assert.AreEqual(RemoteFailureReason.NotFound, missing.Reason);
		Assert.IsEmpty(Names(local.Path), "a failed download leaves nothing");
	}

	// ---- Upload of a stream ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_stream_arrives_complete_as_a_new_file_and_the_work_area_is_empty_afterwards()
	{
		await using Connected server = await OpenAsync(Token);
		using TempDirectory remote = new("remote");
		using TempDirectory area = new("area");
		byte[] data = RandomNumberGenerator.GetBytes((3 * 1024 * 1024) + 17);

		RemoteEntry stored = await RemoteCopy.UploadStreamAsync(server.Session, new MemoryStream(data), new WorkArea(area.Path), remote.Path, "big.bin", RemoteCollision.FailIfExists, cancellationToken: Token);

		Assert.AreEqual("big.bin", stored.Name);
		Assert.AreEqual(data.Length, stored.Size);
		Assert.IsTrue(data.AsSpan().SequenceEqual(File.ReadAllBytes(remote.Combine("big.bin"))));
		CollectionAssert.AreEqual(new[] { "big.bin" }, Names(remote.Path), "no temporary file is left on the server");
		Assert.IsEmpty(Names(area.Path), "no staged copy is left");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_upload_follows_the_collision_rule_when_the_name_is_taken()
	{
		await using Connected server = await OpenAsync(Token);
		using TempDirectory remote = new("remote");
		using TempDirectory area = new("area");
		File.WriteAllText(remote.Combine("b.txt"), "old");
		WorkArea work = new(area.Path);

		RemoteFileException refused = await Assert.ThrowsAsync<RemoteFileException>(async () =>
			await RemoteCopy.UploadStreamAsync(server.Session, new MemoryStream("new"u8.ToArray()), work, remote.Path, "b.txt", RemoteCollision.FailIfExists, cancellationToken: Token));
		Assert.AreEqual(RemoteFailureReason.AlreadyExists, refused.Reason);
		Assert.AreEqual("old", File.ReadAllText(remote.Combine("b.txt")));

		RemoteEntry unique = await RemoteCopy.UploadStreamAsync(server.Session, new MemoryStream("new"u8.ToArray()), work, remote.Path, "b.txt", RemoteCollision.GenerateUniqueName, cancellationToken: Token);
		Assert.AreEqual("b (1).txt", unique.Name);
		Assert.AreEqual("new", File.ReadAllText(remote.Combine("b (1).txt")));
		Assert.AreEqual("old", File.ReadAllText(remote.Combine("b.txt")));

		RemoteEntry replaced = await RemoteCopy.UploadStreamAsync(server.Session, new MemoryStream("newer"u8.ToArray()), work, remote.Path, "b.txt", RemoteCollision.ReplaceExisting, cancellationToken: Token);
		Assert.AreEqual("b.txt", replaced.Name);
		Assert.AreEqual("newer", File.ReadAllText(remote.Combine("b.txt")));
		CollectionAssert.AreEqual(new[] { "b (1).txt", "b.txt" }, Names(remote.Path));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_name_that_is_refused_is_refused_before_the_stream_is_read()
	{
		await using Connected server = await OpenAsync(Token);
		using TempDirectory remote = new("remote");
		using TempDirectory area = new("area");
		File.WriteAllText(remote.Combine("b.txt"), "old");
		ProbeStream stream = new(new byte[1024]);

		_ = await Assert.ThrowsAsync<RemoteFileException>(async () =>
			await RemoteCopy.UploadStreamAsync(server.Session, stream, new WorkArea(area.Path), remote.Path, "b.txt", RemoteCollision.FailIfExists, cancellationToken: Token));

		Assert.AreEqual(0, stream.ReadCalls, "a large source is not read for nothing");
		Assert.IsEmpty(Names(area.Path), "nothing was staged");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_in_the_way_of_an_upload_is_never_replaced()
	{
		await using Connected server = await OpenAsync(Token);
		using TempDirectory remote = new("remote");
		using TempDirectory area = new("area");
		Directory.CreateDirectory(remote.Combine("b.txt"));
		File.WriteAllText(remote.Combine("b.txt/inside.txt"), "inside");

		RemoteFileException failure = await Assert.ThrowsAsync<RemoteFileException>(async () =>
			await RemoteCopy.UploadStreamAsync(server.Session, new MemoryStream("x"u8.ToArray()), new WorkArea(area.Path), remote.Path, "b.txt", RemoteCollision.ReplaceExisting, cancellationToken: Token));

		Assert.AreEqual(RemoteFailureReason.AlreadyExists, failure.Reason);
		Assert.AreEqual("inside", File.ReadAllText(remote.Combine("b.txt/inside.txt")));
		Assert.IsEmpty(Names(area.Path));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_stream_that_fails_midway_leaves_nothing_on_the_server_and_nothing_staged()
	{
		await using Connected server = await OpenAsync(Token);
		using TempDirectory remote = new("remote");
		using TempDirectory area = new("area");
		File.WriteAllText(remote.Combine("keep.txt"), "keep");

		_ = await Assert.ThrowsAsync<IOException>(async () =>
			await RemoteCopy.UploadStreamAsync(server.Session, new ProbeStream(new byte[1_000_000], failAfter: 100_000), new WorkArea(area.Path), remote.Path, "new.bin", RemoteCollision.FailIfExists, cancellationToken: Token));

		CollectionAssert.AreEqual(new[] { "keep.txt" }, Names(remote.Path));
		Assert.IsEmpty(Names(area.Path));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_upload_that_is_canceled_while_the_stream_is_read_leaves_nothing_on_the_server_and_nothing_staged()
	{
		await using Connected server = await OpenAsync(Token);
		using TempDirectory remote = new("remote");
		using TempDirectory area = new("area");
		using CancellationTokenSource canceled = CancellationTokenSource.CreateLinkedTokenSource(Token);
		ProbeStream stream = new(new byte[1_000_000], onFirstRead: canceled.Cancel);

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () =>
			await RemoteCopy.UploadStreamAsync(server.Session, stream, new WorkArea(area.Path), remote.Path, "new.bin", RemoteCollision.FailIfExists, cancellationToken: canceled.Token));

		Assert.IsGreaterThan(0, stream.ReadCalls, "the stream was being read when the cancellation came");
		Assert.IsEmpty(Names(remote.Path));
		Assert.IsEmpty(Names(area.Path));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_upload_with_a_token_that_is_canceled_already_changes_nothing()
	{
		await using Connected server = await OpenAsync(Token);
		using TempDirectory remote = new("remote");
		using TempDirectory area = new("area");
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () =>
			await RemoteCopy.UploadStreamAsync(server.Session, new MemoryStream(new byte[100_000]), new WorkArea(area.Path), remote.Path, "new.bin", RemoteCollision.GenerateUniqueName, cancellationToken: canceled.Token));

		Assert.IsEmpty(Names(remote.Path));
		Assert.IsEmpty(Names(area.Path));
	}

	// ---- Copy between servers, and staging ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_is_copied_from_one_server_to_another_with_its_time_and_nothing_is_left_staged()
	{
		await using Connected first = await OpenAsync(Token);
		await using Connected second = await OpenAsync(Token);
		using TempDirectory fromFolder = new("from");
		using TempDirectory toFolder = new("to");
		using TempDirectory area = new("area");
		byte[] data = RandomNumberGenerator.GetBytes(2_000_000);
		File.WriteAllBytes(fromFolder.Combine("a.bin"), data);
		File.SetLastWriteTimeUtc(fromFolder.Combine("a.bin"), LongAgo);

		RemoteEntry copied = await RemoteCopy.CopyAsync(first.Session, RemotePaths.Combine(fromFolder.Path, "a.bin"), second.Session, new WorkArea(area.Path), toFolder.Path, "b.bin", RemoteCollision.FailIfExists, cancellationToken: Token);

		Assert.AreEqual("b.bin", copied.Name);
		Assert.IsTrue(data.AsSpan().SequenceEqual(File.ReadAllBytes(toFolder.Combine("b.bin"))));
		Assert.AreEqual(LongAgo, File.GetLastWriteTimeUtc(toFolder.Combine("b.bin")), "a copy keeps the time of its original");
		Assert.IsTrue(File.Exists(fromFolder.Combine("a.bin")), "the original stays");
		CollectionAssert.AreEqual(new[] { "b.bin" }, Names(toFolder.Path));
		Assert.IsEmpty(Names(area.Path));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_copy_through_the_work_area_reports_one_transfer_of_twice_the_size()
	{
		await using Connected first = await OpenAsync(Token);
		await using Connected second = await OpenAsync(Token);
		using TempDirectory fromFolder = new("from");
		using TempDirectory toFolder = new("to");
		using TempDirectory area = new("area");
		const int size = 3_000_000;
		File.WriteAllBytes(fromFolder.Combine("a.bin"), RandomNumberGenerator.GetBytes(size));

		List<RemoteTransferProgress> reports = [];
		CollectedProgress collect = new(reports);

		_ = await RemoteCopy.CopyAsync(first.Session, RemotePaths.Combine(fromFolder.Path, "a.bin"), second.Session, new WorkArea(area.Path), toFolder.Path, "b.bin", RemoteCollision.FailIfExists, collect, Token);

		Assert.IsNotEmpty(reports);
		Assert.IsTrue(reports.All(report => report.TotalBytes == 2L * size), "every report is about the whole of both legs");
		Assert.IsTrue(reports.Zip(reports.Skip(1)).All(pair => pair.Second.BytesTransferred >= pair.First.BytesTransferred), "the numbers only grow");
		Assert.IsTrue(reports.Any(report => report.BytesTransferred < size), "the download is the first half");
		Assert.IsTrue(reports.Any(report => report.BytesTransferred > size), "the upload is the second");
		Assert.AreEqual(2L * size, reports.Max(report => report.BytesTransferred), "and the end is the whole");
	}

	[TestMethod]
	public void The_two_legs_of_a_copy_are_put_side_by_side_and_what_is_unknown_is_passed_on()
	{
		List<RemoteTransferProgress> reports = [];
		CollectedProgress collect = new(reports);
		RemoteCopy.LegProgress download = new(collect, secondLeg: false);
		RemoteCopy.LegProgress upload = new(collect, secondLeg: true);

		download.Report(new RemoteTransferProgress(10, 100));
		upload.Report(new RemoteTransferProgress(10, 100));
		download.Report(new RemoteTransferProgress(10, null));
		upload.Report(new RemoteTransferProgress(10, null));
		download.Report(new RemoteTransferProgress(5, long.MaxValue));
		upload.Report(new RemoteTransferProgress(5, long.MaxValue));
		upload.Report(new RemoteTransferProgress(0, 0));

		CollectionAssert.AreEqual(
			new[]
			{
				new RemoteTransferProgress(10, 200),
				new RemoteTransferProgress(110, 200),
				new RemoteTransferProgress(10, null),
				new RemoteTransferProgress(10, null),
				new RemoteTransferProgress(5, long.MaxValue),
				new RemoteTransferProgress(long.MaxValue, long.MaxValue),
				new RemoteTransferProgress(0, 0),
			},
			reports);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_copy_to_a_name_that_is_refused_downloads_nothing()
	{
		await using Connected server = await OpenAsync(Token);
		using TempDirectory folder = new("copy");
		using TempDirectory area = new("area");
		File.WriteAllText(folder.Combine("a.txt"), "a");
		File.WriteAllText(folder.Combine("b.txt"), "b");
		WorkArea work = new(area.Combine("never-created"));

		RemoteFileException failure = await Assert.ThrowsAsync<RemoteFileException>(async () =>
			await RemoteCopy.CopyAsync(server.Session, RemotePaths.Combine(folder.Path, "a.txt"), server.Session, work, folder.Path, "b.txt", RemoteCollision.FailIfExists, cancellationToken: Token));

		Assert.AreEqual(RemoteFailureReason.AlreadyExists, failure.Reason);
		Assert.IsFalse(Directory.Exists(work.Root), "not even the work area was created");
		Assert.AreEqual("b", File.ReadAllText(folder.Combine("b.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_staged_file_has_the_content_and_a_safe_name_and_goes_when_disposed()
	{
		await using Connected server = await OpenAsync(Token);
		using TempDirectory remote = new("remote");
		using TempDirectory area = new("area");
		File.WriteAllText(remote.Combine("a:b.txt"), "staged");
		string path;

		using (StagedFile staged = await RemoteCopy.StageAsync(server.Session, RemotePaths.Combine(remote.Path, "a:b.txt"), new WorkArea(area.Path), maxBytes: 1_000, cancellationToken: Token))
		{
			path = staged.Path;

			Assert.AreEqual("staged", File.ReadAllText(path));
			Assert.AreEqual("a_b.txt", Path.GetFileName(path));
			Assert.HasCount(1, Names(area.Path));
		}

		Assert.IsFalse(File.Exists(path));
		Assert.IsEmpty(Names(area.Path));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_stream_of_a_staged_file_reads_it_and_removes_the_copy_when_it_is_closed()
	{
		await using Connected server = await OpenAsync(Token);
		using TempDirectory remote = new("remote");
		using TempDirectory area = new("area");
		byte[] data = RandomNumberGenerator.GetBytes(300_000);
		File.WriteAllBytes(remote.Combine("a.bin"), data);

		foreach (bool asynchronously in new[] { false, true })
		{
			StagedFile staged = await RemoteCopy.StageAsync(server.Session, RemotePaths.Combine(remote.Path, "a.bin"), new WorkArea(area.Path), maxBytes: 1_000_000, cancellationToken: Token);
			string path = staged.Path;
			FileStream stream = staged.OpenRead();

			Assert.IsTrue(stream.CanRead && stream.CanSeek && !stream.CanWrite);
			stream.Seek(100_000, SeekOrigin.Begin);
			byte[] part = new byte[1_000];
			await stream.ReadExactlyAsync(part, Token);
			Assert.IsTrue(data.AsSpan(100_000, 1_000).SequenceEqual(part), "it can be read from anywhere");
			Assert.IsTrue(File.Exists(path), "the copy is there while the stream is open");

			if (asynchronously)
				await stream.DisposeAsync();
			else
				stream.Dispose();

			Assert.IsFalse(File.Exists(path), $"closing the stream removes the copy (asynchronously: {asynchronously})");
			Assert.IsEmpty(Names(area.Path));

			staged.Dispose();
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_cannot_be_read_is_not_staged_and_leaves_no_work_folder()
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("The test removes the permission to read with a Unix mode.");

			return;
		}

		await using Connected server = await OpenAsync(Token);
		using TempDirectory remote = new("remote");
		using TempDirectory area = new("area");
		string secret = remote.Combine("secret.txt");
		File.WriteAllText(secret, "secret");
		File.SetUnixFileMode(secret, UnixFileMode.None);

		try
		{
			try
			{
				using FileStream probe = File.OpenRead(secret);
				Assert.Inconclusive("This account reads files whatever their mode.");
			}
			catch (UnauthorizedAccessException)
			{
				// As it should be: the account is bound by the mode, like the server's.
			}

			RemoteFileException failure = await Assert.ThrowsAsync<RemoteFileException>(async () =>
				await RemoteCopy.StageAsync(server.Session, RemotePaths.Combine(remote.Path, "secret.txt"), new WorkArea(area.Path), maxBytes: 1_000, cancellationToken: Token));

			Assert.AreEqual(RemoteFailureReason.PermissionDenied, failure.Reason);
			Assert.IsEmpty(Names(area.Path), "the work folder that was made for it is gone");
		}
		finally
		{
			File.SetUnixFileMode(secret, UnixFileMode.UserRead | UnixFileMode.UserWrite);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_over_the_limit_a_folder_and_a_missing_file_are_not_staged_and_nothing_is_created()
	{
		await using Connected server = await OpenAsync(Token);
		using TempDirectory remote = new("remote");
		using TempDirectory area = new("area");
		File.WriteAllBytes(remote.Combine("big.bin"), new byte[2_000]);
		Directory.CreateDirectory(remote.Combine("folder"));
		WorkArea work = new(area.Combine("never-created"));

		RemoteFileException tooLarge = await Assert.ThrowsAsync<RemoteFileException>(async () => await RemoteCopy.StageAsync(server.Session, RemotePaths.Combine(remote.Path, "big.bin"), work, maxBytes: 1_999, cancellationToken: Token));
		RemoteFileException folder = await Assert.ThrowsAsync<RemoteFileException>(async () => await RemoteCopy.StageAsync(server.Session, RemotePaths.Combine(remote.Path, "folder"), work, maxBytes: 1_999, cancellationToken: Token));
		RemoteFileException missing = await Assert.ThrowsAsync<RemoteFileException>(async () => await RemoteCopy.StageAsync(server.Session, RemotePaths.Combine(remote.Path, "nothing"), work, maxBytes: 1_999, cancellationToken: Token));

		Assert.AreEqual(RemoteFailureReason.Unsupported, tooLarge.Reason);
		Assert.AreEqual(RemoteFailureReason.NotAFile, folder.Reason);
		Assert.AreEqual(RemoteFailureReason.NotFound, missing.Reason);
		Assert.IsFalse(Directory.Exists(work.Root));

		using StagedFile exactly = await RemoteCopy.StageAsync(server.Session, RemotePaths.Combine(remote.Path, "big.bin"), work, maxBytes: 2_000, cancellationToken: Token);
		Assert.AreEqual(2_000, new FileInfo(exactly.Path).Length, "a file of exactly the limit is staged");
	}
}
