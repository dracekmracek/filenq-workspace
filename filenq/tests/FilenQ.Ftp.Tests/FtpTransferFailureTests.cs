// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using System.Net.Sockets;
using FilenQ.TestSupport;
using FluentFTP;
using FluentFTP.Exceptions;
using static FilenQ.Ftp.Tests.FtpTestHelpers;

namespace FilenQ.Ftp.Tests;

/// <summary>What a transfer does when the server does not behave: stops, ends early, lies, ignores a request. The server is <see cref="FakeFtpServer"/>, which does these things on purpose.</summary>
[TestClass]
public sealed class FtpTransferFailureTests
{
	private const int TimeoutMilliseconds = 120_000;

	/// <summary>A short limit for what the server does not answer, so that the tests that wait for it do not take a minute.</summary>
	private static readonly FtpOptions s_shortTimeout = new() { KeepAliveInterval = TimeSpan.Zero, OperationTimeout = TimeSpan.FromSeconds(1.5) };

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	private static string Describe(FtpOperationException failure, FakeFtpServer server)
		=> failure + Environment.NewLine + "Commands: " + string.Join(" | ", server.Commands);

	private static byte[] RandomBytes(int length, int seed)
	{
		byte[] bytes = new byte[length];
		new Random(seed).NextBytes(bytes);

		return bytes;
	}

	[TestMethod]
	[Timeout(TimeoutMilliseconds)]
	public async Task A_download_whose_data_stops_is_given_up_the_session_ends_and_what_arrived_is_kept()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		using TempDirectory local = new("filenq-ftp-local");
		byte[] content = RandomBytes(1024 * 1024, 1);
		server.Add("/a.bin", content);
		server.OnRetr = async transfer =>
		{
			await transfer.Data.WriteAsync(content.AsMemory(0, 256 * 1024), transfer.Token);
			await Task.Delay(Timeout.Infinite, transfer.Token);
		};
		await using FtpSession session = await server.ConnectAsync(Token, s_shortTimeout);
		Stopwatch watch = Stopwatch.StartNew();

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.DownloadFileAsync("/a.bin", local.Combine("a.bin"), cancellationToken: Token));

		Assert.AreEqual(FtpFailureReason.OperationTimedOut, failure.Reason, Describe(failure, server));
		Assert.IsLessThan(TimeSpan.FromSeconds(15), watch.Elapsed, "The call did not return in the time that the server was given.");
		Assert.AreEqual(FtpSessionState.Faulted, session.State, "A conversation with a server that went quiet in the middle of the data cannot be taken up again.");
		Assert.IsFalse(File.Exists(local.Combine("a.bin")), "A half file has the name of the target.");
		Assert.IsGreaterThan(0L, LargestFile(local.Path, "*.part"), "What arrived was not kept for a continuation.");
	}

	[TestMethod]
	[Timeout(TimeoutMilliseconds)]
	public async Task An_upload_that_the_server_stops_taking_is_given_up_and_the_session_ends()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		using TempDirectory local = new("filenq-ftp-local");
		_ = FtpTestServer.WriteRandomFile(local.Combine("big.bin"), 192 * 1024 * 1024, seed: 2);
		server.OnStor = async transfer =>
		{
			byte[] buffer = new byte[64 * 1024];

			_ = await transfer.Data.ReadAsync(buffer, transfer.Token);
			await Task.Delay(Timeout.Infinite, transfer.Token);
		};
		await using FtpSession session = await server.ConnectAsync(Token, s_shortTimeout);
		Stopwatch watch = Stopwatch.StartNew();

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.UploadFileAsync(local.Combine("big.bin"), "/big.bin", cancellationToken: Token));

		Assert.AreEqual(FtpFailureReason.OperationTimedOut, failure.Reason, Describe(failure, server));

		// The library has no limit for what it writes, so what ends the upload is the session's: nothing moved for the time limit (1.5 s) and the grace (2 s).
		Assert.IsGreaterThan(TimeSpan.FromSeconds(3), watch.Elapsed, "The upload was given up before the time limit and the grace were over.");
		Assert.IsLessThan(TimeSpan.FromSeconds(15), watch.Elapsed, "The call did not return in the time that the server was given.");
		Assert.AreEqual(FtpSessionState.Faulted, session.State);
	}

	[TestMethod]
	[Timeout(TimeoutMilliseconds)]
	public async Task A_server_that_ends_the_data_early_and_says_it_is_done_leaves_the_prefix_for_a_continuation_and_the_session_alive()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		using TempDirectory local = new("filenq-ftp-local");
		byte[] content = RandomBytes(600_000, 3);
		server.Add("/a.bin", content);
		server.OnRetr = transfer => transfer.Data.WriteAsync(content.AsMemory(0, 250_000), transfer.Token).AsTask();
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.DownloadFileAsync("/a.bin", local.Combine("a.bin"), cancellationToken: Token));

		Assert.AreEqual(FtpFailureReason.ConnectionLost, failure.Reason, "The file did not change; the data ended early. " + Describe(failure, server));
		Assert.AreEqual(FtpSessionState.Connected, session.State, "The server answered in order; the conversation goes on.");
		Assert.AreEqual(250_000L, LargestFile(local.Path, "*.part"));
		Assert.IsFalse(File.Exists(local.Combine("a.bin")));

		// The server is in order now.
		server.OnRetr = null;

		FtpDownloadResult result = await session.DownloadFileAsync("/a.bin", local.Combine("a.bin"), cancellationToken: Token);

		Assert.AreEqual(250_000L, result.ResumedFromBytes);
		CollectionAssert.AreEqual(content, await File.ReadAllBytesAsync(local.Combine("a.bin"), Token));
		CollectionAssert.AreEqual(new[] { "a.bin" }, LocalNames(local.Path));
		Assert.Contains("REST 250000", server.Commands, "The continuation did not ask the server to continue.");
	}

	[TestMethod]
	[Timeout(TimeoutMilliseconds)]
	public async Task A_file_that_changes_during_the_download_is_a_conflict_and_the_part_file_goes()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		using TempDirectory local = new("filenq-ftp-local");
		byte[] content = RandomBytes(600_000, 4);
		server.Add("/a.bin", content);
		server.OnRetr = async transfer =>
		{
			await transfer.Data.WriteAsync(content.AsMemory(0, 100_000), transfer.Token);

			// Somebody replaces the file while it is being read.
			transfer.Server.Add("/a.bin", RandomBytes(300_000, 40), new DateTimeOffset(2021, 1, 1, 0, 0, 0, TimeSpan.Zero));
		};
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.DownloadFileAsync("/a.bin", local.Combine("a.bin"), cancellationToken: Token));

		Assert.AreEqual(FtpFailureReason.Conflict, failure.Reason, Describe(failure, server));
		Assert.IsEmpty(LocalNames(local.Path), "What was written of a file that is gone stayed.");
		Assert.AreEqual(FtpSessionState.Connected, session.State);
	}

	[TestMethod]
	[Timeout(TimeoutMilliseconds)]
	public async Task A_server_that_ignores_the_request_to_continue_is_found_out_by_the_length_and_nothing_wrong_is_kept()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		using TempDirectory local = new("filenq-ftp-local");
		byte[] content = RandomBytes(600_000, 5);
		server.Add("/a.bin", content);
		server.HonorRest = false;
		await using FtpSession session = await server.ConnectAsync(Token);
		FtpEntry entry = await session.StatAsync("/a.bin", Token);
		await File.WriteAllBytesAsync(FtpPartFile.PathFor(local.Combine("a.bin"), FtpFileVersion.Of(entry)!.Value), content.AsMemory(0, 100_000).ToArray(), Token);

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.DownloadFileAsync("/a.bin", local.Combine("a.bin"), cancellationToken: Token));

		Assert.AreEqual(FtpFailureReason.Conflict, failure.Reason, Describe(failure, server));
		Assert.Contains("REST 100000", server.Commands, "The server was not asked to continue, so the test did not test what it says.");
		Assert.IsEmpty(LocalNames(local.Path), "A file that is the first part twice stayed.");
	}

	[TestMethod]
	[Timeout(TimeoutMilliseconds)]
	public async Task A_control_connection_that_the_server_closes_in_the_middle_of_a_download_is_given_up_after_the_time_limit_and_what_arrived_is_kept()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		using TempDirectory local = new("filenq-ftp-local");
		byte[] content = RandomBytes(600_000, 6);
		server.Add("/a.bin", content);
		server.OnRetr = async transfer =>
		{
			await transfer.Data.WriteAsync(content.AsMemory(0, 128 * 1024), transfer.Token);
			transfer.DropControl = true;
		};
		await using FtpSession session = await server.ConnectAsync(Token, s_shortTimeout);
		Stopwatch watch = Stopwatch.StartNew();

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.DownloadFileAsync("/a.bin", local.Combine("a.bin"), cancellationToken: Token));

		// The client library does not tell a closed control connection from a slow server: it waits for the reply for its whole time limit (documented in docs/KNOWN_LIMITATIONS.md).
		Assert.AreEqual(FtpFailureReason.OperationTimedOut, failure.Reason, Describe(failure, server));
		Assert.IsGreaterThan(TimeSpan.FromSeconds(1), watch.Elapsed, "The failure came before the time limit: the test no longer shows the behavior that the limitation describes.");
		Assert.IsLessThan(TimeSpan.FromSeconds(15), watch.Elapsed);
		Assert.AreEqual(FtpSessionState.Faulted, session.State);
		Assert.IsGreaterThan(0L, LargestFile(local.Path, "*.part"));
		Assert.IsFalse(File.Exists(local.Combine("a.bin")));
	}

	[TestMethod]
	[Timeout(TimeoutMilliseconds)]
	public async Task A_server_that_keeps_less_than_it_was_sent_does_not_get_to_replace_a_good_file_with_it()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		using TempDirectory local = new("filenq-ftp-local");
		byte[] old = RandomBytes(1000, 7);
		server.Add("/a.bin", old);
		await File.WriteAllBytesAsync(local.Combine("a.bin"), RandomBytes(300_000, 70), Token);
		server.OnStor = async transfer =>
		{
			using MemoryStream all = new();

			await transfer.Data.CopyToAsync(all, transfer.Token);
			transfer.Server.Files[transfer.Path] = new FakeFile(all.ToArray()[..(int)(all.Length / 2)], DateTimeOffset.UtcNow);
		};
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.UploadFileAsync(local.Combine("a.bin"), "/a.bin", new FtpUploadOptions { Overwrite = true }, cancellationToken: Token));

		Assert.AreEqual(FtpFailureReason.Failure, failure.Reason, Describe(failure, server));
		CollectionAssert.AreEqual(old, server.Files["/a.bin"].Content, "The good file was replaced by a torn one.");
		Assert.IsFalse(server.Files.Keys.Any(static key => key.Contains(".filenq-", StringComparison.Ordinal)), "The temporary file stayed.");
		Assert.AreEqual(FtpSessionState.Connected, session.State);
	}

	[TestMethod]
	[Timeout(TimeoutMilliseconds)]
	public async Task A_server_that_keeps_less_than_it_was_sent_fails_a_direct_write_too()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		using TempDirectory local = new("filenq-ftp-local");
		await File.WriteAllBytesAsync(local.Combine("a.bin"), RandomBytes(300_000, 71), Token);
		server.OnStor = async transfer =>
		{
			using MemoryStream all = new();

			await transfer.Data.CopyToAsync(all, transfer.Token);
			transfer.Server.Files[transfer.Path] = new FakeFile(all.ToArray()[..(int)(all.Length / 2)], DateTimeOffset.UtcNow);
		};
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(
			() => session.UploadFileAsync(local.Combine("a.bin"), "/a.bin", new FtpUploadOptions { WriteDirectly = true }, cancellationToken: Token));

		Assert.AreEqual(FtpFailureReason.Failure, failure.Reason, Describe(failure, server));
		Assert.AreEqual(FtpSessionState.Connected, session.State);
	}

	[TestMethod]
	[Timeout(TimeoutMilliseconds)]
	public async Task A_server_that_cannot_rename_a_file_into_place_after_the_old_one_was_removed_keeps_the_new_content_under_the_temporary_name()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		using TempDirectory local = new("filenq-ftp-local");
		byte[] fresh = RandomBytes(50_000, 72);
		await File.WriteAllBytesAsync(local.Combine("a.bin"), fresh, Token);
		server.Add("/a.bin", RandomBytes(1000, 73));
		server.RenameToReply = "550 Rename refused.";
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(
			() => session.UploadFileAsync(local.Combine("a.bin"), "/a.bin", new FtpUploadOptions { Overwrite = true }, cancellationToken: Token));

		Assert.AreEqual(FtpFailureReason.Failure, failure.Reason, Describe(failure, server));
		Assert.IsFalse(server.Files.ContainsKey("/a.bin"), "The old file should be gone: that is what the fallback does before it renames.");

		string[] kept = [.. server.Files.Keys];

		Assert.HasCount(1, kept, "The new content must be kept under the temporary name, and nothing else is there: " + string.Join(", ", kept));
		Assert.Contains(".filenq-", kept[0], StringComparison.Ordinal);
		CollectionAssert.AreEqual(fresh, server.Files[kept[0]].Content, "The only copy of the new content is damaged.");
		Assert.AreEqual(failure.Path, kept[0], "The failure does not say where the new content is.");
	}

	[TestMethod]
	[Timeout(TimeoutMilliseconds)]
	public async Task A_server_that_does_not_know_the_rename_fails_a_new_file_as_unsupported_and_leaves_nothing_behind()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		using TempDirectory local = new("filenq-ftp-local");
		await File.WriteAllBytesAsync(local.Combine("a.bin"), RandomBytes(50_000, 74), Token);
		server.RenameToReply = "502 Not implemented.";
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.UploadFileAsync(local.Combine("a.bin"), "/new.bin", cancellationToken: Token));

		Assert.AreEqual(FtpFailureReason.Unsupported, failure.Reason, Describe(failure, server));
		Assert.IsEmpty(server.Files, "The temporary file stayed.");
		Assert.AreEqual(FtpSessionState.Connected, session.State);
	}

	[TestMethod]
	[Timeout(TimeoutMilliseconds)]
	public async Task A_refusal_to_store_into_a_folder_that_is_not_there_is_not_found_whichever_code_the_server_uses()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		using TempDirectory local = new("filenq-ftp-local");
		await File.WriteAllBytesAsync(local.Combine("a.bin"), RandomBytes(1000, 75), Token);
		await using FtpSession session = await server.ConnectAsync(Token);

		foreach (string refusal in new[] { "550 Could not create the file.", "553 Could not create the file." })
		{
			server.StorRefusal = refusal;

			FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.UploadFileAsync(local.Combine("a.bin"), "/missing/a.bin", cancellationToken: Token));

			Assert.AreEqual(FtpFailureReason.NotFound, failure.Reason, refusal + Environment.NewLine + Describe(failure, server));
			Assert.AreEqual(FtpSessionState.Connected, session.State);
		}
	}

	[TestMethod]
	[Timeout(TimeoutMilliseconds)]
	public async Task A_temporary_refusal_at_the_end_of_the_data_is_an_answer_in_order_and_the_session_goes_on()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		using TempDirectory local = new("filenq-ftp-local");
		await File.WriteAllBytesAsync(local.Combine("a.bin"), RandomBytes(100_000, 76), Token);
		server.OnStor = async transfer =>
		{
			await transfer.Data.CopyToAsync(Stream.Null, transfer.Token);
			transfer.FinalReply = "452 Insufficient storage space in system.";
		};
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.UploadFileAsync(local.Combine("a.bin"), "/a.bin", cancellationToken: Token));

		Assert.AreEqual(FtpFailureReason.InsufficientStorage, failure.Reason, Describe(failure, server));
		Assert.AreEqual(452, failure.ReplyCode);
		Assert.AreEqual(FtpSessionState.Connected, session.State, "The server answered in order.");
	}

	[TestMethod]
	[Timeout(TimeoutMilliseconds)]
	public async Task A_local_file_that_cannot_be_read_to_its_end_fails_the_upload_as_the_local_problem_it_is_and_leaves_the_old_file()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		byte[] old = RandomBytes(1000, 77);
		server.Add("/a.bin", old);
		await using FtpSession session = await server.ConnectAsync(Token);

		IOException failure = await Assert.ThrowsAsync<IOException>(
			() => session.UploadStreamAsync(new FailingSource(failAfter: 100_000), 300_000, null, static () => { }, "/a.bin", new FtpUploadOptions { Overwrite = true }, null, Token));

		Assert.AreEqual("The disk failed.", failure.Message);
		CollectionAssert.AreEqual(old, server.Files["/a.bin"].Content, "The old file was replaced by a torn one.");
		Assert.HasCount(1, server.Files, "The temporary file stayed: " + string.Join(", ", server.Files.Keys));
		Assert.AreEqual(FtpSessionState.Connected, session.State);
	}

	/// <summary>A source that delivers its data and then fails, as a disk that goes bad in the middle of a file.</summary>
	private sealed class FailingSource(long failAfter) : Stream
	{
		private long _delivered;

		public override bool CanRead => true;

		public override bool CanSeek => false;

		public override bool CanWrite => false;

		public override long Length => throw new NotSupportedException();

		public override long Position
		{
			get => throw new NotSupportedException();
			set => throw new NotSupportedException();
		}

		public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
		{
			if (_delivered >= failAfter)
				return ValueTask.FromException<int>(new IOException("The disk failed."));

			int count = (int)Math.Min(buffer.Length, failAfter - _delivered);
			buffer.Span[..count].Clear();
			_delivered += count;

			return ValueTask.FromResult(count);
		}

		public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

		public override void Flush()
		{
		}

		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

		public override void SetLength(long value) => throw new NotSupportedException();

		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	}

	[TestMethod]
	[Timeout(TimeoutMilliseconds)]
	public async Task A_server_that_has_no_room_says_so_at_the_end_of_the_data_and_the_session_goes_on()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		using TempDirectory local = new("filenq-ftp-local");
		await File.WriteAllBytesAsync(local.Combine("a.bin"), RandomBytes(300_000, 8), Token);
		server.OnStor = async transfer =>
		{
			await transfer.Data.CopyToAsync(Stream.Null, transfer.Token);
			transfer.FinalReply = "552 Disk quota exceeded.";
		};
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.UploadFileAsync(local.Combine("a.bin"), "/a.bin", cancellationToken: Token));

		Assert.AreEqual(FtpFailureReason.InsufficientStorage, failure.Reason, Describe(failure, server));
		Assert.AreEqual(552, failure.ReplyCode);
		Assert.IsEmpty(server.Files, "Something was left on the server.");
		Assert.AreEqual(FtpSessionState.Connected, session.State, "The server answered in order.");
	}

	[TestMethod]
	[Timeout(TimeoutMilliseconds)]
	public async Task A_server_that_sends_without_end_is_cut_off_at_the_size_it_named_and_cannot_fill_the_disk()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		using TempDirectory local = new("filenq-ftp-local");
		server.Add("/a.bin", RandomBytes(300_000, 12));
		long sent = 0;

		// Far more than the file has, without end until the client closes the data connection: a client that takes it all would fill its disk.
		server.OnRetr = async transfer =>
		{
			byte[] block = new byte[64 * 1024];

			try
			{
				while (Interlocked.Read(ref sent) < 512L * 1024 * 1024)
				{
					await transfer.Data.WriteAsync(block, transfer.Token);
					Interlocked.Add(ref sent, block.Length);
				}
			}
			catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
			{
				// The client closed the data connection, which is what it must do.
			}
		};
		await using FtpSession session = await server.ConnectAsync(Token);
		Stopwatch watch = Stopwatch.StartNew();

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(
			() => session.DownloadFileAsync("/a.bin", local.Combine("a.bin"), cancellationToken: Token));

		// Where exactly the data is cut is the business of the sink (TransferStreamsTests); here the connection must end long before the server runs out of data.
		Assert.AreEqual(FtpFailureReason.Conflict, failure.Reason, Describe(failure, server));
		Assert.IsLessThan(64L * 1024 * 1024, Interlocked.Read(ref sent), "The server could go on sending: the transfer was not cut off.");
		Assert.IsEmpty(LocalNames(local.Path), "A part file was kept for a file that is not the one that was asked for.");
		Assert.AreEqual(FtpSessionState.Faulted, session.State, "The conversation cannot go on after a data connection was cut.");
		Assert.IsLessThan(TimeSpan.FromSeconds(20), watch.Elapsed);
	}

	[TestMethod]
	[Timeout(TimeoutMilliseconds)]
	public async Task A_file_without_a_modification_time_has_no_version_and_data_that_ends_early_is_a_conflict_that_removes_the_part_file()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		server.OmitModifiedTime = true;
		using TempDirectory local = new("filenq-ftp-local");
		byte[] content = RandomBytes(100_000, 13);
		server.Add("/a.bin", content);

		// The data ends early and the server says it is done.
		server.OnRetr = transfer => transfer.Data.WriteAsync(content.AsMemory(0, 40_000), transfer.Token).AsTask();
		await using FtpSession session = await server.ConnectAsync(Token);

		Assert.IsNull((await session.StatAsync("/a.bin", Token)).Modified, "The server was expected to give no time.");

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.DownloadFileAsync("/a.bin", local.Combine("a.bin"), cancellationToken: Token));

		Assert.AreEqual(FtpFailureReason.Conflict, failure.Reason, Describe(failure, server));
		Assert.IsEmpty(LocalNames(local.Path), "A part file was kept although nothing says which version of the file it is a part of.");
		Assert.AreEqual(FtpSessionState.Connected, session.State);
	}

	[TestMethod]
	[Timeout(TimeoutMilliseconds)]
	public async Task A_file_whose_time_was_not_known_at_the_start_is_not_continued_even_when_the_server_names_one_at_the_end()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		server.OmitModifiedTime = true;
		using TempDirectory local = new("filenq-ftp-local");
		byte[] content = RandomBytes(100_000, 14);
		server.Add("/a.bin", content);

		// The data ends early, and the server that named no time before names one now: the file cannot be shown to be the same one.
		server.OnRetr = async transfer =>
		{
			transfer.Server.OmitModifiedTime = false;
			await transfer.Data.WriteAsync(content.AsMemory(0, 40_000), transfer.Token);
		};
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.DownloadFileAsync("/a.bin", local.Combine("a.bin"), cancellationToken: Token));

		Assert.AreEqual(FtpFailureReason.Conflict, failure.Reason, Describe(failure, server));
		Assert.IsEmpty(LocalNames(local.Path), "A part file was kept although the file was not known at the start.");
		Assert.AreEqual(FtpSessionState.Connected, session.State);
	}

	[TestMethod]
	[Timeout(TimeoutMilliseconds)]
	public async Task A_refusal_before_any_data_leaves_the_session_in_order_and_the_same_reply_after_data_has_flowed_ends_it()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		await using FtpSession session = await server.ConnectAsync(Token);
		FtpException refusal = new("Error while downloading the file", new FtpCommandException(new FtpReply { Code = "550", Message = "No such file." }));
		FtpSession.CallScope scope = new();

		Exception first = session.AfterFailedTransfer(scope, refusal, localFailure: null, transferred: 0);

		Assert.AreSame(refusal, first);
		Assert.AreEqual(FtpSessionState.Connected, session.State, "A refusal of the request itself does not end the session.");
		Assert.IsFalse(scope.IsLocalFailure);

		Exception second = session.AfterFailedTransfer(scope, refusal, localFailure: null, transferred: 5);

		Assert.AreSame(refusal, second);
		Assert.AreEqual(FtpSessionState.Faulted, session.State, "A reply after data has flowed leaves a data connection that nobody can put right.");
		Assert.IsFalse(scope.IsLocalFailure);
	}

	[TestMethod]
	[Timeout(TimeoutMilliseconds)]
	public async Task A_failure_of_the_local_file_is_what_the_caller_gets_and_it_ends_the_session()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		await using FtpSession session = await server.ConnectAsync(Token);
		IOException disk = new("No space left on device.");
		FtpException wrapped = new("Error while downloading the file", disk);
		FtpSession.CallScope scope = new();

		Exception result = session.AfterFailedTransfer(scope, wrapped, localFailure: disk, transferred: 7);

		Assert.AreSame(disk, result, "The caller must get a full disk as a full disk.");
		Assert.IsTrue(scope.IsLocalFailure, "The call would have made a failure of the server out of it.");
		Assert.AreEqual(FtpSessionState.Faulted, session.State);
	}

	[TestMethod]
	[Timeout(TimeoutMilliseconds)]
	public async Task A_file_that_is_not_the_size_the_server_said_does_not_turn_up_as_a_complete_download()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		using TempDirectory local = new("filenq-ftp-local");
		byte[] content = RandomBytes(100_000, 9);
		server.Add("/a.bin", content);

		// The server sends more than the size that it announced.
		server.OnRetr = async transfer =>
		{
			await transfer.Data.WriteAsync(content, transfer.Token);
			await transfer.Data.WriteAsync(new byte[1000], transfer.Token);
		};
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.DownloadFileAsync("/a.bin", local.Combine("a.bin"), cancellationToken: Token));

		Assert.AreEqual(FtpFailureReason.Conflict, failure.Reason, Describe(failure, server));
		Assert.IsEmpty(LocalNames(local.Path));
	}

	[TestMethod]
	[Timeout(TimeoutMilliseconds)]
	public async Task A_server_that_does_not_tell_upper_case_from_lower_case_has_its_file_replaced_whatever_the_spelling()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		server.LookupIgnoresCase = true;
		using TempDirectory local = new("filenq-ftp-local");
		byte[] replacement = RandomBytes(5000, 2);
		File.WriteAllBytes(local.Combine("new.bin"), replacement);
		server.Add("/Report.TXT", RandomBytes(100, 1));
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpEntry stored = await session.UploadFileAsync(local.Combine("new.bin"), "/report.txt", new FtpUploadOptions { Overwrite = true }, cancellationToken: Token);

		string commands = string.Join(" | ", server.Commands);

		Assert.AreEqual(5000L, stored.Size, commands);
		Assert.HasCount(1, server.Files, "The file was not replaced but a second one was made: " + commands);
		CollectionAssert.AreEqual(replacement, server.Files.Values.Single().Content, commands);
		Assert.AreEqual(FtpSessionState.Connected, session.State);
	}

	[TestMethod]
	[Timeout(TimeoutMilliseconds)]
	public async Task A_name_that_two_files_have_in_some_spelling_is_not_guessed_and_neither_of_them_is_touched()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		server.LookupIgnoresCase = true;
		using TempDirectory local = new("filenq-ftp-local");
		File.WriteAllBytes(local.Combine("new.bin"), RandomBytes(5000, 2));
		byte[] first = RandomBytes(100, 1);
		byte[] second = RandomBytes(200, 3);
		server.Add("/Report.TXT", first);
		server.Add("/REPORT.txt", second);
		await using FtpSession session = await server.ConnectAsync(Token);

		FtpOperationException failure = await Assert.ThrowsAsync<FtpOperationException>(() => session.UploadFileAsync(local.Combine("new.bin"), "/report.txt", new FtpUploadOptions { Overwrite = true }, cancellationToken: Token));

		Assert.AreEqual(FtpFailureReason.Unsupported, failure.Reason, Describe(failure, server));
		CollectionAssert.AreEquivalent(new[] { "/Report.TXT", "/REPORT.txt" }, server.Files.Keys.ToList());
		CollectionAssert.AreEqual(first, server.Files["/Report.TXT"].Content);
		CollectionAssert.AreEqual(second, server.Files["/REPORT.txt"].Content);
		Assert.IsEmpty(server.Commands.Where(static line => line.StartsWith("STOR", StringComparison.Ordinal)), "Data was sent before it was known which file was meant.");
		Assert.AreEqual(FtpSessionState.Connected, session.State, "A refusal before anything was sent must leave the session as it was.");
	}
}
