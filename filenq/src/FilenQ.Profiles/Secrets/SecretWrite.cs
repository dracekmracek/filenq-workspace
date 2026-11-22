// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Profiles.Secrets;

/// <summary>A secret that saving an endpoint stores. Its text cannot be read from outside this library and is not part of <see cref="ToString"/>.</summary>
public sealed class SecretWrite
{
	internal SecretWrite(SecretRef reference, string secret)
	{
		Reference = reference;
		Secret = secret;
	}

	/// <summary>Where the secret is stored.</summary>
	public SecretRef Reference { get; }

	internal string Secret { get; }

	public override string ToString()
		=> $"A {Reference.Purpose} to store";
}
