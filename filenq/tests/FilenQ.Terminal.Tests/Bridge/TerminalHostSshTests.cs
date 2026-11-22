// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers;
using System.Text.Json;
using System.Text.RegularExpressions;
using FilenQ.Terminal.Bridge;
using static FilenQ.Terminal.Tests.TerminalTestHelpers;

namespace FilenQ.Terminal.Tests.Bridge;

/// <summary>
/// The host on a real terminal session: a real OpenSSH server, a real pseudo-terminal and a program of the fixture, with a page that a test plays by hand. What
/// the fakes cannot show is shown here: that the bytes which leave the page arrive at the program, that the size the page reports is the size the program
/// sees, that a flood is held back by a page that does not keep up, and that the end of the session is the end that the page reads.
/// </summary>
[TestClass]
public sealed class TerminalHostSshTests
{
	private static readonly TimeSpan Absence = TimeSpan.FromMilliseconds(300);

	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_command_typed_on_the_page_is_answered_and_the_end_of_the_program_is_the_end_that_the_page_reads()
	{
		RecordingArrayPool pool = new();

		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(Token);
		await using Rig rig = new(session, Token, pool: pool);

		Task<TerminalHostEnd> run = rig.Start();

		await rig.WaitForOutputAsync("READY TERM=");
		rig.Type("echo hello\r");
		await rig.WaitForOutputAsync("GOT echo hello");
		rig.Type("exit 3\r");

		TerminalHostEnd end = await run.WaitAsync(Patience, Token);

		Assert.AreEqual(new TerminalHostEnd(TerminalHostEndReason.SessionEnded, new TerminalEnd(TerminalEndReason.Closed)), end);
		Assert.AreEqual(new EndMessage("closed", null), rig.Surface.Ends.Single());

		await rig.DisposeAsync();

		Assert.AreEqual(0, pool.Outstanding, "every array that carried typed text or output is back");
		pool.AssertNothingWentWrong();
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task The_size_that_the_page_reports_is_the_size_that_the_program_sees_and_so_is_every_change_of_it()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(Token);
		await using Rig rig = new(session, Token);

		_ = rig.Start(cols: 100, rows: 30);

		await rig.WaitForOutputAsync("READY TERM=");
		rig.Type("size\r");
		await rig.WaitForOutputAsync("SIZE=30 100");

		rig.Receive(Page.Size(132, 43));

		await WaitUntilAsync(() => session.Size == new TerminalSize(132, 43), Patience, "the new size of the terminal", Token);

		rig.Type("size\r");
		await rig.WaitForOutputAsync("SIZE=43 132");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_flood_is_held_back_while_the_page_does_not_acknowledge_and_arrives_whole_when_it_does()
	{
		const int Flood = 64 * 65536;
		const int Window = 64 * 1024;

		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(Token);
		await using Rig rig = new(session, Token, ackWindowChars: Window, acknowledging: false);

		_ = rig.Start();

		await rig.WaitForOutputAsync("READY TERM=");
		rig.Type($"flood {Flood}\r");

		await WaitUntilAsync(() => rig.PostedChars >= Window / 4, Patience, "the first of the flood", Token);
		await Task.Delay(Absence * 2, Token);

		long held = rig.PostedChars;

		await Task.Delay(Absence, Token);

		Assert.AreEqual(held, rig.PostedChars, "nothing more is posted while the page does not acknowledge");
		Assert.IsLessThanOrEqualTo(Window, held);
		Assert.IsLessThanOrEqualTo(Window, rig.Host.PeakCharsInFlight);

		rig.StartAcknowledging();

		await WaitUntilAsync(() => rig.PostedChars >= Flood, Patience, "the flood", Token);
		await rig.WaitForOutputAsync("FLOODDONE");

		Match run = Regex.Match(rig.Surface.Text, "x{1000,}");

		Assert.AreEqual(Flood, run.Length, "not a byte of the flood was lost or doubled");
		Assert.IsLessThanOrEqualTo(Window, rig.Host.PeakCharsInFlight, "the window was never exceeded");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_multi_line_paste_reaches_the_program_as_lines_once_the_person_has_agreed()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(Token);
		await using Rig rig = new(session, Token);

		_ = rig.Start();

		await rig.WaitForOutputAsync("READY TERM=");
		rig.Receive(Page.Paste("alpha\nbeta\n"));
		await rig.WaitForOutputAsync("GOT beta");

		string text = rig.Surface.Text;

		Assert.IsLessThan(text.IndexOf("GOT beta", StringComparison.Ordinal), text.IndexOf("GOT alpha", StringComparison.Ordinal), "in the order that they were pasted");
		Assert.AreEqual(new PasteRequest("alpha\rbeta\r", 2, false), rig.Ui.PasteRequests.Single());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_multi_line_paste_that_the_person_declines_never_reaches_the_program()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(Token);
		await using Rig rig = new(session, Token);

		rig.Ui.OnConfirmPaste = static (_, _) => ValueTask.FromResult(false);

		_ = rig.Start();

		await rig.WaitForOutputAsync("READY TERM=");
		rig.Receive(Page.Paste("rm -rf nothing\nsecond\n"));
		await WaitUntilAsync(() => rig.Ui.ConfirmCalls == 1, Patience, "the question", Token);

		rig.Type("after\r");
		await rig.WaitForOutputAsync("GOT after");

		Assert.IsFalse(rig.Surface.Text.Contains("GOT rm", StringComparison.Ordinal));
		Assert.IsFalse(rig.Surface.Text.Contains("GOT second", StringComparison.Ordinal));
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Control_c_that_the_page_sends_interrupts_the_program_and_the_terminal_goes_on()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(Token);
		await using Rig rig = new(session, Token);

		_ = rig.Start();

		await rig.WaitForOutputAsync("READY TERM=");
		rig.Type("sleep\r");
		await rig.WaitForOutputAsync("SLEEPING");
		rig.Type("\u0003");
		await rig.WaitForOutputAsync("INT");
		rig.Type("after\r");
		await rig.WaitForOutputAsync("GOT after");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Text_that_is_not_ascii_goes_to_the_program_and_comes_back_unharmed()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(Token);
		await using Rig rig = new(session, Token);

		_ = rig.Start();

		await rig.WaitForOutputAsync("READY TERM=");
		rig.Type("hex \u00e9\u20ac\U0001F642\r");
		await rig.WaitForOutputAsync("HEX=c3a9e282acf09f9982");
		rig.Type("bytes\r");
		await rig.WaitForOutputAsync("\u001b[1;31mred\u001b[0m \u00e9 \u20ac \U0001F642");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_binary_message_reaches_the_program_byte_for_byte()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(Token);
		await using Rig rig = new(session, Token);

		_ = rig.Start();

		await rig.WaitForOutputAsync("READY TERM=");
		rig.Receive(Page.Binary("hex "u8.ToArray().Concat(new byte[] { 0xC3, 0xA9 }).Append((byte)'\r').ToArray()));
		await rig.WaitForOutputAsync("HEX=c3a9");
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_server_that_vanishes_ends_the_host_with_a_lost_connection_that_the_page_is_told_of()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(Token);
		await using Rig rig = new(session, Token);

		Task<TerminalHostEnd> run = rig.Start();

		await rig.WaitForOutputAsync("READY TERM=");
		await server.Sshd.KillServerAsync();

		TerminalHostEnd end = await run.WaitAsync(Patience, Token);

		Assert.AreEqual(new TerminalHostEnd(TerminalHostEndReason.SessionEnded, new TerminalEnd(TerminalEndReason.ConnectionLost)), end);
		Assert.AreEqual(new EndMessage("connectionLost", null), rig.Surface.Ends.Single());
	}

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task Disposing_the_host_leaves_the_session_open_and_usable_for_whoever_owns_it()
	{
		await using TerminalServer server = await Integration.RequireAsync(() => TerminalServer.StartAsync());
		await using SshTerminalSession session = await server.ConnectAsync(Token);
		Rig rig = new(session, Token);

		await using (rig)
		{
			_ = rig.Start(cols: 90, rows: 30);

			await rig.WaitForOutputAsync("READY TERM=");
		}

		Assert.IsFalse(session.Completion.IsCompleted, "the host has no right to end a session");

		TerminalScreen screen = new(session);

		await session.SendLineAsync("size", Token);

		string answer = await screen.ReadUntilAsync("SIZE=30 90", Patience, Token);

		Assert.Contains("SIZE=30 90", answer);
	}

	/// <summary>A host on a session, a page that acknowledges (or does not, as the test says) and the window around it.</summary>
	private sealed class Rig : IAsyncDisposable
	{
		private readonly CancellationToken _token;
		private long _postedChars;
		private long _lastSequence;
		private int _acknowledging;

		public Rig(SshTerminalSession session, CancellationToken token, int? ackWindowChars = null, bool acknowledging = true, RecordingArrayPool? pool = null)
		{
			_token = token;
			_acknowledging = acknowledging ? 1 : 0;

			Logger = new CapturingLogger();
			Host = new TerminalHost(
				session,
				Surface,
				Ui,
				new TerminalHostOptions
				{
					AckWindowChars = ackWindowChars ?? new TerminalHostOptions().AckWindowChars,
					Pool = pool ?? ArrayPool<byte>.Shared,
				},
				Logger);

			Surface.Posted += OnPosted;
		}

		public FakeSurface Surface { get; } = new();

		public FakeHostUi Ui { get; } = new();

		public CapturingLogger Logger { get; }

		public TerminalHost Host { get; }

		public Task<TerminalHostEnd>? Run { get; private set; }

		/// <summary>The characters of output that were posted to the page.</summary>
		public long PostedChars => Interlocked.Read(ref _postedChars);

		public Task<TerminalHostEnd> Start(int cols = 80, int rows = 24)
		{
			Run = Host.RunAsync(_token);
			Host.ReceiveFromPage(Page.Ready(cols, rows));

			return Run;
		}

		public void Receive(string message)
			=> Host.ReceiveFromPage(message);

		/// <summary>The person types: the page sends what the keys make.</summary>
		public void Type(string text)
			=> Host.ReceiveFromPage(Page.Input(text));

		/// <summary>From now on the page acknowledges what it is sent, and what it was sent already.</summary>
		public void StartAcknowledging()
		{
			_ = Interlocked.Exchange(ref _acknowledging, 1);

			long last = Interlocked.Read(ref _lastSequence);

			if (last > 0)
				Host.ReceiveFromPage(Page.Ack(last));
		}

		public async Task WaitForOutputAsync(string text)
			=> await WaitUntilAsync(() => Surface.Text.Contains(text, StringComparison.Ordinal), Patience, $"the output '{text}'", _token).ConfigureAwait(false);

		public async ValueTask DisposeAsync()
		{
			await Host.DisposeAsync().ConfigureAwait(false);

			if (Run is { } run)
			{
				try
				{
					_ = await run.WaitAsync(Patience, CancellationToken.None).ConfigureAwait(false);
				}
				catch (OperationCanceledException)
				{
					// A test that canceled the run on purpose.
				}
			}
		}

		private void OnPosted(string message)
		{
			using JsonDocument document = JsonDocument.Parse(message);
			JsonElement root = document.RootElement;

			if (root.GetProperty("t").GetString() is not "output")
				return;

			long sequence = root.GetProperty("s").GetInt64();

			_ = Interlocked.Add(ref _postedChars, root.GetProperty("d").GetString()!.Length);
			_ = Interlocked.Exchange(ref _lastSequence, sequence);

			if (Volatile.Read(ref _acknowledging) is 1)
				Host.ReceiveFromPage(Page.Ack(sequence));
		}
	}
}
