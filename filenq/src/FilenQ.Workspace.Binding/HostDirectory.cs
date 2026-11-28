// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using FilenQ.Profiles;

namespace FilenQ.Workspace.Binding;

/// <summary>
/// The host profiles that a layout can refer to, found by identity. It is a copy: a change to the list that it was made from does not reach it, so that what one resolution saw is what the next
/// comparison is made against.
/// </summary>
public sealed class HostDirectory
{
	private readonly ImmutableDictionary<Guid, HostProfile> byId;

	/// <summary>Makes a directory of <paramref name="profiles"/>.</summary>
	/// <exception cref="ArgumentNullException"><paramref name="profiles"/> is null, or one of them is.</exception>
	/// <exception cref="ArgumentException">A profile has no identity, or two have the same one: a store never makes either, so this is a fault of the caller and not data to be repaired here.</exception>
	public HostDirectory(IEnumerable<HostProfile> profiles)
	{
		ArgumentNullException.ThrowIfNull(profiles);

		ImmutableDictionary<Guid, HostProfile>.Builder builder = ImmutableDictionary.CreateBuilder<Guid, HostProfile>();

		foreach (HostProfile profile in profiles)
		{
			ArgumentNullException.ThrowIfNull(profile, nameof(profiles));

			if (profile.Id == Guid.Empty)
				throw new ArgumentException("A profile has no identity.", nameof(profiles));

			if (!builder.TryAdd(profile.Id, profile))
				throw new ArgumentException("Two profiles have the same identity.", nameof(profiles));
		}

		byId = builder.ToImmutable();
	}

	/// <summary>A directory of no profiles.</summary>
	public static HostDirectory Empty { get; } = new([]);

	/// <summary>How many profiles there are.</summary>
	public int Count
		=> byId.Count;

	/// <summary>Finds the profile with the identity.</summary>
	public bool TryGet(Guid id, [NotNullWhen(true)] out HostProfile? profile)
		=> byId.TryGetValue(id, out profile);
}
