// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using FilenQ.TestSupport;
using static FilenQ.Sftp.Tests.SftpTestHelpers;

namespace FilenQ.Sftp.Tests;

/// <summary>Uploads to a real SFTP server. The served file system is the witness: what is there afterwards, and what is not, is what the operation did.</summary>
[TestClass]
public sealed class SftpUploadTests
{
	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_arrives_byte_for_byte_with_its_modification_time_and_without_a_temporary_file()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");

		long length = (6 * MiB) + 17;
		string source = Path.Combine(local.Path, "source.bin");
		byte[] expected = SftpServer.WriteRandomFile(source, length, seed: 21);
		DateTime modified = new(2019, 3, 4, 5, 6, 7, DateTimeKind.Utc);
		File.SetLastWriteTimeUtc(source, modified);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		List<SftpTransferProgress> reports = [];

		SftpEntry stored = await session.UploadFileAsync(
			source,
			server.Remote("uploaded.bin"),
			progress: new SyncProgress<SftpTransferProgress>(reports.Add),
			cancellationToken: TestContext.CancellationToken);

		CollectionAssert.AreEqual(expected, SftpServer.Sha256(server.Path("uploaded.bin")));
		Assert.AreEqual(modified, File.GetLastWriteTimeUtc(server.Path("uploaded.bin")));
		CollectionAssert.AreEqual(new[] { "uploaded.bin" }, LocalNames(server.Root), "no temporary file is left in the folder");

		Assert.AreEqual(length, stored.Size);
		Assert.AreEqual(SftpEntryKind.File, stored.Kind);
		Assert.AreEqual(new DateTimeOffset(modified), stored.Modified);
		Assert.AreEqual("uploaded.bin", stored.Name);

		Assert.IsNotEmpty(reports);
		Assert.AreEqual(0L, reports[0].BytesTransferred);
		Assert.AreEqual(length, reports[^1].BytesTransferred);

		for (int i = 1; i < reports.Count; i++)
			Assert.IsGreaterThanOrEqualTo(reports[i - 1].BytesTransferred, reports[i].BytesTransferred, "progress never goes backwards");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_empty_file_can_be_uploaded()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "empty");
		await File.WriteAllBytesAsync(source, [], TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		SftpEntry stored = await session.UploadFileAsync(source, server.Remote("empty"), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(0L, stored.Size);
		Assert.AreEqual(0L, new FileInfo(server.Path("empty")).Length);
		CollectionAssert.AreEqual(new[] { "empty" }, LocalNames(server.Root));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_name_with_spaces_and_non_ascii_letters_can_be_uploaded()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string[] names = ["příliš žluťoučký kůň.txt", "a b  c.txt", "-leading dash", "star*and?question", "[brackets].txt", "emoji ★ 日本語.txt", "#hash%percent&amp.txt"];

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		foreach (string name in names)
		{
			string source = Path.Combine(local.Path, "src-" + Guid.NewGuid().ToString("N"));
			await File.WriteAllTextAsync(source, "content of " + name, TestContext.CancellationToken);

			await session.UploadFileAsync(source, server.Remote(name), cancellationToken: TestContext.CancellationToken);

			Assert.AreEqual("content of " + name, await File.ReadAllTextAsync(server.Path(name), TestContext.CancellationToken), name);
		}

		CollectionAssert.AreEquivalent(names, LocalNames(server.Root));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task An_existing_file_is_refused_untouched_unless_overwrite_is_set()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "new.txt");
		await File.WriteAllTextAsync(source, "new content", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("target.txt"), "old content", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpOperationException refused = await Assert.ThrowsAsync<SftpOperationException>(
			() => session.UploadFileAsync(source, server.Remote("target.txt"), cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.AlreadyExists, refused.Reason);
		Assert.AreEqual("old content", await File.ReadAllTextAsync(server.Path("target.txt"), TestContext.CancellationToken));
		CollectionAssert.AreEqual(new[] { "target.txt" }, LocalNames(server.Root), "nothing was written, so there is no temporary file");

		await session.UploadFileAsync(source, server.Remote("target.txt"), new SftpUploadOptions { Overwrite = true }, cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual("new content", await File.ReadAllTextAsync(server.Path("target.txt"), TestContext.CancellationToken));
		CollectionAssert.AreEqual(new[] { "target.txt" }, LocalNames(server.Root));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Replacing_a_file_keeps_its_permissions_so_that_a_script_stays_executable()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "script.sh");
		await File.WriteAllTextAsync(source, "#!/bin/sh\necho new\n", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("script.sh"), "#!/bin/sh\necho old\n", TestContext.CancellationToken);
		UnixFileMode mode = (UnixFileMode)Convert.ToInt32("750", 8);
		File.SetUnixFileMode(server.Path("script.sh"), mode);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		SftpEntry stored = await session.UploadFileAsync(source, server.Remote("script.sh"), new SftpUploadOptions { Overwrite = true }, cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual("#!/bin/sh\necho new\n", await File.ReadAllTextAsync(server.Path("script.sh"), TestContext.CancellationToken));
		Assert.AreEqual(mode, File.GetUnixFileMode(server.Path("script.sh")));
		Assert.AreEqual(Convert.ToInt32("750", 8), stored.Mode);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	[DataRow("600")]
	[DataRow("755")]
	[DataRow("4755")]
	[DataRow("2750")]
	public async Task Requested_permissions_are_applied_to_the_new_file(string octal)
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "src");
		await File.WriteAllTextAsync(source, "x", TestContext.CancellationToken);
		int mode = Convert.ToInt32(octal, 8);
		SftpTestHelpers.RequireSetGroupToStick(Path.GetDirectoryName(server.Path("file"))!, mode, directory: false);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		SftpEntry stored = await session.UploadFileAsync(source, server.Remote("file"), new SftpUploadOptions { Permissions = mode }, cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual((UnixFileMode)mode, File.GetUnixFileMode(server.Path("file")));
		Assert.AreEqual(mode, stored.Mode);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_at_the_target_path_is_refused_even_with_overwrite()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "src");
		await File.WriteAllTextAsync(source, "x", TestContext.CancellationToken);
		Directory.CreateDirectory(server.Path("folder"));
		await File.WriteAllTextAsync(server.Path("folder/inner.txt"), "keep", TestContext.CancellationToken);
		Directory.CreateSymbolicLink(server.Path("folderlink"), "folder");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		foreach (string name in new[] { "folder", "folderlink" })
		{
			SftpOperationException refused = await Assert.ThrowsAsync<SftpOperationException>(
				() => session.UploadFileAsync(source, server.Remote(name), new SftpUploadOptions { Overwrite = true }, cancellationToken: TestContext.CancellationToken));

			Assert.AreEqual(SftpFailureReason.AlreadyExists, refused.Reason, name);
		}

		Assert.AreEqual("keep", await File.ReadAllTextAsync(server.Path("folder/inner.txt"), TestContext.CancellationToken));
		CollectionAssert.AreEquivalent(new[] { "folder", "folderlink" }, LocalNames(server.Root));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Uploading_into_a_missing_folder_fails_with_not_found_and_leaves_nothing()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "src");
		await File.WriteAllTextAsync(source, "x", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpOperationException failure = await Assert.ThrowsAsync<SftpOperationException>(
			() => session.UploadFileAsync(source, server.Remote("no-such-folder/file"), cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.NotFound, failure.Reason);
		Assert.IsEmpty(LocalNames(server.Root));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_canceled_upload_leaves_the_old_file_untouched_and_no_temporary_file()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "big.bin");
		SftpServer.WriteRandomFile(source, 32 * MiB, seed: 22);
		byte[] oldContent = SftpServer.WriteRandomFile(server.Path("target.bin"), 1000, seed: 23);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);

		await Assert.ThrowsAsync<OperationCanceledException>(() => session.UploadFileAsync(
			source,
			server.Remote("target.bin"),
			new SftpUploadOptions { Overwrite = true },
			CancelAt(8 * MiB, cancel),
			cancel.Token));

		CollectionAssert.AreEqual(oldContent, SftpServer.Sha256(server.Path("target.bin")), "the old file is as it was");
		CollectionAssert.AreEqual(new[] { "target.bin" }, LocalNames(server.Root), "the temporary file is gone");

		// A new target that was never completed does not exist at all.
		using CancellationTokenSource cancelAgain = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);

		await Assert.ThrowsAsync<OperationCanceledException>(() => session.UploadFileAsync(
			source,
			server.Remote("fresh.bin"),
			progress: CancelAt(8 * MiB, cancelAgain),
			cancellationToken: cancelAgain.Token));

		CollectionAssert.AreEqual(new[] { "target.bin" }, LocalNames(server.Root));

		// And the session is still good.
		await session.UploadFileAsync(source, server.Remote("fresh.bin"), cancellationToken: TestContext.CancellationToken);
		CollectionAssert.AreEqual(SftpServer.Sha256(source), SftpServer.Sha256(server.Path("fresh.bin")));
	}

	[TestMethod]
	[DataRow(true, false, DisplayName = "grows")]
	[DataRow(false, false, DisplayName = "is overwritten in place")]
	[DataRow(true, true, DisplayName = "grows and keeps its modification time")]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_local_file_that_changes_while_it_uploads_does_not_replace_the_old_file_with_a_torn_copy(bool grows, bool keepsModified)
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "doc.bin");
		SftpServer.WriteRandomFile(source, 16 * MiB, seed: 24);
		byte[] oldContent = SftpServer.WriteRandomFile(server.Path("target.bin"), 1000, seed: 25);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		IOException failure = await Assert.ThrowsAsync<IOException>(() => session.UploadFileAsync(
			source,
			server.Remote("target.bin"),
			new SftpUploadOptions { Overwrite = true },
			Changing(source, atBytes: 4 * MiB, grows, keepsModified),
			TestContext.CancellationToken));

		Assert.Contains("changed", failure.Message, StringComparison.Ordinal);
		CollectionAssert.AreEqual(oldContent, SftpServer.Sha256(server.Path("target.bin")), "the old file is as it was");
		CollectionAssert.AreEqual(new[] { "target.bin" }, LocalNames(server.Root), "the temporary file is gone");

		// A new target does not come into being either.
		SftpServer.WriteRandomFile(source, 16 * MiB, seed: 26);

		await Assert.ThrowsAsync<IOException>(() => session.UploadFileAsync(
			source,
			server.Remote("fresh.bin"),
			progress: Changing(source, atBytes: 4 * MiB, grows, keepsModified),
			cancellationToken: TestContext.CancellationToken));

		CollectionAssert.AreEqual(new[] { "target.bin" }, LocalNames(server.Root));

		// And a file that is left alone goes through.
		await session.UploadFileAsync(source, server.Remote("fresh.bin"), cancellationToken: TestContext.CancellationToken);
		CollectionAssert.AreEqual(SftpServer.Sha256(source), SftpServer.Sha256(server.Path("fresh.bin")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_local_file_that_changes_while_it_is_written_directly_is_reported_after_the_fact()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "doc.bin");
		SftpServer.WriteRandomFile(source, 16 * MiB, seed: 27);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		// The data went to its place already (there is no other way to write in place), so all that is left is that the caller is told.
		IOException failure = await Assert.ThrowsAsync<IOException>(() => session.UploadFileAsync(
			source,
			server.Remote("direct.bin"),
			new SftpUploadOptions { WriteDirectly = true },
			Changing(source, atBytes: 4 * MiB, grows: true, keepsModified: false),
			TestContext.CancellationToken));

		Assert.Contains("changed", failure.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_local_read_failure_in_the_middle_of_an_upload_fails_it_and_closes_the_remote_file_in_order(bool writeDirectly)
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "doc.bin");
		SftpServer.WriteRandomFile(source, 16 * MiB, seed: 33);
		byte[] oldContent = SftpServer.WriteRandomFile(server.Path("target.bin"), 1000, seed: 34);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		if (await server.Sshd.GetOpenFilesOfConnectionsAsync() is null)
			Assert.Inconclusive("lsof is not installed or cannot see every process of the connections (set FILENQ_TEST_LSOF_SUDO=1 where sudo needs no password), so what the server has open cannot be looked at.");

		// The library must not see the failure: a library that is made to throw leaves the remote file open until the session ends. It sees the end of
		// the data instead, and the failure is thrown after it has closed the file. That end must not be taken for a complete file.
		session.UploadSource = static stream => new FailingStream(stream, failAfter: 4 * MiB);

		IOException failure = await Assert.ThrowsAsync<IOException>(() => session.UploadFileAsync(
			source,
			server.Remote("target.bin"),
			new SftpUploadOptions { Overwrite = true, WriteDirectly = writeDirectly },
			cancellationToken: TestContext.CancellationToken));

		Assert.Contains("disk", failure.Message, StringComparison.Ordinal);
		Assert.AreEqual(SftpSessionState.Connected, session.State, "a failure of the local file is not a failure of the connection");

		if (!writeDirectly)
		{
			CollectionAssert.AreEqual(oldContent, SftpServer.Sha256(server.Path("target.bin")), "the old file is as it was: half a file never takes its place");
			CollectionAssert.AreEqual(new[] { "target.bin" }, LocalNames(server.Root), "and the temporary file is gone");
		}

		IReadOnlyList<string> open = (await server.Sshd.GetOpenFilesOfConnectionsAsync())!;
		string[] ours = [.. open.Where(static name => name.Contains(".filenq-", StringComparison.Ordinal) || name.Contains("target.bin", StringComparison.Ordinal))];

		Assert.IsEmpty(ours, $"the server still has these open: {string.Join(", ", ours)}");
	}

	/// <summary>A local file that cannot be read past a point: what a disk that fails, or a network share that went away, does.</summary>
	private sealed class FailingStream(Stream inner, long failAfter) : Stream
	{
		private long _read;

		public override bool CanRead => true;

		public override bool CanSeek => false;

		public override bool CanWrite => false;

		public override long Length => throw new NotSupportedException();

		public override long Position
		{
			get => throw new NotSupportedException();
			set => throw new NotSupportedException();
		}

		public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
		{
			if (_read >= failAfter)
				throw new IOException("The disk reported an error.");

			int count = await inner.ReadAsync(buffer[..(int)Math.Min(buffer.Length, failAfter - _read)], cancellationToken);
			_read += count;

			return count;
		}

		public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

		public override void Flush()
		{
		}

		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

		public override void SetLength(long value) => throw new NotSupportedException();

		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	}

	/// <summary>
	/// Changes <paramref name="path"/> when a transfer has moved <paramref name="atBytes"/>, as an editor saving would: one byte more at the end, or one byte
	/// written over the first one (the size stays); some tools put the old modification time back afterwards.
	/// </summary>
	private static SyncProgress<SftpTransferProgress> Changing(string path, long atBytes, bool grows, bool keepsModified)
	{
		int done = 0;

		return new SyncProgress<SftpTransferProgress>(progress =>
		{
			if (progress.BytesTransferred < atBytes || Interlocked.Exchange(ref done, 1) is not 0)
				return;

			DateTime modified = File.GetLastWriteTimeUtc(path);

			using (FileStream stream = new(path, grows ? FileMode.Append : FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
				stream.WriteByte(42);

			if (keepsModified)
				File.SetLastWriteTimeUtc(path, modified);
		});
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_canceled_upload_returns_promptly_and_leaves_no_file_open_in_the_server_and_the_session_connected()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "big.bin");
		SftpServer.WriteRandomFile(source, 24 * MiB, seed: 52);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		if (await server.Sshd.GetOpenFilesOfConnectionsAsync() is null)
			Assert.Inconclusive("lsof is not installed or cannot see every process of the connections (set FILENQ_TEST_LSOF_SUDO=1 where sudo needs no password), so what the server has open cannot be looked at.");

		// SSH.NET leaves the remote file open when it is made to throw (observed: one open file in the server per canceled upload, until the session ends).
		// The session ends the data instead, so that the library closes the file in order.
		for (int attempt = 0; attempt < 4; attempt++)
		{
			using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
			Stopwatch watch = Stopwatch.StartNew();

			await Assert.ThrowsAsync<OperationCanceledException>(() => session.UploadFileAsync(
				source,
				server.Remote($"canceled{attempt}.bin"),
				progress: CancelAt(MiB, cancel),
				cancellationToken: cancel.Token));

			Assert.IsLessThan(10_000, watch.ElapsedMilliseconds, "the cancel was acted on, not waited out");
		}

		Assert.AreEqual(SftpSessionState.Connected, session.State, "a cancel on a healthy connection is not a fault");
		Assert.IsEmpty(LocalNames(server.Root), "no temporary file is left");

		IReadOnlyList<string> open = (await server.Sshd.GetOpenFilesOfConnectionsAsync())!;
		string[] ours = [.. open.Where(static name => name.Contains(".filenq-", StringComparison.Ordinal))];

		Assert.IsEmpty(ours, $"the server still has these open: {string.Join(", ", ours)}");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Uploading_through_a_symbolic_link_replaces_the_file_behind_it_and_keeps_the_link()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "src");
		await File.WriteAllTextAsync(source, "new", TestContext.CancellationToken);
		Directory.CreateDirectory(server.Path("releases"));
		await File.WriteAllTextAsync(server.Path("releases/app.conf"), "old", TestContext.CancellationToken);
		File.CreateSymbolicLink(server.Path("app.conf"), "releases/app.conf");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		SftpEntry stored = await session.UploadFileAsync(source, server.Remote("app.conf"), new SftpUploadOptions { Overwrite = true }, cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual("releases/app.conf", new FileInfo(server.Path("app.conf")).LinkTarget, "the link is still a link, to the same place");
		Assert.AreEqual("new", await File.ReadAllTextAsync(server.Path("releases/app.conf"), TestContext.CancellationToken));
		CollectionAssert.AreEquivalent(new[] { "app.conf", "releases" }, LocalNames(server.Root));
		CollectionAssert.AreEqual(new[] { "app.conf" }, LocalNames(server.Path("releases")), "the temporary file was made next to the real file and is gone");
		Assert.EndsWith("releases/app.conf", stored.FullPath.Replace("/private", string.Empty, StringComparison.Ordinal), "the entry describes the real file");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_save_that_names_the_version_it_started_from_replaces_that_version_only()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "src");
		await File.WriteAllTextAsync(source, "edited", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("doc.txt"), "original", TestContext.CancellationToken);
		File.SetLastWriteTimeUtc(server.Path("doc.txt"), new DateTime(2022, 2, 2, 2, 2, 2, DateTimeKind.Utc));

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		SftpFileVersion started = SftpFileVersion.Of(await session.StatAsync(server.Remote("doc.txt"), TestContext.CancellationToken));

		// The version matches: replaced, although Overwrite was not asked for (naming the version is the permission to replace that version).
		SftpEntry first = await session.UploadFileAsync(
			source,
			server.Remote("doc.txt"),
			new SftpUploadOptions { ExpectedRemoteVersion = started, PreserveModifiedTime = false },
			cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual("edited", await File.ReadAllTextAsync(server.Path("doc.txt"), TestContext.CancellationToken));

		// Somebody else changes the file; a second save from the old version must not overwrite their change.
		await File.WriteAllTextAsync(server.Path("doc.txt"), "somebody else wrote this", TestContext.CancellationToken);

		SftpOperationException conflict = await Assert.ThrowsAsync<SftpOperationException>(() => session.UploadFileAsync(
			source,
			server.Remote("doc.txt"),
			new SftpUploadOptions { ExpectedRemoteVersion = SftpFileVersion.Of(first), PreserveModifiedTime = false },
			cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.Conflict, conflict.Reason);
		Assert.AreEqual("somebody else wrote this", await File.ReadAllTextAsync(server.Path("doc.txt"), TestContext.CancellationToken));
		CollectionAssert.AreEqual(new[] { "doc.txt" }, LocalNames(server.Root));

		// Removed by somebody else: not silently brought back either.
		File.Delete(server.Path("doc.txt"));

		SftpOperationException removed = await Assert.ThrowsAsync<SftpOperationException>(() => session.UploadFileAsync(
			source,
			server.Remote("doc.txt"),
			new SftpUploadOptions { ExpectedRemoteVersion = started },
			cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.Conflict, removed.Reason);
		Assert.IsEmpty(LocalNames(server.Root));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_change_made_by_somebody_else_while_the_new_content_travels_is_not_overwritten()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "src");
		SftpServer.WriteRandomFile(source, 16 * MiB, seed: 51);
		await File.WriteAllTextAsync(server.Path("doc.txt"), "original", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		SftpFileVersion started = SftpFileVersion.Of(await session.StatAsync(server.Remote("doc.txt"), TestContext.CancellationToken));

		// The version is right when the upload starts; somebody else changes the file while the data is on its way.
		int changed = 0;
		IProgress<SftpTransferProgress> somebodyElse = new SyncProgress<SftpTransferProgress>(progress =>
		{
			if (progress.BytesTransferred >= 4 * MiB && Interlocked.Exchange(ref changed, 1) is 0)
				File.WriteAllText(server.Path("doc.txt"), "somebody else wrote this");
		});

		SftpOperationException conflict = await Assert.ThrowsAsync<SftpOperationException>(() => session.UploadFileAsync(
			source,
			server.Remote("doc.txt"),
			new SftpUploadOptions { ExpectedRemoteVersion = started },
			somebodyElse,
			TestContext.CancellationToken));

		Assert.AreEqual(1, changed, "the change happened during the upload");
		Assert.AreEqual(SftpFailureReason.Conflict, conflict.Reason);
		Assert.AreEqual("somebody else wrote this", await File.ReadAllTextAsync(server.Path("doc.txt"), TestContext.CancellationToken));
		CollectionAssert.AreEqual(new[] { "doc.txt" }, LocalNames(server.Root), "the temporary file is gone");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_save_from_a_stale_version_is_refused_before_a_single_byte_is_sent()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "src");
		SftpServer.WriteRandomFile(source, 8 * MiB, seed: 61);
		await File.WriteAllTextAsync(server.Path("doc.txt"), "original", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		SftpFileVersion started = SftpFileVersion.Of(await session.StatAsync(server.Remote("doc.txt"), TestContext.CancellationToken));

		long sent = 0;
		IProgress<SftpTransferProgress> sink = new SyncProgress<SftpTransferProgress>(progress => sent = Math.Max(sent, progress.BytesTransferred));

		// Changed by somebody else: the answer comes before the transfer, not after eight megabytes.
		await File.WriteAllTextAsync(server.Path("doc.txt"), "somebody else wrote this", TestContext.CancellationToken);

		SftpOperationException changed = await Assert.ThrowsAsync<SftpOperationException>(() => session.UploadFileAsync(
			source,
			server.Remote("doc.txt"),
			new SftpUploadOptions { ExpectedRemoteVersion = started },
			sink,
			TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.Conflict, changed.Reason);
		Assert.AreEqual(0L, sent, "nothing was sent");

		// Removed by somebody else: the same.
		File.Delete(server.Path("doc.txt"));

		SftpOperationException removed = await Assert.ThrowsAsync<SftpOperationException>(() => session.UploadFileAsync(
			source,
			server.Remote("doc.txt"),
			new SftpUploadOptions { ExpectedRemoteVersion = started },
			sink,
			TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.Conflict, removed.Reason);
		Assert.AreEqual(0L, sent, "nothing was sent");
		Assert.IsEmpty(LocalNames(server.Root));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_file_that_appears_at_a_new_target_while_the_upload_runs_is_not_replaced()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "src");
		SftpServer.WriteRandomFile(source, 4 * MiB, seed: 62);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		int created = 0;
		IProgress<SftpTransferProgress> somebodyElse = new SyncProgress<SftpTransferProgress>(progress =>
		{
			if (progress.BytesTransferred >= MiB && Interlocked.Exchange(ref created, 1) is 0)
				File.WriteAllText(server.Path("new.bin"), "somebody else was faster");
		});

		SftpOperationException failure = await Assert.ThrowsAsync<SftpOperationException>(() => session.UploadFileAsync(
			source,
			server.Remote("new.bin"),
			progress: somebodyElse,
			cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(1, created, "the file appeared during the upload");
		Assert.AreEqual(SftpFailureReason.AlreadyExists, failure.Reason);
		Assert.AreEqual("somebody else was faster", await File.ReadAllTextAsync(server.Path("new.bin"), TestContext.CancellationToken));
		CollectionAssert.AreEqual(new[] { "new.bin" }, LocalNames(server.Root), "the temporary file is gone");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_named_pipe_is_not_replaced_by_an_upload_whatever_overwrite_says()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "src");
		await File.WriteAllTextAsync(source, "x", TestContext.CancellationToken);
		await ManagedProcess.RunAsync("/usr/bin/mkfifo", [server.Path("pipe")], TimeSpan.FromSeconds(10));

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		SftpOperationException failure = await Assert.ThrowsAsync<SftpOperationException>(() => session.UploadFileAsync(
			source,
			server.Remote("pipe"),
			new SftpUploadOptions { Overwrite = true },
			cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.NotAFile, failure.Reason);
		await ManagedProcess.RunAsync("/bin/sh", ["-c", "test -p \"$1\"", "sh", server.Path("pipe")], TimeSpan.FromSeconds(10));
		CollectionAssert.AreEqual(new[] { "pipe" }, LocalNames(server.Root), "no temporary file was made");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_cancel_after_the_old_file_was_removed_does_not_stop_the_swap()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "src");
		await File.WriteAllTextAsync(source, "new content", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("target.txt"), "old content", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		session.UsePosixRename = false;

		using CancellationTokenSource caller = new();
		session.AfterRemovalOfOldFile = () =>
		{
			caller.Cancel();
			return Task.CompletedTask;
		};

		// The caller gives up at the worst moment: the old file is gone, the new content is still under its temporary name.
		await session.UploadFileAsync(source, server.Remote("target.txt"), new SftpUploadOptions { Overwrite = true }, cancellationToken: caller.Token);

		Assert.IsTrue(caller.IsCancellationRequested);
		Assert.AreEqual("new content", await File.ReadAllTextAsync(server.Path("target.txt"), TestContext.CancellationToken));
		CollectionAssert.AreEqual(new[] { "target.txt" }, LocalNames(server.Root));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_stored_another_number_of_bytes_than_were_sent_is_reported()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "src");
		SftpServer.WriteRandomFile(source, MiB, seed: 63);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		// A server that keeps less than it was sent (a full quota, a buggy appliance) is imitated by cutting the file before it is read back.
		session.BeforeReadBack = () =>
		{
			File.WriteAllText(server.Path("t.bin"), "short");
			return Task.CompletedTask;
		};

		SftpOperationException failure = await Assert.ThrowsAsync<SftpOperationException>(() => session.UploadFileAsync(
			source,
			server.Remote("t.bin"),
			cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.Failure, failure.Reason);
		Assert.Contains("different number of bytes", failure.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_throttled_upload_still_reports_its_start_and_its_end()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "src");
		long length = (3 * MiB) + 5;
		SftpServer.WriteRandomFile(source, length, seed: 64);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken, progressInterval: TimeSpan.FromHours(1));
		List<SftpTransferProgress> seen = [];

		await session.UploadFileAsync(source, server.Remote("t.bin"), progress: new SyncProgress<SftpTransferProgress>(seen.Add), cancellationToken: TestContext.CancellationToken);

		CollectionAssert.AreEqual(new[] { 0L, length }, seen.Select(static p => p.BytesTransferred).ToArray(), "within the interval only the start and the end are reported");
		Assert.IsTrue(seen.All(p => p.TotalBytes == length));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Writing_directly_works_where_a_file_may_be_changed_but_not_created()
	{
		if (Environment.UserName == "root")
			Assert.Inconclusive("Permissions do not restrict root, so the situation cannot be made.");

		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "src");
		await File.WriteAllTextAsync(source, "new content", TestContext.CancellationToken);

		// A folder that is not writable (so no file can be created in it), holding a file that is.
		Directory.CreateDirectory(server.Path("locked"));
		await File.WriteAllTextAsync(server.Path("locked/page.html"), "old content", TestContext.CancellationToken);
		File.SetUnixFileMode(server.Path("locked"), UnixFileMode.UserRead | UnixFileMode.UserExecute);

		try
		{
			await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
			string remote = server.Remote("locked/page.html");

			// The safe way needs a temporary file next to the target, which the folder does not allow; the old file stays as it is.
			SftpOperationException denied = await Assert.ThrowsAsync<SftpOperationException>(
				() => session.UploadFileAsync(source, remote, new SftpUploadOptions { Overwrite = true }, cancellationToken: TestContext.CancellationToken));

			Assert.AreEqual(SftpFailureReason.PermissionDenied, denied.Reason);
			Assert.AreEqual("old content", await File.ReadAllTextAsync(server.Path("locked/page.html"), TestContext.CancellationToken));

			await session.UploadFileAsync(source, remote, new SftpUploadOptions { Overwrite = true, WriteDirectly = true }, cancellationToken: TestContext.CancellationToken);

			Assert.AreEqual("new content", await File.ReadAllTextAsync(server.Path("locked/page.html"), TestContext.CancellationToken));
			CollectionAssert.AreEqual(new[] { "page.html" }, LocalNames(server.Path("locked")));
		}
		finally
		{
			File.SetUnixFileMode(server.Path("locked"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Writing_directly_creates_a_new_file_and_sets_its_permissions_and_time()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "src");
		byte[] expected = SftpServer.WriteRandomFile(source, 3 * MiB, seed: 24);
		DateTime modified = new(2018, 8, 9, 10, 11, 12, DateTimeKind.Utc);
		File.SetLastWriteTimeUtc(source, modified);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		await session.UploadFileAsync(source, server.Remote("direct.bin"), new SftpUploadOptions { WriteDirectly = true, Permissions = Convert.ToInt32("640", 8) }, cancellationToken: TestContext.CancellationToken);

		CollectionAssert.AreEqual(expected, SftpServer.Sha256(server.Path("direct.bin")));
		Assert.AreEqual(modified, File.GetLastWriteTimeUtc(server.Path("direct.bin")));
		Assert.AreEqual((UnixFileMode)Convert.ToInt32("640", 8), File.GetUnixFileMode(server.Path("direct.bin")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_without_an_atomic_replace_gets_the_file_replaced_by_removing_and_renaming()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "src");
		await File.WriteAllTextAsync(source, "new content", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("target.txt"), "old content", TestContext.CancellationToken);
		File.SetUnixFileMode(server.Path("target.txt"), (UnixFileMode)Convert.ToInt32("640", 8));

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		session.UsePosixRename = false;

		await session.UploadFileAsync(source, server.Remote("target.txt"), new SftpUploadOptions { Overwrite = true }, cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual("new content", await File.ReadAllTextAsync(server.Path("target.txt"), TestContext.CancellationToken));
		Assert.AreEqual((UnixFileMode)Convert.ToInt32("640", 8), File.GetUnixFileMode(server.Path("target.txt")), "permissions are kept on this path too");
		CollectionAssert.AreEqual(new[] { "target.txt" }, LocalNames(server.Root));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task When_the_swap_fails_after_the_old_file_was_removed_the_new_content_is_kept_and_the_error_says_where()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "src");
		await File.WriteAllTextAsync(source, "new content", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("target.txt"), "old content", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		session.UsePosixRename = false;

		// Right after the old file is gone, put a folder where the new file is to go: the rename that follows must fail.
		session.AfterRemovalOfOldFile = () =>
		{
			Directory.CreateDirectory(server.Path("target.txt"));
			return Task.CompletedTask;
		};

		SftpOperationException failure = await Assert.ThrowsAsync<SftpOperationException>(() => session.UploadFileAsync(
			source,
			server.Remote("target.txt"),
			new SftpUploadOptions { Overwrite = true },
			cancellationToken: TestContext.CancellationToken));

		Assert.AreEqual(SftpFailureReason.Failure, failure.Reason);
		Assert.IsNotNull(failure.Path);
		Assert.EndsWith(".tmp", failure.Path, "the path of the temporary file is given, so that the caller can tell the user where the new content is");
		Assert.AreEqual("new content", await File.ReadAllTextAsync(failure.Path, TestContext.CancellationToken), "the new content is not cleaned up: it exists nowhere else");
		Assert.IsTrue(Directory.Exists(server.Path("target.txt")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_remote_path_that_names_no_file_is_rejected_before_anything_is_sent()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "src");
		await File.WriteAllTextAsync(source, "x", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		foreach (string bad in new[] { "/", ".", "..", server.Remote("folder/..") })
			await Assert.ThrowsAsync<ArgumentException>(() => session.UploadFileAsync(source, bad, cancellationToken: TestContext.CancellationToken));

		await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.UploadFileAsync(
			source,
			server.Remote("x"),
			new SftpUploadOptions { Permissions = 0x1000 },
			cancellationToken: TestContext.CancellationToken));

		Assert.IsEmpty(LocalNames(server.Root));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_missing_local_file_fails_before_the_server_is_touched_and_the_session_stays_usable()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		await Assert.ThrowsAsync<FileNotFoundException>(() => session.UploadFileAsync(
			Path.Combine(local.Path, "nope"),
			server.Remote("target"),
			cancellationToken: TestContext.CancellationToken));

		Assert.IsEmpty(LocalNames(server.Root));
		Assert.IsEmpty(await ToListAsync(session.ListAsync(server.Remote(""), TestContext.CancellationToken)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Several_uploads_at_once_on_one_session_all_arrive_intact()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		byte[][] expected = new byte[8][];

		for (int i = 0; i < expected.Length; i++)
			expected[i] = SftpServer.WriteRandomFile(Path.Combine(local.Path, $"f{i}.bin"), (2 * MiB) + (i * 12_345), seed: 200 + i);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		await Task.WhenAll(Enumerable.Range(0, expected.Length).Select(i =>
			session.UploadFileAsync(Path.Combine(local.Path, $"f{i}.bin"), server.Remote($"f{i}.bin"), cancellationToken: TestContext.CancellationToken)));

		for (int i = 0; i < expected.Length; i++)
			CollectionAssert.AreEqual(expected[i], SftpServer.Sha256(server.Path($"f{i}.bin")), $"f{i}.bin");

		Assert.HasCount(expected.Length, LocalNames(server.Root), "and no temporary file is left");
	}
}
