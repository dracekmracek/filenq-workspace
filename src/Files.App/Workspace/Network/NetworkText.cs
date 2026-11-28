// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace Files.App.Workspace.Network
{
	/// <summary>
	/// Every text of the Network tab and of the command that opens it. FilenQ's own texts are not in the upstream resource file (that file is upstream-owned and localized by its
	/// community), so they are English only for now; this class is the single place to move them from. The sentences that the tools themselves write (a report, a refusal of a form)
	/// come from <c>FilenQ.NetworkTools.Workbench</c> and are English only for the same reason.
	/// </summary>
	/// <remarks>
	/// The members are static properties, not constants, because the pages bind to them with <c>x:Bind</c>; binding to a static property is a form that upstream XAML already uses.
	/// </remarks>
	internal static class NetworkText
	{
		public static string TabHeader => "Network";

		public static string ActionDescription => "Open the network tools: check a port, read a certificate, send an HTTP request, ask a name server";

		public static string Title => "Network tools";

		public static string Subtitle => "Every check is one request that you start. Nothing is kept: the reports are gone when the tab is closed, and nothing is sent that you did not ask for.";

		// ---- The four tools ----

		public static string ToolTcp => "TCP port";

		public static string ToolTls => "TLS certificate";

		public static string ToolHttp => "HTTP request";

		public static string ToolDns => "DNS lookup";

		// ---- What every tool has ----

		public static string Run => "Run";

		public static string RunTip => "Run the check (Enter in a box does the same)";

		public static string Stop => "Stop";

		public static string StopTip => "Stop the check that is running";

		public static string Copy => "Copy report";

		public static string CopyTip => "Copy the report. Values that may be secrets are replaced, and the body of an answer is left out.";

		public static string Copied => "Report copied. Values that may be secrets were replaced.";

		public static string CopyFailed => "The report could not be copied: another program holds the clipboard. Try again.";

		public static string Running => "Running...";

		public static string NoReport => "Fill in the boxes and run the check.";

		public static string MoreOptions => "More options";

		public static string PinHeader => "Pinned fingerprints";

		public static string PinPlaceholder => "SHA256:..., as the TLS tool shows them, separated by spaces or line breaks. Empty accepts a certificate by the rules of FilenQ.";

		// ---- TCP ----

		public static string TcpTargetHeader => "Host and port";

		public static string TcpTargetPlaceholder => "example.com:22";

		public static string TcpSecondsHeader => "Seconds to connect";

		public static string TcpSecondsPlaceholder => "5";

		public static string TcpReadBanner => "Listen for the greeting that a server sends first";

		// ---- TLS ----

		public static string TlsTargetHeader => "Host and port";

		public static string TlsTargetPlaceholder => "example.com:443 (the port is 443 when left out)";

		public static string TlsServerNameHeader => "Server name";

		public static string TlsServerNamePlaceholder => "The host, when empty";

		public static string TlsProtocolsHeader => "Versions of TLS to offer";

		public static string TlsModern => "1.2 and 1.3";

		public static string TlsOnly12 => "1.2 only";

		public static string TlsOnly13 => "1.3 only";

		public static string TlsAlpnHeader => "Application protocols (ALPN)";

		public static string TlsAlpnPlaceholder => "h2, http/1.1";

		// ---- HTTP ----

		public static string HttpUrlHeader => "Address";

		public static string HttpUrlPlaceholder => "https://example.com/health";

		public static string HttpMethodHeader => "Method";

		public static string HttpHeadersHeader => "Headers";

		public static string HttpHeadersPlaceholder => "Name: value, one on each line. They are sent as they are and not kept.";

		public static string HttpBodyHeader => "Body (text)";

		public static string HttpRedirectsHeader => "Redirects to follow";

		public static string HttpRedirectsPlaceholder => "5";

		public static string HttpTimeoutHeader => "Seconds for the whole request";

		public static string HttpTimeoutPlaceholder => "30";

		public static string HttpBodyKiBHeader => "KiB of the answer to read";

		public static string HttpBodyKiBPlaceholder => "16";

		public static string HttpLocalRedirects => "Follow a redirect that leads from the internet into this computer or its local network";

		// ---- DNS ----

		public static string DnsNameHeader => "Name or address";

		public static string DnsNamePlaceholder => "example.com, or an address to find its name";

		public static string DnsTypeHeader => "Type of the records";

		public static string DnsTypePlaceholder => "A for a name, PTR for an address";

		public static string DnsServerHeader => "Name server";

		public static string DnsServerPlaceholder => "1.1.1.1, or empty for the servers of this computer";

		public static string DnsModeHeader => "Send the question over";

		public static string DnsUdpThenTcp => "UDP, then TCP when the answer is cut short";

		public static string DnsUdpOnly => "UDP only";

		public static string DnsTcpOnly => "TCP only";

		public static string DnsRecursion => "Ask the server to look the name up (recursion)";

		public static string DnsDnssec => "Ask for the records of DNSSEC (they are shown, not checked)";
	}
}
