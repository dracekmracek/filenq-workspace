// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics.CodeAnalysis;
using FilenQ.NetworkTools.Tls;

namespace FilenQ.NetworkTools.Workbench;

/// <summary>The boxes of the TLS tool, as a person filled them in. <see cref="TryBuild"/> reads them.</summary>
/// <param name="Target">The host and the port (<c>example.com:443</c>); the port is 443 when it is left out.</param>
/// <param name="ServerName">The name that the certificate is checked for and that is sent to choose the certificate, when it is not the host; empty is the host.</param>
/// <param name="Protocols">Which versions of TLS to offer.</param>
/// <param name="ApplicationProtocols">The protocols to offer through ALPN, separated by commas or spaces (<c>h2, http/1.1</c>); empty offers none.</param>
/// <param name="Pin">Fingerprints of certificates that are the only ones to accept, as this tool shows them; empty accepts a certificate by the rules of FilenQ.</param>
public sealed record TlsForm(string Target, string ServerName = "", TlsProtocolSelection Protocols = TlsProtocolSelection.Modern, string ApplicationProtocols = "", string Pin = "")
{
	/// <summary>The port of a target that has none.</summary>
	public const int DefaultPort = 443;

	private static readonly char[] ProtocolSeparators = [' ', ',', ';', '\t'];

	/// <summary>Reads the form.</summary>
	/// <param name="request">The inspection, when the form is valid.</param>
	/// <param name="problem">A sentence that says what to change, when it is not.</param>
	public bool TryBuild([NotNullWhen(true)] out TlsToolRequest? request, [NotNullWhen(false)] out string? problem)
	{
		request = null;

		if (!FormFields.TryTarget(Target, DefaultPort, "example.com:443", out NetworkTarget? target, out problem))
			return false;

		string serverName = ServerName.Trim();

		if (serverName.Length > 0 && !IsServerName(serverName))
		{
			problem = "The server name must be a host name or an address, without a port.";

			return false;
		}

		if (!Enum.IsDefined(Protocols))
		{
			problem = "Choose which versions of TLS to offer.";

			return false;
		}

		if (!TryProtocols(ApplicationProtocols, out string[] protocols, out problem))
			return false;

		if (!FormFields.TryPins(Pin, out IReadOnlyList<string> pins, out problem))
			return false;

		request = new TlsToolRequest(
			target,
			new TlsInspectionOptions
			{
				ServerName = serverName.Length == 0 ? null : serverName,
				Protocols = Protocols,
				ApplicationProtocols = protocols,
				PinnedFingerprints = pins.Count == 0 ? null : pins,
				RequirePinned = pins.Count > 0,
			});

		return true;
	}

	private static bool IsServerName(string name)
	{
		try
		{
			_ = new NetworkTarget(name, DefaultPort);

			return true;
		}
		catch (ArgumentException)
		{
			return false;
		}
	}

	private static bool TryProtocols(string text, out string[] protocols, [NotNullWhen(false)] out string? problem)
	{
		problem = null;
		protocols = [.. text.Split(ProtocolSeparators, StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal)];

		if (protocols.Length > TlsInspectionOptions.MaxApplicationProtocols)
		{
			problem = $"At most {TlsInspectionOptions.MaxApplicationProtocols} application protocols can be offered.";

			return false;
		}

		if (protocols.Any(static protocol => protocol.Length > 255 || protocol.Any(static c => c is < ' ' or > '~')))
		{
			problem = "An application protocol is a name such as h2 or http/1.1, in printable ASCII.";

			return false;
		}

		return true;
	}
}
