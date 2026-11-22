// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FilenQ.Terminal;

/// <summary>
/// Which shell of this computer a terminal tab runs, in the form the tab keeps as its navigation parameter: the sibling of <see cref="TerminalTarget"/> for a
/// terminal that is not on another host. It holds the key of a shell (<see cref="LocalShell.Id"/>) and not a path: the path is looked up again at every start, among
/// what <see cref="LocalShellCatalog"/> finds, so a text that was edited in the file of saved tabs cannot name a program that was not offered. What is read back is not
/// trusted, as for <see cref="TerminalTarget"/>.
/// </summary>
public sealed record LocalTerminalTarget
{
	/// <summary>The key of the text that tells this kind of target from <see cref="TerminalTarget"/>.</summary>
	internal const string ShellKey = "shell";

	/// <summary>The key of a shell.</summary>
	public string ShellId { get; }

	/// <summary>What the tab is called before the program in the terminal names it; <see langword="null"/> for none.</summary>
	public string? Title { get; }

	/// <summary>The token that <see cref="TerminalLaunchRegistry.Register"/> gave when a person asked for this terminal, or <see langword="null"/> for a tab that comes from the saved tabs (it then starts nothing on its own).</summary>
	public string? Launch { get; }

	/// <exception cref="ArgumentException"><paramref name="shellId"/> is not the key of a shell.</exception>
	public LocalTerminalTarget(string shellId, string? title = null, string? launch = null)
	{
		if (!LocalShell.IsValidId(shellId))
			throw new ArgumentException("A shell is named by letters, digits and . _ : - (1 to 64 of them).", nameof(shellId));

		ShellId = shellId;
		Title = TerminalTarget.CleanTitle(title);
		Launch = TerminalTarget.IsLaunchToken(launch) ? launch : null;
	}

	/// <summary>The text of the target, to be kept as the navigation parameter of a tab.</summary>
	public string Serialize()
	{
		JsonObject text = new()
		{
			["v"] = TerminalTarget.Version,
			[ShellKey] = ShellId,
		};

		if (Title is not null)
			text["title"] = Title;

		if (Launch is not null)
			text["launch"] = Launch;

		return text.ToJsonString();
	}

	/// <summary>
	/// Reads what <see cref="Serialize"/> wrote. False for anything else: no text, text that is not a JSON object of this version, a key that is missing or not the key of
	/// a shell, a text that also names a login (that is a <see cref="TerminalTarget"/>), a title that is not text. A launch token that is not one is left out.
	/// </summary>
	public static bool TryParse(string? text, [NotNullWhen(true)] out LocalTerminalTarget? target)
	{
		target = null;

		if (string.IsNullOrWhiteSpace(text) || text.Length > TerminalTarget.MaxTextChars)
			return false;

		try
		{
			if (JsonNode.Parse(text, documentOptions: TerminalTarget.ParseOptions) is not JsonObject root
				|| root.ContainsKey("profile") || root.ContainsKey("endpoint")
				|| !TerminalTarget.TryReadInt(root["v"], out int version) || version != TerminalTarget.Version
				|| root[ShellKey] is not JsonValue shell || !shell.TryGetValue(out string? shellId) || !LocalShell.IsValidId(shellId)
				|| !TerminalTarget.TryReadOptionalText(root["title"], out string? title))
			{
				return false;
			}

			_ = TerminalTarget.TryReadOptionalText(root["launch"], out string? launch);

			target = new LocalTerminalTarget(shellId, title, launch);

			return true;
		}
		catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
		{
			return false;
		}
	}
}
