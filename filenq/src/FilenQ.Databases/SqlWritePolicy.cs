// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics.CodeAnalysis;
using FilenQ.Profiles;

namespace FilenQ.Databases;

/// <summary>What a person must do before the statements of a connection may change data.</summary>
public enum SqlWriteQuestionKind
{
	/// <summary>Agree once that the connection may change data.</summary>
	Confirm,

	/// <summary>Type the name of the host profile: the host is a production host, and a click is too easy.</summary>
	TypeName,
}

/// <summary>What the window has to ask before it may ask for a connection that can change data.</summary>
/// <param name="Kind">How the person answers.</param>
/// <param name="ProfileName">The name of the host profile; the text to type for <see cref="SqlWriteQuestionKind.TypeName"/>.</param>
/// <param name="Environment">How the profile is marked; the window may show it next to the question.</param>
public sealed record SqlWriteQuestion(SqlWriteQuestionKind Kind, string ProfileName, HostEnvironment Environment);

/// <summary>
/// The person's agreement that a connection to one host profile may change data. It can only be made by <see cref="SqlWritePolicy.TryConsent"/>, which checks the answer to
/// the question that the profile calls for, so that a window cannot turn writing on without having asked.
/// </summary>
public sealed class SqlWriteConsent
{
	internal SqlWriteConsent(Guid profileId)
	{
		ProfileId = profileId;
	}

	/// <summary>The host profile that the person agreed for; the consent is for no other.</summary>
	public Guid ProfileId { get; }
}

/// <summary>
/// When a connection may change data, and what that costs the person. A connection is read-only until the person agrees, and the agreement is never remembered: it belongs
/// to one connection, and the next one asks again. A production host asks for more than a click, because the cost of a statement in the wrong window is highest there.
/// </summary>
/// <remarks>Read-only is a convenience that the server enforces for the statements as sent (a transaction that is read-only by default), not a security boundary: a statement can switch it off. The database's own permissions are the boundary.</remarks>
public static class SqlWritePolicy
{
	/// <summary>The question to put to the person before <see cref="TryConsent"/> is called.</summary>
	public static SqlWriteQuestion Question(HostProfile profile)
	{
		ArgumentNullException.ThrowIfNull(profile);

		return new SqlWriteQuestion(profile.Environment is HostEnvironment.Production ? SqlWriteQuestionKind.TypeName : SqlWriteQuestionKind.Confirm, profile.Name.Trim(), profile.Environment);
	}

	/// <summary>
	/// Makes the consent when the answer is the right one: any answer to <see cref="SqlWriteQuestionKind.Confirm"/> (the person pressed the button that agrees), and exactly the
	/// name of the profile for <see cref="SqlWriteQuestionKind.TypeName"/> (white space around it is not counted, the case is).
	/// </summary>
	/// <param name="profile">The profile that the connection is for.</param>
	/// <param name="typed">What the person typed, when the question asked for it.</param>
	/// <param name="consent">The consent, to be given to the connection; <see langword="null"/> when the answer was wrong.</param>
	public static bool TryConsent(HostProfile profile, string? typed, [NotNullWhen(true)] out SqlWriteConsent? consent)
	{
		ArgumentNullException.ThrowIfNull(profile);

		consent = null;

		SqlWriteQuestion question = Question(profile);

		// A name that is nothing cannot be typed, so it cannot be agreed to by an empty answer either.
		if (question.Kind is SqlWriteQuestionKind.TypeName && (question.ProfileName.Length is 0 || !string.Equals(typed?.Trim(), question.ProfileName, StringComparison.Ordinal)))
			return false;

		consent = new SqlWriteConsent(profile.Id);

		return true;
	}
}
