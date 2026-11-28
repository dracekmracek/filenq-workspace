// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Storage;

/// <summary>
/// A workspace as a person left it: a name for the tab, the arrangement of tiles, and the host that the workspace is on. The host is named by the identity of its profile, never by an address
/// or a secret, so that the file says nothing that is private beyond the places that tiles start in.
/// </summary>
/// <param name="Id">The identity of the workspace; a tab refers to it. It is never <see cref="Guid.Empty"/>.</param>
/// <param name="Name">The name that a person gave it, 1 to <see cref="WorkspaceLimits.MaxNameLength"/> characters without control characters. The store trims it.</param>
/// <param name="Layout">The arrangement of tiles.</param>
/// <param name="LinkedHost">The identity of the profile of the host that the linked tiles follow, or <see cref="Guid.Empty"/> when the workspace is on no host.</param>
public sealed record WorkspaceDocument(Guid Id, string Name, TileLayout Layout, Guid LinkedHost = default)
{
	/// <summary>The first rule that the workspace breaks, as a sentence that never quotes the name or a place, or null when it breaks none.</summary>
	public string? FindProblem()
	{
		if (Id == Guid.Empty)
			return "A workspace needs an identity.";

		string name = Name?.Trim() ?? string.Empty;

		if (name.Length == 0)
			return "A workspace needs a name.";

		if (name.Length > WorkspaceLimits.MaxNameLength)
			return $"The name of a workspace has at most {WorkspaceLimits.MaxNameLength} characters.";

		foreach (char character in name)
		{
			if (char.IsControl(character))
				return "The name of a workspace may not contain control characters.";
		}

		// A text box that stops at a number of characters can cut a character that UTF-16 writes as two; the JSON writer would replace the half with another character without a word.
		if (!IsWellFormed(name))
			return "The name of a workspace is not valid Unicode text.";

		if (Layout is null)
			return "A workspace needs a layout.";

		if (TileLayoutValidator.Validate(Layout) is { IsEmpty: false } problems)
			return "The layout is not valid: " + problems[0].Message;

		return null;
	}

	private static bool IsWellFormed(string text)
	{
		for (int index = 0; index < text.Length; index++)
		{
			if (char.IsHighSurrogate(text[index]) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
				index++;
			else if (char.IsSurrogate(text[index]))
				return false;
		}

		return true;
	}

	/// <summary>The same workspace with the name trimmed, which is how the store keeps it.</summary>
	internal WorkspaceDocument Normalized()
		=> Name is null ? this : this with { Name = Name.Trim() };
}
