// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace FilenQ.Connections.HostKeys;

/// <summary>How a line of an OpenSSH <c>known_hosts</c> file is marked.</summary>
public enum KnownHostsMarker
{
	/// <summary>A key of the hosts.</summary>
	None,

	/// <summary>The key of a certificate authority that signs host certificates (<c>@cert-authority</c>). It is not the key of a host.</summary>
	CertificateAuthority,

	/// <summary>A key that must never be accepted for the hosts (<c>@revoked</c>).</summary>
	Revoked,
}

/// <summary>One key line of a <c>known_hosts</c> file: for which names it is, which key it holds and how it is marked.</summary>
public sealed class KnownHostsEntry
{
	/// <summary>The marker of the hashed form of a name, <c>|1|salt|hash</c>.</summary>
	internal const string HashPrefix = "|1|";

	private const int Sha1Length = 20;
	private const int MaxPatternLength = 1023;

	private readonly string[]? _patterns;
	private readonly byte[]? _salt;
	private readonly byte[]? _hash;

	private KnownHostsEntry(int line, KnownHostsMarker marker, string hosts, HostPublicKey key, string[]? patterns, byte[]? salt, byte[]? hash)
	{
		Line = line;
		Marker = marker;
		Hosts = hosts;
		Key = key;
		_patterns = patterns;
		_salt = salt;
		_hash = hash;
	}

	/// <summary>The number of the line in the file, from 1.</summary>
	public int Line { get; }

	public KnownHostsMarker Marker { get; }

	/// <summary>The names as the file has them: a list of patterns separated by commas, or one hashed name.</summary>
	public string Hosts { get; }

	public HostPublicKey Key { get; }

	/// <summary>True when the file does not say which host this is for; it only lets it be recognized (<c>HashKnownHosts</c>).</summary>
	public bool IsHashed => _salt is not null;

	/// <summary>
	/// True when the names of the entry take in <paramref name="host"/>, by the rules of OpenSSH: the name is the host, or <c>[host]:port</c> when the port is not 22; patterns are lower-cased and
	/// may have <c>*</c> and <c>?</c>; a pattern with <c>!</c> in front that matches excludes the entry whatever else matches.
	/// </summary>
	public bool AppliesTo(HostEndpoint host)
	{
		ArgumentNullException.ThrowIfNull(host);

		string name = host.ToString();

		if (_patterns is null)
			return HashedNameIs(name);

		bool matched = false;

		foreach (string pattern in _patterns)
		{
			bool negated = pattern.StartsWith('!');
			ReadOnlySpan<char> text = negated ? pattern.AsSpan(1) : pattern.AsSpan();

			// A pattern that OpenSSH would not take makes the whole list match nothing.
			if (text.Length > MaxPatternLength)
				return false;

			if (!Matches(name, text))
				continue;

			if (negated)
				return false;

			matched = true;
		}

		return matched;
	}

	/// <summary>Reads the names of a line; <see langword="null"/> when they are a hashed name that is not one.</summary>
	internal static KnownHostsEntry? Create(int line, KnownHostsMarker marker, string hosts, HostPublicKey key)
	{
		if (!hosts.StartsWith(HashPrefix, StringComparison.Ordinal))
			return new KnownHostsEntry(line, marker, hosts, key, [.. hosts.Split(',').Select(LowerAscii)], null, null);

		string[] parts = hosts.Split('|');

		// "|1|salt|hash" splits into an empty part, "1", the salt and the hash.
		if (parts.Length != 4 || !TryDecode(parts[2], out byte[]? salt) || !TryDecode(parts[3], out byte[]? hash))
			return null;

		return new KnownHostsEntry(line, marker, hosts, key, null, salt, hash);
	}

	private bool HashedNameIs(string name)
	{
#pragma warning disable CA5350 // The format of a hashed name in OpenSSH is HMAC-SHA1; it is only read to recognize a host, never to protect anything.
		byte[] computed = HMACSHA1.HashData(_salt!, Encoding.UTF8.GetBytes(name));
#pragma warning restore CA5350

		return CryptographicOperations.FixedTimeEquals(computed, _hash!);
	}

	private static bool TryDecode(string text, out byte[]? bytes)
	{
		bytes = null;

		try
		{
			byte[] decoded = Convert.FromBase64String(text);

			if (decoded.Length != Sha1Length)
				return false;

			bytes = decoded;

			return true;
		}
		catch (FormatException)
		{
			return false;
		}
	}

	/// <summary>Lower-cases the letters A to Z and nothing else, as OpenSSH does.</summary>
	private static string LowerAscii(string text)
		=> string.Create(text.Length, text, static (span, source) =>
		{
			for (int i = 0; i < span.Length; i++)
				span[i] = char.IsAsciiLetterUpper(source[i]) ? (char)(source[i] | 0x20) : source[i];
		});

	/// <summary><c>*</c> is any run of characters (also none) and <c>?</c> is any one character; nothing else is special.</summary>
	private static bool Matches(ReadOnlySpan<char> text, ReadOnlySpan<char> pattern)
	{
		int t = 0;
		int p = 0;
		int star = -1;
		int mark = 0;

		while (t < text.Length)
		{
			if (p < pattern.Length && pattern[p] is '*')
			{
				star = p++;
				mark = t;
			}
			else if (p < pattern.Length && (pattern[p] is '?' || pattern[p] == text[t]))
			{
				p++;
				t++;
			}
			else if (star >= 0)
			{
				p = star + 1;
				t = ++mark;
			}
			else
			{
				return false;
			}
		}

		while (p < pattern.Length && pattern[p] is '*')
			p++;

		return p == pattern.Length;
	}
}

/// <summary>A line of a <c>known_hosts</c> file that was left out, and why.</summary>
public sealed record KnownHostsProblem(int Line, string Message);

/// <summary>What a <c>known_hosts</c> file says about one host.</summary>
/// <param name="Host">The host that was asked about.</param>
/// <param name="Keys">The keys of the host in the order of the file, each once, without the ones that the file revokes.</param>
/// <param name="Revoked">Keys that the file lists for the host and also revokes.</param>
/// <param name="HasCertificateAuthority">The file has the key of a certificate authority for the host, which means that the host may be known by a certificate that FilenQ does not check.</param>
public sealed record KnownHostsLookup(HostEndpoint Host, ImmutableArray<HostPublicKey> Keys, ImmutableArray<HostPublicKey> Revoked, bool HasCertificateAuthority)
{
	/// <summary>True when the file has nothing to say about the host.</summary>
	public bool IsEmpty => Keys.IsEmpty && Revoked.IsEmpty && !HasCertificateAuthority;
}

/// <summary>
/// An OpenSSH <c>known_hosts</c> file, read. It is the list of host keys that someone already decided to trust, so reading it is how the keys of hosts that are imported from an OpenSSH configuration can
/// be taken over; this class decides nothing about trust, it only says what the file holds. A line that is not understood is left out and reported, never guessed at.
/// </summary>
public sealed class KnownHostsFile
{
	/// <summary>The longest line that is read. A line of a host key file is a few hundred bytes; a longer one is not one.</summary>
	public const int MaxLineLength = 64 * 1024;

	/// <summary>How many lines of the file are read; the rest is left out and reported once.</summary>
	public const int MaxEntries = 200_000;

	/// <summary>How many problems are listed; <see cref="ProblemsTotal"/> counts all of them.</summary>
	public const int MaxProblems = 100;

	private const string CertificateAuthorityMarker = "@cert-authority";
	private const string RevokedMarker = "@revoked";

	private KnownHostsFile(ImmutableArray<KnownHostsEntry> entries, ImmutableArray<KnownHostsProblem> problems, int problemsTotal)
	{
		Entries = entries;
		Problems = problems;
		ProblemsTotal = problemsTotal;
	}

	public static KnownHostsFile Empty { get; } = new([], [], 0);

	/// <summary>The key lines that were understood, in the order of the file.</summary>
	public ImmutableArray<KnownHostsEntry> Entries { get; }

	/// <summary>The first <see cref="MaxProblems"/> lines that were left out.</summary>
	public ImmutableArray<KnownHostsProblem> Problems { get; }

	/// <summary>The number of lines that were left out.</summary>
	public int ProblemsTotal { get; }

	/// <summary>Reads the text of a file; lines end with a line feed, as OpenSSH reads them.</summary>
	public static KnownHostsFile Parse(string text)
		=> Parse(text, MaxEntries);

	internal static KnownHostsFile Parse(string text, int maxEntries)
	{
		ArgumentNullException.ThrowIfNull(text);

		// A byte order mark that an editor put there is not a part of the first name.
		ReadOnlySpan<char> rest = text.AsSpan();

		if (rest.Length > 0 && rest[0] == '\uFEFF')
			rest = rest[1..];

		ImmutableArray<KnownHostsEntry>.Builder entries = ImmutableArray.CreateBuilder<KnownHostsEntry>();
		ImmutableArray<KnownHostsProblem>.Builder problems = ImmutableArray.CreateBuilder<KnownHostsProblem>();
		int problemsTotal = 0;
		int number = 0;

		while (!rest.IsEmpty)
		{
			int end = rest.IndexOf('\n');
			ReadOnlySpan<char> line = end < 0 ? rest : rest[..end];

			rest = end < 0 ? [] : rest[(end + 1)..];
			number++;

			if (!TryParseLine(line, number, out KnownHostsEntry? entry, out string? problem))
			{
				if (problem is not null)
					Report(problems, ref problemsTotal, number, problem);

				continue;
			}

			if (entries.Count >= maxEntries)
			{
				Report(problems, ref problemsTotal, number, "The file has more key lines than are read; this one and the rest were left out.");

				break;
			}

			entries.Add(entry);
		}

		return new KnownHostsFile(entries.ToImmutable(), problems.ToImmutable(), problemsTotal);
	}

	/// <summary>The entries that name <paramref name="host"/>, whatever their marker, in the order of the file.</summary>
	public IEnumerable<KnownHostsEntry> Find(HostEndpoint host)
	{
		ArgumentNullException.ThrowIfNull(host);

		return Entries.Where(entry => entry.AppliesTo(host));
	}

	/// <summary>What the file says about <paramref name="host"/>: its keys, which of them the file revokes, and whether it knows a certificate authority for it.</summary>
	public KnownHostsLookup Lookup(HostEndpoint host)
	{
		ArgumentNullException.ThrowIfNull(host);

		List<HostPublicKey> keys = [];
		HashSet<HostPublicKey> revoked = [];
		bool authority = false;

		foreach (KnownHostsEntry entry in Find(host))
		{
			switch (entry.Marker)
			{
				case KnownHostsMarker.None:
					if (!keys.Contains(entry.Key))
						keys.Add(entry.Key);

					break;

				case KnownHostsMarker.Revoked:
					_ = revoked.Add(entry.Key);
					break;

				case KnownHostsMarker.CertificateAuthority:
					authority = true;
					break;
			}
		}

		return new KnownHostsLookup(
			host,
			[.. keys.Where(key => !revoked.Contains(key))],
			[.. keys.Where(revoked.Contains)],
			authority);
	}

	private static void Report(ImmutableArray<KnownHostsProblem>.Builder problems, ref int total, int line, string message)
	{
		total++;

		if (problems.Count < MaxProblems)
			problems.Add(new KnownHostsProblem(line, message));
	}

	private static bool TryParseLine(ReadOnlySpan<char> line, int number, [NotNullWhen(true)] out KnownHostsEntry? entry, out string? problem)
	{
		entry = null;
		problem = null;

		if (line.Length > MaxLineLength)
		{
			problem = "The line is too long and was left out.";

			return false;
		}

		if (line.Length > 0 && line[^1] is '\r')
			line = line[..^1];

		line = SkipBlanks(line);

		if (line.IsEmpty || line[0] is '#')
			return false;

		KnownHostsMarker marker = KnownHostsMarker.None;

		if (line[0] is '@')
		{
			ReadOnlySpan<char> word = FirstWord(line, out line);

			if (word.Equals(CertificateAuthorityMarker, StringComparison.Ordinal))
				marker = KnownHostsMarker.CertificateAuthority;
			else if (word.Equals(RevokedMarker, StringComparison.Ordinal))
				marker = KnownHostsMarker.Revoked;
			else
			{
				problem = "The line starts with a marker that is not known.";

				return false;
			}

			line = SkipBlanks(line);

			// A second marker is as invalid as an unknown one.
			if (line.Length > 0 && line[0] is '@')
			{
				problem = "The line has more than one marker.";

				return false;
			}
		}

		ReadOnlySpan<char> hosts = FirstWord(line, out ReadOnlySpan<char> key);

		key = SkipBlanks(key);

		if (hosts.IsEmpty || key.IsEmpty)
		{
			problem = "The line has no key.";

			return false;
		}

		HostPublicKey parsed;

		try
		{
			parsed = HostPublicKey.ParseOpenSshPublicKey(key.ToString());
		}
		catch (FormatException)
		{
			problem = "The key is not one that is understood (a key of the old SSH 1 form, or damaged).";

			return false;
		}

		KnownHostsEntry? created = KnownHostsEntry.Create(number, marker, hosts.ToString(), parsed);

		if (created is null)
		{
			problem = "The hashed name is not one that is understood.";

			return false;
		}

		entry = created;

		return true;
	}

	private static ReadOnlySpan<char> SkipBlanks(ReadOnlySpan<char> text)
	{
		int index = 0;

		while (index < text.Length && text[index] is ' ' or '\t')
			index++;

		return text[index..];
	}

	private static ReadOnlySpan<char> FirstWord(ReadOnlySpan<char> text, out ReadOnlySpan<char> rest)
	{
		int end = text.IndexOfAny(' ', '\t');

		if (end < 0)
		{
			rest = [];

			return text;
		}

		rest = text[end..];

		return text[..end];
	}
}
