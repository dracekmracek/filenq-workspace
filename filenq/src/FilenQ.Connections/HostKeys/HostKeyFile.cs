// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FilenQ.Connections.HostKeys;

/// <summary>
/// The layout of the file of trusted host keys, version 1. Every member is required and an unknown member is an error: a file that is not
/// exactly what this version wrote is not rewritten, because rewriting it would silently drop what it holds. A change of the layout gets a new version.
/// </summary>
internal sealed class StoredHostKeyFile
{
	public required int Version { get; init; }

	public required List<StoredHost> Hosts { get; init; }
}

internal sealed class StoredHost
{
	public required string Host { get; init; }

	public required int Port { get; init; }

	public required List<StoredKey> Keys { get; init; }
}

internal sealed class StoredKey
{
	/// <summary>Key type, for example <c>ssh-ed25519</c>. Redundant with the key itself; a mismatch is a sign of a damaged or hand-edited entry.</summary>
	public required string Type { get; init; }

	/// <summary>The public key blob in SSH wire format, base64.</summary>
	public required string Key { get; init; }

	/// <summary>OpenSSH-style SHA-256 fingerprint. Redundant with the key itself, for people reading the file and for detecting a damaged entry.</summary>
	public required string Fingerprint { get; init; }

	public required DateTimeOffset AddedUtc { get; init; }
}

/// <summary>
/// Reads strictly (a member that is not in the layout, a missing member or a null where there must be a value is an error) and writes readably: indented, and
/// with <c>+</c> and <c>/</c> as they are, because a person compares the fingerprint in this file with the one the server shows. The naming of the members is
/// fixed when the code is generated; the rest is set when the context is made.
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(StoredHostKeyFile))]
internal sealed partial class HostKeyFileJsonContext : JsonSerializerContext
{
	public static HostKeyFileJsonContext Strict { get; } = new(new JsonSerializerOptions
	{
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		WriteIndented = true,
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
		UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
		RespectNullableAnnotations = true,
	});
}
