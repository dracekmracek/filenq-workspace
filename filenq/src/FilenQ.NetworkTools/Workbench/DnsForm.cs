// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics.CodeAnalysis;
using System.Net;
using FilenQ.NetworkTools.Dns;

namespace FilenQ.NetworkTools.Workbench;

/// <summary>The boxes of the DNS tool, as a person filled them in. <see cref="TryBuild"/> reads them.</summary>
/// <param name="Name">A name to look up, or an address to find its name (the reverse lookup).</param>
/// <param name="Type">The type of the records (<c>A</c>, <c>MX</c>, <c>TXT</c>, <c>TYPE65</c>); empty is <c>A</c> for a name and <c>PTR</c> for an address.</param>
/// <param name="Server">The name server to ask, as an address with an optional port (<c>1.1.1.1</c>, <c>[2001:4860:4860::8888]:53</c>); empty asks the servers of this computer.</param>
/// <param name="Mode">How to send the question.</param>
/// <param name="RecursionDesired">Ask the server to look the name up for this computer.</param>
/// <param name="DnssecOk">Ask the server to send the records of DNSSEC (they are shown, not checked).</param>
public sealed record DnsForm(string Name, string Type = "", string Server = "", DnsTransportMode Mode = DnsTransportMode.UdpThenTcp, bool RecursionDesired = true, bool DnssecOk = false)
{
	/// <summary>Reads the form.</summary>
	/// <param name="request">The query, when the form is valid.</param>
	/// <param name="problem">A sentence that says what to change, when it is not.</param>
	public bool TryBuild([NotNullWhen(true)] out DnsToolRequest? request, [NotNullWhen(false)] out string? problem)
	{
		request = null;

		if (!TryQuestion(out DnsQuestion? question, out problem))
			return false;

		if (!TryServer(Server, out IPEndPoint? server, out problem))
			return false;

		if (!Enum.IsDefined(Mode))
		{
			problem = "Choose how to send the question.";

			return false;
		}

		request = new DnsToolRequest(
			question,
			new DnsQueryOptions
			{
				Server = server,
				Mode = Mode,
				RecursionDesired = RecursionDesired,
				DnssecOk = DnssecOk,
			});

		return true;
	}

	private bool TryQuestion([NotNullWhen(true)] out DnsQuestion? question, [NotNullWhen(false)] out string? problem)
	{
		question = null;
		problem = null;

		string name = Name.Trim();

		if (name.Length == 0)
		{
			problem = "Type a name, such as example.com, or an address to find its name.";

			return false;
		}

		string typeText = Type.Trim();
		DnsRecordType type = DnsRecordType.A;

		if (typeText.Length > 0)
		{
			if (!DnsRecordTypes.TryParse(typeText, out type))
			{
				problem = "The type must be a name such as A, AAAA, MX, TXT, NS, CNAME, SOA, SRV, PTR or CAA, or TYPE and a number.";

				return false;
			}

			if (!DnsRecordTypes.CanBeAsked(type, out string? reason))
			{
				problem = reason;

				return false;
			}
		}

		if (TryAddress(name, out IPAddress? address))
		{
			if (typeText.Length > 0 && type is not DnsRecordType.PTR)
			{
				problem = "An address is looked up for its name: leave the type empty or choose PTR.";

				return false;
			}

			question = DnsQuestion.Reverse(address);

			return true;
		}

		if (!DnsName.TryParse(name, out DnsName? dnsName, out problem))
			return false;

		question = new DnsQuestion(dnsName, type);

		return true;
	}

	private static bool TryAddress(string text, [NotNullWhen(true)] out IPAddress? address)
	{
		address = null;

		try
		{
			address = new NetworkTarget(text, 1).Address;
		}
		catch (ArgumentException)
		{
			return false;
		}

		return address is not null;
	}

	private static bool TryServer(string text, out IPEndPoint? server, [NotNullWhen(false)] out string? problem)
	{
		server = null;
		problem = null;

		string trimmed = text.Trim();

		if (trimmed.Length == 0)
			return true;

		if (!NetworkTarget.TryParse(trimmed, DnsQueryOptions.DefaultPort, out NetworkTarget? target) || target.Address is null)
		{
			problem = "The server must be an address with an optional port, such as 1.1.1.1 or [2001:4860:4860::8888]:53.";

			return false;
		}

		IPEndPoint endpoint = new(target.Address, target.Port);

		if (!DnsQueryOptions.IsAcceptableServer(endpoint, out problem))
			return false;

		server = endpoint;

		return true;
	}
}
