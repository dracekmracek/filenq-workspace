// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;
using Microsoft.UI.Xaml;
using System.Windows.Input;

namespace Files.App.Workspace.Hosts
{
	/// <summary>
	/// One line of the host list: the texts it shows, worked out once when the row is created, and the two commands of its buttons.
	/// </summary>
	internal sealed class HostRow
	{
		public HostRow(HostProfile profile, ICommand editCommand, ICommand removeCommand)
		{
			Profile = profile;
			EditCommand = editCommand;
			RemoveCommand = removeCommand;

			EnvironmentText = profile.Environment switch
			{
				HostEnvironment.Development => HostsText.EnvironmentDevelopment,
				HostEnvironment.Test => HostsText.EnvironmentTest,
				HostEnvironment.Production => HostsText.EnvironmentProduction,
				_ => string.Empty,
			};

			var isProduction = profile.Environment == HostEnvironment.Production;
			ProductionVisibility = isProduction ? Visibility.Visible : Visibility.Collapsed;
			OtherEnvironmentVisibility = !isProduction && EnvironmentText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

			Details = HostListQuery.DescribeDetails(profile, HostsText.NoConnections);
			AccessibleName = string.Join(", ", new[] { profile.Name, profile.Address, EnvironmentText }.Where(text => text.Length > 0));
		}

		public HostProfile Profile { get; }

		public string Name
			=> Profile.Name;

		public string Address
			=> Profile.Address;

		public string EnvironmentText { get; }

		public Visibility ProductionVisibility { get; }

		public Visibility OtherEnvironmentVisibility { get; }

		/// <summary>The kinds and ports of the connections, then the labels.</summary>
		public string Details { get; }

		/// <summary>What a screen reader says for the row: name, address and environment.</summary>
		public string AccessibleName { get; }

		public ICommand EditCommand { get; }

		public ICommand RemoveCommand { get; }

		/// <summary>
		/// A list item that is not a control is announced from its text; without this a screen reader would read the name of the type.
		/// </summary>
		public override string ToString()
			=> AccessibleName;
	}
}
