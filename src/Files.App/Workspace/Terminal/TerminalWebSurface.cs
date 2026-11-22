// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Terminal.Bridge;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using System.Globalization;
using System.IO;

namespace Files.App.Workspace.Terminal
{
	/// <summary>Why the terminal page cannot be used any more, once it was started.</summary>
	internal enum TerminalViewFailure
	{
		/// <summary>The process that draws the page, or the browser, ended or failed.</summary>
		ProcessFailed,
	}

	/// <summary>The terminal page could not be started; the message says why, in words that are shown to the person.</summary>
	internal sealed class TerminalViewStartException(string message, Exception? innerException = null) : Exception(message, innerException);

	/// <summary>
	/// The page of the terminal (<c>Assets/Terminal/terminal.html</c>, xterm.js) in a WebView2 of its own. It is a surface for <see cref="TerminalHost"/>: what the host posts goes
	/// to the page, and what the page posts is handed to the host. The page is served from a folder of the installation through a virtual host name, so that it needs no
	/// network and nothing else can be loaded into it; it is allowed nothing else a web page can be (no new windows, no downloads, no permissions, no navigation away).
	/// </summary>
	/// <remarks>
	/// Created, started and disposed on the UI thread. It is created once for a terminal and kept while the tab is switched away from; a page that failed is not reused
	/// (the connection it showed is over by then).
	/// </remarks>
	internal sealed partial class TerminalWebSurface(DispatcherQueue dispatcher, ILogger logger) : ITerminalSurface, IDisposable
	{
		/// <summary>The name that the folder of the page is served under. It ends in <c>.example</c>, which is reserved: it never names a real server.</summary>
		private const string HostName = "filenq-terminal.example";

		private const string PagePath = "/terminal.html";

		private readonly WebView2 _view = new()
		{
			HorizontalAlignment = HorizontalAlignment.Stretch,
			VerticalAlignment = VerticalAlignment.Stretch,
		};

		private TerminalHost? _host;
		private Panel? _parent;
		private volatile bool _disposed;

		/// <summary>Raised on the UI thread when the page cannot be used any more.</summary>
		public event EventHandler<TerminalViewFailure>? Failed;

		/// <summary>The folder of the page, in the installation.</summary>
		public static string AssetsFolder
			=> Path.Combine(AppContext.BaseDirectory, "Assets", "Terminal");

		/// <summary>Checks what the page needs before anybody is asked for a password: its files, and a WebView2 runtime.</summary>
		/// <exception cref="TerminalViewStartException">The page cannot be started.</exception>
		public static async Task EnsureAvailableAsync()
		{
			if (!File.Exists(Path.Combine(AssetsFolder, "terminal.html")))
				throw new TerminalViewStartException(TerminalTabText.AssetsMissing);

			try
			{
				_ = await TerminalWebViewEnvironment.GetAsync();
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				throw new TerminalViewStartException(ex.Message, ex);
			}
		}

		/// <summary>Hands the messages of the page to a host. Call it before <see cref="StartAsync"/>: the page says that it is ready once, and a message nobody takes is lost.</summary>
		public void Attach(TerminalHost host)
		{
			ArgumentNullException.ThrowIfNull(host);

			_host = host;
		}

		/// <summary>Puts the page into <paramref name="parent"/> and loads it. The host gets the messages of the page from now on.</summary>
		/// <param name="windowsBuild">The Windows build number when the session is a shell of this computer in a pseudo-console (the page then emulates how ConPTY redraws lines); 0 for any other session.</param>
		/// <exception cref="TerminalViewStartException">The page cannot be started.</exception>
		/// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
		public async Task StartAsync(Panel parent, bool dark, bool screenReader, int windowsBuild, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(parent);
			ObjectDisposedException.ThrowIf(_disposed, this);

			try
			{
				var environment = await TerminalWebViewEnvironment.GetAsync();
				cancellationToken.ThrowIfCancellationRequested();

				_parent = parent;
				parent.Children.Add(_view);

				await _view.EnsureCoreWebView2Async(environment);
				cancellationToken.ThrowIfCancellationRequested();
				ObjectDisposedException.ThrowIf(_disposed, this);

				var core = _view.CoreWebView2;
				Harden(core);
				SetDark(dark);

				core.SetVirtualHostNameToFolderMapping(HostName, AssetsFolder, CoreWebView2HostResourceAccessKind.DenyCors);
				core.NavigationStarting += Core_NavigationStarting;
				core.NewWindowRequested += Core_NewWindowRequested;
				core.PermissionRequested += Core_PermissionRequested;
				core.DownloadStarting += Core_DownloadStarting;
				core.WebMessageReceived += Core_WebMessageReceived;
				core.ProcessFailed += Core_ProcessFailed;

				var query = windowsBuild > 0
					? string.Create(CultureInfo.InvariantCulture, $"?sr={(screenReader ? 1 : 0)}&winbuild={windowsBuild}")
					: $"?sr={(screenReader ? 1 : 0)}";

				core.Navigate($"https://{HostName}{PagePath}{query}");
			}
			catch (Exception ex) when (ex is not (OperationCanceledException or ObjectDisposedException or TerminalViewStartException))
			{
				throw new TerminalViewStartException(ex.Message, ex);
			}
		}

		/// <summary>Follows the theme of the application: the page reads it as the color scheme that the browser prefers.</summary>
		public void SetDark(bool dark)
		{
			if (_disposed || _view.CoreWebView2 is not { } core)
				return;

			core.Profile.PreferredColorScheme = dark ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Light;
		}

		/// <summary>Gives the keyboard to the page, so that what is typed goes to the terminal.</summary>
		public void FocusPage()
		{
			if (!_disposed)
				_ = _view.Focus(FocusState.Programmatic);
		}

		/// <inheritdoc/>
		public ValueTask PostAsync(string message, CancellationToken cancellationToken)
		{
			var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

			var enqueued = dispatcher.TryEnqueue(() =>
			{
				try
				{
					if (_disposed || _view.CoreWebView2 is not { } core)
						throw new ObjectDisposedException(nameof(TerminalWebSurface));

					core.PostWebMessageAsString(message);
					completion.TrySetResult();
				}
				catch (Exception ex)
				{
					completion.TrySetException(ex);
				}
			});

			if (!enqueued)
				return ValueTask.FromException(new InvalidOperationException("The window is closing, so the page cannot be reached."));

			return new ValueTask(completion.Task.WaitAsync(cancellationToken));
		}

		/// <summary>Takes the page out of the window and closes it. Call it on the UI thread; calling it twice is fine.</summary>
		public void Dispose()
		{
			if (_disposed)
				return;

			_disposed = true;
			_host = null;

			if (_view.CoreWebView2 is { } core)
			{
				core.WebMessageReceived -= Core_WebMessageReceived;
				core.ProcessFailed -= Core_ProcessFailed;
			}

			_ = _parent?.Children.Remove(_view);
			_view.Close();
		}

		private static void Harden(CoreWebView2 core)
		{
			var settings = core.Settings;
			settings.AreDevToolsEnabled = false;
			settings.AreDefaultContextMenusEnabled = false;
			settings.AreBrowserAcceleratorKeysEnabled = false;
			settings.AreHostObjectsAllowed = false;
			settings.AreDefaultScriptDialogsEnabled = false;
			settings.IsBuiltInErrorPageEnabled = false;
			settings.IsStatusBarEnabled = false;
			settings.IsZoomControlEnabled = false;
			settings.IsPasswordAutosaveEnabled = false;
			settings.IsGeneralAutofillEnabled = false;
			settings.IsScriptEnabled = true;
			settings.IsWebMessageEnabled = true;
		}

		/// <summary>Only the page itself is loaded; a link, a redirect or a script that tries to go anywhere else is stopped.</summary>
		private static void Core_NavigationStarting(CoreWebView2 sender, CoreWebView2NavigationStartingEventArgs args)
		{
			if (!Uri.TryCreate(args.Uri, UriKind.Absolute, out var target) ||
				target.Scheme != Uri.UriSchemeHttps ||
				!string.Equals(target.Host, HostName, StringComparison.OrdinalIgnoreCase) ||
				!string.Equals(target.AbsolutePath, PagePath, StringComparison.Ordinal))
				args.Cancel = true;
		}

		private static void Core_NewWindowRequested(CoreWebView2 sender, CoreWebView2NewWindowRequestedEventArgs args)
			=> args.Handled = true;

		private static void Core_PermissionRequested(CoreWebView2 sender, CoreWebView2PermissionRequestedEventArgs args)
			=> args.State = CoreWebView2PermissionState.Deny;

		private static void Core_DownloadStarting(CoreWebView2 sender, CoreWebView2DownloadStartingEventArgs args)
		{
			args.Cancel = true;
			args.Handled = true;
		}

		private void Core_WebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
		{
			string message;

			try
			{
				message = args.TryGetWebMessageAsString();
			}
			catch (ArgumentException)
			{
				// Not a string: the page only posts strings, so this is not from the page.
				return;
			}

			_host?.ReceiveFromPage(message);
		}

		private void Core_ProcessFailed(CoreWebView2 sender, CoreWebView2ProcessFailedEventArgs args)
		{
			var kind = args.ProcessFailedKind;
			logger.LogWarning("A process of the terminal page failed: {Kind}.", kind);

			// A process that does not answer may come back; one that ended did not.
			if (kind is not CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
				Failed?.Invoke(this, TerminalViewFailure.ProcessFailed);
		}
	}
}
