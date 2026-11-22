// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FilenQ.Terminal.Bridge;

namespace FilenQ.Terminal;

/// <summary>
/// Which login of which saved host a terminal tab belongs to, in the form the tab keeps as its navigation parameter: a short JSON text that the application
/// saves with its tabs and reads back at the next start, or when the tab is duplicated or moved to another window. It names the login by identity and holds
/// no secret and no address. What is read back is not trusted (the file of saved tabs can be edited and can be damaged): a text that is not exactly this is
/// refused, and the tab then opens in a state that connects nothing.
/// </summary>
public sealed record TerminalTarget
{
	/// <summary>The longest title that is kept, in characters: it is the header of a tab.</summary>
	public const int MaxTitleChars = 128;

	/// <summary>The longest text that is read back as a target. A real one is about 200 characters.</summary>
	public const int MaxTextChars = 1024;

	/// <summary>The length of a launch token: sixteen random bytes, in hexadecimal.</summary>
	public const int LaunchChars = 32;

	internal const int Version = 1;

	/// <summary>How a text that a person could have edited is read: a member that is given twice makes it unreadable, where the default would fail on the first member that is looked up.</summary>
	internal static readonly JsonDocumentOptions ParseOptions = new() { AllowDuplicateProperties = false };

	/// <summary>The saved host.</summary>
	public Guid ProfileId { get; }

	/// <summary>The SSH login of that host.</summary>
	public Guid EndpointId { get; }

	/// <summary>What the tab is called before the program in the terminal names it (the host and the login, as the hosts list shows them); <see langword="null"/> for none.</summary>
	public string? Title { get; }

	/// <summary>
	/// The token that <see cref="TerminalLaunchRegistry.Register"/> gave when a person asked for this terminal, or <see langword="null"/> for a tab that comes from the
	/// saved tabs. A tab connects on its own only when its token is still registered in this process, so that a restored, duplicated or moved tab never
	/// connects without being asked to.
	/// </summary>
	public string? Launch { get; }

	/// <exception cref="ArgumentException">An identity is empty.</exception>
	public TerminalTarget(Guid profileId, Guid endpointId, string? title = null, string? launch = null)
	{
		if (profileId == Guid.Empty)
			throw new ArgumentException("A host profile has an identity.", nameof(profileId));

		if (endpointId == Guid.Empty)
			throw new ArgumentException("A login has an identity.", nameof(endpointId));

		ProfileId = profileId;
		EndpointId = endpointId;
		Title = CleanTitle(title);
		Launch = IsLaunchToken(launch) ? launch : null;
	}

	/// <summary>The text of the target, to be kept as the navigation parameter of a tab.</summary>
	public string Serialize()
	{
		JsonObject text = new()
		{
			["v"] = Version,
			["profile"] = ProfileId.ToString("D", CultureInfo.InvariantCulture),
			["endpoint"] = EndpointId.ToString("D", CultureInfo.InvariantCulture),
		};

		if (Title is not null)
			text["title"] = Title;

		if (Launch is not null)
			text["launch"] = Launch;

		return text.ToJsonString();
	}

	/// <summary>
	/// Reads what <see cref="Serialize"/> wrote. False for anything else: no text, text that is not a JSON object of this version, an identity that is missing, empty or
	/// not a GUID, a title that is not text. A launch token that is not one is left out and does not make the text invalid (the tab then connects nothing, which is
	/// the safe reading).
	/// </summary>
	public static bool TryParse(string? text, [NotNullWhen(true)] out TerminalTarget? target)
	{
		target = null;

		if (string.IsNullOrWhiteSpace(text) || text.Length > MaxTextChars)
			return false;

		try
		{
			// A text that names a shell of this computer is not a target of a login: the two kinds are told apart by that key.
			if (JsonNode.Parse(text, documentOptions: ParseOptions) is not JsonObject root
				|| root.ContainsKey(LocalTerminalTarget.ShellKey)
				|| !TryReadInt(root["v"], out int version) || version != Version
				|| !TryReadGuid(root["profile"], out Guid profile)
				|| !TryReadGuid(root["endpoint"], out Guid endpoint)
				|| !TryReadOptionalText(root["title"], out string? title))
			{
				return false;
			}

			// What is not a token is left out: the tab then connects nothing, which is the safe reading.
			_ = TryReadOptionalText(root["launch"], out string? launch);

			target = new TerminalTarget(profile, endpoint, title, launch);

			return true;
		}
		catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
		{
			return false;
		}
	}

	/// <summary>Whether <paramref name="text"/> has the form of a token that <see cref="TerminalLaunchRegistry"/> gives.</summary>
	internal static bool IsLaunchToken(string? text)
		=> text is { Length: LaunchChars } && text.All(static c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

	internal static string? CleanTitle(string? title)
	{
		if (string.IsNullOrEmpty(title))
			return null;

		StringBuilder cleaned = new(Math.Min(title.Length, MaxTitleChars));

		foreach (char c in title)
		{
			if (!TerminalText.IsControlOrDirection(c))
				_ = cleaned.Append(c);

			if (cleaned.Length >= MaxTitleChars)
				break;
		}

		string result = cleaned.ToString().Trim();

		// A cut must not leave half of a surrogate pair.
		if (result.Length > 0 && char.IsHighSurrogate(result[^1]))
			result = result[..^1];

		return result.Length is 0 ? null : result;
	}

	internal static bool TryReadInt(JsonNode? node, out int value)
	{
		value = 0;

		return node is JsonValue json && json.TryGetValue(out value);
	}

	private static bool TryReadGuid(JsonNode? node, out Guid value)
	{
		value = Guid.Empty;

		return node is JsonValue json
			&& json.TryGetValue(out string? text)
			&& Guid.TryParseExact(text, "D", out value)
			&& value != Guid.Empty;
	}

	/// <summary>A property that may be missing or null, and is text when it is there.</summary>
	internal static bool TryReadOptionalText(JsonNode? node, out string? value)
	{
		value = null;

		if (node is null)
			return true;

		return node is JsonValue json && json.TryGetValue(out value);
	}
}
