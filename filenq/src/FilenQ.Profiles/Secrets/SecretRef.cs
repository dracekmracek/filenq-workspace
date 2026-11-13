// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FilenQ.Profiles.Secrets;

/// <summary>What a stored secret is for. Every endpoint owns at most one secret of each purpose.</summary>
public enum SecretPurpose
{
	/// <summary>The password of the endpoint's account.</summary>
	Password = 0,

	/// <summary>The passphrase that protects a private key file.</summary>
	KeyPassphrase = 1,
}

/// <summary>
/// A reference to one secret in an <see cref="ISecretStore"/>. A profile file contains references and never secrets.
/// A reference names exactly one profile, one endpoint of that profile and one purpose, so a profile that was edited by hand
/// cannot be made to read another endpoint's secret: the validator rejects a reference that does not belong to its owner.
/// </summary>
/// <remarks>The text form is <c>filenq/&lt;profile id, 32 hex digits&gt;/&lt;endpoint id, 32 hex digits&gt;/&lt;password|key-passphrase&gt;</c>.</remarks>
[JsonConverter(typeof(SecretRefJsonConverter))]
public readonly record struct SecretRef(Guid ProfileId, Guid EndpointId, SecretPurpose Purpose)
{
	private const string Prefix = "filenq/";

	/// <summary>The key under which a secret store holds the secret. Also the form that is written to the profile file.</summary>
	public string Key
		=> string.Create(CultureInfo.InvariantCulture, $"{Prefix}{ProfileId:N}/{EndpointId:N}/{PurposeName(Purpose)}");

	/// <summary>True for <c>default</c>, which refers to nothing and is never valid in a profile.</summary>
	public bool IsEmpty
		=> ProfileId == Guid.Empty || EndpointId == Guid.Empty;

	public static bool TryParse([NotNullWhen(true)] string? text, out SecretRef reference)
	{
		reference = default;

		if (text is null || !text.StartsWith(Prefix, StringComparison.Ordinal))
			return false;

		string[] parts = text[Prefix.Length..].Split('/');
		if (parts.Length != 3 || parts[0].Length != 32 || parts[1].Length != 32)
			return false;

		if (!Guid.TryParseExact(parts[0], "N", out Guid profileId) || !Guid.TryParseExact(parts[1], "N", out Guid endpointId))
			return false;

		// Guid.TryParseExact accepts upper case; the canonical form is lower case so that one secret has one key.
		if (!IsLowerHex(parts[0]) || !IsLowerHex(parts[1]))
			return false;

		SecretPurpose? purpose = parts[2] switch
		{
			"password" => SecretPurpose.Password,
			"key-passphrase" => SecretPurpose.KeyPassphrase,
			_ => null,
		};
		if (purpose is null)
			return false;

		SecretRef parsed = new(profileId, endpointId, purpose.Value);
		if (parsed.IsEmpty)
			return false;

		reference = parsed;
		return true;
	}

	public override string ToString()
		=> Key;

	private static string PurposeName(SecretPurpose purpose)
		=> purpose switch
		{
			SecretPurpose.Password => "password",
			SecretPurpose.KeyPassphrase => "key-passphrase",
			_ => throw new ArgumentOutOfRangeException(nameof(purpose)),
		};

	private static bool IsLowerHex(string text)
	{
		foreach (char c in text)
		{
			if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
				return false;
		}

		return true;
	}
}

internal sealed class SecretRefJsonConverter : JsonConverter<SecretRef>
{
	public override SecretRef Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
	{
		string? text = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;

		return SecretRef.TryParse(text, out SecretRef reference)
			? reference
			: throw new JsonException("A secret reference must be a string of the form filenq/<profile id>/<endpoint id>/<password|key-passphrase>.");
	}

	public override void Write(Utf8JsonWriter writer, SecretRef value, JsonSerializerOptions options)
	{
		// A default value would write a key that Read refuses; fail on the writing side instead of producing a file nobody can load.
		if (value.IsEmpty)
			throw new JsonException("An empty secret reference cannot be written.");

		writer.WriteStringValue(value.Key);
	}
}
