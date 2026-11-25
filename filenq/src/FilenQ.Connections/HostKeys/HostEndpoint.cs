// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Connections.HostKeys;

/// <summary>
/// Identity of a server as seen by the user (an SSH server, an FTPS server): a normalized host name (or IP literal) plus port.
/// Two endpoints are the same host for trust purposes only when both parts match.
/// </summary>
public sealed record HostEndpoint
{
	public HostEndpoint(string host, int port)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(host);
		ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);

		Host = Normalize(host);
		Port = port;
	}

	public string Host { get; }

	public int Port { get; }

	/// <summary>Formats like OpenSSH <c>known_hosts</c> patterns: <c>host</c> for port 22, <c>[host]:port</c> otherwise.</summary>
	public override string ToString()
		=> Port == 22 ? Host : $"[{Host}]:{Port}";

	private static string Normalize(string host)
	{
		string value = host.Trim();

		// Accept bracketed IPv6 literals ("[::1]") and trailing-dot FQDNs ("example.com.").
		if (value.Length > 2 && value[0] is '[' && value[^1] is ']')
			value = value[1..^1];

		return value.TrimEnd('.').ToLowerInvariant();
	}
}
