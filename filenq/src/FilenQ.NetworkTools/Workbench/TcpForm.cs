// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics.CodeAnalysis;

namespace FilenQ.NetworkTools.Workbench;

/// <summary>The boxes of the TCP tool, as a person filled them in. <see cref="TryBuild"/> reads them.</summary>
/// <param name="Target">The host and the port (<c>example.com:22</c>); the port is required.</param>
/// <param name="ConnectSeconds">How long one connection may take, in seconds, from 1 to 60; empty is 5.</param>
/// <param name="ReadBanner">Whether to listen for the greeting that a server sends first.</param>
public sealed record TcpForm(string Target, string ConnectSeconds = "", bool ReadBanner = false)
{
	/// <summary>The default time for one connection.</summary>
	public const int DefaultConnectSeconds = 5;

	/// <summary>The longest time for one connection that the form takes.</summary>
	public const int MaxConnectSeconds = 60;

	/// <summary>The most time that a whole check may take, however long one connection may.</summary>
	public const int MaxTotalSeconds = 120;

	/// <summary>Reads the form.</summary>
	/// <param name="request">The check, when the form is valid.</param>
	/// <param name="problem">A sentence that says what to change, when it is not.</param>
	public bool TryBuild([NotNullWhen(true)] out TcpToolRequest? request, [NotNullWhen(false)] out string? problem)
	{
		request = null;

		if (!FormFields.TryTarget(Target, null, "example.com:22", out NetworkTarget? target, out problem))
			return false;

		if (!FormFields.TryWholeNumber(ConnectSeconds, "The time to connect", 1, MaxConnectSeconds, DefaultConnectSeconds, out int seconds, out problem))
			return false;

		request = new TcpToolRequest(
			target,
			new TcpCheckOptions
			{
				ConnectTimeout = TimeSpan.FromSeconds(seconds),
				TotalTimeout = TimeSpan.FromSeconds(Math.Min(MaxTotalSeconds, Math.Max(30, seconds * 4))),
				ReadBanner = ReadBanner,
			});

		return true;
	}
}
