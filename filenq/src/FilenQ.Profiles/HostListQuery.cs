// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Globalization;

namespace FilenQ.Profiles;

/// <summary>The rows that a list of hosts shows: the profiles that match the filter, in alphabetical order, cut to what a screen can hold.</summary>
/// <param name="Shown">The first matches, at most as many as the caller asked for.</param>
/// <param name="Matched">How many profiles match the filter, whether or not all of them are in <paramref name="Shown"/>.</param>
/// <param name="Total">How many profiles there are, whether or not they match.</param>
public sealed record HostListPage(ImmutableArray<HostProfile> Shown, int Matched, int Total)
{
	/// <summary>Some of the matches are not in <see cref="Shown"/>.</summary>
	public bool IsCut
		=> Matched > Shown.Length;
}

/// <summary>
/// What a list of hosts needs from the profiles, without a user interface: which ones to show for what the user typed, and the line of
/// text that tells what a host offers. It is kept out of the user interface so that it is tested on every platform.
/// </summary>
public static class HostListQuery
{
	/// <summary>The most endpoints that <see cref="DescribeDetails"/> spells out; the rest are counted.</summary>
	public const int DefaultMaxEndpointsShown = 6;

	/// <summary>
	/// Picks the hosts to show. The filter is split at spaces into terms; a host matches when every term is found, ignoring case, in
	/// its name, its address or one of its labels. An empty filter matches every host.
	/// </summary>
	/// <param name="profiles">The profiles of the store, in any order.</param>
	/// <param name="filter">What the user typed, or <see langword="null"/>.</param>
	/// <param name="maxRows">How many hosts at most to return; a list is virtualized, but it is also bounded.</param>
	public static HostListPage Select(ImmutableArray<HostProfile> profiles, string? filter, int maxRows)
	{
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxRows);

		if (profiles.IsDefaultOrEmpty)
			return new HostListPage([], 0, 0);

		string[] terms = filter is null ? [] : filter.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

		var matches = (terms.Length == 0 ? profiles : profiles.Where(profile => MatchesAll(profile, terms)))
			.OrderBy(profile => profile.Name, StringComparer.CurrentCultureIgnoreCase)
			.ToList();

		return new HostListPage([.. matches.Take(maxRows)], matches.Count, profiles.Length);
	}

	/// <summary>
	/// The second line of a host: the kind and port of each connection it has (<c>ssh 22 · postgresql 5432</c>), then its labels.
	/// A host without connections says <paramref name="noConnectionsText"/> instead, because "nothing" reads as a mistake.
	/// </summary>
	/// <param name="profile">The host.</param>
	/// <param name="noConnectionsText">The words for a host that has no connection yet; the caller owns the language.</param>
	/// <param name="maxEndpointsShown">How many connections to spell out; the rest are counted as <c>+3</c>.</param>
	public static string DescribeDetails(HostProfile profile, string noConnectionsText, int maxEndpointsShown = DefaultMaxEndpointsShown)
	{
		ArgumentNullException.ThrowIfNull(profile);
		ArgumentNullException.ThrowIfNull(noConnectionsText);
		ArgumentOutOfRangeException.ThrowIfNegative(maxEndpointsShown);

		var parts = new List<string>();

		var endpoints = profile.Endpoints.IsDefault ? [] : profile.Endpoints;
		foreach (var endpoint in endpoints.Take(maxEndpointsShown))
			parts.Add(string.Create(CultureInfo.InvariantCulture, $"{endpoint.Kind} {endpoint.Port}"));

		if (endpoints.Length > maxEndpointsShown)
			parts.Add(string.Create(CultureInfo.InvariantCulture, $"+{endpoints.Length - maxEndpointsShown}"));

		if (parts.Count == 0)
			parts.Add(noConnectionsText);

		var labels = profile.Labels.IsDefault ? [] : profile.Labels;
		if (labels.Length > 0)
			parts.Add(string.Join(", ", labels));

		return string.Join(" \u00B7 ", parts);
	}

	private static bool MatchesAll(HostProfile profile, string[] terms)
	{
		foreach (var term in terms)
		{
			if (!Matches(profile, term))
				return false;
		}

		return true;
	}

	private static bool Matches(HostProfile profile, string term)
	{
		if (profile.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
			profile.Address.Contains(term, StringComparison.OrdinalIgnoreCase))
			return true;

		if (profile.Labels.IsDefault)
			return false;

		foreach (var label in profile.Labels)
		{
			if (label.Contains(term, StringComparison.OrdinalIgnoreCase))
				return true;
		}

		return false;
	}
}
