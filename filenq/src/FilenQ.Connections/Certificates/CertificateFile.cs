// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FilenQ.Connections.Certificates;

/// <summary>
/// The layout of the file of trusted certificates, version 1. Every member is required and an unknown member is an error: a file that is not exactly what this version wrote is not
/// rewritten, because rewriting it would silently drop what it holds. A change of the layout gets a new version.
/// </summary>
internal sealed class StoredCertificateFile
{
	public required int Version { get; init; }

	public required List<StoredCertificate> Certificates { get; init; }
}

internal sealed class StoredCertificate
{
	public required string Host { get; init; }

	public required int Port { get; init; }

	/// <summary>The fingerprint of the certificate: <c>SHA256:</c> and unpadded base64, the way a person sees it in a dialog.</summary>
	public required string Fingerprint { get; init; }

	/// <summary>Who the certificate was for, to tell a person which certificate this is. Never used to decide anything.</summary>
	public required string Subject { get; init; }

	public required DateTimeOffset NotAfterUtc { get; init; }

	public required DateTimeOffset AddedUtc { get; init; }
}

/// <summary>
/// Reads strictly (a member that is not in the layout, a missing member or a null where there must be a value is an error) and writes readably: indented, and with <c>+</c> and <c>/</c> as
/// they are, because a person compares the fingerprint in this file with the one the server shows.
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(StoredCertificateFile))]
internal sealed partial class CertificateFileJsonContext : JsonSerializerContext
{
	public static CertificateFileJsonContext Strict { get; } = new(new JsonSerializerOptions
	{
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		WriteIndented = true,
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
		UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
		RespectNullableAnnotations = true,
	});
}
