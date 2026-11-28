// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using FilenQ.NetworkTools.Tls;

namespace FilenQ.NetworkTools.Workbench;

/// <summary>
/// Reads what a person typed into the boxes of a tool. A box that is empty means the default; a box that is not valid is refused with a sentence that says what to write, and nothing is guessed.
/// What a person typed is shown back in a refusal only after <see cref="ToolText"/> made it safe and short.
/// </summary>
internal static class FormFields
{
	/// <summary>The most pinned fingerprints that a form takes.</summary>
	public const int MaxPins = 8;

	private const int EchoLength = 60;

	private static readonly char[] PinSeparators = [' ', ',', ';', '\t', '\r', '\n'];

	/// <summary>Reads a whole number in a range; an empty box is <paramref name="fallback"/>.</summary>
	public static bool TryWholeNumber(string? text, string what, int minimum, int maximum, int fallback, out int value, [NotNullWhen(false)] out string? problem)
	{
		value = fallback;
		problem = null;

		string trimmed = text?.Trim() ?? string.Empty;

		if (trimmed.Length == 0)
			return true;

		if (!int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) || parsed < minimum || parsed > maximum)
		{
			problem = $"{what} must be a whole number from {minimum.ToString(CultureInfo.InvariantCulture)} to {maximum.ToString(CultureInfo.InvariantCulture)}.";

			return false;
		}

		value = parsed;

		return true;
	}

	/// <summary>Reads a host and a port. With no default port the text must carry one.</summary>
	/// <param name="text">What was typed.</param>
	/// <param name="defaultPort">The port of a text that has none, or <see langword="null"/> when the text must have one.</param>
	/// <param name="example">A target that is written the right way, for the sentence of a refusal.</param>
	/// <param name="target">The target.</param>
	/// <param name="problem">What is wrong.</param>
	public static bool TryTarget(string? text, int? defaultPort, string example, [NotNullWhen(true)] out NetworkTarget? target, [NotNullWhen(false)] out string? problem)
	{
		target = null;
		problem = null;

		string trimmed = text?.Trim() ?? string.Empty;

		if (trimmed.Length == 0)
		{
			problem = $"Type the host{(defaultPort is null ? " and the port" : string.Empty)}, as in {example}.";

			return false;
		}

		if (defaultPort is { } port)
		{
			if (NetworkTarget.TryParse(trimmed, port, out target))
				return true;
		}
		else if (NetworkTarget.TryParse(trimmed, 1, out NetworkTarget? withOne) && NetworkTarget.TryParse(trimmed, 2, out NetworkTarget? withTwo))
		{
			// A text that gives the same answer with two different default ports carries its own port.
			if (withOne.Port == withTwo.Port)
			{
				target = withOne;

				return true;
			}

			problem = $"Add the port, as in {example}.";

			return false;
		}

		problem = $"\"{ToolText.Sanitize(trimmed, EchoLength)}\" is not a host name or an address{(defaultPort is null ? " with a port" : string.Empty)}. Write it in full, as in {example}.";

		return false;
	}

	/// <summary>Reads fingerprints that were pinned: separated by spaces, commas, semicolons or line breaks, each as the TLS tool shows it.</summary>
	public static bool TryPins(string? text, out IReadOnlyList<string> pins, [NotNullWhen(false)] out string? problem)
	{
		pins = [];
		problem = null;

		string[] parts = (text ?? string.Empty).Split(PinSeparators, StringSplitOptions.RemoveEmptyEntries);

		if (parts.Length > MaxPins)
		{
			problem = $"At most {MaxPins.ToString(CultureInfo.InvariantCulture)} pinned certificates can be given.";

			return false;
		}

		foreach (string part in parts)
		{
			if (!TlsCertificateFingerprint.IsValid(part))
			{
				problem = $"\"{ToolText.Sanitize(part, EchoLength)}\" is not a pin. A pin is SHA256: and 43 characters, as the TLS tool shows it.";

				return false;
			}
		}

		pins = [.. parts.Distinct(StringComparer.Ordinal)];

		return true;
	}
}
