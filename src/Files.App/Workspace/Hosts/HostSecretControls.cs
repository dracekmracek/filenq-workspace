// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles.Secrets;
using Microsoft.UI.Xaml.Controls;

namespace Files.App.Workspace.Hosts
{
	/// <summary>
	/// The two controls that the forms of the Hosts tab use for a secret that a person may keep: the choice between being asked at every connection and saving it in the
	/// Windows Credential Manager, and the box in which it is typed. What the choice means is <see cref="SecretInput"/> and <see cref="EndpointSecrets"/>, which have tests.
	/// </summary>
	internal static class HostSecretControls
	{
		/// <summary>The index of the choice to be asked at every connection.</summary>
		public const int Ask = 0;

		/// <summary>The index of the choice to save the secret.</summary>
		public const int Save = 1;

		public static RadioButtons CreateMode(bool saved)
		{
			var mode = new RadioButtons();
			mode.Items.Add(HostsText.SecretAsk);
			mode.Items.Add(HostsText.SecretSave);
			mode.SelectedIndex = saved ? Save : Ask;

			return mode;
		}

		public static PasswordBox CreateBox(string header, string placeholder)
			=> new()
			{
				Header = header,
				PlaceholderText = placeholder,
				PasswordRevealMode = PasswordRevealMode.Hidden,
				MaxLength = SecretLimits.GuaranteedLength,
			};
	}
}
