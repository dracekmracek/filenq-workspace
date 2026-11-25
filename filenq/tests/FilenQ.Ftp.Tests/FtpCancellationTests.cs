// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using FilenQ.TestSupport;
using Microsoft.Extensions.Logging;
using static FilenQ.Ftp.Tests.FtpTestHelpers;

namespace FilenQ.Ftp.Tests;

/// <summary>
/// What a call that is canceled leaves behind, and what ends a request that nobody waits for. The client library reads a whole listing before it hands out the first entry, so the limit of entries does not
/// stop a server that never ends a listing: what does is the caller (canceling lets the caller go at once), the time limit of the operations (the request is given that much time to end, then the session
/// ends) and closing the session. The server is <see cref="FakeFtpServer"/>, which can be told to go on for ever.
/// </summary>
[TestClass]
public sealed class FtpCancellationTests
{
	private static readonly TimeSpan s_patience = TimeSpan.FromSeconds(30);

	/// <summary>One second of silence is a lost connection; a request that was given up has one second and the grace of the session (2 s) to end.</summary>
	private static readonly FtpOptions s_shortLimit = new() { KeepAliveInterval = TimeSpan.Zero, OperationTimeout = TimeSpan.FromSeconds(1) };

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	/// <summary>Makes every listing of the server one that never ends. The task ends when the client closes the data connection, which is how the server notices that nobody reads any more.</summary>
	private static Task ServeEndlessListings(FakeFtpServer server)
	{
		TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

		server.AdvertiseMachineListing = false;
		server.OnList = async transfer =>
		{
			try
			{
				for (long i = 0; ; i++)
					await transfer.Data.WriteAsync(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"-rw-r--r-- 1 user group 1 Jan  2  2020 file{i}\r\n")), transfer.Token).ConfigureAwait(false);
			}
			catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
			{
				closed.TrySetResult();

				throw;
			}
		};

		return closed.Task;
	}

	private static string[] Sent(FakeFtpServer server, string command)
		=> [.. server.Commands.Where(line => line == command || line.StartsWith(command + " ", StringComparison.Ordinal))];

	// ------------------------------------------------------------------ a request that nobody waits for

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_listing_that_never_ends_lets_the_caller_go_at_once_and_ends_the_session_at_the_time_limit()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		Task dataConnectionClosed = ServeEndlessListings(server);
		CapturingLogger log = new();
		await using FtpSession session = await server.ConnectAsync(Token, s_shortLimit, log);

		ConcurrentQueue<(TimeSpan At, FtpOperationException Failure)> faults = new();
		Stopwatch sinceCancel = new();
		session.Faulted += (_, e) => faults.Enqueue((sinceCancel.Elapsed, e.Exception));

		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
		Task listing = session.ListAsync("/endless", cancel.Token).ReadAsync(cancel.Token);

		await WaitUntilAsync(() => Sent(server, "LIST").Length is 1, s_patience, "the listing to have begun", Token);
		await Task.Delay(300, Token);

		Assert.IsFalse(listing.IsCompleted, "The listing of a server that never stops sending has ended.");

		sinceCancel.Start();
		cancel.Cancel();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => listing).WaitAsync(TimeSpan.FromSeconds(1), Token);
		Assert.AreEqual(FtpSessionState.Connected, session.State, "The request was not given the time to end.");

		await dataConnectionClosed.WaitAsync(s_patience, Token);
		await WaitUntilAsync(() => session.State is FtpSessionState.Faulted, s_patience, "the session to end", Token);

		// Whoever ended the session, the connection is shut down at once and not when the caller gets round to closing the session.
		await server.ControlClosed.WaitAsync(s_patience, Token);

		Assert.HasCount(1, faults);

		(TimeSpan at, FtpOperationException failure) = faults.Single();

		Assert.AreEqual(FtpFailureReason.OperationTimedOut, failure.Reason, failure.ToString());
		Assert.IsGreaterThanOrEqualTo(TimeSpan.FromSeconds(2.5), at, "The session ended before the request had its time (the time limit of the operations and the grace).");
		Assert.IsLessThan(TimeSpan.FromSeconds(15), at, "The request that was given up was not ended in time.");
		Assert.IsTrue(log.Entries.Any(static e => e.Level is LogLevel.Warning && e.Text.Contains("had given up", StringComparison.Ordinal)), "The ending of the request was not logged: " + string.Join(" | ", log.Messages));

		FtpOperationException later = await Assert.ThrowsAsync<FtpOperationException>(() => session.StatAsync("/", Token));

		Assert.AreEqual(FtpFailureReason.ConnectionLost, later.Reason);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_request_that_ends_in_time_after_the_caller_gave_it_up_leaves_the_session_alone()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		server.AdvertiseMachineListing = false;
		server.OnList = async transfer =>
		{
			// Data keeps coming (never one second of silence), and the listing ends after about two seconds.
			int lines = transfer.Path.EndsWith("/slow", StringComparison.Ordinal) ? 4 : 1;

			for (int i = 0; i < lines; i++)
			{
				await transfer.Data.WriteAsync(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"-rw-r--r-- 1 user group 1 Jan  2  2020 file{i}\r\n")), transfer.Token).ConfigureAwait(false);

				if (lines > 1)
					await Task.Delay(500, transfer.Token).ConfigureAwait(false);
			}
		};
		await using FtpSession session = await server.ConnectAsync(Token, s_shortLimit);

		ConcurrentQueue<FtpOperationException> faults = new();
		session.Faulted += (_, e) => faults.Enqueue(e.Exception);

		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
		Task listing = session.ListAsync("/slow", cancel.Token).ReadAsync(cancel.Token);

		await WaitUntilAsync(() => Sent(server, "LIST").Length is 1, s_patience, "the listing to have begun", Token);

		cancel.Cancel();
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => listing);

		// Past the time that the request had (3 s), the session is still there, and it can be used as soon as the request has ended.
		await Task.Delay(TimeSpan.FromSeconds(3.5), Token);

		Assert.AreEqual(FtpSessionState.Connected, session.State);
		Assert.IsEmpty(faults);
		CollectionAssert.AreEqual(new[] { "file0" }, Names(await session.ListAsync("/quick", Token).ReadAsync(Token)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_call_that_the_caller_cancels_while_it_waits_for_its_turn_leaves_the_session_alone()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

		server.AdvertiseMachineListing = false;
		server.OnList = async transfer =>
		{
			await release.Task.WaitAsync(transfer.Token).ConfigureAwait(false);
			await transfer.Data.WriteAsync(Encoding.UTF8.GetBytes("-rw-r--r-- 1 user group 1 Jan  2  2020 file0\r\n"), transfer.Token).ConfigureAwait(false);
		};
		await using FtpSession session = await server.ConnectAsync(Token, s_shortLimit);

		Task<List<FtpEntry>> first = session.ListAsync("/", Token).ReadAsync(Token);

		await WaitUntilAsync(() => Sent(server, "LIST").Length is 1, s_patience, "the first listing to have begun", Token);

		// The second call is behind the first, which holds the connection: nothing of it was sent, so there is nothing to wait for and nothing to end.
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
		Task second = session.CreateDirectoryAsync("/never", cancellationToken: cancel.Token);

		await cancel.CancelAsync();
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => second);

		// A session that was ended for it would show before the first request is over.
		await Task.Delay(500, Token);

		Assert.AreEqual(FtpSessionState.Connected, session.State, "A call that had not begun ended the session when it was canceled.");

		release.SetResult();

		CollectionAssert.AreEqual(new[] { "file0" }, Names(await first.WaitAsync(s_patience, Token)));
		Assert.IsEmpty(Sent(server, "MKD"), "A request that was canceled before it began was sent.");
		CollectionAssert.AreEqual(new[] { "file0" }, Names(await session.ListAsync("/", Token).ReadAsync(Token)));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_call_that_waits_for_its_turn_while_the_session_ends_is_let_go_and_is_never_sent()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		await using TcpRecordingProxy proxy = new(server.Port);

		// The server says nothing on the data connection, so the first listing is given up after the second of silence that the session allows.
		server.AdvertiseMachineListing = false;
		server.OnList = transfer => Task.Delay(Timeout.Infinite, transfer.Token);
		await using FtpSession session = await server.ConnectAsync(Token, s_shortLimit, port: proxy.Port);

		Task first = session.ListAsync("/", Token).ReadAsync(Token);

		await WaitUntilAsync(() => Sent(server, "LIST").Length is 1, s_patience, "the first listing to have begun", Token);

		// The second call is behind the first, which holds the connection.
		Task second = session.CreateDirectoryAsync("/never", cancellationToken: Token);

		FtpOperationException letGo = await Assert.ThrowsAsync<FtpOperationException>(() => second).WaitAsync(s_patience, Token);

		Assert.AreEqual(FtpFailureReason.ConnectionLost, letGo.Reason);
		_ = await Assert.ThrowsAsync<FtpOperationException>(() => first).WaitAsync(s_patience, Token);

		// What the second call does when its turn comes is for nobody to see but the server; the proxy sees what the client sends even when the server does not read it.
		await Task.Delay(1_000, Token);

		Assert.DoesNotContain("MKD", proxy.ClientText, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Closing_the_session_ends_a_listing_that_never_ends_and_the_data_connection_with_it()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		Task dataConnectionClosed = ServeEndlessListings(server);
		FtpSession session = await server.ConnectAsync(Token, s_shortLimit);

		Task listing = session.ListAsync("/endless", Token).ReadAsync(Token);

		await WaitUntilAsync(() => Sent(server, "LIST").Length is 1, s_patience, "the listing to have begun", Token);
		await Task.Delay(300, Token);

		await session.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(15), Token);

		_ = await Assert.ThrowsAsync<ObjectDisposedException>(() => listing).WaitAsync(TimeSpan.FromSeconds(5), Token);
		await dataConnectionClosed.WaitAsync(TimeSpan.FromSeconds(10), Token);
	}

	// ------------------------------------------------------------------ a request of many steps

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_recursive_delete_that_the_caller_cancels_stops_with_the_entry_that_is_being_removed()
	{
		const int Files = 40;

		await using FakeFtpServer server = FakeFtpServer.Start();
		server.AdvertiseMachineListing = false;
		server.OnList = async transfer =>
		{
			string text = transfer.Path.EndsWith("/tree", StringComparison.Ordinal)
				? string.Concat(Enumerable.Range(0, Files).Select(static i => string.Create(CultureInfo.InvariantCulture, $"-rw-r--r-- 1 user group 1 Jan  2  2020 f{i:D2}.txt\r\n")))
				: "drwxr-xr-x 1 user group 0 Jan  2  2020 tree\r\n";

			await transfer.Data.WriteAsync(Encoding.UTF8.GetBytes(text), transfer.Token).ConfigureAwait(false);
		};
		server.OnDelete = _ => Task.Delay(100, Token);

		for (int i = 0; i < Files; i++)
			server.Add(string.Create(CultureInfo.InvariantCulture, $"/tree/f{i:D2}.txt"), [1]);

		await using FtpSession session = await server.ConnectAsync(Token, FtpTestServer.QuietOptions);

		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
		Task delete = session.DeleteAsync("/tree", recursive: true, cancel.Token);

		await WaitUntilAsync(() => Sent(server, "DELE").Length >= 3, s_patience, "the third file to be removed", Token);

		cancel.Cancel();
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => delete).WaitAsync(TimeSpan.FromSeconds(1), Token);

		// The entry that was being removed is removed; of the others, which would be fifteen more in the time that the test waits, none (a few are allowed for a machine that is slow to notice).
		await Task.Delay(TimeSpan.FromSeconds(1.5), Token);

		string[] removed = Sent(server, "DELE");

		Assert.IsLessThanOrEqualTo(5, removed.Length, string.Join(" | ", removed));
		Assert.IsEmpty(Sent(server, "RMD"), "The folder was removed although the delete was canceled.");
		Assert.AreEqual(FtpSessionState.Connected, session.State);

		// A command that had been left unfinished would leave its reply to be read by this one.
		Assert.AreEqual("tree", (await session.StatAsync("/tree", Token)).Name);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_recursive_delete_that_the_caller_cancels_does_not_go_on_to_the_next_folder()
	{
		const int Folders = 40;

		await using FakeFtpServer server = FakeFtpServer.Start();
		server.AdvertiseMachineListing = false;
		server.OnList = async transfer =>
		{
			// Folders without content: what is left to do after each is its removal.
			string text = transfer.Path.EndsWith("/tree", StringComparison.Ordinal)
				? string.Concat(Enumerable.Range(0, Folders).Select(static i => string.Create(CultureInfo.InvariantCulture, $"drwxr-xr-x 1 user group 0 Jan  2  2020 d{i:D2}\r\n")))
				: transfer.Path.Contains("/tree/", StringComparison.Ordinal) ? string.Empty : "drwxr-xr-x 1 user group 0 Jan  2  2020 tree\r\n";

			await transfer.Data.WriteAsync(Encoding.UTF8.GetBytes(text), transfer.Token).ConfigureAwait(false);
		};
		server.OnRemoveDirectory = _ => Task.Delay(100, Token);
		await using FtpSession session = await server.ConnectAsync(Token, FtpTestServer.QuietOptions);

		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
		Task delete = session.DeleteAsync("/tree", recursive: true, cancel.Token);

		await WaitUntilAsync(() => Sent(server, "RMD").Length >= 3, s_patience, "the third folder to be removed", Token);

		cancel.Cancel();
		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => delete).WaitAsync(TimeSpan.FromSeconds(1), Token);

		// The folder that was being removed is removed; of the others, which would be fifteen more in the time that the test waits, none (a few are allowed for a machine that is slow to notice).
		await Task.Delay(TimeSpan.FromSeconds(1.5), Token);

		string[] removed = Sent(server, "RMD");

		Assert.IsLessThanOrEqualTo(5, removed.Length, string.Join(" | ", removed));
		CollectionAssert.DoesNotContain(removed, "RMD /tree", "The folder itself was removed although the delete was canceled.");
		Assert.AreEqual(FtpSessionState.Connected, session.State);

		// A command that had been left unfinished would leave its reply to be read by this one.
		Assert.AreEqual("tree", (await session.StatAsync("/tree", Token)).Name);
	}

	// ------------------------------------------------------------------ a canceled upload and a session that is closed at once

	/// <summary>Makes the server take what an upload sends slowly (16 KiB every 5 ms), so that the caller has time to cancel. The task ends when the first data has arrived.</summary>
	private Task ServeSlowUploads(FakeFtpServer server)
	{
		TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);

		server.OnStor = async transfer =>
		{
			byte[] buffer = new byte[16 * 1024];

			while (await transfer.Data.ReadAsync(buffer, transfer.Token).ConfigureAwait(false) > 0)
			{
				started.TrySetResult();
				await Task.Delay(5, Token).ConfigureAwait(false);
			}
		};

		return started.Task;
	}

	/// <summary>Cancels an upload that has started, and returns when the call has ended with the cancellation.</summary>
	private async Task CancelAnUploadAsync(FtpSession session, Task started, string localFile)
	{
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);

		Task<FtpEntry> upload = session.UploadFileAsync(localFile, "/big.bin", cancellationToken: cancel.Token);

		await started.WaitAsync(s_patience, Token);
		await cancel.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => upload);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Closing_the_session_right_after_a_canceled_upload_waits_for_the_removal_of_its_temporary_file()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		using TempDirectory local = new("filenq-ftp-local");
		await File.WriteAllBytesAsync(local.Combine("big.bin"), new byte[8 * 1024 * 1024], Token);
		Task started = ServeSlowUploads(server);
		TaskCompletionSource removed = new(TaskCreationOptions.RunContinuationsAsynchronously);
		server.OnDelete = async _ =>
		{
			await Task.Delay(500, Token).ConfigureAwait(false);
			removed.TrySetResult();
		};
		FtpSession session = await server.ConnectAsync(Token, FtpTestServer.QuietOptions);

		await CancelAnUploadAsync(session, started, local.Combine("big.bin"));

		// The caller is let go at once; the removal is on its way, and the server takes half a second for it.
		await session.DisposeAsync();

		string[] deletes = Sent(server, "DELE");

		Assert.HasCount(1, deletes, string.Join(" | ", deletes));
		Assert.StartsWith("DELE /.filenq-", deletes[0], StringComparison.Ordinal);
		Assert.EndsWith(".tmp", deletes[0], StringComparison.Ordinal);
		Assert.IsTrue(removed.Task.IsCompleted, "The session was closed before the temporary file was removed.");
		Assert.AreEqual(FtpSessionState.Closed, session.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Closing_the_session_waits_for_the_removal_of_the_temporary_file_for_no_longer_than_the_grace()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		using TempDirectory local = new("filenq-ftp-local");
		await File.WriteAllBytesAsync(local.Combine("big.bin"), new byte[8 * 1024 * 1024], Token);
		Task started = ServeSlowUploads(server);
		server.OnDelete = _ => Task.Delay(TimeSpan.FromSeconds(60), Token);
		FtpSession session = await server.ConnectAsync(Token, FtpTestServer.QuietOptions);
		session.WindDownGrace = TimeSpan.FromMilliseconds(400);
		session.DisposeTimeout = TimeSpan.FromMilliseconds(500);

		await CancelAnUploadAsync(session, started, local.Combine("big.bin"));

		Stopwatch watch = Stopwatch.StartNew();
		await session.DisposeAsync();
		watch.Stop();

		Assert.HasCount(1, Sent(server, "DELE"), "The removal was not even tried.");
		Assert.IsGreaterThanOrEqualTo(300L, watch.ElapsedMilliseconds, "The session was closed without giving the removal its moment.");
		Assert.IsLessThan(10_000L, watch.ElapsedMilliseconds, "The session waited for a removal that does not end.");
		Assert.AreEqual(FtpSessionState.Closed, session.State);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Closing_a_session_whose_upload_was_not_canceled_does_not_wait_for_anything()
	{
		await using FakeFtpServer server = FakeFtpServer.Start();
		FtpSession session = await server.ConnectAsync(Token, FtpTestServer.QuietOptions);
		session.WindDownGrace = TimeSpan.FromSeconds(30);

		Stopwatch watch = Stopwatch.StartNew();
		await session.DisposeAsync();

		Assert.IsLessThan(5_000L, watch.ElapsedMilliseconds);
		Assert.AreEqual(FtpSessionState.Closed, session.State);
	}
}
