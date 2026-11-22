// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using Microsoft.Web.WebView2.Core;
using System.IO;
using Windows.Storage;

namespace Files.App.Workspace.Terminal
{
	/// <summary>
	/// The WebView2 environment of the terminal pages, and of nothing else. A terminal page shows what servers print and is treated as hostile
	/// (docs/DECISIONS/ADR-003-terminal-rendering.md), so it does not share a browser profile, cookies or storage with the web views of the previews.
	/// </summary>
	internal static class TerminalWebViewEnvironment
	{
		private const string UserDataFolderName = "WebView2-Terminal";

		private static Task<CoreWebView2Environment>? _environment;

		/// <summary>Gets the environment, which keeps its browser profile in the temporary folder of the app and downloads no optional browser components.</summary>
		public static Task<CoreWebView2Environment> GetAsync()
		{
			var environment = _environment;
			if (environment is null or { IsFaulted: true })
				_environment = environment = CreateAsync();

			return environment;
		}

		private static async Task<CoreWebView2Environment> CreateAsync()
		{
			var userDataFolder = Path.Combine(ApplicationData.Current.TemporaryFolder.Path, UserDataFolderName);
			var options = new CoreWebView2EnvironmentOptions() { AdditionalBrowserArguments = "--disable-component-update" };

			return await CoreWebView2Environment.CreateWithOptionsAsync(null, userDataFolder, options);
		}
	}
}
