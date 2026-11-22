// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text.Json;
using FilenQ.Terminal.Bridge;

namespace FilenQ.Terminal.Tests.Bridge;

/// <summary>
/// A host with a session, a page and a window that a test drives by hand, and the pool and the logger that it looks at afterwards. Disposing it stops the
/// host and waits for <see cref="Run"/>, so no test leaves work behind.
/// </summary>
internal sealed class HostHarness : IAsyncDisposable
{
	private readonly CancellationToken _cancellationToken;

	public HostHarness(
		CancellationToken cancellationToken,
		int? ackWindowChars = null,
		TimeSpan? readyTimeout = null,
		bool confirmMultiLinePaste = true,
		TimeSpan? disposeTimeout = null,
		int? maxQueuedInputBytes = null,
		TerminalSize? sessionSize = null)
	{
		_cancellationToken = cancellationToken;

		TerminalHostOptions defaults = new();

		Pool = new RecordingArrayPool();
		Session = new FakeTerminalSession(sessionSize);
		Surface = new FakeSurface();
		Ui = new FakeHostUi();
		Logger = new CapturingLogger();
		Host = new TerminalHost(
			Session,
			Surface,
			Ui,
			new TerminalHostOptions
			{
				AckWindowChars = ackWindowChars ?? defaults.AckWindowChars,
				ReadyTimeout = readyTimeout ?? defaults.ReadyTimeout,
				ConfirmMultiLinePaste = confirmMultiLinePaste,
				DisposeTimeout = disposeTimeout ?? defaults.DisposeTimeout,
				MaxQueuedInputBytes = maxQueuedInputBytes ?? defaults.MaxQueuedInputBytes,
				Pool = Pool,
			},
			Logger);
	}

	public RecordingArrayPool Pool { get; }

	public FakeTerminalSession Session { get; }

	public FakeSurface Surface { get; }

	public FakeHostUi Ui { get; }

	public CapturingLogger Logger { get; }

	public TerminalHost Host { get; }

	/// <summary>The run of the host, once <see cref="Start"/> was called.</summary>
	public Task<TerminalHostEnd>? Run { get; private set; }

	public Task<TerminalHostEnd> Start()
		=> Run ??= Host.RunAsync(_cancellationToken);

	/// <summary>The page posts a message.</summary>
	public void Receive(string message)
		=> Host.ReceiveFromPage(message);

	/// <summary>Starts the host and has the page say that it is ready.</summary>
	public Task<TerminalHostEnd> StartReady(int cols = 80, int rows = 24)
	{
		Task<TerminalHostEnd> run = Start();

		Receive(Page.Ready(cols, rows));

		return run;
	}

	/// <summary>Has the page acknowledge every piece that it has been sent so far.</summary>
	public void AckEverythingPosted()
	{
		IReadOnlyList<OutputPiece> pieces = Surface.Pieces;

		if (pieces.Count > 0)
			Receive(Page.Ack(pieces[^1].Sequence));
	}

	/// <summary>Has the page acknowledge each piece as soon as it arrives, as a page that is fast enough does.</summary>
	public void AutoAcknowledge()
	{
		Surface.Posted += message =>
		{
			using JsonDocument document = JsonDocument.Parse(message);
			JsonElement root = document.RootElement;

			if (root.GetProperty("t").GetString() is "output")
				Receive(Page.Ack(root.GetProperty("s").GetInt64()));
		};
	}

	/// <summary>Whether any log entry holds this text.</summary>
	public bool LogMentions(string text)
		=> Logger.Messages.Any(message => message.Contains(text, StringComparison.Ordinal));

	public async ValueTask DisposeAsync()
	{
		await Host.DisposeAsync().ConfigureAwait(false);

		if (Run is { } run)
		{
			try
			{
				_ = await run.WaitAsync(TerminalTestHelpers.Patience, CancellationToken.None).ConfigureAwait(false);
			}
			catch (OperationCanceledException)
			{
				// A test that canceled the run on purpose.
			}
		}

		await Session.DisposeAsync().ConfigureAwait(false);
	}
}
