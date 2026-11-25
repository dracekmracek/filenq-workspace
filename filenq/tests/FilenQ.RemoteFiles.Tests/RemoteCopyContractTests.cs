// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Security.Cryptography;
using FilenQ.Remote;
using FilenQ.TestSupport;

namespace FilenQ.RemoteFiles.Tests;

/// <summary>What <see cref="RemoteCopy"/> does on a real server of each protocol: files moving between the server and the local side with the collision rules of a file manager.</summary>
[TestClass]
public abstract class RemoteCopyContractTests : HelperContractTests
{
	private static readonly DateTimeOffset s_longAgo = new(2001, 2, 3, 4, 5, 6, TimeSpan.Zero);

	private static readonly int s_alreadyExists = unchecked((int)0x800700B7);

	// ---- Download to a folder ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_is_downloaded_into_a_folder_with_its_content_and_its_time()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory local = new("filenq-copy-local");
		File.WriteAllText(server.Local("a.txt"), "content");
		File.SetLastWriteTimeUtc(server.Local("a.txt"), s_longAgo.UtcDateTime);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		string path = await RemoteCopy.DownloadToFolderAsync(session, server.Remote("a.txt"), local.Path, "a.txt", RemoteCollision.FailIfExists, cancellationToken: Token);

		Assert.AreEqual(Path.Combine(local.Path, "a.txt"), path);
		Assert.AreEqual("content", File.ReadAllText(path));
		Assert.AreEqual(s_longAgo.UtcDateTime, File.GetLastWriteTimeUtc(path));
		CollectionAssert.AreEqual(new[] { "a.txt" }, NamesIn(local.Path), "no part file is left");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_download_follows_the_collision_rule_when_the_name_is_taken()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory local = new("filenq-copy-local");
		File.WriteAllText(server.Local("a.txt"), "new");
		File.WriteAllText(local.Combine("a.txt"), "old");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		IOException refused = await Assert.ThrowsAsync<IOException>(async () => await RemoteCopy.DownloadToFolderAsync(session, server.Remote("a.txt"), local.Path, "a.txt", RemoteCollision.FailIfExists, cancellationToken: Token));

		Assert.AreEqual(s_alreadyExists, refused.HResult, "the code a file manager recognizes");
		Assert.AreEqual("old", File.ReadAllText(local.Combine("a.txt")));

		string kept = await RemoteCopy.DownloadToFolderAsync(session, server.Remote("a.txt"), local.Path, "a.txt", RemoteCollision.OpenIfExists, cancellationToken: Token);

		Assert.AreEqual(Path.Combine(local.Path, "a.txt"), kept);
		Assert.AreEqual("old", File.ReadAllText(kept), "what is there is used and nothing is downloaded");

		string unique = await RemoteCopy.DownloadToFolderAsync(session, server.Remote("a.txt"), local.Path, "a.txt", RemoteCollision.GenerateUniqueName, cancellationToken: Token);

		Assert.AreEqual(Path.Combine(local.Path, "a (2).txt"), unique);
		Assert.AreEqual("new", File.ReadAllText(unique));
		Assert.AreEqual("old", File.ReadAllText(local.Combine("a.txt")));

		string replaced = await RemoteCopy.DownloadToFolderAsync(session, server.Remote("a.txt"), local.Path, "a.txt", RemoteCollision.ReplaceExisting, cancellationToken: Token);

		Assert.AreEqual(Path.Combine(local.Path, "a.txt"), replaced);
		Assert.AreEqual("new", File.ReadAllText(replaced));
		CollectionAssert.AreEqual(new[] { "a (2).txt", "a.txt" }, NamesIn(local.Path));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_download_needs_a_file_that_is_there_and_a_folder_that_is_there()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory local = new("filenq-copy-local");
		_ = Directory.CreateDirectory(server.Local("folder"));
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		RemoteFileException notAFile = await Assert.ThrowsAsync<RemoteFileException>(async () => await RemoteCopy.DownloadToFolderAsync(session, server.Remote("folder"), local.Path, "x", RemoteCollision.FailIfExists, cancellationToken: Token));
		RemoteFileException missing = await Assert.ThrowsAsync<RemoteFileException>(async () => await RemoteCopy.DownloadToFolderAsync(session, server.Remote("nothing.txt"), local.Path, "x", RemoteCollision.FailIfExists, cancellationToken: Token));

		Assert.AreEqual(RemoteFailureReason.NotAFile, notAFile.Reason);
		Assert.AreEqual(RemoteFailureReason.NotFound, missing.Reason);

		File.WriteAllText(server.Local("a.txt"), "content");

		_ = await Assert.ThrowsAsync<DirectoryNotFoundException>(async () => await RemoteCopy.DownloadToFolderAsync(session, server.Remote("a.txt"), local.Combine("no-such-folder"), "x", RemoteCollision.FailIfExists, cancellationToken: Token));

		Assert.IsEmpty(NamesIn(local.Path), "nothing is left behind");
	}

	// ---- Upload of a stream ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_stream_arrives_complete_as_a_new_file_and_nothing_is_left_behind()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory area = new("filenq-copy-area");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		byte[] data = RandomNumberGenerator.GetBytes((3 * 1024 * 1024) + 17);

		RemoteEntry stored = await RemoteCopy.UploadStreamAsync(session, new MemoryStream(data), new WorkArea(area.Path), server.RemoteRoot, "big.bin", RemoteCollision.FailIfExists, cancellationToken: Token);

		Assert.AreEqual("big.bin", stored.Name);
		Assert.AreEqual(data.Length, stored.Size);
		Assert.IsTrue(data.AsSpan().SequenceEqual(File.ReadAllBytes(server.Local("big.bin"))));
		CollectionAssert.AreEqual(new[] { "big.bin" }, NamesIn(server.LocalRoot), "no temporary file is left on the server");
		Assert.IsEmpty(NamesIn(area.Path), "no staged copy is left");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_upload_follows_the_collision_rule_when_the_name_is_taken()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory area = new("filenq-copy-area");
		File.WriteAllText(server.Local("b.txt"), "old");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		WorkArea work = new(area.Path);

		RemoteFileException refused = await Assert.ThrowsAsync<RemoteFileException>(async () =>
			await RemoteCopy.UploadStreamAsync(session, new MemoryStream("new"u8.ToArray()), work, server.RemoteRoot, "b.txt", RemoteCollision.FailIfExists, cancellationToken: Token));

		Assert.AreEqual(RemoteFailureReason.AlreadyExists, refused.Reason);
		Assert.AreEqual("old", File.ReadAllText(server.Local("b.txt")));

		RemoteEntry unique = await RemoteCopy.UploadStreamAsync(session, new MemoryStream("new"u8.ToArray()), work, server.RemoteRoot, "b.txt", RemoteCollision.GenerateUniqueName, cancellationToken: Token);

		Assert.AreEqual("b (1).txt", unique.Name);
		Assert.AreEqual("new", File.ReadAllText(server.Local("b (1).txt")));
		Assert.AreEqual("old", File.ReadAllText(server.Local("b.txt")));

		RemoteEntry replaced = await RemoteCopy.UploadStreamAsync(session, new MemoryStream("newer"u8.ToArray()), work, server.RemoteRoot, "b.txt", RemoteCollision.ReplaceExisting, cancellationToken: Token);

		Assert.AreEqual("b.txt", replaced.Name);
		Assert.AreEqual("newer", File.ReadAllText(server.Local("b.txt")));
		CollectionAssert.AreEqual(new[] { "b (1).txt", "b.txt" }, NamesIn(server.LocalRoot));
		Assert.IsEmpty(NamesIn(area.Path));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_in_the_way_of_an_upload_is_never_replaced()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory area = new("filenq-copy-area");
		_ = Directory.CreateDirectory(server.Local("taken"));
		File.WriteAllText(server.Local("taken/inside.txt"), "inside");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		foreach (RemoteCollision collision in new[] { RemoteCollision.ReplaceExisting, RemoteCollision.FailIfExists })
		{
			_ = await Assert.ThrowsAsync<RemoteFileException>(async () =>
				await RemoteCopy.UploadStreamAsync(session, new MemoryStream("new"u8.ToArray()), new WorkArea(area.Path), server.RemoteRoot, "taken", collision, cancellationToken: Token), collision.ToString());
		}

		Assert.AreEqual("inside", File.ReadAllText(server.Local("taken/inside.txt")));
		CollectionAssert.AreEqual(new[] { "taken" }, NamesIn(server.LocalRoot));
		Assert.IsEmpty(NamesIn(area.Path));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_stream_that_fails_midway_leaves_nothing_on_the_server_and_nothing_staged()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory area = new("filenq-copy-area");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		_ = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
			await RemoteCopy.UploadStreamAsync(session, new FailingStream(100_000), new WorkArea(area.Path), server.RemoteRoot, "never.bin", RemoteCollision.FailIfExists, cancellationToken: Token));

		Assert.IsEmpty(NamesIn(server.LocalRoot), "nothing arrived, not even half of the file");
		Assert.IsEmpty(NamesIn(area.Path), "nothing is staged");
	}

	// ---- Staging ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_staged_file_has_the_content_and_goes_when_disposed()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory area = new("filenq-copy-area");
		byte[] data = RandomNumberGenerator.GetBytes(300_000);
		File.WriteAllBytes(server.Local("data.bin"), data);
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		string stagedPath;

		using (StagedFile staged = await RemoteCopy.StageAsync(session, server.Remote("data.bin"), new WorkArea(area.Path), maxBytes: 1_000_000, cancellationToken: Token))
		{
			stagedPath = staged.Path;

			Assert.AreEqual("data.bin", Path.GetFileName(stagedPath));
			Assert.IsTrue(data.AsSpan().SequenceEqual(File.ReadAllBytes(stagedPath)));
		}

		Assert.IsFalse(File.Exists(stagedPath));
		Assert.IsEmpty(NamesIn(area.Path), "the work folder is gone with the file");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_over_the_limit_a_folder_and_a_missing_file_are_not_staged_and_nothing_is_created()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory area = new("filenq-copy-area");
		File.WriteAllBytes(server.Local("big.bin"), new byte[2000]);
		_ = Directory.CreateDirectory(server.Local("folder"));
		await using IRemoteFileSession session = await server.ConnectAsync(Token);
		WorkArea work = new(area.Path);

		RemoteFileException tooLarge = await Assert.ThrowsAsync<RemoteFileException>(async () => await RemoteCopy.StageAsync(session, server.Remote("big.bin"), work, maxBytes: 1999, cancellationToken: Token));
		RemoteFileException folder = await Assert.ThrowsAsync<RemoteFileException>(async () => await RemoteCopy.StageAsync(session, server.Remote("folder"), work, maxBytes: 1_000_000, cancellationToken: Token));
		RemoteFileException missing = await Assert.ThrowsAsync<RemoteFileException>(async () => await RemoteCopy.StageAsync(session, server.Remote("nothing"), work, maxBytes: 1_000_000, cancellationToken: Token));

		Assert.AreEqual(RemoteFailureReason.Unsupported, tooLarge.Reason);
		Assert.AreEqual(RemoteFailureReason.NotAFile, folder.Reason);
		Assert.AreEqual(RemoteFailureReason.NotFound, missing.Reason);
		Assert.IsEmpty(NamesIn(area.Path), "no work folder is left");

		using StagedFile exactly = await RemoteCopy.StageAsync(session, server.Remote("big.bin"), work, maxBytes: 2000, cancellationToken: Token);

		Assert.AreEqual(2000, new FileInfo(exactly.Path).Length, "the limit is the largest size that is taken");
	}

	// ---- Within one server ----

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_is_copied_within_one_server_with_its_time_and_the_original_stays()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory area = new("filenq-copy-area");
		File.WriteAllText(server.Local("a.txt"), "content");
		File.SetLastWriteTimeUtc(server.Local("a.txt"), s_longAgo.UtcDateTime);
		_ = Directory.CreateDirectory(server.Local("copies"));
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		RemoteEntry copy = await RemoteCopy.CopyAsync(session, server.Remote("a.txt"), session, new WorkArea(area.Path), server.Remote("copies"), "a.txt", RemoteCollision.FailIfExists, cancellationToken: Token);

		Assert.AreEqual(server.Remote("copies/a.txt"), copy.FullPath);
		Assert.AreEqual("content", File.ReadAllText(server.Local("copies/a.txt")));
		Assert.AreEqual(s_longAgo.UtcDateTime, File.GetLastWriteTimeUtc(server.Local("copies/a.txt")));
		Assert.AreEqual("content", File.ReadAllText(server.Local("a.txt")));
		Assert.IsEmpty(NamesIn(area.Path), "nothing is left staged");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_copy_to_a_name_that_is_refused_downloads_nothing()
	{
		await using ContractServer server = await Integration.RequireAsync(StartServerAsync);
		using TempDirectory area = new("filenq-copy-area");
		File.WriteAllText(server.Local("a.txt"), "content");
		await using IRemoteFileSession session = await server.ConnectAsync(Token);

		RemoteFileException refused = await Assert.ThrowsAsync<RemoteFileException>(async () =>
			await RemoteCopy.CopyAsync(session, server.Remote("a.txt"), session, new WorkArea(area.Path), server.RemoteRoot, "a.txt", RemoteCollision.FailIfExists, cancellationToken: Token));

		Assert.AreEqual(RemoteFailureReason.AlreadyExists, refused.Reason);
		Assert.IsEmpty(NamesIn(area.Path), "nothing was downloaded for it");
		CollectionAssert.AreEqual(new[] { "a.txt" }, NamesIn(server.LocalRoot));
	}

	/// <summary>A stream that delivers some bytes and then fails.</summary>
	private sealed class FailingStream(int bytesBeforeFailing) : Stream
	{
		private int _given;

		public override bool CanRead => true;

		public override bool CanSeek => false;

		public override bool CanWrite => false;

		public override long Length => throw new NotSupportedException();

		public override long Position
		{
			get => throw new NotSupportedException();
			set => throw new NotSupportedException();
		}

		public override int Read(byte[] buffer, int offset, int count)
			=> Read(buffer.AsSpan(offset, count));

		public override int Read(Span<byte> buffer)
		{
			if (_given >= bytesBeforeFailing)
				throw new InvalidOperationException("The source of the stream failed.");

			int count = Math.Min(buffer.Length, bytesBeforeFailing - _given);
			buffer[..count].Clear();
			_given += count;

			return count;
		}

		public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
			=> ValueTask.FromResult(Read(buffer.Span));

		public override void Flush()
		{
		}

		public override long Seek(long offset, SeekOrigin origin)
			=> throw new NotSupportedException();

		public override void SetLength(long value)
			=> throw new NotSupportedException();

		public override void Write(byte[] buffer, int offset, int count)
			=> throw new NotSupportedException();
	}
}

[TestClass]
public sealed class SftpRemoteCopyContractTests : RemoteCopyContractTests
{
	protected override async Task<ContractServer> StartServerAsync()
		=> await SftpContractServer.StartAsync();
}

[TestClass]
public sealed class FtpRemoteCopyContractTests : RemoteCopyContractTests
{
	protected override async Task<ContractServer> StartServerAsync()
		=> await FtpContractServer.StartAsync();
}
