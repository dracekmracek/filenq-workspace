// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Buffers;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilenQ.Terminal.Bridge;

/// <summary>
/// Connects a <see cref="ITerminalSession"/> to the page that draws it, over the message protocol of <c>docs/DECISIONS/ADR-003-terminal-rendering.md</c>
/// (version 1): the output of the program goes to the page as decoded text in numbered pieces, and the page says which pieces it has drawn, so that a
/// slow page holds the program back instead of filling the memory; what the person types, pastes and clicks, and the size of the window, come
/// back as messages from the page, and every one of them is read strictly and checked before it does anything (see <see cref="PageMessageReader"/>).
/// </summary>
/// <remarks>
/// <para>
/// The page is untrusted, like the server whose output it shows: a message that does not fit the protocol is ignored and logged by its reason,
/// never with its content. What is pasted is cleaned of everything that a terminal acts on and is shown to the person first when it holds a line break;
/// a link is offered only when it is a plain <c>http</c> or <c>https</c> address, and is opened by nobody but the person; a title is cleaned and cut.
/// </para>
/// <para>
/// The host does not own the session, the surface or the window: whoever created them disposes them. A host serves one page and one session, once.
/// </para>
/// </remarks>
public sealed class TerminalHost : IAsyncDisposable
{
	private const int Waiting = 0;
	private const int Running = 1;
	private const int Stopped = 2;

	/// <summary>How much of the output is taken from the session at a time.</summary>
	private const int ReadChunkBytes = 32 * 1024;

	/// <summary>How many links and pastes may wait for the person: the window shows one at a time.</summary>
	private const int MaxPendingRequests = 4;

	private readonly ITerminalSession _session;
	private readonly ITerminalSurface _surface;
	private readonly ITerminalHostUi _ui;
	private readonly TerminalHostOptions _options;
	private readonly ILogger _logger;
	private readonly ArrayPool<byte> _pool;
	private readonly AckWindow _window;
	private readonly TaskCompletionSource<ReadyMessage> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
	private readonly Channel<InputChunk> _input = Channel.CreateUnbounded<InputChunk>(new UnboundedChannelOptions { SingleReader = true });
	private readonly Channel<TerminalSize> _sizes = Channel.CreateBounded<TerminalSize>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
	private readonly Channel<Func<CancellationToken, ValueTask>> _requests = Channel.CreateBounded<Func<CancellationToken, ValueTask>>(new BoundedChannelOptions(MaxPendingRequests) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });

	// Canceled when the host is disposed. Not disposed on purpose: it has no timer and no wait handle, and a call that races the end must still read its token.
	private readonly CancellationTokenSource _lifetime = new();

	private long _queuedInputBytes;
	private int _state;
	private int _started;
	private int _disposed;

	/// <param name="session">The terminal whose output is shown. It is not owned.</param>
	/// <param name="surface">The page that draws it.</param>
	/// <param name="ui">The window around it, which a person is asked and told things in.</param>
	/// <param name="options">The settings; the defaults when null.</param>
	/// <param name="logger">Where the host logs by reasons and types; nothing is logged when null.</param>
	public TerminalHost(ITerminalSession session, ITerminalSurface surface, ITerminalHostUi ui, TerminalHostOptions? options = null, ILogger? logger = null)
	{
		ArgumentNullException.ThrowIfNull(session);
		ArgumentNullException.ThrowIfNull(surface);
		ArgumentNullException.ThrowIfNull(ui);

		options ??= new TerminalHostOptions();
		options.Validate();

		_session = session;
		_surface = surface;
		_ui = ui;
		_options = options;
		_logger = logger ?? NullLogger.Instance;
		_pool = options.Pool;
		_window = new AckWindow(options.AckWindowChars);
	}

	/// <summary>Test seam: the characters that were sent to the page and are not acknowledged.</summary>
	internal long CharsInFlight
		=> _window.InFlight;

	/// <summary>Test seam: the most characters that were ever in flight.</summary>
	internal long PeakCharsInFlight
		=> _window.PeakInFlight;

	/// <summary>Test seam: the bytes of input that wait for the program.</summary>
	internal long QueuedInputBytes
		=> Interlocked.Read(ref _queuedInputBytes);

	/// <summary>
	/// Hands over a message that the page posted. Can be called from any thread, and never throws for what the page sent: a message that is not accepted is
	/// logged by its reason and dropped. Nothing is done with anything before the page has said that it is ready, or after the host has stopped.
	/// </summary>
	public void ReceiveFromPage(string message)
	{
		if (Volatile.Read(ref _state) is Stopped)
			return;

		PageMessage? parsed = null;
		MessageProblem problem = MessageProblem.NotJson;

		if (message is null || !PageMessageReader.TryRead(message, out parsed, out problem))
		{
			TerminalLog.PageMessageRefused(_logger, problem);

			return;
		}

		Handle(parsed);
	}

	/// <summary>
	/// Serves the page until the session ends: waits for the page to be ready, gives the session the size of the page, then sends the output and
	/// carries out what the page asks, and finally tells the page how the session ended. Call it once.
	/// </summary>
	/// <returns>How the host ended. It never fails for what the page or the session did; it is canceled only by <paramref name="cancellationToken"/>.</returns>
	/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled. Everything is stopped.</exception>
	/// <exception cref="ObjectDisposedException">The host was disposed.</exception>
	/// <exception cref="InvalidOperationException">The host was started before.</exception>
	public async Task<TerminalHostEnd> RunAsync(CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) is 1, this);

		if (Interlocked.Exchange(ref _started, 1) is 1)
			throw new InvalidOperationException("The terminal host has been started before.");

		try
		{
			return await RunCoreAsync(cancellationToken).ConfigureAwait(false);
		}
		finally
		{
			_ = _finished.TrySetResult();
		}
	}

	/// <summary>Stops the host: pending work is canceled, and what was typed and not yet sent is dropped (cleared). Does not dispose the session. Calling it twice is fine.</summary>
	public async ValueTask DisposeAsync()
	{
		if (Interlocked.Exchange(ref _disposed, 1) is 1)
			return;

		Volatile.Write(ref _state, Stopped);

		await _lifetime.CancelAsync().ConfigureAwait(false);

		CompleteChannels();

		if (Volatile.Read(ref _started) is 1)
		{
			try
			{
				await _finished.Task.WaitAsync(_options.DisposeTimeout).ConfigureAwait(false);
			}
			catch (TimeoutException)
			{
				TerminalLog.BridgeCloseTimedOut(_logger);
			}
		}

		DrainInput();
	}

	private async Task<TerminalHostEnd> RunCoreAsync(CancellationToken cancellationToken)
	{
		using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
		CancellationToken token = linked.Token;
		Task[] loops = [];

		try
		{
			ReadyMessage? ready = await WaitForReadyAsync(token).ConfigureAwait(false);

			if (ready is null)
				return new TerminalHostEnd(TerminalHostEndReason.PageNotReady);

			if (ready.Version != BridgeLimits.ProtocolVersion)
				return new TerminalHostEnd(TerminalHostEndReason.PageVersionNotSupported);

			// The session started with a size that was a guess: it gets the one that the page measured.
			TerminalSize applied = _session.Size;

			if (ready.Size != applied)
			{
				try
				{
					await _session.ResizeAsync(ready.Size, token).ConfigureAwait(false);

					applied = ready.Size;
				}
				catch (Exception ex) when (ex is TerminalException or ObjectDisposedException)
				{
					// The session is over; the pump of the output finds that out and tells the page.
				}
			}

			loops = [WriteInputAsync(token), ApplyResizesAsync(applied, token), RunRequestsAsync(token)];

			return await PumpOutputAsync(token).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && _lifetime.IsCancellationRequested)
		{
			return new TerminalHostEnd(TerminalHostEndReason.Disposed);
		}
		finally
		{
			Volatile.Write(ref _state, Stopped);

			await linked.CancelAsync().ConfigureAwait(false);

			CompleteChannels();

			await StopAsync(loops).ConfigureAwait(false);

			DrainInput();
		}
	}

	/// <returns>The message of the page that says it is ready; <see langword="null"/> when it was not in time.</returns>
	private async Task<ReadyMessage?> WaitForReadyAsync(CancellationToken token)
	{
		try
		{
			return await _ready.Task.WaitAsync(_options.ReadyTimeout, token).ConfigureAwait(false);
		}
		catch (TimeoutException)
		{
			// Whatever the page says after this is too late.
			Volatile.Write(ref _state, Stopped);

			TerminalLog.PageNotReady(_logger, _options.ReadyTimeout);

			return null;
		}
	}

	private async Task StopAsync(Task[] loops)
	{
		if (loops.Length is 0)
			return;

		try
		{
			await Task.WhenAll(loops).WaitAsync(_options.DisposeTimeout).ConfigureAwait(false);
		}
		catch (TimeoutException)
		{
			TerminalLog.BridgeCloseTimedOut(_logger);
		}
	}

	private void CompleteChannels()
	{
		_ = _input.Writer.TryComplete();
		_ = _sizes.Writer.TryComplete();
		_ = _requests.Writer.TryComplete();
	}

	private void Handle(PageMessage message)
	{
		if (message is ReadyMessage ready)
		{
			HandleReady(ready);

			return;
		}

		int state = Volatile.Read(ref _state);

		if (state is not Running)
		{
			if (state is Waiting)
				TerminalLog.ProtocolViolated(_logger, ProtocolViolation.MessageBeforeReady);

			return;
		}

		switch (message)
		{
			case InputMessage input:
				QueueText(input.Text);
				break;

			case BinaryInputMessage binary:
				QueueInput(binary.Bytes, binary.Bytes.Length, pooled: false);
				break;

			case AckMessage ack:
				if (!_window.Acknowledge(ack.Sequence))
					TerminalLog.ProtocolViolated(_logger, ProtocolViolation.UnknownAcknowledgement);

				break;

			case SizeMessage size:
				_ = _sizes.Writer.TryWrite(size.Size);
				break;

			case TitleMessage title:
				NotifyTitle(TerminalTitleText.Clean(title.Text));
				break;

			case LinkMessage link:
				HandleLink(link.Url);
				break;

			case PasteMessage paste:
				HandlePaste(paste);
				break;
		}
	}

	private void HandleReady(ReadyMessage ready)
	{
		int next = ready.Version == BridgeLimits.ProtocolVersion ? Running : Stopped;
		int previous = Interlocked.CompareExchange(ref _state, next, Waiting);

		if (previous is not Waiting)
		{
			if (previous is Running)
				TerminalLog.ProtocolViolated(_logger, ProtocolViolation.DuplicateReady);

			return;
		}

		if (next is Stopped)
			TerminalLog.PageVersionNotSupported(_logger, ready.Version, BridgeLimits.ProtocolVersion);

		_ = _ready.TrySetResult(ready);
	}

	private void HandleLink(string url)
	{
		if (!TerminalLinkPolicy.TryAccept(url, out Uri? link))
		{
			TerminalLog.LinkNotOffered(_logger);

			return;
		}

		Enqueue(token => _ui.OpenLinkAsync(link, token));
	}

	private void HandlePaste(PasteMessage paste)
	{
		// The size is that of the text as the page sent it, and cleaning only ever makes a text shorter. A page that cuts a larger paste short sends one
		// character more than the limit, so that the person is told and does not get the first part of it.
		if (paste.Text.Length > BridgeLimits.MaxPasteChars)
		{
			ReportProblem(TerminalHostProblem.PasteTooLarge);

			return;
		}

		string cleaned = TerminalPaste.Clean(paste.Text);

		if (cleaned.Length is 0)
			return;

		int lineBreaks = TerminalPaste.CountLineBreaks(cleaned);

		if (lineBreaks is 0 || !_options.ConfirmMultiLinePaste)
		{
			QueueInput(TerminalPaste.ToBytes(cleaned, paste.Bracketed));

			return;
		}

		PasteRequest request = new(cleaned, lineBreaks, paste.Bracketed);

		Enqueue(async token =>
		{
			if (await _ui.ConfirmPasteAsync(request, token).ConfigureAwait(false))
				QueueInput(TerminalPaste.ToBytes(cleaned, paste.Bracketed));
		});
	}

	private void Enqueue(Func<CancellationToken, ValueTask> request)
	{
		if (!_requests.Writer.TryWrite(request))
			TerminalLog.ProtocolViolated(_logger, ProtocolViolation.TooManyRequests);
	}

	private void QueueText(string text)
	{
		byte[] rented = _pool.Rent(Encoding.UTF8.GetMaxByteCount(text.Length));
		int length = Encoding.UTF8.GetBytes(text, rented);

		QueueInput(rented, length, pooled: true);
	}

	private void QueueInput(byte[] bytes)
		=> QueueInput(bytes, bytes.Length, pooled: false);

	private void QueueInput(byte[] array, int length, bool pooled)
	{
		InputChunk chunk = new(array, length, pooled);
		bool overBudget = Interlocked.Add(ref _queuedInputBytes, length) > _options.MaxQueuedInputBytes;

		if (!overBudget && _input.Writer.TryWrite(chunk))
			return;

		// Not queued: the program does not read what it is sent, or nothing reads the queue any more.
		_ = Interlocked.Add(ref _queuedInputBytes, -length);

		Release(in chunk);

		if (overBudget)
		{
			TerminalLog.InputDropped(_logger, _options.MaxQueuedInputBytes);
			ReportProblem(TerminalHostProblem.InputDropped);
		}
	}

	/// <summary>Whatever held typed or pasted text is cleared, and goes back to the pool if it came from there.</summary>
	private void Release(in InputChunk chunk)
	{
		if (chunk.Pooled)
			_pool.Return(chunk.Array, clearArray: true);
		else
			Array.Clear(chunk.Array);
	}

	private void DrainInput()
	{
		while (_input.Reader.TryRead(out InputChunk chunk))
		{
			_ = Interlocked.Add(ref _queuedInputBytes, -chunk.Length);

			Release(in chunk);
		}
	}

	private async Task WriteInputAsync(CancellationToken token)
	{
		try
		{
			await foreach (InputChunk chunk in _input.Reader.ReadAllAsync(token).ConfigureAwait(false))
			{
				bool failed = false;

				try
				{
					await _session.WriteAsync(chunk.Array.AsMemory(0, chunk.Length), token).ConfigureAwait(false);
				}
				catch (Exception ex) when (ex is TerminalException or ObjectDisposedException)
				{
					// The session is over: what else was typed has nowhere to go, and the pump of the output tells the page.
					failed = true;
				}
				finally
				{
					_ = Interlocked.Add(ref _queuedInputBytes, -chunk.Length);

					Release(in chunk);
				}

				if (failed)
					break;
			}
		}
		catch (OperationCanceledException) when (token.IsCancellationRequested)
		{
		}
		finally
		{
			_ = _input.Writer.TryComplete();

			DrainInput();
		}
	}

	private async Task ApplyResizesAsync(TerminalSize applied, CancellationToken token)
	{
		try
		{
			await foreach (TerminalSize size in _sizes.Reader.ReadAllAsync(token).ConfigureAwait(false))
			{
				if (size == applied)
					continue;

				try
				{
					await _session.ResizeAsync(size, token).ConfigureAwait(false);

					applied = size;
				}
				catch (Exception ex) when (ex is TerminalException or ObjectDisposedException)
				{
					break;
				}
			}
		}
		catch (OperationCanceledException) when (token.IsCancellationRequested)
		{
		}
	}

	private async Task RunRequestsAsync(CancellationToken token)
	{
		try
		{
			await foreach (Func<CancellationToken, ValueTask> request in _requests.Reader.ReadAllAsync(token).ConfigureAwait(false))
			{
				try
				{
					await request(token).ConfigureAwait(false);
				}
				catch (OperationCanceledException) when (token.IsCancellationRequested)
				{
					throw;
				}
#pragma warning disable CA1031 // A callback of the window that fails must not stop the terminal: it is logged by its type and the next request is served.
				catch (Exception ex)
				{
					TerminalLog.UiCallbackFailed(_logger, ex.GetType());
				}
#pragma warning restore CA1031
			}
		}
		catch (OperationCanceledException) when (token.IsCancellationRequested)
		{
		}
	}

	private async Task<TerminalHostEnd> PumpOutputAsync(CancellationToken token)
	{
		byte[] bytes = _pool.Rent(ReadChunkBytes);
		char[] chars = ArrayPool<char>.Shared.Rent(Utf8StreamDecoder.MaxChars(ReadChunkBytes));
		Utf8StreamDecoder decoder = new();

		try
		{
			while (true)
			{
				int read;

				try
				{
					read = await _session.ReadAsync(bytes.AsMemory(0, ReadChunkBytes), token).ConfigureAwait(false);
				}
				catch (ObjectDisposedException)
				{
					break;
				}

				if (read is 0)
					break;

				int count = decoder.Decode(bytes.AsSpan(0, read), chars);

				if (count > 0 && !await TrySendOutputAsync(chars.AsMemory(0, count), token).ConfigureAwait(false))
					return new TerminalHostEnd(TerminalHostEndReason.SurfaceFailed);
			}

			// A character that was cut off by the end of the output.
			int tail = decoder.Finish(chars);

			if (tail > 0 && !await TrySendOutputAsync(chars.AsMemory(0, tail), token).ConfigureAwait(false))
				return new TerminalHostEnd(TerminalHostEndReason.SurfaceFailed);

			TerminalEnd end = await _session.Completion.WaitAsync(token).ConfigureAwait(false);

			if (!await TryPostAsync(HostMessageWriter.End(end), token).ConfigureAwait(false))
				return new TerminalHostEnd(TerminalHostEndReason.SurfaceFailed);

			return new TerminalHostEnd(TerminalHostEndReason.SessionEnded, end);
		}
		finally
		{
			_pool.Return(bytes, clearArray: true);
			ArrayPool<char>.Shared.Return(chars, clearArray: true);
		}
	}

	private async ValueTask<bool> TrySendOutputAsync(ReadOnlyMemory<char> text, CancellationToken token)
	{
		long sequence = await _window.ReserveAsync(text.Length, token).ConfigureAwait(false);

		return await TryPostAsync(HostMessageWriter.Output(sequence, text.Span), token).ConfigureAwait(false);
	}

	/// <returns>False when the page cannot be reached any more.</returns>
	private async ValueTask<bool> TryPostAsync(string message, CancellationToken token)
	{
		try
		{
			await _surface.PostAsync(message, token).ConfigureAwait(false);

			return true;
		}
#pragma warning disable CA1031 // Whatever the surface throws means that the page is gone; it is logged by its type.
		catch (Exception ex)
		{
			// The host is stopping: what the surface said about it is no failure of the page.
			token.ThrowIfCancellationRequested();

			TerminalLog.SurfaceFailed(_logger, ex.GetType());

			return false;
		}
#pragma warning restore CA1031
	}

	private void NotifyTitle(string? title)
	{
		try
		{
			_ui.TitleChanged(title);
		}
#pragma warning disable CA1031 // A callback of the window that fails must not stop the terminal.
		catch (Exception ex)
		{
			TerminalLog.UiCallbackFailed(_logger, ex.GetType());
		}
#pragma warning restore CA1031
	}

	private void ReportProblem(TerminalHostProblem problem)
	{
		try
		{
			_ui.Problem(problem);
		}
#pragma warning disable CA1031 // A callback of the window that fails must not stop the terminal.
		catch (Exception ex)
		{
			TerminalLog.UiCallbackFailed(_logger, ex.GetType());
		}
#pragma warning restore CA1031
	}

	private readonly record struct InputChunk(byte[] Array, int Length, bool Pooled);
}
