// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Terminal;

/// <summary>The label of a terminal: where it runs, the way people write it.</summary>
internal static class TerminalTitle
{
	/// <summary><c>user@host</c>, or <c>user@host:port</c> when the port is not 22; an IPv6 address is put in brackets, so that its colons are not taken for a port.</summary>
	public static string Format(string userName, string host, int port)
	{
		string shown = host.Contains(':', StringComparison.Ordinal) && !host.StartsWith('[') ? $"[{host}]" : host;

		return port is 22
			? FormattableString.Invariant($"{userName}@{shown}")
			: FormattableString.Invariant($"{userName}@{shown}:{port}");
	}
}
