// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Terminal.Bridge;

namespace FilenQ.Terminal.Tests.Bridge;

/// <summary>The window around the terminal, as a test sees it: it records what the host showed and asked, and answers as the test says.</summary>
internal sealed class FakeHostUi : ITerminalHostUi
{
	private readonly object _gate = new();
	private readonly List<string?> _titles = [];
	private readonly List<PasteRequest> _pasteRequests = [];
	private readonly List<Uri> _links = [];
	private readonly List<TerminalHostProblem> _problems = [];
	private int _openCalls;
	private int _confirmCalls;

	/// <summary>What the person answers to a paste: yes, unless the test says otherwise. May block, or throw.</summary>
	public Func<PasteRequest, CancellationToken, ValueTask<bool>> OnConfirmPaste { get; set; } = static (_, _) => ValueTask.FromResult(true);

	/// <summary>What opening a link does. May block, or throw.</summary>
	public Func<Uri, CancellationToken, ValueTask> OnOpenLink { get; set; } = static (_, _) => ValueTask.CompletedTask;

	/// <summary>Runs inside every title change. May throw.</summary>
	public Action<string?>? OnTitle { get; set; }

	/// <summary>Runs inside every problem report. May throw.</summary>
	public Action<TerminalHostProblem>? OnProblem { get; set; }

	public IReadOnlyList<string?> Titles
	{
		get
		{
			lock (_gate)
				return [.. _titles];
		}
	}

	public IReadOnlyList<PasteRequest> PasteRequests
	{
		get
		{
			lock (_gate)
				return [.. _pasteRequests];
		}
	}

	public IReadOnlyList<Uri> Links
	{
		get
		{
			lock (_gate)
				return [.. _links];
		}
	}

	public IReadOnlyList<TerminalHostProblem> Problems
	{
		get
		{
			lock (_gate)
				return [.. _problems];
		}
	}

	/// <summary>How many pastes were put to the person (the ones that wait in <see cref="OnConfirmPaste"/> too).</summary>
	public int ConfirmCalls => Volatile.Read(ref _confirmCalls);

	/// <summary>How many links were offered (the ones that wait in <see cref="OnOpenLink"/> too).</summary>
	public int OpenCalls => Volatile.Read(ref _openCalls);

	public void TitleChanged(string? title)
	{
		lock (_gate)
			_titles.Add(title);

		OnTitle?.Invoke(title);
	}

	public async ValueTask<bool> ConfirmPasteAsync(PasteRequest request, CancellationToken cancellationToken)
	{
		lock (_gate)
			_pasteRequests.Add(request);

		_ = Interlocked.Increment(ref _confirmCalls);

		return await OnConfirmPaste(request, cancellationToken).ConfigureAwait(false);
	}

	public async ValueTask OpenLinkAsync(Uri link, CancellationToken cancellationToken)
	{
		lock (_gate)
			_links.Add(link);

		_ = Interlocked.Increment(ref _openCalls);

		await OnOpenLink(link, cancellationToken).ConfigureAwait(false);
	}

	public void Problem(TerminalHostProblem problem)
	{
		lock (_gate)
			_problems.Add(problem);

		OnProblem?.Invoke(problem);
	}
}
