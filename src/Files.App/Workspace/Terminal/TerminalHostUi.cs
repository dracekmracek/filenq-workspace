// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Files.App.Workspace.Remote;
using FilenQ.Terminal.Bridge;
using Microsoft.UI.Dispatching;

namespace Files.App.Workspace.Terminal
{
	/// <summary>
	/// The window around a terminal, as <see cref="TerminalHost"/> sees it: the title of the program goes to the page that owns the terminal, a problem is shown there,
	/// and a paste with line breaks or a link is asked about in a dialog (the same queue of dialogs that the questions of a connection use).
	/// </summary>
	/// <param name="dispatcher">The UI thread. Titles and problems are handed to the callbacks on it.</param>
	/// <param name="titleChanged">Called with the cleaned title of the program, or <see langword="null"/> when the program cleared it.</param>
	/// <param name="problem">Called when something that was typed or pasted was refused or lost.</param>
	internal sealed class TerminalHostUi(DispatcherQueue dispatcher, Action<string?> titleChanged, Action<TerminalHostProblem> problem) : ITerminalHostUi
	{
		public void TitleChanged(string? title)
			=> _ = dispatcher.TryEnqueue(() => titleChanged(title));

		public void Problem(TerminalHostProblem value)
			=> _ = dispatcher.TryEnqueue(() => problem(value));

		public async ValueTask<bool> ConfirmPasteAsync(PasteRequest request, CancellationToken cancellationToken)
			=> await RemoteInteraction.Instance.ConfirmPasteAsync(request.Text, request.LineBreaks, cancellationToken);

		public async ValueTask OpenLinkAsync(Uri link, CancellationToken cancellationToken)
		{
			if (!await RemoteInteraction.Instance.ConfirmOpenLinkAsync(link.AbsoluteUri, cancellationToken))
				return;

			_ = await Windows.System.Launcher.LaunchUriAsync(link);
		}
	}
}
