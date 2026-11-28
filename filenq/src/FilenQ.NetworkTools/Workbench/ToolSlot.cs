// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.NetworkTools.Workbench;

/// <summary>
/// The place where a window keeps what one tool is doing and what it last found: one run at a time, a way to stop it, and the last report. It is the whole logic of a tool's page that is not drawing, so
/// that a run that is stopped, repeated or finished late cannot show the wrong thing.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="RunAsync"/> is meant to be awaited from the thread of the window: the state changes, and <see cref="Changed"/> is raised, where the awaiting code continues. <see cref="Cancel"/> and
/// <see cref="Dispose"/> may be called from any thread. A run that was cancelled never changes the state when it ends, even if a new run has started since.
/// </para>
/// </remarks>
public sealed class ToolSlot : IDisposable
{
	private readonly Lock _gate = new();
	private CancellationTokenSource? _running;
	private long _run;
	private bool _disposed;

	/// <param name="tool">The tool whose runs this slot keeps.</param>
	public ToolSlot(NetworkTool tool)
	{
		Tool = tool;
	}

	/// <summary>Raised after the state changed: a run started, ended or was stopped, or a problem was set.</summary>
	public event EventHandler? Changed;

	/// <summary>The tool.</summary>
	public NetworkTool Tool { get; }

	/// <summary>True while a run is under way.</summary>
	public bool IsRunning { get; private set; }

	/// <summary>What the last run found; <see langword="null"/> while a run is under way and after a run that did not produce a report.</summary>
	public ToolReport? Report { get; private set; }

	/// <summary>What to tell the person instead of a report: that the form is not valid, that the run was stopped, or that it failed; <see langword="null"/> when there is a report or nothing has happened.</summary>
	public string? Problem { get; private set; }

	/// <summary>Counts every change of the state, so that a window can tell whether what it shows is current.</summary>
	public long Revision { get; private set; }

	/// <summary>Shows a problem with the form instead of the last report. It does nothing while a run is under way.</summary>
	public void SetProblem(string problem)
	{
		ArgumentException.ThrowIfNullOrEmpty(problem);

		lock (_gate)
		{
			if (IsRunning || _disposed)
				return;

			Report = null;
			Problem = problem;
			Revision++;
		}

		Changed?.Invoke(this, EventArgs.Empty);
	}

	/// <summary>
	/// Starts a run, unless one is under way, and returns when it has ended. The run's end is the new state: its report; or a problem for a run that failed (the type and the message of the exception, made safe
	/// to show) and none for a run that was stopped, which says so.
	/// </summary>
	/// <param name="run">The work: it makes the report, and ends early when the token says so.</param>
	/// <returns>False when a run was under way, or the slot was disposed, and nothing was started.</returns>
	public async Task<bool> RunAsync(Func<CancellationToken, Task<ToolReport>> run)
	{
		ArgumentNullException.ThrowIfNull(run);

		CancellationTokenSource source;
		long number;

		lock (_gate)
		{
			if (IsRunning || _disposed)
				return false;

			source = new CancellationTokenSource();
			_running = source;
			number = ++_run;
			IsRunning = true;
			Report = null;
			Problem = null;
			Revision++;
		}

		Changed?.Invoke(this, EventArgs.Empty);

		ToolReport? report = null;
		string? problem = null;

		try
		{
			report = await run(source.Token).ConfigureAwait(true);
		}
		catch (OperationCanceledException)
		{
			problem = "The check was stopped.";
		}
#pragma warning disable CA1031 // A run that fails in an unexpected way is shown to the person; it must not end the window.
		catch (Exception ex)
#pragma warning restore CA1031
		{
			problem = "The check failed: " + ToolText.Sanitize(ex.GetType().Name + (string.IsNullOrEmpty(ex.Message) ? string.Empty : " - " + ex.Message), 300);
		}

		bool changed = false;

		lock (_gate)
		{
			// A run that was stopped has already been replaced in the state: its late end must not change it.
			if (number == _run && ReferenceEquals(_running, source))
			{
				_running = null;
				IsRunning = false;
				Report = report;
				Problem = report is null ? problem ?? "The check ended without a report." : null;
				Revision++;
				changed = true;
			}
		}

		source.Dispose();

		if (changed)
			Changed?.Invoke(this, EventArgs.Empty);

		return true;
	}

	/// <summary>Stops the run that is under way, if there is one. The slot is free at once and says that the run was stopped; the run ends in its own time and changes nothing.</summary>
	public void Cancel()
	{
		CancellationTokenSource? source;

		lock (_gate)
		{
			source = _running;

			if (source is null)
				return;

			_running = null;
			IsRunning = false;
			Report = null;
			Problem = "The check was stopped.";
			Revision++;
		}

		CancelQuietly(source);
		Changed?.Invoke(this, EventArgs.Empty);
	}

	/// <summary>Stops the run that is under way and refuses new ones.</summary>
	public void Dispose()
	{
		CancellationTokenSource? source;

		lock (_gate)
		{
			if (_disposed)
				return;

			_disposed = true;
			source = _running;
			_running = null;
			IsRunning = false;
		}

		if (source is not null)
			CancelQuietly(source);
	}

	private static void CancelQuietly(CancellationTokenSource source)
	{
		try
		{
			source.Cancel();
		}
		catch (ObjectDisposedException)
		{
			// The run ended and disposed its source between the moment this one was taken and now: there is nothing left to stop.
		}
	}
}
