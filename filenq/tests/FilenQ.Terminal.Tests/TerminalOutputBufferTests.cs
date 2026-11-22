// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers;

namespace FilenQ.Terminal.Tests;

[TestClass]
public sealed class TerminalOutputBufferTests
{
	private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

	public TestContext TestContext { get; set; } = null!;

	private static void Put(TerminalOutputBuffer buffer, params byte[] data)
		=> Put(buffer, true, data);

	private static void Put(TerminalOutputBuffer buffer, bool waitForRoom, params byte[] data)
	{
		byte[] rented = ArrayPool<byte>.Shared.Rent(Math.Max(data.Length, 1));

		data.CopyTo(rented, 0);
		buffer.Write(rented, data.Length, waitForRoom);
	}

	private static void PutFrom(RecordingArrayPool pool, TerminalOutputBuffer buffer, params byte[] data)
	{
		byte[] rented = pool.Rent(Math.Max(data.Length, 1));

		data.CopyTo(rented, 0);
		buffer.Write(rented, data.Length);
	}

	private static byte[] Sequence(int start, int count)
		=> [.. Enumerable.Range(start, count).Select(static i => (byte)i)];

	[TestMethod]
	[Timeout(30_000)]
	public async Task Output_is_read_in_the_order_it_was_written_across_chunks_and_across_partial_reads()
	{
		TerminalOutputBuffer buffer = new(1000);

		Put(buffer, 1, 2, 3);
		Put(buffer, 4, 5);
		Put(buffer, 6);
		buffer.Complete();

		byte[] destination = new byte[2];
		List<byte> got = [];

		int read;
		while ((read = await buffer.ReadAsync(destination, TestContext.CancellationToken)) > 0)
		{
			Assert.IsLessThanOrEqualTo(2, read);
			got.AddRange(destination.AsSpan(0, read));
		}

		CollectionAssert.AreEqual(new byte[] { 1, 2, 3, 4, 5, 6 }, got);
		Assert.AreEqual(0, buffer.BufferedBytes);
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_read_gives_what_is_there_and_does_not_wait_for_a_full_destination()
	{
		TerminalOutputBuffer buffer = new(1000);

		Put(buffer, 1, 2, 3);

		byte[] destination = new byte[100];

		Assert.AreEqual(3, await buffer.ReadAsync(destination, TestContext.CancellationToken));
		CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, destination[..3]);
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_read_that_finds_no_output_waits_and_is_woken_by_the_next_write()
	{
		TerminalOutputBuffer buffer = new(1000);
		byte[] destination = new byte[10];

		ValueTask<int> read = buffer.ReadAsync(destination, TestContext.CancellationToken);

		await Task.Delay(100, TestContext.CancellationToken);
		Assert.IsFalse(read.IsCompleted, "there is nothing to read");

		Put(buffer, 9, 8);

		Assert.AreEqual(2, await read.AsTask().WaitAsync(Patience, TestContext.CancellationToken));
		CollectionAssert.AreEqual(new byte[] { 9, 8 }, destination[..2]);
	}

	[TestMethod]
	public async Task A_read_into_nothing_is_refused_because_0_means_that_the_output_has_ended()
	{
		TerminalOutputBuffer buffer = new(1000);

		Put(buffer, 1);

		await Assert.ThrowsAsync<ArgumentException>(async () => await buffer.ReadAsync(Memory<byte>.Empty, TestContext.CancellationToken));
		Assert.AreEqual(1, buffer.BufferedBytes, "nothing was taken");
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_second_read_while_one_is_waiting_is_refused_and_the_first_is_not_disturbed()
	{
		TerminalOutputBuffer buffer = new(1000);
		byte[] destination = new byte[10];

		ValueTask<int> first = buffer.ReadAsync(destination, TestContext.CancellationToken);

		await Assert.ThrowsAsync<InvalidOperationException>(async () => await buffer.ReadAsync(new byte[10], TestContext.CancellationToken));

		Put(buffer, 7);

		Assert.AreEqual(1, await first.AsTask().WaitAsync(Patience, TestContext.CancellationToken));

		// And the next read is the reader's turn again.
		Put(buffer, 6);
		Assert.AreEqual(1, await buffer.ReadAsync(destination, TestContext.CancellationToken));
		Assert.AreEqual(6, destination[0]);
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_read_that_is_canceled_loses_nothing_and_the_next_read_goes_on()
	{
		TerminalOutputBuffer buffer = new(1000);
		byte[] destination = new byte[10];

		using (CancellationTokenSource cancel = new())
		{
			ValueTask<int> read = buffer.ReadAsync(destination, cancel.Token);

			await cancel.CancelAsync();
			await Assert.ThrowsAsync<OperationCanceledException>(async () => await read);
		}

		Put(buffer, 5, 4, 3);

		Assert.AreEqual(3, await buffer.ReadAsync(destination, TestContext.CancellationToken));
		CollectionAssert.AreEqual(new byte[] { 5, 4, 3 }, destination[..3]);
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_token_that_is_canceled_before_the_read_stops_it_even_when_output_is_waiting()
	{
		TerminalOutputBuffer buffer = new(1000);

		Put(buffer, 1);

		using CancellationTokenSource cancel = new();
		await cancel.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(async () => await buffer.ReadAsync(new byte[10], cancel.Token));
		Assert.AreEqual(1, buffer.BufferedBytes, "nothing was taken");
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task The_producer_waits_while_the_queue_is_full_and_goes_on_as_soon_as_the_reader_has_made_room()
	{
		TerminalOutputBuffer buffer = new(1000);

		Put(buffer, Sequence(0, 100));
		Put(buffer, new byte[900]);
		Assert.AreEqual(1000, buffer.BufferedBytes);

		Task writer = Task.Run(() => Put(buffer, 42), TestContext.CancellationToken);

		await Task.Delay(200, TestContext.CancellationToken);
		Assert.IsFalse(writer.IsCompleted, "the queue is full: the producer is held back");
		Assert.AreEqual(1000, buffer.BufferedBytes);

		// One byte of room is room: the limit is where the producer stops, not a size that must be read down to.
		byte[] one = new byte[1];

		Assert.AreEqual(1, await buffer.ReadAsync(one, TestContext.CancellationToken));
		await writer.WaitAsync(Patience, TestContext.CancellationToken);

		Assert.AreEqual(1000, buffer.BufferedBytes, "one byte out, one byte in");
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_producer_that_is_held_back_stays_held_back_while_the_queue_is_at_the_limit_even_after_a_read_of_nothing_new()
	{
		TerminalOutputBuffer buffer = new(100);

		Put(buffer, new byte[100]);

		Task writer = Task.Run(() => Put(buffer, 1), TestContext.CancellationToken);

		await Task.Delay(200, TestContext.CancellationToken);
		Assert.IsFalse(writer.IsCompleted);

		// Reading nothing (a canceled read) does not let it go.
		using CancellationTokenSource cancel = new();
		await cancel.CancelAsync();
		await Assert.ThrowsAsync<OperationCanceledException>(async () => await buffer.ReadAsync(new byte[10], cancel.Token));

		await Task.Delay(100, TestContext.CancellationToken);
		Assert.IsFalse(writer.IsCompleted);

		buffer.Abort();
		await writer.WaitAsync(Patience, TestContext.CancellationToken);
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task Every_producer_that_was_held_back_goes_on_when_one_read_has_made_room_for_all_of_them()
	{
		TerminalOutputBuffer buffer = new(10);

		Put(buffer, new byte[10]);

		Task[] writers = [.. Enumerable.Range(0, 3).Select(i => Task.Run(() => Put(buffer, (byte)i), TestContext.CancellationToken))];

		await Task.Delay(300, TestContext.CancellationToken);
		Assert.IsFalse(writers.Any(static writer => writer.IsCompleted), "the queue is full: all three are held back");

		// One read empties the queue, and nothing else wakes anybody: there is room for each of them, so each must go on.
		Assert.AreEqual(10, await buffer.ReadAsync(new byte[10], TestContext.CancellationToken));
		await Task.WhenAll(writers).WaitAsync(Patience, TestContext.CancellationToken);

		Assert.AreEqual(3, buffer.BufferedBytes);
	}

	[TestMethod]
	[Timeout(30_000)]
	public void A_chunk_that_arrives_below_the_limit_is_queued_whole_so_the_queue_holds_at_most_the_limit_less_one_plus_a_chunk()
	{
		TerminalOutputBuffer buffer = new(100);

		Put(buffer, new byte[99]);
		Put(buffer, new byte[500]);

		Assert.AreEqual(599, buffer.BufferedBytes);
		Assert.AreEqual(599, buffer.PeakBufferedBytes);
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task Complete_lets_the_reader_take_what_is_queued_and_then_tells_it_the_end()
	{
		TerminalOutputBuffer buffer = new(1000);

		Put(buffer, 1, 2);
		buffer.Complete();

		byte[] destination = new byte[10];

		Assert.AreEqual(2, await buffer.ReadAsync(destination, TestContext.CancellationToken));
		Assert.AreEqual(0, await buffer.ReadAsync(destination, TestContext.CancellationToken));
		Assert.AreEqual(0, await buffer.ReadAsync(destination, TestContext.CancellationToken), "the end stays the end");
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task Complete_wakes_a_reader_that_waits_for_output()
	{
		TerminalOutputBuffer buffer = new(1000);

		ValueTask<int> read = buffer.ReadAsync(new byte[10], TestContext.CancellationToken);

		await Task.Delay(100, TestContext.CancellationToken);
		Assert.IsFalse(read.IsCompleted);

		buffer.Complete();

		Assert.AreEqual(0, await read.AsTask().WaitAsync(Patience, TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_write_that_was_waiting_for_room_when_the_end_came_is_still_queued_and_the_end_comes_after_it()
	{
		TerminalOutputBuffer buffer = new(10);

		Put(buffer, new byte[10]);

		Task writer = Task.Run(() => Put(buffer, 99), TestContext.CancellationToken);

		await Task.Delay(200, TestContext.CancellationToken);
		Assert.IsFalse(writer.IsCompleted);

		buffer.Complete();

		// The reader takes what is queued; the producer that was waiting gets in; the reader must not hear the end before that byte.
		byte[] destination = new byte[100];
		List<byte> got = [];

		int read;
		while ((read = await buffer.ReadAsync(destination, TestContext.CancellationToken)) > 0)
			got.AddRange(destination.AsSpan(0, read));

		await writer.WaitAsync(Patience, TestContext.CancellationToken);

		Assert.HasCount(11, got);
		Assert.AreEqual(99, got[^1]);
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_write_that_begins_after_the_end_is_dropped()
	{
		TerminalOutputBuffer buffer = new(1000);

		buffer.Complete();
		Put(buffer, 1, 2, 3);

		Assert.AreEqual(0, buffer.BufferedBytes);
		Assert.AreEqual(0, await buffer.ReadAsync(new byte[10], TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task Abort_drops_the_queue_and_the_reader_hears_the_end_at_once()
	{
		TerminalOutputBuffer buffer = new(1000);

		Put(buffer, 1, 2, 3);
		buffer.Abort();

		Assert.AreEqual(0, buffer.BufferedBytes);
		Assert.AreEqual(0, await buffer.ReadAsync(new byte[10], TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task Abort_wakes_a_reader_that_waits_for_output()
	{
		TerminalOutputBuffer buffer = new(1000);

		ValueTask<int> read = buffer.ReadAsync(new byte[10], TestContext.CancellationToken);

		await Task.Delay(100, TestContext.CancellationToken);
		buffer.Abort();

		Assert.AreEqual(0, await read.AsTask().WaitAsync(Patience, TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task Abort_lets_a_producer_that_is_held_back_go_and_drops_what_it_brought()
	{
		TerminalOutputBuffer buffer = new(10);

		Put(buffer, new byte[10]);

		Task writer = Task.Run(() => Put(buffer, 1, 2, 3), TestContext.CancellationToken);

		await Task.Delay(200, TestContext.CancellationToken);
		Assert.IsFalse(writer.IsCompleted);

		buffer.Abort();
		await writer.WaitAsync(Patience, TestContext.CancellationToken);

		Assert.AreEqual(0, buffer.BufferedBytes);
		Assert.AreEqual(0, await buffer.ReadAsync(new byte[10], TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(30_000)]
	public void Output_that_arrives_after_an_abort_is_dropped_without_waiting()
	{
		TerminalOutputBuffer buffer = new(10);

		buffer.Abort();
		Put(buffer, new byte[100]);
		Put(buffer, new byte[100]);

		Assert.AreEqual(0, buffer.BufferedBytes);
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_write_of_no_bytes_queues_nothing_and_does_not_wake_the_reader_into_a_zero_read()
	{
		TerminalOutputBuffer buffer = new(1000);

		ValueTask<int> read = buffer.ReadAsync(new byte[10], TestContext.CancellationToken);

		Put(buffer);
		await Task.Delay(100, TestContext.CancellationToken);

		Assert.IsFalse(read.IsCompleted, "an empty write is no output, and 0 would mean the end");
		Assert.AreEqual(0, buffer.BufferedBytes);

		Put(buffer, 1);
		Assert.AreEqual(1, await read.AsTask().WaitAsync(Patience, TestContext.CancellationToken));
	}

	[TestMethod]
	[Timeout(30_000)]
	public void Without_waiting_for_room_output_is_queued_beyond_the_limit()
	{
		TerminalOutputBuffer buffer = new(10);

		Put(buffer, new byte[10]);
		Put(buffer, false, new byte[50]);

		Assert.AreEqual(60, buffer.BufferedBytes);
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_chunk_goes_back_to_the_pool_cleared_when_it_has_been_read_whole_and_not_before()
	{
		RecordingArrayPool pool = new();
		TerminalOutputBuffer buffer = new(1000, pool);

		PutFrom(pool, buffer, 1, 2, 3, 4, 5);

		byte[] destination = new byte[2];

		Assert.AreEqual(2, await buffer.ReadAsync(destination, TestContext.CancellationToken));
		Assert.AreEqual(1, pool.Outstanding, "a chunk that was read in part is still in use");

		Assert.AreEqual(2, await buffer.ReadAsync(destination, TestContext.CancellationToken));
		Assert.AreEqual(1, pool.Outstanding, "so is one that was read in part twice");

		Assert.AreEqual(1, await buffer.ReadAsync(destination, TestContext.CancellationToken));
		Assert.AreEqual(0, pool.Outstanding, "the last byte of the chunk was read");
		Assert.AreEqual(1, pool.Returned);
		pool.AssertNothingWentWrong();
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task Everything_that_is_queued_or_on_its_way_in_goes_back_to_the_pool_cleared_when_the_queue_is_abandoned()
	{
		RecordingArrayPool pool = new();
		TerminalOutputBuffer buffer = new(10, pool);

		PutFrom(pool, buffer, new byte[10]);

		// Read in part, so that the head of the queue has an offset.
		Assert.AreEqual(3, await buffer.ReadAsync(new byte[3], TestContext.CancellationToken));

		PutFrom(pool, buffer, new byte[3]);

		Task held = Task.Run(() => PutFrom(pool, buffer, 1, 2, 3), TestContext.CancellationToken);

		await Task.Delay(200, TestContext.CancellationToken);
		Assert.IsFalse(held.IsCompleted, "the queue is full");
		Assert.AreEqual(3, pool.Outstanding, "a chunk that was read in part and one that was not read are queued, and a third waits to be");

		buffer.Abort();
		await held.WaitAsync(Patience, TestContext.CancellationToken);

		Assert.AreEqual(0, pool.Outstanding);
		pool.AssertNothingWentWrong();
	}

	[TestMethod]
	[Timeout(30_000)]
	public void A_write_that_is_dropped_gives_its_array_back_cleared_whatever_the_reason()
	{
		RecordingArrayPool pool = new();

		TerminalOutputBuffer open = new(10, pool);

		PutFrom(pool, open);
		Assert.AreEqual(0, pool.Outstanding, "a write of no bytes");

		TerminalOutputBuffer completed = new(10, pool);

		completed.Complete();
		PutFrom(pool, completed, 1, 2);
		Assert.AreEqual(0, pool.Outstanding, "a write after the end");

		TerminalOutputBuffer aborted = new(10, pool);

		aborted.Abort();
		PutFrom(pool, aborted, 1, 2);
		Assert.AreEqual(0, pool.Outstanding, "a write after an abort");

		Assert.AreEqual(3, pool.Rented);
		pool.AssertNothingWentWrong();
	}

	[TestMethod]
	public void The_arguments_of_a_write_are_checked()
	{
		TerminalOutputBuffer buffer = new(10);
		byte[] array = new byte[4];

		Assert.Throws<ArgumentNullException>(() => buffer.Write(null!, 0));
		Assert.Throws<ArgumentOutOfRangeException>(() => buffer.Write(array, -1));
		Assert.Throws<ArgumentOutOfRangeException>(() => buffer.Write(array, 5));
		Assert.Throws<ArgumentOutOfRangeException>(() => new TerminalOutputBuffer(0));
		Assert.AreEqual(0, buffer.BufferedBytes);
	}

	[TestMethod]
	[Timeout(60_000)]
	public async Task A_long_run_of_chunks_of_every_size_arrives_in_order_and_the_queue_stays_bounded()
	{
		const int Limit = 4096;
		const int Chunks = 20_000;

		TerminalOutputBuffer buffer = new(Limit);
		Random random = new(12345);
		int[] sizes = [.. Enumerable.Range(0, Chunks).Select(_ => random.Next(1, 1500))];
		long total = sizes.Sum(static s => (long)s);
		int largest = sizes.Max();

		Task producer = Task.Run(
			() =>
			{
				int counter = 0;

				foreach (int size in sizes)
				{
					byte[] rented = ArrayPool<byte>.Shared.Rent(size);

					for (int i = 0; i < size; i++)
						rented[i] = (byte)(counter++ % 251);

					buffer.Write(rented, size);
				}

				buffer.Complete();
			},
			TestContext.CancellationToken);

		Random readSizes = new(777);
		byte[] destination = new byte[3000];
		long seen = 0;
		int read;

		while ((read = await buffer.ReadAsync(destination.AsMemory(0, readSizes.Next(1, destination.Length)), TestContext.CancellationToken)) > 0)
		{
			for (int i = 0; i < read; i++)
			{
				if (destination[i] != (byte)(seen++ % 251))
					Assert.Fail($"The byte at {seen - 1} is out of order.");
			}
		}

		await producer.WaitAsync(Patience, TestContext.CancellationToken);

		Assert.AreEqual(total, seen);
		Assert.IsLessThanOrEqualTo(Limit - 1 + largest, buffer.PeakBufferedBytes, "the queue never held more than the limit less one and a chunk");
		Assert.IsGreaterThan(0, buffer.PeakBufferedBytes);
	}
}
