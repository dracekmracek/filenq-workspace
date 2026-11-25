// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;

namespace FilenQ.Profiles.Import;

/// <summary>What an OpenSSH client configuration gives one name: the first value of every keyword that applies to it, and every <c>IdentityFile</c> in the order of the file.</summary>
internal sealed class ResolvedSshHost
{
	public required string Alias { get; init; }

	/// <summary>Whether a <c>Host</c> line that applies names the alias itself. A name that only a pattern matches, or that stands on a line that is never read, is no host of its own.</summary>
	public bool NamedByHostLine { get; init; }

	public required IReadOnlyDictionary<string, ImmutableArray<string>> Values { get; init; }

	public required ImmutableArray<string> IdentityFiles { get; init; }

	/// <summary>The <c>Match</c> lines that were reached and could not be evaluated: what follows them was not used.</summary>
	public required ImmutableArray<MatchStatement> SkippedMatches { get; init; }

	public bool Has(string keyword)
		=> Values.ContainsKey(keyword);

	/// <summary>The first argument of the first value of a keyword, or <see langword="null"/>.</summary>
	public string? First(string keyword)
		=> Values.TryGetValue(keyword, out ImmutableArray<string> arguments) && arguments.Length > 0 ? arguments[0] : null;
}

/// <summary>
/// Decides what a configuration gives a name, the way <c>ssh -G name</c> does for the keywords that matter here: statements are read in order; a <c>Host</c> line says whether what follows
/// applies; the first value of a keyword wins, except <c>IdentityFile</c>, which adds up; an <c>Include</c> is read only where it applies and leaves the state of its file behind it.
/// </summary>
internal static class SshConfigResolver
{
	/// <summary>The most identity files that one host takes (as in OpenSSH).</summary>
	public const int MaxIdentityFiles = 100;

	/// <summary>The names that the <c>Host</c> lines give without a wildcard or a negation, in the order of the files, each once.</summary>
	public static ImmutableArray<string> LiteralAliases(SshConfigDocument root)
	{
		HashSet<string> seen = new(StringComparer.Ordinal);
		ImmutableArray<string>.Builder aliases = ImmutableArray.CreateBuilder<string>();

		Visit(root);

		return aliases.ToImmutable();

		void Visit(SshConfigDocument document)
		{
			foreach (SshConfigStatement statement in document.Statements)
			{
				switch (statement)
				{
					case HostStatement host:
						foreach (string pattern in host.Patterns)
						{
							if (!pattern.StartsWith('!') && !SshConfigText.HasWildcard(pattern) && seen.Add(pattern))
								aliases.Add(pattern);
						}

						break;

					case IncludeStatement include:
						foreach (SshConfigDocument included in include.Documents)
							Visit(included);

						break;
				}
			}
		}
	}

	public static ResolvedSshHost Resolve(SshConfigDocument root, string alias)
	{
		Walker walker = new(alias);
		walker.Walk(root, active: true);

		return new ResolvedSshHost
		{
			Alias = alias,
			NamedByHostLine = walker.Named,
			Values = walker.Values,
			IdentityFiles = [.. walker.Identities],
			SkippedMatches = [.. walker.Skipped],
		};
	}

	private sealed class Walker(string alias)
	{
		public Dictionary<string, ImmutableArray<string>> Values { get; } = [];

		public List<string> Identities { get; } = [];

		public List<MatchStatement> Skipped { get; } = [];

		public bool Named { get; private set; }

		public void Walk(SshConfigDocument document, bool active)
		{
			foreach (SshConfigStatement statement in document.Statements)
			{
				switch (statement)
				{
					case HostStatement host:
						active = HostApplies(host.Patterns, out bool literal);
						Named |= active && literal;
						break;

					case MatchStatement match:
						active = match.IsAll;

						if (!active)
							Skipped.Add(match);

						break;

					case IncludeStatement include:
						// An included file starts in the state of the place that includes it, and what its own lines change ends with it.
						if (active)
						{
							foreach (SshConfigDocument included in include.Documents)
								Walk(included, active);
						}

						break;

					case DirectiveStatement directive:
						if (active)
							Apply(directive);

						break;
				}
			}
		}

		/// <summary>A <c>Host</c> line applies when a pattern matches and no negated pattern does, whatever their order.</summary>
		private bool HostApplies(ImmutableArray<string> patterns, out bool literal)
		{
			bool matched = false;
			literal = false;

			foreach (string raw in patterns)
			{
				bool negated = raw.StartsWith('!');
				string pattern = negated ? raw[1..] : raw;

				if (!SshConfigText.MatchesPattern(alias, pattern))
					continue;

				if (negated)
				{
					literal = false;

					return false;
				}

				matched = true;
				literal |= !SshConfigText.HasWildcard(pattern);
			}

			return matched;
		}

		private void Apply(DirectiveStatement directive)
		{
			// A line without its argument says nothing; OpenSSH refuses such a configuration, and one broken line is not a reason to lose the rest of it here.
			if (directive.Arguments.Length == 0)
				return;

			switch (directive.Keyword)
			{
				case "identityfile":
					if (Identities.Count < MaxIdentityFiles && !Identities.Contains(directive.Arguments[0], StringComparer.Ordinal))
						Identities.Add(directive.Arguments[0]);

					break;

				// OpenSSH keeps one of ProxyJump and ProxyCommand, whichever is set first (and "none" counts as set). A ProxyJump that is none is the exception: a ProxyCommand may still follow it.
				case "proxyjump":
					if (!Values.ContainsKey("proxyjump") && !Values.ContainsKey("proxycommand"))
						Values["proxyjump"] = directive.Arguments;

					break;

				case "proxycommand":
					if (!Values.ContainsKey("proxycommand") && !(Values.TryGetValue("proxyjump", out ImmutableArray<string> jump) && !IsNone(jump)))
						Values["proxycommand"] = directive.Arguments;

					break;

				default:
					_ = Values.TryAdd(directive.Keyword, directive.Arguments);
					break;
			}
		}

		private static bool IsNone(ImmutableArray<string> arguments)
			=> arguments.Length > 0 && arguments[0].Equals("none", StringComparison.OrdinalIgnoreCase);
	}
}
