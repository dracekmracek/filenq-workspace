// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;
using static FilenQ.Sftp.Tests.SftpTestHelpers;

namespace FilenQ.Sftp.Tests;

/// <summary>
/// How a listing reaches its reader: read ahead on the pool by a bounded amount, never by the reader's own thread, and in the order the library delivered
/// it up to the failure that ended it. The library's steps are replaced after the session was opened against a real server, because a real server cannot be
/// made to block or to fail at an exact entry.
/// </summary>
[TestClass]
public sealed class SftpListingTests
{
	public TestContext TestContext { get; set; } = null!;

	/// <summary>The attributes object of a real file: the library offers no way to make one, and a fake entry needs it.</summary>
	private static async Task<SftpFileAttributes> RealAttributesAsync(SftpServer server, SftpSession session, CancellationToken cancellationToken)
	{
		await File.WriteAllTextAsync(server.Path("real.txt"), "x", cancellationToken);

		return session.RawClient.Get(server.Remote("real.txt")).Attributes;
	}

	private static async IAsyncEnumerable<ISftpFile> Many(string directory, SftpFileAttributes attributes, int count, Action pulled)
	{
		List<string> deleted = [];

		for (int i = 0; i < count; i++)
		{
			await Task.Yield();
			pulled();

			yield return new FakeSftpFile($"file-{i:D6}", directory, attributes, deleted);
		}
	}

	/// <summary>
	/// A listing with two entries whose steps block the thread that runs them, before they have anything to return: what the library does when it sends under
	/// a lock that something else holds. The first step blocks, or the second.
	/// </summary>
	private static async IAsyncEnumerable<ISftpFile> BlockingStep(string directory, SftpFileAttributes attributes, ManualResetEventSlim release, bool beforeTheFirstEntry)
	{
		List<string> deleted = [];

		if (beforeTheFirstEntry)
			release.Wait();
		else
			await Task.Yield();

		yield return new FakeSftpFile("a", directory, attributes, deleted);

		if (!beforeTheFirstEntry)
			release.Wait();

		yield return new FakeSftpFile("b", directory, attributes, deleted);
	}

	private static async IAsyncEnumerable<ISftpFile> OnlyDots(string directory, SftpFileAttributes attributes, Action pulled)
	{
		List<string> deleted = [];

		while (true)
		{
			await Task.Yield();
			pulled();

			yield return new FakeSftpFile(".", directory, attributes, deleted);
		}
	}

	private static async IAsyncEnumerable<ISftpFile> ThreeThenFailure(string directory, SftpFileAttributes attributes)
	{
		List<string> deleted = [];

		for (int i = 0; i < 3; i++)
		{
			await Task.Yield();

			yield return new FakeSftpFile($"f{i}", directory, attributes, deleted);
		}

		await Task.Yield();

		throw new SshException("the server went away");
	}

	private static async Task<int> WhenStableAsync(Func<int> read, CancellationToken cancellationToken)
	{
		int last = read();
		Stopwatch unchanged = Stopwatch.StartNew();

		while (unchanged.ElapsedMilliseconds < 500)
		{
			await Task.Delay(25, cancellationToken);

			int now = read();

			if (now != last)
			{
				last = now;
				unchanged.Restart();
			}
		}

		return last;
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_listing_is_read_ahead_of_its_reader_by_a_bounded_number_of_entries_only()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		SftpFileAttributes attributes = await RealAttributesAsync(server, session, TestContext.CancellationToken);

		const int Total = 5_000;
		int pulled = 0;
		session.ListingSource = (directory, _) => Many(directory, attributes, Total, () => Interlocked.Increment(ref pulled));

		await using IAsyncEnumerator<SftpEntry> entries = session.ListAsync(server.Remote(""), TestContext.CancellationToken).GetAsyncEnumerator(TestContext.CancellationToken);

		Assert.IsTrue(await entries.MoveNextAsync());

		// The reader stands still. The producer runs as far as the buffer lets it (256 entries, one in its hand, one with the reader) and waits there.
		int ahead = await WhenStableAsync(() => Volatile.Read(ref pulled), TestContext.CancellationToken);

		Assert.IsGreaterThan(200, ahead, "it reads ahead of the reader");
		Assert.IsLessThan(280, ahead, "but only by what the buffer holds, not by the whole folder");

		int read = 1;

		while (await entries.MoveNextAsync())
		{
			Assert.AreEqual($"file-{read:D6}", entries.Current.Name, "in the order the library delivered");
			read++;
		}

		Assert.AreEqual(Total, read);
	}

	[TestMethod]
	[DataRow(true)]
	[DataRow(false)]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_step_of_the_library_that_blocks_before_it_returns_does_not_hold_the_reader(bool blocksBeforeTheFirstEntry)
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		SftpFileAttributes attributes = await RealAttributesAsync(server, session, TestContext.CancellationToken);
		using ManualResetEventSlim release = new();

		try
		{
			session.ListingSource = (directory, _) => BlockingStep(directory, attributes, release, blocksBeforeTheFirstEntry);

			await using IAsyncEnumerator<SftpEntry> entries = session.ListAsync(server.Remote(""), TestContext.CancellationToken).GetAsyncEnumerator(TestContext.CancellationToken);

			if (!blocksBeforeTheFirstEntry)
			{
				Assert.IsTrue(await entries.MoveNextAsync());
				Assert.AreEqual("a", entries.Current.Name);
			}

			// Asking for the next entry is a call on this thread. It must return although the library's step behind it does not.
			Task<ValueTask<bool>> call = Task.Run(entries.MoveNextAsync, TestContext.CancellationToken);
			ValueTask<bool> next = await call.WaitAsync(TimeSpan.FromSeconds(10), TestContext.CancellationToken);

			Assert.IsFalse(next.IsCompleted, "nothing to hand out yet");

			release.Set();

			Assert.IsTrue(await next);
			Assert.AreEqual(blocksBeforeTheFirstEntry ? "a" : "b", entries.Current.Name);

			if (blocksBeforeTheFirstEntry)
			{
				Assert.IsTrue(await entries.MoveNextAsync());
				Assert.AreEqual("b", entries.Current.Name);
			}

			Assert.IsFalse(await entries.MoveNextAsync());
		}
		finally
		{
			release.Set();
		}
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_listing_that_fails_after_some_entries_hands_out_those_entries_first_and_then_the_failure()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		SftpFileAttributes attributes = await RealAttributesAsync(server, session, TestContext.CancellationToken);
		session.ListingSource = (directory, _) => ThreeThenFailure(directory, attributes);

		List<string> names = [];

		await Assert.ThrowsAsync<SftpOperationException>(async () =>
		{
			await foreach (SftpEntry entry in session.ListAsync(server.Remote(""), TestContext.CancellationToken))
				names.Add(entry.Name);
		});

		CollectionAssert.AreEqual(new[] { "f0", "f1", "f2" }, names, "what arrived before the failure is not lost");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_reader_that_leaves_early_lets_the_producer_end_the_library_listing()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		SftpFileAttributes attributes = await RealAttributesAsync(server, session, TestContext.CancellationToken);

		int pulled = 0;
		int disposed = 0;
		session.ListingSource = (directory, _) => new ListingThatTellsWhenEnded(Many(directory, attributes, 100_000, () => Interlocked.Increment(ref pulled)), () => Interlocked.Increment(ref disposed));

		await foreach (SftpEntry entry in session.ListAsync(server.Remote(""), TestContext.CancellationToken))
		{
			Assert.IsNotNull(entry);

			break;
		}

		// The producer ends the library's listing in the background (which is what closes the folder on a real server), and stops reading.
		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(30));

		while (Volatile.Read(ref disposed) is 0)
			await Task.Delay(10, timeout.Token);

		int stopped = await WhenStableAsync(() => Volatile.Read(ref pulled), TestContext.CancellationToken);

		Assert.IsLessThan(400, stopped, "it did not go on reading a folder nobody reads");
		Assert.AreEqual(1, Volatile.Read(ref disposed), "and the listing was ended once");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_listing_that_hands_out_nothing_stops_when_its_reader_gives_up()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		SftpFileAttributes attributes = await RealAttributesAsync(server, session, TestContext.CancellationToken);

		// Nothing but ".": every step is read and dropped, nothing is ever written to the reader, so only the reader's leaving can end it.
		int pulled = 0;
		int disposed = 0;
		session.ListingSource = (directory, _) => new ListingThatTellsWhenEnded(
			OnlyDots(directory, attributes, () => Interlocked.Increment(ref pulled)),
			() => Interlocked.Increment(ref disposed));

		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		Task<List<SftpEntry>> read = ToListAsync(session.ListAsync(server.Remote(""), cancel.Token));

		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(30));

		while (Volatile.Read(ref pulled) < 100)
			await Task.Delay(10, timeout.Token);

		await cancel.CancelAsync();
		await Assert.ThrowsAsync<OperationCanceledException>(() => read);

		while (Volatile.Read(ref disposed) is 0)
			await Task.Delay(10, timeout.Token);

		Assert.AreEqual(1, Volatile.Read(ref disposed), "the listing was ended, once");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	[DataRow(false, DisplayName = "the listing ends")]
	[DataRow(true, DisplayName = "the listing fails")]
	public async Task A_listing_is_over_for_its_reader_while_the_folder_is_still_being_closed_on_the_server(bool fails)
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);
		SftpFileAttributes attributes = await RealAttributesAsync(server, session, TestContext.CancellationToken);

		TaskCompletionSource closeStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource letCloseFinish = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource closeFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);

		session.ListingSource = (directory, _) => new ListingWithClose(
			TwoFiles(directory, attributes),
			fails ? new SftpPermissionDeniedException("denied") : null,
			async () =>
			{
				closeStarted.TrySetResult();
				await letCloseFinish.Task.ConfigureAwait(false);
				closeFinished.TrySetResult();
			});

		try
		{
			// Closing the folder is a request to the server: the reader must not wait for it to be answered, neither for the end nor for the failure.
			Task<List<SftpEntry>> read = ToListAsync(session.ListAsync(server.Remote(""), TestContext.CancellationToken));

			if (fails)
			{
				SftpOperationException failure = await Assert.ThrowsAsync<SftpOperationException>(() => read.WaitAsync(TimeSpan.FromSeconds(30), TestContext.CancellationToken));

				Assert.AreEqual(SftpFailureReason.PermissionDenied, failure.Reason);
			}
			else
			{
				Assert.HasCount(2, await read.WaitAsync(TimeSpan.FromSeconds(30), TestContext.CancellationToken));
			}

			await closeStarted.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.CancellationToken);
			Assert.IsFalse(closeFinished.Task.IsCompleted, "the folder is still being closed");
		}
		finally
		{
			letCloseFinish.TrySetResult();
		}

		await closeFinished.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.CancellationToken);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_folder_that_cannot_be_closed_after_a_listing_is_logged_by_the_type_of_the_error_alone_and_does_not_disturb_the_listing()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		CapturingLogger logger = new();
		await using SftpSession session = await server.ConnectAsync(TestContext.CancellationToken, logger: logger);
		SftpFileAttributes attributes = await RealAttributesAsync(server, session, TestContext.CancellationToken);

		session.ListingSource = (directory, _) => new ListingWithClose(
			TwoFiles(directory, attributes),
			null,
			static () => throw new InvalidOperationException("a message that holds SECRET-FOLDER-NAME"));

		List<SftpEntry> entries = await ToListAsync(session.ListAsync(server.Remote(""), TestContext.CancellationToken));

		Assert.HasCount(2, entries);

		// The folder is closed in the background, after the reader has everything.
		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(30));

		while (!logger.Entries.Any(static e => e.Text.Contains("InvalidOperationException", StringComparison.Ordinal)))
			await Task.Delay(10, timeout.Token);

		(Microsoft.Extensions.Logging.LogLevel level, string text) = logger.Entries.Single(static e => e.Text.Contains("InvalidOperationException", StringComparison.Ordinal));

		Assert.AreEqual(Microsoft.Extensions.Logging.LogLevel.Debug, level, "nothing a user could act on");
		Assert.Contains("Listing", text, StringComparison.Ordinal, "what was being cleaned up is named");
		Assert.DoesNotContain("SECRET-FOLDER-NAME", text, StringComparison.Ordinal, "only the type of the error is logged");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_listing_that_the_end_of_the_session_cuts_short_fails_as_a_closed_session_and_not_as_a_cancellation()
	{
		await using SftpServer server = await Integration.RequireAsync(() => SftpServer.StartAsync());
		SftpSession session = await server.ConnectAsync(TestContext.CancellationToken);

		try
		{
			SftpFileAttributes attributes = await RealAttributesAsync(server, session, TestContext.CancellationToken);
			TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
			session.ListingSource = (directory, _) => OneEntryThenSilence(directory, attributes, release.Task);

			try
			{
				await using IAsyncEnumerator<SftpEntry> reader = session.ListAsync(server.Remote(""), TestContext.CancellationToken).GetAsyncEnumerator(TestContext.CancellationToken);

				Assert.IsTrue(await reader.MoveNextAsync(), "the first entry arrives");

				Task<bool> waiting = reader.MoveNextAsync().AsTask();
				await session.DisposeAsync();

				await Assert.ThrowsAsync<ObjectDisposedException>(() => waiting);
			}
			finally
			{
				release.TrySetResult();
			}
		}
		finally
		{
			await session.DisposeAsync();
		}
	}

	private static List<ISftpFile> TwoFiles(string directory, SftpFileAttributes attributes)
	{
		List<string> deleted = [];

		return [new FakeSftpFile("a", directory, attributes, deleted), new FakeSftpFile("b", directory, attributes, deleted)];
	}

	private static async IAsyncEnumerable<ISftpFile> OneEntryThenSilence(string directory, SftpFileAttributes attributes, Task silence)
	{
		yield return new FakeSftpFile("only", directory, attributes, []);

		await silence;
	}

	/// <summary>
	/// A listing that hands out <paramref name="files"/>, then ends or throws <paramref name="failure"/> from its next step, and closes its folder (on the
	/// server, for the library's own listing) with <paramref name="close"/> when it is disposed, which is after it has told how it ended.
	/// </summary>
	private sealed class ListingWithClose(IReadOnlyList<ISftpFile> files, Exception? failure, Func<ValueTask> close) : IAsyncEnumerable<ISftpFile>
	{
		public IAsyncEnumerator<ISftpFile> GetAsyncEnumerator(CancellationToken cancellationToken = default) => new Enumerator(files, failure, close);

		private sealed class Enumerator(IReadOnlyList<ISftpFile> files, Exception? failure, Func<ValueTask> close) : IAsyncEnumerator<ISftpFile>
		{
			private int _index = -1;

			public ISftpFile Current => files[_index];

			public ValueTask<bool> MoveNextAsync()
			{
				_index++;

				if (_index < files.Count)
					return ValueTask.FromResult(true);

				return failure is null ? ValueTask.FromResult(false) : ValueTask.FromException<bool>(failure);
			}

			public ValueTask DisposeAsync() => close();
		}
	}

	/// <summary>A listing that tells when it is disposed, which for the library's own listing is the moment it closes its folder on the server.</summary>
	private sealed class ListingThatTellsWhenEnded(IAsyncEnumerable<ISftpFile> inner, Action onDispose) : IAsyncEnumerable<ISftpFile>
	{
		public async IAsyncEnumerator<ISftpFile> GetAsyncEnumerator(CancellationToken cancellationToken = default)
		{
			try
			{
				await foreach (ISftpFile file in inner.WithCancellation(cancellationToken))
					yield return file;
			}
			finally
			{
				onDispose();
			}
		}
	}
}
