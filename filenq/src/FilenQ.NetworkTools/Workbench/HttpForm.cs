// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using FilenQ.NetworkTools.Http;

namespace FilenQ.NetworkTools.Workbench;

/// <summary>The boxes of the HTTP tool, as a person filled them in. <see cref="TryBuild"/> reads them.</summary>
/// <param name="Url">The address (<c>https://example.com/health</c>); a text without a scheme is refused.</param>
/// <param name="Method">The method; empty is <c>GET</c>.</param>
/// <param name="Headers">The headers to send, one on each line as <c>Name: value</c>.</param>
/// <param name="Body">The body to send, as text (UTF-8); line breaks are sent as line feeds.</param>
/// <param name="MaxRedirects">How many redirects to follow, from 0 to 20; empty is 5.</param>
/// <param name="TimeoutSeconds">How long the whole probe may take, in seconds, from 1 to 120; empty is 30.</param>
/// <param name="BodyKiB">How much of the answer's body to read and show, in KiB, from 1 to 256; empty is 16.</param>
/// <param name="AllowRedirectsToLocalNetwork">Follow a redirect that leads from the internet into this computer or its local network.</param>
/// <param name="Pin">Fingerprints of certificates that are the only ones to accept (see <see cref="TlsForm.Pin"/>); empty accepts a certificate by the rules of FilenQ.</param>
public sealed record HttpForm(
	string Url,
	string Method = "GET",
	string Headers = "",
	string Body = "",
	string MaxRedirects = "",
	string TimeoutSeconds = "",
	string BodyKiB = "",
	bool AllowRedirectsToLocalNetwork = false,
	string Pin = "")
{
	/// <summary>The redirects that are followed when the box is empty.</summary>
	public const int DefaultMaxRedirects = 5;

	/// <summary>The time for a whole probe when the box is empty.</summary>
	public const int DefaultTimeoutSeconds = 30;

	/// <summary>The longest time for a probe that the form takes.</summary>
	public const int MaxTimeoutSeconds = 120;

	/// <summary>The size of the body that is read when the box is empty.</summary>
	public const int DefaultBodyKiB = 16;

	/// <summary>The largest size of body that the form asks for.</summary>
	public const int MaxBodyKiB = 256;

	/// <summary>Reads the form.</summary>
	/// <param name="request">The probe, when the form is valid.</param>
	/// <param name="problem">A sentence that says what to change, when it is not.</param>
	public bool TryBuild([NotNullWhen(true)] out HttpToolRequest? request, [NotNullWhen(false)] out string? problem)
	{
		request = null;

		if (!TryHeaders(Headers, out List<HttpHeader> headers, out problem))
			return false;

		if (Body.Length > HttpProbeRequest.MaxBodyBytes)
		{
			problem = "The body of a request is at most 1 MiB.";

			return false;
		}

		if (!FormFields.TryWholeNumber(MaxRedirects, "The number of redirects", 0, HttpProbeOptions.MaxRedirectsLimit, DefaultMaxRedirects, out int redirects, out problem)
			|| !FormFields.TryWholeNumber(TimeoutSeconds, "The time for the request", 1, MaxTimeoutSeconds, DefaultTimeoutSeconds, out int seconds, out problem)
			|| !FormFields.TryWholeNumber(BodyKiB, "The size of the body to show", 1, MaxBodyKiB, DefaultBodyKiB, out int kibibytes, out problem)
			|| !FormFields.TryPins(Pin, out IReadOnlyList<string> pins, out problem))
		{
			return false;
		}

		byte[] body = Encoding.UTF8.GetBytes(NormalizeLineBreaks(Body));

		if (!HttpProbeRequest.TryCreate(Url.Trim(), Method, headers, body, out HttpProbeRequest? made, out problem))
			return false;

		request = new HttpToolRequest(
			made,
			new HttpProbeOptions
			{
				MaxRedirects = redirects,
				TotalTimeout = TimeSpan.FromSeconds(seconds),
				MaxResponseBodyBytes = kibibytes * 1024,
				AllowRedirectsToLocalNetwork = AllowRedirectsToLocalNetwork,
				PinnedFingerprints = pins.Count == 0 ? null : pins,
				RequirePinned = pins.Count > 0,
			});

		return true;
	}

	private static string NormalizeLineBreaks(string text)
		=> text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

	private static bool TryHeaders(string text, out List<HttpHeader> headers, [NotNullWhen(false)] out string? problem)
	{
		headers = [];
		problem = null;

		string[] lines = NormalizeLineBreaks(text).Split('\n');

		for (int index = 0; index < lines.Length; index++)
		{
			string line = lines[index].Trim();

			if (line.Length == 0)
				continue;

			int colon = line.IndexOf(':', StringComparison.Ordinal);

			if (colon <= 0)
			{
				problem = $"Line {(index + 1).ToString(CultureInfo.InvariantCulture)} of the headers is not in the form Name: value.";

				return false;
			}

			headers.Add(new HttpHeader(line[..colon].Trim(), line[(colon + 1)..].Trim()));
		}

		return true;
	}
}
