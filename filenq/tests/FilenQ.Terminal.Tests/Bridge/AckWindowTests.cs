// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Terminal.Bridge;
using static FilenQ.Terminal.Tests.TerminalTestHelpers;

namespace FilenQ.Terminal.Tests.Bridge;

/// <summary>
/// The flow control of the output: what was sent and not acknowledged is bounded, a page that is slow makes the sender wait, and a page that acknowledges
/// what it was never sent is not believed.
/// </summary>
[TestClass]
public sealed class AckWindowTests
{
	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	public async Task Pieces_are_numbered_from_one_and_counted_while_the_window_has_room()
	{
		AckWindow window = new(100);

		Assert.AreEqual(1, await window.ReserveAsync(40, TestContext.CancellationToken));
		Assert.AreEqual(2, await window.ReserveAsync(40, TestContext.CancellationToken));
		Assert.AreEqual(80, window.InFlight);
	}

	[TestMethod]
	public async Task A_piece_that_does_not_fit_waits_until_the_page_has_caught_up_and_then_goes()
	{
		AckWindow window = new(100);

		_ = await window.ReserveAsync(60, TestContext.CancellationToken);
		_ = await window.ReserveAsync(30, TestContext.CancellationToken);

		ValueTask<long> third = window.ReserveAsync(20, TestContext.CancellationToken);

		await Task.Delay(100, TestContext.CancellationToken);

		Assert.IsFalse(third.IsCompleted, "90 characters are in flight and 20 more would be 110 of 100");
		Assert.AreEqual(90, window.InFlight, "a piece that waits is not counted");

		Assert.IsTrue(window.Acknowledge(1));
		Assert.AreEqual(3, await third.AsTask().WaitAsync(Patience, TestContext.CancellationToken));
		Assert.AreEqual(50, window.InFlight);
	}

	[TestMethod]
	public async Task A_piece_that_exactly_fills_the_window_is_sent_and_one_character_more_is_not()
	{
		AckWindow window = new(100);

		_ = await window.ReserveAsync(100, TestContext.CancellationToken);

		ValueTask<long> next = window.ReserveAsync(1, TestContext.CancellationToken);

		await Task.Delay(50, TestContext.CancellationToken);

		Assert.IsFalse(next.IsCompleted);
		Assert.IsTrue(window.Acknowledge(1));
		Assert.AreEqual(2, await next.AsTask().WaitAsync(Patience, TestContext.CancellationToken));
	}

	[TestMethod]
	public async Task A_piece_that_brings_the_window_to_exactly_its_size_goes_without_waiting()
	{
		AckWindow window = new(100);

		_ = await window.ReserveAsync(60, TestContext.CancellationToken);

		// Something is in flight, so this is the edge of the rule itself and not the exception that lets a piece into an empty window.
		ValueTask<long> second = window.ReserveAsync(40, TestContext.CancellationToken);

		Assert.IsTrue(second.IsCompleted, "60 and 40 are exactly 100 of 100");
		Assert.AreEqual(2, await second);
		Assert.AreEqual(100, window.InFlight);
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_wait_that_follows_a_wait_that_ended_waits_for_an_acknowledgement_of_its_own()
	{
		AckWindow window = new(100);

		_ = await window.ReserveAsync(100, TestContext.CancellationToken);

		ValueTask<long> first = window.ReserveAsync(100, TestContext.CancellationToken);

		await Task.Delay(50, TestContext.CancellationToken);

		Assert.IsFalse(first.IsCompleted);
		Assert.IsTrue(window.Acknowledge(1));
		Assert.AreEqual(2, await first.AsTask().WaitAsync(Patience, TestContext.CancellationToken));

		// The window is full again. The signal that let the first wait go must not be the one that the next wait finds: a wait that finds a signal that was
		// given already goes around its loop without ever waiting, and a reservation that has nothing to wait for would never return.
		ValueTask<long> second = window.ReserveAsync(100, TestContext.CancellationToken);

		await Task.Delay(50, TestContext.CancellationToken);

		Assert.IsFalse(second.IsCompleted);
		Assert.IsTrue(window.Acknowledge(2));
		Assert.AreEqual(3, await second.AsTask().WaitAsync(Patience, TestContext.CancellationToken));
	}

	[TestMethod]
	public async Task A_piece_that_is_larger_than_the_whole_window_goes_alone_because_it_could_not_go_otherwise()
	{
		AckWindow window = new(100);

		Assert.AreEqual(1, await window.ReserveAsync(500, TestContext.CancellationToken), "nothing is in flight, so it goes");
		Assert.AreEqual(500, window.InFlight);

		ValueTask<long> small = window.ReserveAsync(1, TestContext.CancellationToken);

		await Task.Delay(50, TestContext.CancellationToken);

		Assert.IsFalse(small.IsCompleted, "and nothing goes beside it");

		_ = window.Acknowledge(1);

		Assert.AreEqual(2, await small.AsTask().WaitAsync(Patience, TestContext.CancellationToken));
	}

	[TestMethod]
	public async Task A_large_piece_waits_for_everything_before_it_to_be_drawn()
	{
		AckWindow window = new(100);

		_ = await window.ReserveAsync(10, TestContext.CancellationToken);

		ValueTask<long> large = window.ReserveAsync(500, TestContext.CancellationToken);

		await Task.Delay(50, TestContext.CancellationToken);

		Assert.IsFalse(large.IsCompleted);
		_ = window.Acknowledge(1);
		Assert.AreEqual(2, await large.AsTask().WaitAsync(Patience, TestContext.CancellationToken));
	}

	[TestMethod]
	public async Task One_acknowledgement_covers_every_piece_up_to_its_number()
	{
		AckWindow window = new(1000);

		for (int i = 0; i < 5; i++)
		{
			_ = await window.ReserveAsync(10 * (i + 1), TestContext.CancellationToken);
		}

		Assert.AreEqual(150, window.InFlight);
		Assert.IsTrue(window.Acknowledge(3));
		Assert.AreEqual(90, window.InFlight, "pieces 4 and 5 are left: 40 and 50");
		Assert.IsTrue(window.Acknowledge(5));
		Assert.AreEqual(0, window.InFlight);
	}

	[TestMethod]
	[DataRow(0L)]
	[DataRow(-1L)]
	[DataRow(long.MinValue)]
	[DataRow(4L)]
	[DataRow(long.MaxValue)]
	public async Task An_acknowledgement_of_what_was_never_sent_is_not_believed_and_changes_nothing(long sequence)
	{
		AckWindow window = new(1000);

		_ = await window.ReserveAsync(10, TestContext.CancellationToken);
		_ = await window.ReserveAsync(10, TestContext.CancellationToken);
		_ = await window.ReserveAsync(10, TestContext.CancellationToken);

		Assert.IsFalse(window.Acknowledge(sequence));
		Assert.AreEqual(30, window.InFlight);
	}

	[TestMethod]
	public async Task An_acknowledgement_that_was_given_already_or_goes_back_is_not_believed_either()
	{
		AckWindow window = new(1000);

		_ = await window.ReserveAsync(10, TestContext.CancellationToken);
		_ = await window.ReserveAsync(10, TestContext.CancellationToken);
		_ = await window.ReserveAsync(10, TestContext.CancellationToken);

		Assert.IsTrue(window.Acknowledge(2));
		Assert.IsFalse(window.Acknowledge(2), "the same again");
		Assert.IsFalse(window.Acknowledge(1), "an older one");
		Assert.AreEqual(10, window.InFlight);
		Assert.IsTrue(window.Acknowledge(3));
		Assert.AreEqual(0, window.InFlight);
	}

	[TestMethod]
	public void An_acknowledgement_before_anything_was_sent_is_refused()
	{
		AckWindow window = new(1000);

		Assert.IsFalse(window.Acknowledge(1));
		Assert.AreEqual(0, window.InFlight);
	}

	[TestMethod]
	public async Task A_wait_that_is_canceled_leaves_no_trace_and_the_next_piece_gets_the_next_number()
	{
		AckWindow window = new(100);

		_ = await window.ReserveAsync(100, TestContext.CancellationToken);

		using CancellationTokenSource cancel = new();

		ValueTask<long> waiting = window.ReserveAsync(50, cancel.Token);

		await Task.Delay(50, TestContext.CancellationToken);

		await cancel.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await waiting);

		Assert.AreEqual(100, window.InFlight, "the canceled piece was not counted");
		Assert.IsTrue(window.Acknowledge(1));
		Assert.AreEqual(2, await window.ReserveAsync(50, TestContext.CancellationToken), "and it did not take a number");
	}

	[TestMethod]
	public async Task A_token_that_is_canceled_already_stops_a_piece_even_when_there_is_room()
	{
		AckWindow window = new(100);

		using CancellationTokenSource cancel = new();

		await cancel.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await window.ReserveAsync(10, cancel.Token));

		Assert.AreEqual(0, window.InFlight);
	}

	[TestMethod]
	public async Task The_peak_is_the_most_that_was_ever_in_flight()
	{
		AckWindow window = new(1000);

		_ = await window.ReserveAsync(300, TestContext.CancellationToken);
		_ = await window.ReserveAsync(200, TestContext.CancellationToken);

		_ = window.Acknowledge(2);

		_ = await window.ReserveAsync(100, TestContext.CancellationToken);

		Assert.AreEqual(500, window.PeakInFlight);
		Assert.AreEqual(100, window.InFlight);
	}

	[TestMethod]
	public void A_window_and_a_piece_need_a_size()
	{
		_ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new AckWindow(0));
		_ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new AckWindow(-1));
		_ = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new AckWindow(10).ReserveAsync(0, CancellationToken.None).AsTask().GetAwaiter().GetResult());
	}

	[TestMethod]
	public async Task A_sender_and_a_page_that_run_at_their_own_pace_never_get_more_in_flight_than_the_window_and_never_stop()
	{
		const int Pieces = 5000;
		AckWindow window = new(1000);
		long highest = 0;

		Task sender = Task.Run(async () =>
		{
			for (int i = 0; i < Pieces; i++)
			{
				long sequence = await window.ReserveAsync(1 + (i % 97), TestContext.CancellationToken);

				Assert.AreEqual(i + 1, sequence);
				Assert.IsLessThanOrEqualTo(1000, window.InFlight);

				_ = Interlocked.Exchange(ref highest, sequence);
			}
		}, TestContext.CancellationToken);

		Task page = Task.Run(async () =>
		{
			long acknowledged = 0;

			while (acknowledged < Pieces)
			{
				long sent = Interlocked.Read(ref highest);

				if (sent > acknowledged && window.Acknowledge(sent))
					acknowledged = sent;
				else
					await Task.Yield();
			}
		}, TestContext.CancellationToken);

		await Task.WhenAll(sender, page).WaitAsync(Patience, TestContext.CancellationToken);

		Assert.IsLessThanOrEqualTo(1000, window.PeakInFlight);
		Assert.AreEqual(0, window.InFlight);
	}
}
