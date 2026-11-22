// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Sockets;
using FilenQ.Connections.Agent;
using FilenQ.TestSupport;

namespace FilenQ.Connections.Tests.Agent;

/// <summary>
/// How a message reaches an agent over a Unix socket and over a named pipe, against an agent that the test controls (<see cref="FakeAgentServer"/>): the framing, the limits, and what
/// is made of an agent that is not there, says nothing, or says something no agent says. The Unix socket tests are not run on Windows, where they have not been tried.
/// </summary>
[TestClass]
public sealed class SshAgentTransportTests
{
	private static readonly TimeSpan Generous = TimeSpan.FromSeconds(20);

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[Timeout(30_000)]
	public async Task A_request_goes_out_with_its_length_and_the_answer_comes_back(bool pipe)
	{
		byte[] answer = [12, 0, 0, 0, 0];
		await using FakeAgentServer server = Start(pipe, FakeAgentServer.AnswerWith(answer));

		byte[] received = await server.Transport.ExchangeAsync(new byte[] { 11 }, Generous, Token);

		CollectionAssert.AreEqual(answer, received);
		CollectionAssert.AreEqual(new byte[] { 11 }, server.Requests.Single(), "the agent read the request by the length that went in front of it");
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[Timeout(30_000)]
	public async Task A_message_of_the_most_bytes_that_are_allowed_goes_both_ways(bool pipe)
	{
		byte[] request = AgentTestData.Pattern(256 * 1024, 3);
		byte[] answer = AgentTestData.Pattern(256 * 1024, 5);
		await using FakeAgentServer server = Start(pipe, FakeAgentServer.AnswerWith(answer));

		byte[] received = await server.Transport.ExchangeAsync(request, Generous, Token);

		CollectionAssert.AreEqual(answer, received);
		CollectionAssert.AreEqual(request, server.Requests.Single());
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[Timeout(30_000)]
	public async Task An_answer_that_arrives_a_byte_at_a_time_is_read_whole(bool pipe)
	{
		byte[] answer = [12, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8];
		await using FakeAgentServer server = Start(pipe, async connection =>
		{
			await connection.ReadRequestAsync();
			byte[] frame = new byte[sizeof(uint) + answer.Length];
			BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)answer.Length);
			answer.CopyTo(frame, sizeof(uint));

			foreach (byte b in frame)
			{
				await connection.WriteRawAsync([b]);
				await Task.Delay(3, connection.Stopped);
			}
		});

		byte[] received = await server.Transport.ExchangeAsync(new byte[] { 11 }, Generous, Token);

		CollectionAssert.AreEqual(answer, received);
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[Timeout(30_000)]
	public async Task A_connection_is_made_for_every_request(bool pipe)
	{
		await using FakeAgentServer server = Start(pipe, FakeAgentServer.AnswerWith([12, 0, 0, 0, 0]));

		await server.Transport.ExchangeAsync(new byte[] { 11 }, Generous, Token);
		await server.Transport.ExchangeAsync(new byte[] { 11 }, Generous, Token);

		Assert.AreEqual(2, server.Accepted);
		Assert.HasCount(2, server.Requests);
	}

	// ---- What an agent must never do ----

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[Timeout(30_000)]
	public async Task An_announced_message_longer_than_the_limit_is_refused_before_a_byte_of_it_is_read(bool pipe)
	{
		await using FakeAgentServer server = Start(pipe, async connection =>
		{
			await connection.ReadRequestAsync();
			await connection.WriteRawAsync(Length((256 * 1024) + 1));
			await Task.Delay(Timeout.Infinite, connection.Stopped);
		});

		SshAgentException failure = await Assert.ThrowsExactlyAsync<SshAgentException>(() => server.Transport.ExchangeAsync(new byte[] { 11 }, Generous, Token));

		Assert.AreEqual(SshAgentFailureReason.BadAnswer, failure.Reason);
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[Timeout(30_000)]
	public async Task An_announced_length_of_zero_is_refused(bool pipe)
	{
		await using FakeAgentServer server = Start(pipe, async connection =>
		{
			await connection.ReadRequestAsync();
			await connection.WriteRawAsync(Length(0));
			await Task.Delay(Timeout.Infinite, connection.Stopped);
		});

		SshAgentException failure = await Assert.ThrowsExactlyAsync<SshAgentException>(() => server.Transport.ExchangeAsync(new byte[] { 11 }, Generous, Token));

		Assert.AreEqual(SshAgentFailureReason.BadAnswer, failure.Reason);
	}

	[TestMethod]
	[DataRow(false, 0)]
	[DataRow(false, 2)]
	[DataRow(false, 14)]
	[DataRow(true, 0)]
	[DataRow(true, 2)]
	[DataRow(true, 14)]
	[Timeout(30_000)]
	public async Task An_agent_that_closes_the_connection_before_it_has_answered_all_is_a_disconnect(bool pipe, int bytesWrittenFirst)
	{
		// Zero: nothing at all. Two: half of the length. Fourteen: the length and ten bytes of a message of a hundred.
		byte[] whole = [.. Length(100), .. new byte[100]];
		await using FakeAgentServer server = Start(pipe, async connection =>
		{
			await connection.ReadRequestAsync();

			if (bytesWrittenFirst > 0)
				await connection.WriteRawAsync(whole[..bytesWrittenFirst]);
		});

		SshAgentException failure = await Assert.ThrowsExactlyAsync<SshAgentException>(() => server.Transport.ExchangeAsync(new byte[] { 11 }, Generous, Token));

		Assert.AreEqual(SshAgentFailureReason.Disconnected, failure.Reason);
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[Timeout(30_000)]
	public async Task The_connection_to_the_agent_is_closed_when_the_answer_has_been_read(bool pipe)
	{
		TaskCompletionSource<int> afterAnswer = new(TaskCreationOptions.RunContinuationsAsynchronously);
		await using FakeAgentServer server = Start(pipe, async connection =>
		{
			await connection.ReadRequestAsync();
			await connection.ReplyAsync([12, 0, 0, 0, 0]);

			// What the agent sees next is the end of the connection, as soon as the client is done with it; a client that kept it open would be waited for.
			afterAnswer.TrySetResult(await connection.Stream.ReadAsync(new byte[1], connection.Stopped));
		});

		await server.Transport.ExchangeAsync(new byte[] { 11 }, Generous, Token);

		Assert.AreEqual(0, await afterAnswer.Task.WaitAsync(TimeSpan.FromSeconds(10), Token), "the agent saw the end of the connection");
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[Timeout(30_000)]
	public async Task An_agent_that_does_not_answer_is_given_up_on_when_the_time_is_over(bool pipe)
	{
		await using FakeAgentServer server = Start(pipe, FakeAgentServer.HangAsync);
		Stopwatch watch = Stopwatch.StartNew();

		SshAgentException failure = await Assert.ThrowsExactlyAsync<SshAgentException>(() => server.Transport.ExchangeAsync(new byte[] { 11 }, TimeSpan.FromMilliseconds(400), Token));

		Assert.AreEqual(SshAgentFailureReason.TimedOut, failure.Reason);
		Assert.IsGreaterThanOrEqualTo(300, watch.ElapsedMilliseconds, "it waited for the time that was given");
		Assert.IsLessThan(10_000, watch.ElapsedMilliseconds, "and not much longer");
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[Timeout(30_000)]
	public async Task Canceling_ends_the_wait_with_a_cancellation_and_not_with_an_agent_failure(bool pipe)
	{
		await using FakeAgentServer server = Start(pipe, FakeAgentServer.HangAsync);
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
		Task<byte[]> exchange = server.Transport.ExchangeAsync(new byte[] { 11 }, Generous, cancel.Token);

		await Task.Delay(300, Token);
		Assert.IsFalse(exchange.IsCompleted, "the exchange waits for the agent");

		await cancel.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(() => exchange);
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	[Timeout(30_000)]
	public async Task A_token_that_is_canceled_already_makes_no_connection(bool pipe)
	{
		await using FakeAgentServer server = Start(pipe, FakeAgentServer.AnswerWith([12, 0, 0, 0, 0]));
		using CancellationTokenSource cancel = new();
		await cancel.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(() => server.Transport.ExchangeAsync(new byte[] { 11 }, Generous, cancel.Token));

		Assert.AreEqual(0, server.Accepted);
	}

	// ---- An agent that is not there ----

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_socket_that_does_not_exist_is_no_agent()
	{
		SkipOnWindows();
		using TempDirectory directory = TempDirectory.CreateShort("fqn");
		UnixSocketAgentTransport transport = new(directory.Combine("missing"));

		SshAgentException failure = await Assert.ThrowsExactlyAsync<SshAgentException>(() => transport.ExchangeAsync(new byte[] { 11 }, Generous, Token));

		Assert.AreEqual(SshAgentFailureReason.NotFound, failure.Reason);
		Assert.DoesNotContain(directory.Path, failure.Message, StringComparison.Ordinal, "the message does not give away where the agent was looked for");
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_socket_that_nobody_listens_at_is_an_agent_that_cannot_be_reached_and_not_one_that_is_missing()
	{
		SkipOnWindows();
		using TempDirectory directory = TempDirectory.CreateShort("fqb");
		string path = directory.Combine("a");

		// Bound and never listening: the file of the socket is there, and every connection to it is refused.
		using Socket owner = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
		owner.Bind(new UnixDomainSocketEndPoint(path));

		SshAgentException failure = await Assert.ThrowsExactlyAsync<SshAgentException>(() => new UnixSocketAgentTransport(path).ExchangeAsync(new byte[] { 11 }, Generous, Token));

		Assert.AreEqual(SshAgentFailureReason.Unreachable, failure.Reason);
		Assert.DoesNotContain(directory.Path, failure.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_path_that_is_a_folder_or_a_file_is_not_an_agent()
	{
		SkipOnWindows();
		using TempDirectory directory = TempDirectory.CreateShort("fqd");
		string file = directory.Combine("plain");
		await File.WriteAllTextAsync(file, "not a socket", Token);

		foreach (string path in new[] { directory.Path, file })
		{
			SshAgentException failure = await Assert.ThrowsExactlyAsync<SshAgentException>(() => new UnixSocketAgentTransport(path).ExchangeAsync(new byte[] { 11 }, Generous, Token));

			Assert.IsTrue(failure.Reason is SshAgentFailureReason.Unreachable or SshAgentFailureReason.NotFound, $"{failure.Reason}");
		}
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_pipe_that_does_not_exist_is_no_agent_after_a_short_wait()
	{
		NamedPipeAgentTransport transport = new($"fqm-{Guid.NewGuid():N}"[..12]);
		Stopwatch watch = Stopwatch.StartNew();

		SshAgentException failure = await Assert.ThrowsExactlyAsync<SshAgentException>(() => transport.ExchangeAsync(new byte[] { 11 }, Generous, Token));

		Assert.AreEqual(SshAgentFailureReason.NotFound, failure.Reason);
		Assert.IsLessThan(10_000, watch.ElapsedMilliseconds, "a person without an agent does not wait for long");
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task The_pipe_of_the_openssh_agent_of_windows_that_is_not_there_is_told_with_the_service_that_may_be_switched_off_and_another_pipe_is_not()
	{
		// Where Windows has the service it may be running, so what is told for a pipe that is not there can only be tried where there is no such pipe.
		SkipOnWindows();

		NamedPipeAgentTransport openSsh = new();
		NamedPipeAgentTransport other = new($"fqm-{Guid.NewGuid():N}"[..12]);

		SshAgentException first = await Assert.ThrowsExactlyAsync<SshAgentException>(() => openSsh.ExchangeAsync(new byte[] { 11 }, Generous, Token));
		SshAgentException second = await Assert.ThrowsExactlyAsync<SshAgentException>(() => other.ExchangeAsync(new byte[] { 11 }, Generous, Token));

		Assert.AreEqual(SshAgentFailureReason.NotFound, first.Reason);
		Assert.AreEqual(SshAgentFailureReason.NotFound, second.Reason);
		Assert.Contains("OpenSSH Authentication Agent", first.Message, StringComparison.Ordinal);
		Assert.Contains("SSH_AUTH_SOCK", first.Message, StringComparison.Ordinal);
		Assert.DoesNotContain("OpenSSH Authentication Agent", second.Message, StringComparison.Ordinal);
		Assert.Contains("where this session says it is", second.Message, StringComparison.Ordinal);
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_pipe_name_that_the_system_cannot_use_is_no_agent_and_not_an_exception_of_the_system()
	{
		NamedPipeAgentTransport transport = new(new string('p', 400));

		SshAgentException failure = await Assert.ThrowsExactlyAsync<SshAgentException>(() => transport.ExchangeAsync(new byte[] { 11 }, Generous, Token));

		Assert.IsTrue(failure.Reason is SshAgentFailureReason.Unreachable or SshAgentFailureReason.NotFound, $"{failure.Reason}");
	}

	[TestMethod]
	public void A_path_that_is_longer_than_the_system_allows_is_refused_when_the_transport_is_made()
		=> Assert.ThrowsExactly<ArgumentException>(() => _ = new UnixSocketAgentTransport("/tmp/" + new string('a', 300)));

	[TestMethod]
	public void An_empty_path_or_pipe_name_is_refused()
	{
		Assert.ThrowsExactly<ArgumentException>(() => _ = new UnixSocketAgentTransport(" "));
		Assert.ThrowsExactly<ArgumentException>(() => _ = new NamedPipeAgentTransport(string.Empty));
		Assert.ThrowsExactly<ArgumentNullException>(() => _ = new UnixSocketAgentTransport(null!));
	}

	// ---- The caller's mistakes ----

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_request_that_is_empty_or_longer_than_the_limit_is_refused_without_a_connection()
	{
		await using FakeAgentServer server = Start(pipe: true, FakeAgentServer.AnswerWith([12, 0, 0, 0, 0]));

		await Assert.ThrowsExactlyAsync<ArgumentException>(() => server.Transport.ExchangeAsync(ReadOnlyMemory<byte>.Empty, Generous, Token));
		await Assert.ThrowsExactlyAsync<ArgumentException>(() => server.Transport.ExchangeAsync(new byte[(256 * 1024) + 1], Generous, Token));

		Assert.AreEqual(0, server.Accepted);
	}

	[TestMethod]
	[Timeout(30_000)]
	public async Task A_time_that_is_not_positive_is_refused()
	{
		await using FakeAgentServer server = Start(pipe: true, FakeAgentServer.AnswerWith([12, 0, 0, 0, 0]));

		await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => server.Transport.ExchangeAsync(new byte[] { 11 }, TimeSpan.Zero, Token));
		await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => server.Transport.ExchangeAsync(new byte[] { 11 }, TimeSpan.FromSeconds(-1), Token));
	}

	private static byte[] Length(int length)
	{
		byte[] bytes = new byte[sizeof(uint)];
		BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)length);

		return bytes;
	}

	private static FakeAgentServer Start(bool pipe, Func<FakeAgentConnection, Task> handler)
	{
		if (!pipe)
			SkipOnWindows();

		return pipe ? FakeAgentServer.StartPipe(handler) : FakeAgentServer.StartUnix(handler);
	}

	private static void SkipOnWindows()
	{
		if (OperatingSystem.IsWindows())
			Assert.Inconclusive("Unix sockets are not tried on Windows: the production use there is the named pipe, which these tests cover as well.");
	}
}
