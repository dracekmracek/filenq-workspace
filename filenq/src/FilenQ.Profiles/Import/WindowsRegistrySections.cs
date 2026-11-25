// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace FilenQ.Profiles.Import;

/// <summary>
/// Reads the saved sessions of another program from the registry of this computer: the keys below a path of <c>HKEY_CURRENT_USER</c>, each with its text and number values. The registry is only
/// read, never written, and a value that holds a secret is not taken. A key that cannot be opened is left out. Not tested on Windows yet: the tests run where there is no registry, and the same
/// sessions are read from an export (<c>.reg</c>) by the tests.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WindowsRegistrySections
{
	public static IReadOnlyList<ImportSection> Read(string parentPath)
	{
		List<ImportSection> sections = [];

		try
		{
			using RegistryKey? parent = Registry.CurrentUser.OpenSubKey(parentPath, writable: false);

			if (parent is null)
				return sections;

			foreach (string name in parent.GetSubKeyNames())
			{
				if (sections.Count >= ImportRules.MaxSections)
					break;

				using RegistryKey? key = parent.OpenSubKey(name, writable: false);

				if (key is not null)
					sections.Add(new ImportSection(name, ReadValues(key)));
			}
		}
		catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
		{
			// What could not be read is not offered; the caller says that nothing was found.
		}

		return sections;
	}

	private static Dictionary<string, string> ReadValues(RegistryKey key)
	{
		Dictionary<string, string> values = ImportRules.NewValues();

		foreach (string name in key.GetValueNames())
		{
			if (values.Count >= ImportRules.MaxValuesPerSection)
				break;

			if (name.Length == 0 || ImportRules.IsSecretSetting(name))
				continue;

			switch (key.GetValueKind(name))
			{
				case RegistryValueKind.String or RegistryValueKind.ExpandString:
					if (key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string text)
						values[name] = text;

					break;

				case RegistryValueKind.DWord:
					if (key.GetValue(name) is int number)
						values[name] = unchecked((uint)number).ToString(CultureInfo.InvariantCulture);

					break;
			}
		}

		return values;
	}
}
