// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;

namespace FilenQ.Profiles;

/// <summary>One reason a profile is not acceptable: where it is and what is wrong. A message never contains a secret.</summary>
public sealed record ProfileProblem(string Path, string Message)
{
	public override string ToString()
		=> $"{Path}: {Message}";
}

/// <summary>A change was refused because the profile (or the set of profiles) would be invalid. Nothing was written.</summary>
public sealed class ProfileValidationException : Exception
{
	public ProfileValidationException(ImmutableArray<ProfileProblem> problems)
		: base(Describe(problems))
	{
		Problems = problems;
	}

	public ImmutableArray<ProfileProblem> Problems { get; }

	private static string Describe(ImmutableArray<ProfileProblem> problems)
		=> problems.IsDefaultOrEmpty
			? "The profile is not valid."
			: "The profile is not valid: " + string.Join("; ", problems.Take(5)) + (problems.Length > 5 ? $"; and {problems.Length - 5} more" : string.Empty);
}
