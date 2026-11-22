// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics.CodeAnalysis;

namespace FilenQ.Terminal.Bridge;

/// <summary>
/// Which of the links that a person clicks in a terminal may be offered for opening at all. The text of a terminal is chosen by whoever wrote the program,
/// so a link can name anything: only an address of the web goes on, as one thing that a window can show in full and a person can judge, and it is opened
/// by nobody but the person who agrees (<see cref="ITerminalHostUi.OpenLinkAsync"/>).
/// </summary>
internal static class TerminalLinkPolicy
{
	/// <summary>
	/// Accepts an absolute <c>http</c> or <c>https</c> address of at most <see cref="BridgeLimits.MaxLinkChars"/> characters that has a host, nothing in
	/// front of the host that ends in <c>@</c> (a user name or password: <c>https://bank.example@evil.example</c> reads like one site and goes to another,
	/// and even an empty one has no honest use), and no space or control character. Any other scheme (<c>file</c>, <c>javascript</c>,
	/// <c>ms-settings</c>, a program's own) is refused.
	/// </summary>
	/// <param name="text">What the page says was clicked.</param>
	/// <param name="link">The address in the form that is shown to the person and then opened: <see cref="Uri.AbsoluteUri"/>, with a host name of other letters than ASCII written in punycode (<c>xn--bcher-kva.example</c>), because that is the name that the network sees and the one that shows a look-alike for what it is.</param>
	public static bool TryAccept(string text, [NotNullWhen(true)] out Uri? link)
	{
		ArgumentNullException.ThrowIfNull(text);

		link = null;

		if (text.Length is 0 || text.Length > BridgeLimits.MaxLinkChars)
			return false;

		foreach (char c in text)
		{
			if (char.IsControl(c) || char.IsWhiteSpace(c) || TerminalText.IsControlOrDirection(c))
				return false;
		}

		if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? parsed))
			return false;

		if (parsed.Scheme is not ("http" or "https") || parsed.Host.Length is 0 || HasUserInfo(parsed))
			return false;

		// AbsoluteUri keeps a host name in the letters it was written in, and the person has to see the name that will be asked for.
		link = parsed.HostNameType is UriHostNameType.Dns && !string.Equals(parsed.Host, parsed.IdnHost, StringComparison.Ordinal)
			? new UriBuilder(parsed) { Host = parsed.IdnHost }.Uri
			: parsed;

		return true;
	}

	/// <summary>Whether the address has anything before an <c>@</c> in front of the host, even nothing: <c>https://@example.org/</c>.</summary>
	private static bool HasUserInfo(Uri address)
	{
		// AbsoluteUri always has the form scheme://authority/..., and the authority is where a user name would be.
		ReadOnlySpan<char> afterScheme = address.AbsoluteUri.AsSpan(address.Scheme.Length + 3);
		int end = afterScheme.IndexOfAny('/', '?', '#');

		return (end < 0 ? afterScheme : afterScheme[..end]).Contains('@');
	}
}
