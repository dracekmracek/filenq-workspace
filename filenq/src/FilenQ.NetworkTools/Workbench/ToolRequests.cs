// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.NetworkTools.Dns;
using FilenQ.NetworkTools.Http;
using FilenQ.NetworkTools.Tls;

namespace FilenQ.NetworkTools.Workbench;

/// <summary>A TCP check that a form made: a target that is valid, with the options that the form chose.</summary>
/// <param name="Target">What to connect to.</param>
/// <param name="Options">How.</param>
public sealed record TcpToolRequest(NetworkTarget Target, TcpCheckOptions Options);

/// <summary>A TLS inspection that a form made.</summary>
/// <param name="Target">What to inspect.</param>
/// <param name="Options">How.</param>
public sealed record TlsToolRequest(NetworkTarget Target, TlsInspectionOptions Options);

/// <summary>An HTTP probe that a form made: a request that has been checked as a whole.</summary>
/// <param name="Request">What to send.</param>
/// <param name="Options">How.</param>
public sealed record HttpToolRequest(HttpProbeRequest Request, HttpProbeOptions Options);

/// <summary>A DNS query that a form made.</summary>
/// <param name="Question">What to ask.</param>
/// <param name="Options">How, and of whom.</param>
public sealed record DnsToolRequest(DnsQuestion Question, DnsQueryOptions Options);
