// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Profiles.Secrets;

/// <summary>
/// What a person decided about one secret of an endpoint, the password of an account or the passphrase of a key file: to be asked at every
/// connection, or to have it kept in the secret store.
/// </summary>
/// <param name="Save">
/// Keep the secret. <see langword="false"/> keeps nothing, and a secret that was kept is deleted when the endpoint is saved.
/// </param>
/// <param name="Typed">
/// The secret that was typed. Empty (or <see langword="null"/>) keeps the one that is stored; an endpoint that has none needs one to be typed. It
/// is ignored when <paramref name="Save"/> is <see langword="false"/>, and it is never trimmed, because a space can be part of a password.
/// </param>
/// <remarks><see cref="ToString"/> does not show <paramref name="Typed"/>, so that an input that is logged or shown by a debugger does not give the secret away.</remarks>
public readonly record struct SecretInput(bool Save, string? Typed = null)
{
	public override string ToString()
		=> !Save ? "Ask each time" : string.IsNullOrEmpty(Typed) ? "Keep the saved one" : "Save the typed one";
}
