// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Terminal;
using FilenQ.Terminal.Bridge;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;

namespace Files.App.Workspace.Terminal
{
	/// <summary>
	/// One run of a terminal tab: the session (SSH, or a shell of this computer), the page that draws it and the host that serves the page from the session. They are created
	/// together and disposed together, in the order that stops the work first; a terminal that is started again is a new run, because a page that showed one session is not reused.
	/// </summary>
	internal sealed partial class TerminalRun(ITerminalSession session, TerminalWebSurface surface, TerminalHost host, DispatcherQueue dispatcher, ILogger logger) : IAsyncDisposable
	{
		private int _disposed;

		public ITerminalSession Session { get; } = session;

		public TerminalWebSurface Surface { get; } = surface;

		public TerminalHost Host { get; } = host;

		/// <summary>
		/// Takes the page out of the window (at once: the host then fails to reach it and stops), stops the host and closes the session. Nothing here throws, and calling it
		/// twice is fine. It does not wait for the window: closing the page is queued on the UI thread.
		/// </summary>
		public async ValueTask DisposeAsync()
		{
			if (Interlocked.Exchange(ref _disposed, 1) is 1)
				return;

			if (!dispatcher.TryEnqueue(CloseSurface))
				logger.LogWarning("The page of a terminal could not be closed: the window is closing.");

			await StopAsync(Host.DisposeAsync, "host");
			await StopAsync(Session.DisposeAsync, "session");
		}

		private void CloseSurface()
		{
			try
			{
				Surface.Dispose();
			}
			catch (Exception ex)
			{
				logger.LogWarning("The page of a terminal could not be closed: {Type}.", ex.GetType().Name);
			}
		}

		private async ValueTask StopAsync(Func<ValueTask> stop, string what)
		{
			try
			{
				await stop();
			}
			catch (Exception ex)
			{
				logger.LogWarning("The {What} of a terminal could not be stopped: {Type}.", what, ex.GetType().Name);
			}
		}
	}
}
