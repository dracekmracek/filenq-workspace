// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using FilenQ.Connections.HostKeys;
using FilenQ.Profiles;
using FilenQ.RemoteFiles;

namespace FilenQ.Remote;

/// <summary>Why a text is not a <see cref="RemoteUrl"/>.</summary>
public enum RemoteUrlProblem
{
	None = 0,

	/// <summary>Nothing but white space.</summary>
	Empty,

	/// <summary>The text does not start with the scheme of an address of a server: <c>sftp://</c>, <c>ftpes://</c>, <c>ftp://</c>, <c>ftps://</c> or <c>ftp-insecure://</c>.</summary>
	UnknownScheme,

	/// <summary>There is no host between the scheme (and the user name) and the port or the path.</summary>
	MissingHost,

	/// <summary>The host is neither a name nor an IPv4 or IPv6 address (an IPv6 address needs brackets, and a zone identifier is not accepted).</summary>
	InvalidHost,

	/// <summary>The port is not a number from 1 to 65535.</summary>
	InvalidPort,

	/// <summary>The user name is empty, too long or malformed.</summary>
	InvalidUser,

	/// <summary>
	/// The address carries a password (<c>user:password@host</c>). A password in an address ends up in the address bar, in the history and in logs,
	/// so it is never accepted, not even an empty one.
	/// </summary>
	PasswordInUrl,

	/// <summary>A <c>%</c> that is not followed by two hexadecimal digits, or percent-encoded bytes that are not UTF-8.</summary>
	InvalidEscape,

	/// <summary>A control character, or a NUL that a percent-encoding smuggled in.</summary>
	InvalidCharacter,

	/// <summary>A <c>?</c> or <c>#</c>: an address of a server has neither a query nor a fragment, so a file name with one of them must write <c>%3F</c> or <c>%23</c>.</summary>
	QueryOrFragment,

	/// <summary>The path is longer than <see cref="RemotePaths.MaxPathBytes"/>.</summary>
	PathTooLong,
}

/// <summary>
/// What an address speaks. The FTP schemes say how the connection is protected, because an address is where a person decides that: there is no scheme for "FTP, and encrypt if the server
/// happens to offer it".
/// </summary>
public enum RemoteUrlScheme
{
	/// <summary><c>sftp://</c>: SFTP over SSH, port 22.</summary>
	Sftp = 0,

	/// <summary><c>ftpes://</c> (and <c>ftp://</c>, which a person types out of habit): FTP with explicit TLS, which is required, port 21. A server that does not offer it is not connected to.</summary>
	FtpExplicit,

	/// <summary><c>ftps://</c>: FTP with implicit TLS, port 990.</summary>
	FtpImplicit,

	/// <summary>
	/// <c>ftp-insecure://</c>: FTP without any encryption, port 21. The password and every file cross the network where anyone on the way can read and change them. An address with this
	/// scheme is connected only through a saved login that asks for no encryption (it is how the address bar shows the place of such a login); on its own it names no login that may be used.
	/// </summary>
	FtpPlain,
}

/// <summary>
/// An address of a place on a server, <c>scheme://[user@]host[:port][/path]</c>: what a user types into an address bar and what the address bar shows. The schemes are
/// <c>sftp</c>, <c>ftpes</c> (or <c>ftp</c>), <c>ftps</c> and <c>ftp-insecure</c>, see <see cref="RemoteUrlScheme"/>. It is a value that is valid by construction (the class cannot be
/// copied with other parts), and it never holds a secret.
/// </summary>
/// <remarks>
/// A path that is left out means the folder the server starts in (usually the home folder, <see cref="Path"/> is <see langword="null"/>); <c>sftp://host/</c> is the root.
/// There is no <c>~</c> in a path: <c>/~/x</c> is a folder named <c>~</c>. The host is compared without regard to case and kept in lower case; the default port of the scheme is left out
/// of the text. The text of an address is always written with the canonical scheme (<c>ftpes://</c> for <c>ftp://</c>), so that what the address bar shows says how the connection is
/// protected. Spaces in a typed path are accepted; every other character that is not plain is written as a percent-encoded UTF-8 byte.
/// </remarks>
public sealed class RemoteUrl : IEquatable<RemoteUrl>
{
	public const int DefaultSftpPort = 22;
	public const int DefaultFtpPort = 21;
	public const int DefaultFtpsPort = 990;

	private const int MaxUserBytes = 256;

	private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

	/// <summary>The schemes that are read, with the one that a text is written with first. A person types <c>ftp://</c> for what it is here: FTP with TLS.</summary>
	private static readonly (string Text, RemoteUrlScheme Scheme)[] SchemeNames =
	[
		("sftp", RemoteUrlScheme.Sftp),
		("ftpes", RemoteUrlScheme.FtpExplicit),
		("ftp", RemoteUrlScheme.FtpExplicit),
		("ftps", RemoteUrlScheme.FtpImplicit),
		("ftp-insecure", RemoteUrlScheme.FtpPlain),
	];

	private RemoteUrl(RemoteUrlScheme scheme, string? userName, string host, int port, string? path)
	{
		Scheme = scheme;
		UserName = userName;
		Host = host;
		Port = port;
		Path = path;
	}

	/// <summary>What the address speaks, and for FTP how the connection is protected.</summary>
	public RemoteUrlScheme Scheme { get; }

	/// <summary>The protocol of the scheme: SFTP for <c>sftp://</c>, FTP for the others.</summary>
	public RemoteProtocol Protocol
		=> Scheme is RemoteUrlScheme.Sftp ? RemoteProtocol.Sftp : RemoteProtocol.Ftp;

	/// <summary>The account to log in as, or <see langword="null"/> when the address names none (the caller asks, or uses the profile's).</summary>
	public string? UserName { get; }

	/// <summary>The host name in lower case, or an IP address (an IPv6 address without brackets).</summary>
	public string Host { get; }

	public int Port { get; }

	/// <summary>An absolute path, normalized by <see cref="RemotePaths.Normalize"/>, or <see langword="null"/> for the folder the server starts in.</summary>
	public string? Path { get; }

	/// <summary>The host and port as the host key store knows them.</summary>
	public HostEndpoint Endpoint
		=> new(Host, Port);

	/// <summary>Reads an address. Never throws for a text; says what is wrong instead.</summary>
	public static bool TryParse(string? text, [NotNullWhen(true)] out RemoteUrl? url, out RemoteUrlProblem problem)
		=> TryParseCore(text, literalPath: false, out url, out problem);

	/// <summary>
	/// Reads the form in which a file manager writes the place of an item: the same as <see cref="TryParse"/>, except that the path is taken <i>literally</i>.
	/// A file manager builds the paths of the items it shows by putting a name behind a folder and cuts them at the last slash, so a name with a <c>%</c>,
	/// a <c>#</c> or a <c>?</c> must be what it is; <c>sftp://host/100%</c> is the folder <c>100%</c>, and <c>sftp://host/a%20b</c> is the folder <c>a%20b</c>.
	/// An address without a path is the root, because that is what cutting the last name off <c>sftp://host/home</c> leaves. The user name is still
	/// percent-encoded, like in <see cref="ToString"/>.
	/// </summary>
	public static bool TryParseExplorerPath(string? text, [NotNullWhen(true)] out RemoteUrl? url, out RemoteUrlProblem problem)
		=> TryParseCore(text, literalPath: true, out url, out problem);

	private static bool TryParseCore(string? text, bool literalPath, [NotNullWhen(true)] out RemoteUrl? url, out RemoteUrlProblem problem)
	{
		url = null;

		if (string.IsNullOrWhiteSpace(text))
		{
			problem = RemoteUrlProblem.Empty;

			return false;
		}

		// A file manager's path is exact: a name may end in a space on a server, and what ends the text is part of it.
		ReadOnlySpan<char> rest = literalPath ? text.AsSpan().TrimStart() : text.AsSpan().Trim();

		int separator = rest.IndexOf("://", StringComparison.Ordinal);

		if (separator < 0 || !TryReadScheme(rest[..separator], out RemoteUrlScheme scheme))
		{
			problem = RemoteUrlProblem.UnknownScheme;

			return false;
		}

		rest = rest[(separator + 3)..];

		foreach (char c in rest)
		{
			if (char.IsControl(c))
			{
				problem = RemoteUrlProblem.InvalidCharacter;

				return false;
			}
		}

		int slash = rest.IndexOf('/');
		ReadOnlySpan<char> authority = slash < 0 ? rest : rest[..slash];
		ReadOnlySpan<char> rawPath = slash < 0 ? [] : rest[slash..];

		if (authority.IndexOfAny('?', '#') >= 0 || (!literalPath && rawPath.IndexOfAny('?', '#') >= 0))
		{
			problem = RemoteUrlProblem.QueryOrFragment;

			return false;
		}

		string? userName = null;
		int at = authority.LastIndexOf('@');
		ReadOnlySpan<char> hostAndPort = authority;

		if (at >= 0)
		{
			ReadOnlySpan<char> userInfo = authority[..at];
			hostAndPort = authority[(at + 1)..];

			if (userInfo.Contains(':'))
			{
				problem = RemoteUrlProblem.PasswordInUrl;

				return false;
			}

			if (!TryDecode(userInfo, refuseEncodedSlash: false, out string? decodedUser, out problem))
				return false;

			if (!IsValidUser(decodedUser))
			{
				problem = RemoteUrlProblem.InvalidUser;

				return false;
			}

			userName = decodedUser;
		}

		if (!TrySplitHostAndPort(hostAndPort, DefaultPortOf(scheme), out string? host, out int port, out problem))
			return false;

		string? path = null;

		if (literalPath && rawPath.IsEmpty)
		{
			path = "/";
		}
		else if (!rawPath.IsEmpty)
		{
			string? decodedPath;

			if (literalPath)
			{
				decodedPath = rawPath.ToString();

				if (!IsValidUnicode(decodedPath, out problem))
					return false;
			}
			else if (!TryDecode(rawPath, refuseEncodedSlash: true, out decodedPath, out problem))
			{
				return false;
			}

			if (decodedPath.Contains('\0', StringComparison.Ordinal) || ContainsControl(decodedPath))
			{
				problem = RemoteUrlProblem.InvalidCharacter;

				return false;
			}

			if (Encoding.UTF8.GetByteCount(decodedPath) > RemotePaths.MaxPathBytes)
			{
				problem = RemoteUrlProblem.PathTooLong;

				return false;
			}

			path = RemotePaths.Normalize(decodedPath);
		}

		url = new RemoteUrl(scheme, userName, host, port, path);
		problem = RemoteUrlProblem.None;

		return true;
	}

	/// <summary>Reads an address.</summary>
	/// <exception cref="FormatException">The text is not the address of a server; the message names the problem.</exception>
	public static RemoteUrl Parse(string text)
		=> TryParse(text, out RemoteUrl? url, out RemoteUrlProblem problem)
			? url
			: throw new FormatException($"Not an address of a server: {problem}.");

	/// <summary>Builds an address from its parts. The same rules as for a text apply, and a failure is an <see cref="ArgumentException"/>.</summary>
	/// <param name="scheme">What the address speaks.</param>
	/// <param name="host">A host name or an IP address (an IPv6 address with or without brackets).</param>
	/// <param name="port">The port, or <see langword="null"/> for the default port of the scheme.</param>
	/// <param name="path">An absolute path, or <see langword="null"/> for the folder the server starts in.</param>
	public static RemoteUrl Create(RemoteUrlScheme scheme, string host, int? port = null, string? userName = null, string? path = null)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(host);

		// The default port is looked up even when a port is given: that is where a scheme that this version does not know is refused.
		int defaultPort = DefaultPortOf(scheme);
		int effectivePort = port ?? defaultPort;

		ArgumentOutOfRangeException.ThrowIfLessThan(effectivePort, 1, nameof(port));
		ArgumentOutOfRangeException.ThrowIfGreaterThan(effectivePort, 65535, nameof(port));

		if (!TryNormalizeHost(host, out string? normalized))
			throw new ArgumentException("Not a host name or an IP address.", nameof(host));

		if (userName is not null && !IsValidUser(userName))
			throw new ArgumentException("Not a user name an address can carry.", nameof(userName));

		return new RemoteUrl(scheme, userName, normalized, effectivePort, path is null ? null : NormalizePath(path));
	}

	/// <summary>The address of a place on an SFTP server: <see cref="Create"/> with the scheme <c>sftp</c>.</summary>
	public static RemoteUrl CreateSftp(string host, int port = DefaultSftpPort, string? userName = null, string? path = null)
		=> Create(RemoteUrlScheme.Sftp, host, port, userName, path);

	/// <summary>The port that an address with <paramref name="scheme"/> and no port in it means.</summary>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="scheme"/> is none that this version knows.</exception>
	public static int DefaultPortOf(RemoteUrlScheme scheme)
		=> scheme switch
		{
			RemoteUrlScheme.Sftp => DefaultSftpPort,
			RemoteUrlScheme.FtpExplicit or RemoteUrlScheme.FtpPlain => DefaultFtpPort,
			RemoteUrlScheme.FtpImplicit => DefaultFtpsPort,
			_ => throw new ArgumentOutOfRangeException(nameof(scheme), scheme, "This version does not know the scheme."),
		};

	/// <summary>The scheme as an address is written: <c>ftpes</c> and not <c>ftp</c> for FTP with explicit TLS, so that the text says how the connection is protected.</summary>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="scheme"/> is none that this version knows.</exception>
	public static string SchemeText(RemoteUrlScheme scheme)
		=> scheme switch
		{
			RemoteUrlScheme.Sftp => "sftp",
			RemoteUrlScheme.FtpExplicit => "ftpes",
			RemoteUrlScheme.FtpImplicit => "ftps",
			RemoteUrlScheme.FtpPlain => "ftp-insecure",
			_ => throw new ArgumentOutOfRangeException(nameof(scheme), scheme, "This version does not know the scheme."),
		};

	private static bool TryReadScheme(ReadOnlySpan<char> text, out RemoteUrlScheme scheme)
	{
		foreach ((string name, RemoteUrlScheme candidate) in SchemeNames)
		{
			if (text.Equals(name, StringComparison.OrdinalIgnoreCase))
			{
				scheme = candidate;

				return true;
			}
		}

		scheme = default;

		return false;
	}

	/// <summary>The same server and account, another place.</summary>
	public RemoteUrl WithPath(string? path)
		=> new(Scheme, UserName, Host, Port, path is null ? null : NormalizePath(path));

	/// <summary>The same place with another account, or none.</summary>
	public RemoteUrl WithUserName(string? userName)
	{
		if (userName is not null && !IsValidUser(userName))
			throw new ArgumentException("Not a user name an address can carry.", nameof(userName));

		return new RemoteUrl(Scheme, userName, Host, Port, Path);
	}

	/// <summary>The address as text, in a form that <see cref="Parse"/> reads back as the same address.</summary>
	public override string ToString()
	{
		StringBuilder text = new(SchemeText(Scheme));

		text.Append("://");

		if (UserName is not null)
			text.Append(Escape(UserName, keepSlash: false)).Append('@');

		text.Append(Host.Contains(':', StringComparison.Ordinal) ? $"[{Host}]" : Host);

		if (Port != DefaultPortOf(Scheme))
			text.Append(':').Append(Port.ToString(CultureInfo.InvariantCulture));

		if (Path is not null)
			text.Append(Escape(Path, keepSlash: true));

		return text.ToString();
	}

	/// <summary>
	/// The place as a file manager writes it (see <see cref="TryParseExplorerPath"/>): the path literally, and for the root nothing at all, because that is
	/// what a file manager makes of the parent of a first-level folder. An address without a path (the folder the server starts in) cannot be written in
	/// this form and is the root in it, so a caller that wants the start folder asks the server for it first.
	/// </summary>
	public string ToExplorerPath()
	{
		StringBuilder text = new(SchemeText(Scheme));

		text.Append("://");

		if (UserName is not null)
			text.Append(Escape(UserName, keepSlash: false)).Append('@');

		text.Append(Host.Contains(':', StringComparison.Ordinal) ? $"[{Host}]" : Host);

		if (Port != DefaultPortOf(Scheme))
			text.Append(':').Append(Port.ToString(CultureInfo.InvariantCulture));

		if (Path is not null && Path != "/")
			text.Append(Path);

		return text.ToString();
	}

	public bool Equals(RemoteUrl? other)
		=> other is not null
			&& Scheme == other.Scheme
			&& string.Equals(UserName, other.UserName, StringComparison.Ordinal)
			&& string.Equals(Host, other.Host, StringComparison.Ordinal)
			&& Port == other.Port
			&& string.Equals(Path, other.Path, StringComparison.Ordinal);

	public override bool Equals(object? obj)
		=> Equals(obj as RemoteUrl);

	public override int GetHashCode()
		=> HashCode.Combine(Scheme, UserName, Host, Port, Path);

	private static string NormalizePath(string path)
	{
		ArgumentException.ThrowIfNullOrEmpty(path);

		if (path[0] != '/')
			throw new ArgumentException("The path of an address is absolute.", nameof(path));

		if (path.Contains('\0', StringComparison.Ordinal) || ContainsControl(path) || !IsValidUnicode(path, out _))
			throw new ArgumentException("A path must not contain control characters or half of a surrogate pair.", nameof(path));

		if (Encoding.UTF8.GetByteCount(path) > RemotePaths.MaxPathBytes)
			throw new ArgumentException($"A path must not be longer than {RemotePaths.MaxPathBytes} bytes.", nameof(path));

		return RemotePaths.Normalize(path);
	}

	private static bool ContainsControl(string text)
	{
		foreach (char c in text)
		{
			if (char.IsControl(c))
				return true;
		}

		return false;
	}

	private static bool IsValidUser(string user)
		=> user.Length > 0
			&& IsValidUnicode(user, out _)
			&& Encoding.UTF8.GetByteCount(user) <= MaxUserBytes
			&& !ContainsControl(user)
			&& user.AsSpan().IndexOfAny(':', '/') < 0
			&& !char.IsWhiteSpace(user[0])
			&& !char.IsWhiteSpace(user[^1]);

	private static bool TrySplitHostAndPort(ReadOnlySpan<char> text, int defaultPort, [NotNullWhen(true)] out string? host, out int port, out RemoteUrlProblem problem)
	{
		host = null;
		port = defaultPort;
		problem = RemoteUrlProblem.None;

		if (text.IsEmpty)
		{
			problem = RemoteUrlProblem.MissingHost;

			return false;
		}

		ReadOnlySpan<char> hostPart;
		ReadOnlySpan<char> portPart = default;
		bool hasPort = false;

		if (text[0] == '[')
		{
			int close = text.IndexOf(']');

			if (close < 0)
			{
				problem = RemoteUrlProblem.InvalidHost;

				return false;
			}

			hostPart = text[..(close + 1)];

			if (close + 1 < text.Length)
			{
				if (text[close + 1] != ':')
				{
					problem = RemoteUrlProblem.InvalidHost;

					return false;
				}

				hasPort = true;
				portPart = text[(close + 2)..];
			}
		}
		else
		{
			int colon = text.IndexOf(':');

			if (colon >= 0 && text[(colon + 1)..].Contains(':'))
			{
				// An IPv6 address without brackets cannot be told from a port.
				problem = RemoteUrlProblem.InvalidHost;

				return false;
			}

			hostPart = colon < 0 ? text : text[..colon];

			if (colon >= 0)
			{
				hasPort = true;
				portPart = text[(colon + 1)..];
			}
		}

		if (hostPart.IsEmpty)
		{
			problem = RemoteUrlProblem.MissingHost;

			return false;
		}

		// A host does not hold white space; the host normalization below would trim it away and take "host :22" for "host:22".
		foreach (char c in hostPart)
		{
			if (char.IsWhiteSpace(c))
			{
				problem = RemoteUrlProblem.InvalidHost;

				return false;
			}
		}

		if (!TryNormalizeHost(hostPart.ToString(), out host))
		{
			problem = RemoteUrlProblem.InvalidHost;

			return false;
		}

		if (hasPort && !TryParsePort(portPart, out port))
		{
			problem = RemoteUrlProblem.InvalidPort;
			host = null;

			return false;
		}

		return true;
	}

	private static bool TryParsePort(ReadOnlySpan<char> text, out int port)
	{
		port = 0;

		if (text.IsEmpty || text.Length > 5)
			return false;

		foreach (char c in text)
		{
			if (c is < '0' or > '9')
				return false;
		}

		return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out port) && port is >= 1 and <= 65535;
	}

	/// <summary>
	/// The canonical host of <see cref="HostAddress"/>, the one rule that profiles use too, so that a typed address and a saved profile of the same server
	/// are one host key identity. A host that is an IPv6 address must have its brackets here; <c>host:port</c> is not a host.
	/// </summary>
	private static bool TryNormalizeHost(string text, [NotNullWhen(true)] out string? host)
		=> HostAddress.TryNormalize(text, out host, out _);

	/// <summary>
	/// Reads percent-encoded UTF-8. A character that is not an escape stands for itself. In a path an encoded slash is refused: a name cannot hold a slash,
	/// so <c>a%2Fb</c> can only be an attempt to hide a separator.
	/// </summary>
	private static bool TryDecode(ReadOnlySpan<char> text, bool refuseEncodedSlash, [NotNullWhen(true)] out string? decoded, out RemoteUrlProblem problem)
	{
		decoded = null;
		problem = RemoteUrlProblem.None;

		if (!text.Contains('%'))
		{
			decoded = text.ToString();

			return IsValidUnicode(decoded, out problem);
		}

		List<byte> bytes = new(text.Length);

		for (int i = 0; i < text.Length; i++)
		{
			char c = text[i];

			if (c == '%')
			{
				if (i + 2 >= text.Length || !byte.TryParse(text.Slice(i + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte value) || (refuseEncodedSlash && value == (byte)'/'))
				{
					problem = RemoteUrlProblem.InvalidEscape;

					return false;
				}

				bytes.Add(value);
				i += 2;

				continue;
			}

			int units = char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]) ? 2 : 1;

			try
			{
				bytes.AddRange(StrictUtf8.GetBytes(text.Slice(i, units).ToString()));
			}
			catch (EncoderFallbackException)
			{
				problem = RemoteUrlProblem.InvalidCharacter;

				return false;
			}

			i += units - 1;
		}

		try
		{
			decoded = StrictUtf8.GetString([.. bytes]);

			return true;
		}
		catch (DecoderFallbackException)
		{
			problem = RemoteUrlProblem.InvalidEscape;

			return false;
		}
	}

	/// <summary>False for text that cannot be written as UTF-8 (a surrogate that has no partner).</summary>
	private static bool IsValidUnicode(string text, out RemoteUrlProblem problem)
	{
		problem = RemoteUrlProblem.None;

		try
		{
			_ = StrictUtf8.GetByteCount(text);

			return true;
		}
		catch (EncoderFallbackException)
		{
			problem = RemoteUrlProblem.InvalidCharacter;

			return false;
		}
	}

	/// <summary>Writes a text as it stands in an address: letters, digits and <c>-._~</c> as they are, a space in a path as it is not (it is encoded), everything else as UTF-8 bytes.</summary>
	private static string Escape(string text, bool keepSlash)
	{
		StringBuilder result = new(text.Length + 8);

		foreach (byte b in StrictUtf8.GetBytes(text))
		{
			char c = (char)b;

			if (b < 0x80 && (char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '~' || (keepSlash && c == '/')))
				result.Append(c);
			else
				result.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
		}

		return result.ToString();
	}
}
