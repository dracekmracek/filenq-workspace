// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using FilenQ.Connections.HostKeys;
using FilenQ.Connections.Ssh;
using FilenQ.TestSupport;
using Microsoft.Extensions.Logging;
using Renci.SshNet.Common;
using static FilenQ.Sftp.Tests.SftpTestHelpers;

namespace FilenQ.Sftp.Tests;

/// <summary>Connecting, closing, losing the server, and what a session must refuse or never reveal.</summary>
[TestClass]
public sealed class SftpSessionTests
{
	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_closed_session_refuses_everything_with_object_disposed_and_closing_twice_is_fine()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		await session.DisposeAsync();
		await session.DisposeAsync();

		Assert.AreEqual(SftpSessionState.Closed, session.State);
		await Assert.ThrowsAsync<ObjectDisposedException>(() => session.StatAsync(server.Remote(""), TestContext.CancellationToken));
		await Assert.ThrowsAsync<ObjectDisposedException>(() => session.ExistsAsync(server.Remote(""), TestContext.CancellationToken));
		await Assert.ThrowsAsync<ObjectDisposedException>(() => ToListAsync(session.ListAsync(server.Remote(""), TestContext.CancellationToken)));
		await Assert.ThrowsAsync<ObjectDisposedException>(() => session.DeleteAsync(server.Remote("x"), cancellationToken: TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_failure_that_reaches_a_call_after_the_caller_closed_the_session_is_reported_as_closed_and_does_not_fault_it()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		int faultCount = 0;
		session.Faulted += (_, _) => Interlocked.Increment(ref faultCount);

		await session.DisposeAsync();

		// What SSH.NET throws in a call that is running while its connection is shut down. The window between the session being marked closed and the
		// waiting calls being released is too short to hit with a real call, so the translation is asked directly.
		ObjectDisposedException closed = Assert.Throws<ObjectDisposedException>(() => session.Translate(new SshConnectionException("The connection was closed."), "x"));
		Assert.IsInstanceOfType<SshConnectionException>(closed.InnerException);

		await Task.Delay(100, TestContext.CancellationToken);
		Assert.AreEqual(SftpSessionState.Closed, session.State);
		Assert.AreEqual(0, faultCount, "closing the session is the caller's decision, not a fault");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_token_that_is_already_canceled_stops_every_operation_before_anything_is_sent()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "src");
		await File.WriteAllTextAsync(source, "x", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("remote.txt"), "x", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		using CancellationTokenSource canceled = new();
		await canceled.CancelAsync();
		CancellationToken token = canceled.Token;

		await Assert.ThrowsAsync<OperationCanceledException>(() => session.StatAsync(server.Remote("remote.txt"), token));
		await Assert.ThrowsAsync<OperationCanceledException>(() => ToListAsync(session.ListAsync(server.Remote(""), token)));
		await Assert.ThrowsAsync<OperationCanceledException>(() => session.DownloadFileAsync(server.Remote("remote.txt"), Path.Combine(local.Path, "d"), cancellationToken: token));
		await Assert.ThrowsAsync<OperationCanceledException>(() => session.UploadFileAsync(source, server.Remote("u.txt"), cancellationToken: token));
		await Assert.ThrowsAsync<OperationCanceledException>(() => session.DeleteAsync(server.Remote("remote.txt"), cancellationToken: token));
		await Assert.ThrowsAsync<OperationCanceledException>(() => session.RenameAsync(server.Remote("remote.txt"), server.Remote("r2.txt"), cancellationToken: token));
		await Assert.ThrowsAsync<OperationCanceledException>(() => session.CreateDirectoryAsync(server.Remote("dir"), cancellationToken: token));

		CollectionAssert.AreEqual(new[] { "remote.txt" }, LocalNames(server.Root));
		Assert.IsEmpty(LocalNames(local.Path).Where(static n => n != "src"));
		Assert.AreEqual(SftpSessionState.Connected, session.State, "a canceled call is not a fault");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Losing_the_server_faults_the_session_once_and_every_later_call_says_connection_lost()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken, keepAlive: TimeSpan.FromSeconds(1));

		int faultCount = 0;
		TaskCompletionSource<SftpSessionFaultedEventArgs> faulted = new(TaskCreationOptions.RunContinuationsAsynchronously);
		session.Faulted += (_, e) =>
		{
			Interlocked.Increment(ref faultCount);
			faulted.TrySetResult(e);
		};

		Assert.IsTrue(await session.ExistsAsync(server.Remote(""), TestContext.CancellationToken));

		await server.Sshd.KillServerAsync();

		SftpSessionFaultedEventArgs fault = await faulted.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.CancellationToken);
		Assert.AreEqual(SftpFailureReason.ConnectionLost, fault.Exception.Reason);
		Assert.AreEqual(SftpSessionState.Faulted, session.State);

		SftpOperationException afterwards = await Assert.ThrowsAsync<SftpOperationException>(() => session.StatAsync(server.Remote(""), TestContext.CancellationToken));
		Assert.AreEqual(SftpFailureReason.ConnectionLost, afterwards.Reason);
		await Assert.ThrowsAsync<SftpOperationException>(() => ToListAsync(session.ListAsync(server.Remote(""), TestContext.CancellationToken)));

		await Task.Delay(500, TestContext.CancellationToken);
		Assert.AreEqual(1, faultCount, "a fault is reported exactly once");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Calls_made_right_after_the_server_is_lost_fail_as_connection_lost_whatever_they_are()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "src");
		await File.WriteAllTextAsync(source, "x", TestContext.CancellationToken);
		await File.WriteAllTextAsync(server.Path("remote.txt"), "x", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken, keepAlive: TimeSpan.FromSeconds(1));
		CancellationToken ct = TestContext.CancellationToken;
		int round = 0;

		Func<Task>[] calls =
		[
			() => session.StatAsync(server.Remote("remote.txt"), ct),
			() => ToListAsync(session.ListAsync(server.Remote(""), ct)),
			() => session.ExistsAsync(server.Remote("remote.txt"), ct),
			() => session.DeleteAsync(server.Remote("remote.txt"), cancellationToken: ct),
			() => session.RenameAsync(server.Remote("remote.txt"), server.Remote("moved.txt"), cancellationToken: ct),
			() => session.CreateDirectoryAsync(server.Remote("a/b"), createParents: true, cancellationToken: ct),
			() => session.SetPermissionsAsync(server.Remote("remote.txt"), 0x1A4, ct),
			() => session.SetModifiedTimeAsync(server.Remote("remote.txt"), DateTimeOffset.UtcNow, ct),
			() => session.UploadFileAsync(source, server.Remote($"up{round}.txt"), cancellationToken: ct),
			() => session.DownloadFileAsync(server.Remote("remote.txt"), Path.Combine(local.Path, $"down{round}"), cancellationToken: ct),
		];

		await server.Sshd.KillServerAsync();

		int lost = 0;
		Stopwatch watch = Stopwatch.StartNew();

		while (lost < calls.Length * 3 && watch.Elapsed < TimeSpan.FromSeconds(60))
		{
			Func<Task> call = calls[round++ % calls.Length];

			try
			{
				await call();
			}
			catch (SftpOperationException ex)
			{
				Assert.AreEqual(SftpFailureReason.ConnectionLost, ex.Reason, ex.ToString());
				lost++;
			}
		}

		Assert.AreEqual(calls.Length * 3, lost, "every kind of call was refused as a lost connection, in time");
		Assert.AreEqual(SftpSessionState.Faulted, session.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_stops_answering_fails_the_call_in_time_instead_of_hanging()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		SftpOptions options = new() { OperationTimeout = TimeSpan.FromSeconds(3) };

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken, options);
		Assert.IsTrue(await session.ExistsAsync(server.Remote(""), TestContext.CancellationToken));

		// The connection stays open and nothing is answered any more: what a network that drops packets looks like.
		await server.Sshd.FreezeServerAsync();

		try
		{
			Stopwatch watch = Stopwatch.StartNew();

			SftpOperationException failure = await Assert.ThrowsAsync<SftpOperationException>(() => session.StatAsync(server.Remote(""), TestContext.CancellationToken));

			Assert.AreEqual(SftpFailureReason.OperationTimedOut, failure.Reason, failure.ToString());
			Assert.IsLessThan(20_000, watch.ElapsedMilliseconds, "it fails after the operation timeout, not when the operating system gives up on the socket");
		}
		finally
		{
			await server.Sshd.ResumeServerAsync();
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Losing_the_server_during_a_download_fails_it_as_connection_lost_and_keeps_the_part_file()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		SftpServer.WriteRandomFile(server.Path("big.bin"), 64 * MiB, seed: 31);
		string target = Path.Combine(local.Path, "big.bin");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken, keepAlive: TimeSpan.FromSeconds(1));

		int killed = 0;
		Task? kill = null;
		IProgress<SftpTransferProgress> killAt = new SyncProgress<SftpTransferProgress>(progress =>
		{
			if (progress.BytesTransferred >= 8 * MiB && Interlocked.Exchange(ref killed, 1) is 0)
				kill = Task.Run(server.Sshd.KillServerAsync);
		});

		Stopwatch watch = Stopwatch.StartNew();

		SftpOperationException failure = await Assert.ThrowsAsync<SftpOperationException>(
			() => session.DownloadFileAsync(server.Remote("big.bin"), target, progress: killAt, cancellationToken: TestContext.CancellationToken));

		Assert.IsNotNull(kill);
		await kill;
		Assert.AreEqual(SftpFailureReason.ConnectionLost, failure.Reason);
		Assert.IsLessThan(45_000, watch.ElapsedMilliseconds, "it must fail when the connection is gone, not wait for the operation timeout");
		Assert.AreEqual(SftpSessionState.Faulted, session.State);
		Assert.IsFalse(File.Exists(target));
		Assert.HasCount(1, Directory.GetFiles(local.Path, "*.part"), "what arrived is kept for a later resume");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Losing_the_server_during_an_upload_fails_it_as_connection_lost_and_leaves_the_old_file_alone()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "big.bin");
		SftpServer.WriteRandomFile(source, 64 * MiB, seed: 32);
		byte[] oldContent = SftpServer.WriteRandomFile(server.Path("target.bin"), 1000, seed: 33);
		CapturingLogger logger = new();

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken, logger: logger, keepAlive: TimeSpan.FromSeconds(1));

		int killed = 0;
		Task? kill = null;
		IProgress<SftpTransferProgress> killAt = new SyncProgress<SftpTransferProgress>(progress =>
		{
			if (progress.BytesTransferred >= 8 * MiB && Interlocked.Exchange(ref killed, 1) is 0)
				kill = Task.Run(server.Sshd.KillServerAsync);
		});

		Stopwatch watch = Stopwatch.StartNew();

		SftpOperationException failure = await Assert.ThrowsAsync<SftpOperationException>(() => session.UploadFileAsync(
			source,
			server.Remote("target.bin"),
			new SftpUploadOptions { Overwrite = true },
			killAt,
			TestContext.CancellationToken));

		Assert.IsNotNull(kill);
		await kill;
		Assert.AreEqual(SftpFailureReason.ConnectionLost, failure.Reason);
		Assert.IsLessThan(45_000, watch.ElapsedMilliseconds);
		CollectionAssert.AreEqual(oldContent, SftpServer.Sha256(server.Path("target.bin")), "the old file is as it was");

		// Documented limit: with the connection gone the temporary file cannot be removed. That is logged, by what was cleaned up and the type of the error.
		Assert.HasCount(1, Directory.GetFiles(server.Root, ".filenq-*.tmp"));

		(LogLevel level, string text) = logger.Entries.Single(static e => e.Text.StartsWith("Cleaning up the TemporaryFile", StringComparison.Ordinal));
		Assert.AreEqual(LogLevel.Debug, level);
		Assert.Contains("SftpOperationException", text, StringComparison.Ordinal);
		Assert.DoesNotContain(".filenq-", text, StringComparison.Ordinal, "the name of the temporary file is not logged");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Closing_the_session_during_an_upload_ends_it_as_closed_however_the_library_fails_when_its_client_goes_away_under_it()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "big.bin");
		SftpServer.WriteRandomFile(source, 64 * MiB, seed: 34);
		byte[] oldContent = SftpServer.WriteRandomFile(server.Path("target.bin"), 1000, seed: 35);

		SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		int faulted = 0;
		session.Faulted += (_, _) => Interlocked.Increment(ref faulted);

		int closed = 0;
		Task? disposal = null;
		IProgress<SftpTransferProgress> closeAt = new SyncProgress<SftpTransferProgress>(progress =>
		{
			if (progress.BytesTransferred >= 8 * MiB && Interlocked.Exchange(ref closed, 1) is 0)
				disposal = Task.Run(() => session.DisposeAsync().AsTask());
		});

		await Assert.ThrowsAsync<ObjectDisposedException>(() => session.UploadFileAsync(
			source,
			server.Remote("target.bin"),
			new SftpUploadOptions { Overwrite = true },
			closeAt,
			TestContext.CancellationToken));

		Assert.IsNotNull(disposal);
		await disposal;
		Assert.AreEqual(SftpSessionState.Closed, session.State);
		Assert.AreEqual(0, Volatile.Read(ref faulted), "closing the session is not a fault of it");
		CollectionAssert.AreEqual(oldContent, SftpServer.Sha256(server.Path("target.bin")), "the old file is as it was");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Closing_the_session_during_a_download_ends_it_as_closed_and_keeps_the_part_file()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		SftpServer.WriteRandomFile(server.Path("big.bin"), 64 * MiB, seed: 36);
		string target = Path.Combine(local.Path, "big.bin");

		SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		int faulted = 0;
		session.Faulted += (_, _) => Interlocked.Increment(ref faulted);

		int closed = 0;
		Task? disposal = null;
		IProgress<SftpTransferProgress> closeAt = new SyncProgress<SftpTransferProgress>(progress =>
		{
			if (progress.BytesTransferred >= 8 * MiB && Interlocked.Exchange(ref closed, 1) is 0)
				disposal = Task.Run(() => session.DisposeAsync().AsTask());
		});

		await Assert.ThrowsAsync<ObjectDisposedException>(
			() => session.DownloadFileAsync(server.Remote("big.bin"), target, progress: closeAt, cancellationToken: TestContext.CancellationToken));

		Assert.IsNotNull(disposal);
		await disposal;
		Assert.AreEqual(SftpSessionState.Closed, session.State);
		Assert.AreEqual(0, Volatile.Read(ref faulted), "closing the session is not a fault of it");
		Assert.IsFalse(File.Exists(target));
		Assert.HasCount(1, Directory.GetFiles(local.Path, "*.part"), "what arrived is kept for a later resume");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_leftovers_of_closing_are_a_failure_of_the_session_only_once_the_session_was_closed()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

#pragma warning disable CA2201 // SSH.NET lets exactly these escape from a call that races the disposal of its client: they are what is classified here.
		Exception[] failures = [new SshConnectionException("connection"), new SshOperationTimeoutException("timeout"), new SocketException(), new NotSupportedException()];
		Exception[] leftovers = [new NullReferenceException(), new ObjectDisposedException("client"), new InvalidOperationException("state")];
#pragma warning restore CA2201
		Exception[] others =
		[
			new IOException(),
			new UnauthorizedAccessException(),
			new ArgumentException("argument"),
			new OperationCanceledException(),
			new TimeoutException(),
			new SftpOperationException(SftpFailureReason.Failure, "already translated"),
		];

		try
		{
			foreach (Exception exception in failures)
				Assert.IsTrue(session.IsFailureOfServerOrConnection(exception), $"{exception.GetType().Name} in an open session");

			foreach (Exception exception in leftovers.Concat(others))
				Assert.IsFalse(session.IsFailureOfServerOrConnection(exception), $"{exception.GetType().Name} in an open session");

			await session.DisposeAsync();

			foreach (Exception exception in failures.Concat(leftovers))
				Assert.IsTrue(session.IsFailureOfServerOrConnection(exception), $"{exception.GetType().Name} in a closed session");

			foreach (Exception exception in others)
				Assert.IsFalse(session.IsFailureOfServerOrConnection(exception), $"{exception.GetType().Name} in a closed session");
		}
		finally
		{
			await session.DisposeAsync();
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_stops_answering_during_a_download_fails_it_in_time_and_keeps_what_arrived()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		SftpServer.WriteRandomFile(server.Path("big.bin"), 64 * MiB, seed: 41);
		string target = Path.Combine(local.Path, "big.bin");

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken, new SftpOptions { OperationTimeout = TimeSpan.FromSeconds(3) });

		int frozen = 0;
		Task? freeze = null;
		IProgress<SftpTransferProgress> freezeAt = new SyncProgress<SftpTransferProgress>(progress =>
		{
			if (progress.BytesTransferred >= 4 * MiB && Interlocked.Exchange(ref frozen, 1) is 0)
				freeze = Task.Run(server.Sshd.FreezeServerAsync);
		});

		try
		{
			Stopwatch watch = Stopwatch.StartNew();

			SftpOperationException failure = await Assert.ThrowsAsync<SftpOperationException>(
				() => session.DownloadFileAsync(server.Remote("big.bin"), target, progress: freezeAt, cancellationToken: TestContext.CancellationToken));

			Assert.IsNotNull(freeze);
			await freeze;
			Assert.AreEqual(SftpFailureReason.OperationTimedOut, failure.Reason, failure.ToString());
			Assert.IsLessThan(30_000, watch.ElapsedMilliseconds, "it fails after the operation timeout, not when the operating system gives up on the socket");
		}
		finally
		{
			await server.Sshd.ResumeServerAsync();
		}

		Assert.IsFalse(File.Exists(target));
		Assert.HasCount(1, Directory.GetFiles(local.Path, "*.part"), "what arrived is kept for a later resume");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_stops_answering_during_an_upload_fails_it_in_time_and_gives_up_the_connection()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "big.bin");
		SftpServer.WriteRandomFile(source, 96 * MiB, seed: 42);
		byte[] oldContent = SftpServer.WriteRandomFile(server.Path("target.bin"), 1000, seed: 43);

		// SSH.NET sends the data of an upload in a socket call that never times out: only the watch over the transfer ends this.
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken, new SftpOptions { OperationTimeout = TimeSpan.FromSeconds(3) });
		session.DisposeTimeout = TimeSpan.FromSeconds(3);
		ConcurrentQueue<SftpSessionFaultedEventArgs> faults = [];
		session.Faulted += (_, e) => faults.Enqueue(e);
		ServerFreezer freezer = new(server, 2 * MiB);

		try
		{
			Stopwatch watch = Stopwatch.StartNew();

			SftpOperationException failure = await Assert.ThrowsAsync<SftpOperationException>(() => session.UploadFileAsync(
				source,
				server.Remote("target.bin"),
				new SftpUploadOptions { Overwrite = true },
				freezer,
				TestContext.CancellationToken));

			await freezer.Frozen;
			Assert.AreEqual(SftpFailureReason.OperationTimedOut, failure.Reason, failure.ToString());
			Assert.IsLessThan(30_000, watch.ElapsedMilliseconds, "it fails after the stall limit, not when the operating system gives up on the socket");
			Assert.AreEqual(SftpSessionState.Faulted, session.State, "SSH.NET is stuck inside the transfer: its connection cannot be trusted any more");
			Assert.HasCount(1, faults);
			Assert.AreEqual(SftpFailureReason.OperationTimedOut, faults.Single().Exception.Reason);

			// Whatever is called now is refused at once: the connection is gone.
			watch.Restart();
			SftpOperationException later = await Assert.ThrowsAsync<SftpOperationException>(() => session.StatAsync(server.Remote(""), TestContext.CancellationToken));
			Assert.AreEqual(SftpFailureReason.ConnectionLost, later.Reason);
			Assert.IsLessThan(2_000, watch.ElapsedMilliseconds);
		}
		finally
		{
			await server.Sshd.ResumeServerAsync();
		}

		CollectionAssert.AreEqual(oldContent, SftpServer.Sha256(server.Path("target.bin")), "the old file is as it was");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_cancel_during_an_upload_that_is_stuck_returns_within_the_grace_period_and_gives_up_the_connection()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "big.bin");
		SftpServer.WriteRandomFile(source, 96 * MiB, seed: 44);

		// The default timeout: it is the cancel that ends this, not the stall limit.
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		session.CancelGracePeriod = TimeSpan.FromSeconds(1.5);
		session.DisposeTimeout = TimeSpan.FromSeconds(3);
		using CancellationTokenSource cancel = new();
		ServerFreezer freezer = new(server, 2 * MiB);

		try
		{
			Task<SftpEntry> upload = session.UploadFileAsync(source, server.Remote("big.bin"), progress: freezer, cancellationToken: cancel.Token);

			await freezer.Frozen;

			// By now the upload has run into the frozen server and is stuck in a socket send.
			await Task.Delay(500, TestContext.CancellationToken);
			Assert.IsFalse(upload.IsCompleted);

			Stopwatch watch = Stopwatch.StartNew();
			await cancel.CancelAsync();
			await Assert.ThrowsAsync<OperationCanceledException>(() => upload);

			Assert.IsLessThan(10_000, watch.ElapsedMilliseconds, "the cancel was not left waiting for the network");
			Assert.AreEqual(SftpSessionState.Faulted, session.State);
		}
		finally
		{
			await server.Sshd.ResumeServerAsync();
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Closing_a_session_whose_connection_is_stuck_does_not_wait_for_the_network()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "big.bin");
		SftpServer.WriteRandomFile(source, 96 * MiB, seed: 45);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		session.CancelGracePeriod = TimeSpan.FromSeconds(1);
		session.DisposeTimeout = TimeSpan.FromSeconds(2);
		ServerFreezer freezer = new(server, 2 * MiB);

		try
		{
			Task<SftpEntry> upload = session.UploadFileAsync(source, server.Remote("big.bin"), progress: freezer, cancellationToken: TestContext.CancellationToken);

			await freezer.Frozen;
			await Task.Delay(500, TestContext.CancellationToken);

			Stopwatch watch = Stopwatch.StartNew();
			await session.DisposeAsync();

			Assert.IsLessThan(8_000, watch.ElapsedMilliseconds, "closing waited for the dispose timeout at most, not for the operating system");
			Assert.AreEqual(SftpSessionState.Closed, session.State);

			// The transfer that was running learns that its session was closed (not that the server failed).
			await Assert.ThrowsAsync<ObjectDisposedException>(() => upload);
			Assert.IsLessThan(15_000, watch.ElapsedMilliseconds);
		}
		finally
		{
			await server.Sshd.ResumeServerAsync();
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Every_kind_of_call_returns_at_once_when_it_is_canceled_although_the_server_does_not_answer()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "src");
		await File.WriteAllTextAsync(source, "x", TestContext.CancellationToken);

		foreach (string name in new[] { "a.txt", "b.txt", "c.txt", "d.txt", "e.txt" })
			await File.WriteAllTextAsync(server.Path(name), "x", TestContext.CancellationToken);

		Directory.CreateDirectory(server.Path("folder"));

		// The default timeout of a minute: these calls can only end by their cancellation.
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		session.DisposeTimeout = TimeSpan.FromSeconds(3);

		(string Name, Func<CancellationToken, Task> Call)[] calls =
		[
			("stat", token => session.StatAsync(server.Remote("a.txt"), token)),
			("exists", token => session.ExistsAsync(server.Remote("a.txt"), token)),
			("list", token => ToListAsync(session.ListAsync(server.Remote("folder"), token))),
			("delete", token => session.DeleteAsync(server.Remote("b.txt"), cancellationToken: token)),
			("rename", token => session.RenameAsync(server.Remote("c.txt"), server.Remote("c2.txt"), cancellationToken: token)),
			("rename over", token => session.RenameAsync(server.Remote("d.txt"), server.Remote("e.txt"), overwrite: true, cancellationToken: token)),
			("mkdir", token => session.CreateDirectoryAsync(server.Remote("made"), cancellationToken: token)),
			("chmod", token => session.SetPermissionsAsync(server.Remote("a.txt"), 0x1A4, token)),
			("touch", token => session.SetModifiedTimeAsync(server.Remote("a.txt"), DateTimeOffset.UtcNow, token)),
			("upload", token => session.UploadFileAsync(source, server.Remote("up.txt"), cancellationToken: token)),
			("download", token => session.DownloadFileAsync(server.Remote("a.txt"), Path.Combine(local.Path, "down"), cancellationToken: token)),
		];

		await server.Sshd.FreezeServerAsync();

		try
		{
			foreach ((string name, Func<CancellationToken, Task> call) in calls)
			{
				using CancellationTokenSource cancel = new(TimeSpan.FromMilliseconds(300));
				Stopwatch watch = Stopwatch.StartNew();

				await Assert.ThrowsAsync<OperationCanceledException>(() => call(cancel.Token), name);

				Assert.IsLessThan(5_000, watch.ElapsedMilliseconds, $"{name} did not return when it was canceled");
			}

			Assert.AreEqual(SftpSessionState.Connected, session.State, "a canceled call is not a fault");
		}
		finally
		{
			await server.Sshd.ResumeServerAsync();
		}

		// The server answers again, including to the requests that were canceled meanwhile: the session works as before.
		Assert.IsTrue(await session.ExistsAsync(server.Remote("a.txt"), TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Other_calls_return_when_they_are_canceled_although_a_stuck_transfer_holds_the_connection()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "big.bin");
		byte[] expected = SftpServer.WriteRandomFile(source, 48 * MiB, seed: 47);
		await File.WriteAllTextAsync(server.Path("a.txt"), "x", TestContext.CancellationToken);
		Directory.CreateDirectory(server.Path("folder"));

		// A stall limit that is not reached here: the transfer is stuck for a few seconds and then goes on.
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken, new SftpOptions { OperationTimeout = TimeSpan.FromSeconds(20) });
		session.DisposeTimeout = TimeSpan.FromSeconds(3);
		ServerFreezer freezer = new(server, 2 * MiB);

		Task<SftpEntry> upload = session.UploadFileAsync(source, server.Remote("big.bin"), progress: freezer, cancellationToken: TestContext.CancellationToken);

		try
		{
			await freezer.Frozen;

			// By now the library is stuck in the upload, and whatever else wants to send on this connection waits behind it.
			await Task.Delay(1_000, TestContext.CancellationToken);
			Assert.IsFalse(upload.IsCompleted);

			(string Name, Func<CancellationToken, Task> Call)[] calls =
			[
				("stat", token => session.StatAsync(server.Remote("a.txt"), token)),
				("list", token => ToListAsync(session.ListAsync(server.Remote("folder"), token))),
				("exists", token => session.ExistsAsync(server.Remote("a.txt"), token)),
				("chmod", token => session.SetPermissionsAsync(server.Remote("a.txt"), 0x1A4, token)),
			];

			foreach ((string name, Func<CancellationToken, Task> call) in calls)
			{
				using CancellationTokenSource cancel = new(TimeSpan.FromMilliseconds(300));
				Stopwatch watch = Stopwatch.StartNew();

				await Assert.ThrowsAsync<OperationCanceledException>(() => call(cancel.Token), name);

				Assert.IsLessThan(5_000, watch.ElapsedMilliseconds, $"{name} did not return when it was canceled");
			}
		}
		finally
		{
			await server.Sshd.ResumeServerAsync();
		}

		// The server answers again before the limit: the transfer was only slow, and it finishes.
		await upload;
		CollectionAssert.AreEqual(expected, SftpServer.Sha256(server.Path("big.bin")));
		Assert.AreEqual(SftpSessionState.Connected, session.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Closing_the_session_releases_a_call_that_waits_for_a_server_that_does_not_answer()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await File.WriteAllTextAsync(server.Path("a.txt"), "x", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		session.DisposeTimeout = TimeSpan.FromSeconds(3);

		await server.Sshd.FreezeServerAsync();

		try
		{
			Task<SftpEntry> waiting = session.StatAsync(server.Remote("a.txt"), TestContext.CancellationToken);
			await Task.Delay(300, TestContext.CancellationToken);
			Assert.IsFalse(waiting.IsCompleted);

			Stopwatch watch = Stopwatch.StartNew();
			await session.DisposeAsync();

			await Assert.ThrowsAsync<ObjectDisposedException>(() => waiting);
			Assert.IsLessThan(10_000, watch.ElapsedMilliseconds);
		}
		finally
		{
			await server.Sshd.ResumeServerAsync();
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_call_that_waits_for_the_server_is_released_when_the_connection_is_reported_lost()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await File.WriteAllTextAsync(server.Path("a.txt"), "x", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		session.DisposeTimeout = TimeSpan.FromSeconds(3);

		await server.Sshd.FreezeServerAsync();

		try
		{
			Task<SftpEntry> waiting = session.StatAsync(server.Remote("a.txt"), TestContext.CancellationToken);
			await Task.Delay(300, TestContext.CancellationToken);
			Assert.IsFalse(waiting.IsCompleted);

			Stopwatch watch = Stopwatch.StartNew();
			session.OnConnectionLost(new SshConnectionException("the network is gone"));

			SftpOperationException failure = await Assert.ThrowsAsync<SftpOperationException>(() => waiting);

			Assert.AreEqual(SftpFailureReason.ConnectionLost, failure.Reason);
			Assert.IsLessThan(5_000, watch.ElapsedMilliseconds, "it did not wait for an answer that cannot come");
		}
		finally
		{
			await server.Sshd.ResumeServerAsync();
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_connection_that_was_given_up_is_closed_as_soon_as_the_server_answers_again()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		string source = Path.Combine(local.Path, "big.bin");
		SftpServer.WriteRandomFile(source, 96 * MiB, seed: 46);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken, new SftpOptions { OperationTimeout = TimeSpan.FromSeconds(3) });
		session.DisposeTimeout = TimeSpan.FromSeconds(3);
		ServerFreezer freezer = new(server, 2 * MiB);

		try
		{
			await Assert.ThrowsAsync<SftpOperationException>(() => session.UploadFileAsync(source, server.Remote("big.bin"), progress: freezer, cancellationToken: TestContext.CancellationToken));
			await freezer.Frozen;

			Assert.AreEqual(SftpSessionState.Faulted, session.State);
			Assert.IsGreaterThan(0, await server.Sshd.CountConnectionsAsync(), "the connection is still there: SSH.NET is stuck inside it");
		}
		finally
		{
			await server.Sshd.ResumeServerAsync();
		}

		// Nobody calls anything on the session any more, and nothing is closing it: the teardown that the give-up started ends the connection by itself.
		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(30));

		while (await server.Sshd.CountConnectionsAsync() != 0)
			await Task.Delay(100, timeout.Token);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_listing_that_is_canceled_returns_at_once_and_the_session_lists_again_when_the_server_answers()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		Directory.CreateDirectory(server.Path("folder"));

		for (int i = 0; i < 50; i++)
			await File.WriteAllTextAsync(server.Path($"folder/{i}.txt"), "x", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		session.DisposeTimeout = TimeSpan.FromSeconds(3);

		// A listing that is stopped half way through, as when the user leaves the folder.
		int seen = 0;

		await foreach (SftpEntry entry in session.ListAsync(server.Remote("folder"), TestContext.CancellationToken))
		{
			Assert.IsNotNull(entry);

			if (++seen == 10)
				break;
		}

		await server.Sshd.FreezeServerAsync();

		try
		{
			using CancellationTokenSource cancel = new(TimeSpan.FromMilliseconds(300));
			Stopwatch watch = Stopwatch.StartNew();

			await Assert.ThrowsAsync<OperationCanceledException>(() => ToListAsync(session.ListAsync(server.Remote("folder"), cancel.Token)));

			Assert.IsLessThan(5_000, watch.ElapsedMilliseconds);
		}
		finally
		{
			await server.Sshd.ResumeServerAsync();
		}

		Assert.HasCount(50, await ToListAsync(session.ListAsync(server.Remote("folder"), TestContext.CancellationToken)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_listing_that_is_canceled_or_abandoned_closes_its_folder_in_the_server_even_when_the_server_answers_late()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		Directory.CreateDirectory(server.Path("folder"));

		// Enough names for several batches: the listing is still open on the server when the caller stops.
		for (int i = 0; i < 3000; i++)
			await File.WriteAllTextAsync(server.Path($"folder/a-rather-long-file-name-so-that-batches-are-full-{i}.txt"), "x", TestContext.CancellationToken);

		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		session.DisposeTimeout = TimeSpan.FromSeconds(3);

		if (await server.Sshd.GetOpenFilesOfConnectionsAsync() is null)
			Assert.Inconclusive("lsof is not installed or cannot see every process of the connections (set FILENQ_TEST_LSOF_SUDO=1 where sudo needs no password), so what the server has open cannot be looked at.");

		for (int attempt = 0; attempt < 3; attempt++)
		{
			// Canceled half way through.
			using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
			int seen = 0;

			await Assert.ThrowsAsync<OperationCanceledException>(async () =>
			{
				await foreach (SftpEntry entry in session.ListAsync(server.Remote("folder"), cancel.Token))
				{
					Assert.IsNotNull(entry);

					if (++seen == 20)
						await cancel.CancelAsync();
				}
			});

			// Left half way through, without a cancellation.
			seen = 0;

			await foreach (SftpEntry entry in session.ListAsync(server.Remote("folder"), TestContext.CancellationToken))
			{
				Assert.IsNotNull(entry);

				if (++seen == 20)
					break;
			}
		}

		// And one that is canceled while the server does not answer: its folder is closed when the server does.
		await server.Sshd.FreezeServerAsync();

		try
		{
			using CancellationTokenSource cancel = new(TimeSpan.FromMilliseconds(300));

			await Assert.ThrowsAsync<OperationCanceledException>(() => ToListAsync(session.ListAsync(server.Remote("folder"), cancel.Token)));
		}
		finally
		{
			await server.Sshd.ResumeServerAsync();
		}

		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(30));

		while (true)
		{
			IReadOnlyList<string> open = (await server.Sshd.GetOpenFilesOfConnectionsAsync())!;

			if (!open.Any(static name => name.EndsWith("/folder", StringComparison.Ordinal)))
				break;

			await Task.Delay(100, timeout.Token);
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_subscriber_of_Faulted_that_throws_neither_ends_the_process_nor_hides_the_fault_from_the_others()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		CapturingLogger logger = new();
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken, logger: logger, keepAlive: TimeSpan.FromSeconds(1));

		TaskCompletionSource<SftpSessionFaultedEventArgs> seen = new(TaskCreationOptions.RunContinuationsAsynchronously);
		session.Faulted += static (_, _) => throw new InvalidOperationException("a subscriber with a bug and a secret-looking message");
		session.Faulted += (_, e) => seen.TrySetResult(e);

		await server.Sshd.KillServerAsync();

		SftpSessionFaultedEventArgs fault = await seen.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.CancellationToken);

		Assert.AreEqual(SftpFailureReason.ConnectionLost, fault.Exception.Reason);
		Assert.AreEqual(SftpSessionState.Faulted, session.State);

		(LogLevel level, string text) = logger.Entries.Single(static e => e.Level is LogLevel.Error);
		Assert.Contains("InvalidOperationException", text, StringComparison.Ordinal);
		Assert.DoesNotContain("secret-looking", text, StringComparison.Ordinal, "only the type of what a subscriber threw is logged");
		Assert.AreEqual(LogLevel.Error, level);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_lost_connection_is_reported_once_however_many_times_and_from_wherever_it_is_noticed()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		int raised = 0;
		session.Faulted += (_, _) => Interlocked.Increment(ref raised);

		session.OnConnectionLost(new SocketException());
		session.OnConnectionLost(new SshConnectionException("again"));

		await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => session.OnConnectionLost(new SocketException()), TestContext.CancellationToken)));

		Assert.AreEqual(1, raised);
		Assert.AreEqual(SftpSessionState.Faulted, session.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_connection_that_is_reported_lost_after_the_session_was_closed_changes_nothing()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		int raised = 0;
		session.Faulted += (_, _) => Interlocked.Increment(ref raised);

		await session.DisposeAsync();
		session.OnConnectionLost(new SocketException());

		Assert.AreEqual(SftpSessionState.Closed, session.State, "closing it was the caller's decision: it does not become a fault afterwards");
		Assert.AreEqual(0, raised);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_host_that_is_not_trusted_yet_is_refused_before_any_login()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync(trustHostKey: false));

		SshHostKeyVerificationException refused = await Assert.ThrowsAsync<SshHostKeyVerificationException>(
			() => server.ConnectAsync(TestContext.CancellationToken));

		Assert.AreEqual(HostKeyTrust.UnknownHost, refused.Verdict.Trust);
		Assert.AreEqual(server.Sshd.HostKey.FingerprintSha256, refused.Verdict.Presented.FingerprintSha256, "the caller can show the fingerprint and ask the user");

		// After the user's approval it works, and only then.
		await server.TrustHostKeyAsync(TestContext.CancellationToken);
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		Assert.AreEqual(SftpSessionState.Connected, session.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_host_whose_key_has_changed_is_refused()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync(trustHostKey: false));
		await using SftpServer impostor = await Integration.RequireAsync(() => SftpServer.StartAsync(trustHostKey: false));

		// The key that was trusted for this address belongs to another server.
		await server.HostKeys.AddAsync(new TrustedHostKey(new HostEndpoint("127.0.0.1", server.Sshd.Port), impostor.Sshd.HostKey, DateTimeOffset.UtcNow), TestContext.CancellationToken);

		SshHostKeyVerificationException refused = await Assert.ThrowsAsync<SshHostKeyVerificationException>(
			() => server.ConnectAsync(TestContext.CancellationToken));

		Assert.AreEqual(HostKeyTrust.KeyChanged, refused.Verdict.Trust);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_without_the_sftp_subsystem_fails_to_connect_with_a_clear_error_and_leaks_nothing()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync(new SshdFixtureOptions { EnableSftp = false }));

		SshConnectionFailedException failure = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => server.ConnectAsync(TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.ConnectionFailed, failure.Reason, failure.ToString());
		Assert.DoesNotContain("password", failure.Message, StringComparison.OrdinalIgnoreCase);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_speaks_only_old_algorithms_is_usable_for_files_with_the_opt_ins_and_refused_without()
	{
		SshdFixtureOptions appliance = new()
		{
			EnableSftp = true,
			HostKeyType = SshKeyType.Rsa,
			KexAlgorithms = "diffie-hellman-group14-sha1",
			HostKeyAlgorithms = "ssh-rsa",
			Ciphers = "aes128-cbc",
			Macs = "hmac-sha1",
		};

		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync(appliance));
		using TempDirectory local = new("filenq-local");
		byte[] expected = SftpServer.WriteRandomFile(server.Path("data.bin"), MiB + 3, seed: 41);

		SshConnectionFailedException refused = await Assert.ThrowsAsync<SshConnectionFailedException>(
			() => server.ConnectAsync(TestContext.CancellationToken));

		Assert.AreEqual(SshConnectionFailureReason.NoCommonAlgorithm, refused.Reason);

		SshLegacyAlgorithms all = SshLegacyAlgorithms.DiffieHellmanSha1 | SshLegacyAlgorithms.RsaSha1HostKey | SshLegacyAlgorithms.CbcCiphers | SshLegacyAlgorithms.HmacSha1;
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken, legacy: all);

		Assert.AreEqual(all, session.Negotiated.LegacyFlagsInUse, "the session says which old algorithms it had to use, for a warning in the UI");

		List<SftpEntry> listed = await ToListAsync(session.ListAsync(server.Remote(""), TestContext.CancellationToken));
		Assert.AreEqual("data.bin", listed.Single().Name);

		string target = Path.Combine(local.Path, "data.bin");
		await session.DownloadFileAsync(server.Remote("data.bin"), target, cancellationToken: TestContext.CancellationToken);
		CollectionAssert.AreEqual(expected, SftpServer.Sha256(target));

		await session.UploadFileAsync(target, server.Remote("again.bin"), cancellationToken: TestContext.CancellationToken);
		CollectionAssert.AreEqual(expected, SftpServer.Sha256(server.Path("again.bin")));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task No_log_message_at_any_level_contains_a_path_or_a_file_name_and_none_above_debug_could()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		using TempDirectory local = new("filenq-local");
		CapturingLogger logger = new();

		const string secretName = "SECRET-CLIENT-NAME-4711";
		string source = Path.Combine(local.Path, secretName);
		await File.WriteAllTextAsync(source, "payload", TestContext.CancellationToken);

		await using (SftpSession session = await server.ConnectAsync(TestContext.CancellationToken, logger: logger))
		{
			await session.UploadFileAsync(source, server.Remote(secretName), cancellationToken: TestContext.CancellationToken);
			await ToListAsync(session.ListAsync(server.Remote(""), TestContext.CancellationToken));
			await session.DownloadFileAsync(server.Remote(secretName), Path.Combine(local.Path, "copy"), cancellationToken: TestContext.CancellationToken);
			await session.RenameAsync(server.Remote(secretName), server.Remote(secretName + "-renamed"), cancellationToken: TestContext.CancellationToken);
			await session.DeleteAsync(server.Remote(secretName + "-renamed"), cancellationToken: TestContext.CancellationToken);

			// Failures log too, and must not carry the path either.
			await Assert.ThrowsAsync<SftpOperationException>(() => session.StatAsync(server.Remote(secretName + "-missing"), TestContext.CancellationToken));
			await Assert.ThrowsAsync<SftpOperationException>(() => session.DeleteAsync(server.Remote(secretName + "-missing"), cancellationToken: TestContext.CancellationToken));
		}

		Assert.IsNotEmpty(logger.Entries, "something is logged");

		foreach ((Microsoft.Extensions.Logging.LogLevel level, string text) in logger.Entries)
		{
			Assert.DoesNotContain(secretName, text, StringComparison.Ordinal, $"[{level}] {text}");
			Assert.DoesNotContain(server.Root, text, StringComparison.Ordinal, $"[{level}] {text}");
			Assert.DoesNotContain(local.Path, text, StringComparison.Ordinal, $"[{level}] {text}");
			Assert.DoesNotContain(server.Sshd.AuthorizedClientKeyPath, text, StringComparison.Ordinal, $"[{level}] {text}");
		}
	}
}
