// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Secrets;

namespace FilenQ.Profiles.Tests;

/// <summary>Deterministic, synthetic profiles. Nothing here names a real host, account or key.</summary>
internal static class Samples
{
	/// <summary>A 43 character base64 text: shaped like a SHA-256 host key fingerprint, belonging to no server.</summary>
	public const string SyntheticPin = "SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

	public static Guid Id(int number)
		=> new($"{number:x8}-0000-0000-0000-000000000000");

	public static HostProfile Profile(int number, string? name = null)
		=> new()
		{
			Id = Id(number),
			Name = name ?? $"server-{number}",
			Address = $"host{number}.example.test",
		};

	/// <summary>An SSH endpoint whose identity is derived from <paramref name="number"/>; endpoints of different profiles may use different numbers to be referenced across profiles.</summary>
	public static SshEndpoint Ssh(int number, string? name = null)
		=> new()
		{
			Id = Id(500 + number),
			Name = name ?? $"ssh-{number}",
			UserName = "ops",
		};

	/// <summary>A profile that uses every kind of endpoint and every optional field, with references that belong together.</summary>
	public static HostProfile Full(int number)
	{
		Guid profileId = Id(number);
		Guid sshId = Id(number * 100 + 1);
		Guid rdpId = Id(number * 100 + 2);
		Guid postgresId = Id(number * 100 + 3);
		Guid sqlServerId = Id(number * 100 + 4);
		Guid ftpId = Id(number * 100 + 5);
		Guid tunnelId = Id(number * 100 + 6);

		return new HostProfile
		{
			Id = profileId,
			Name = $"full-{number}",
			Address = "db1.example.test",
			Environment = HostEnvironment.Test,
			Labels = ["web", "eu"],
			Notes = "first line\nsecond line",
			DefaultLocalFolder = "/srv/data",
			PreferredLayout = "explorer:4",
			Endpoints =
			[
				new SshEndpoint
				{
					Id = sshId,
					Name = "main",
					UserName = "ops",
					Authentication = SshAuthMethod.PrivateKey,
					PrivateKeyPath = "/keys/id_ed25519",
					KeyPassphrase = new SecretRef(profileId, sshId, SecretPurpose.KeyPassphrase),
					ThenQuestions = true,
					LegacyAlgorithms = LegacySshAlgorithms.CbcCiphers | LegacySshAlgorithms.HmacSha1,
					HostKeyPin = SyntheticPin,
					DefaultRemoteFolder = "/var/www",
				},
				new RdpEndpoint
				{
					Id = rdpId,
					Name = "desktop",
					UserName = "Administrator",
					Domain = "EXAMPLE",
					Password = new SecretRef(profileId, rdpId, SecretPurpose.Password),
				},
				new PostgreSqlEndpoint
				{
					Id = postgresId,
					Name = "main database",
					UserName = "app",
					Database = "app",
					Password = new SecretRef(profileId, postgresId, SecretPurpose.Password),
					Tunnel = new EndpointRef(profileId, sshId),
					RootCertificatePath = "/certs/root.pem",
					ServerName = "db.example.test",
				},
				new SqlServerEndpoint
				{
					Id = sqlServerId,
					Name = "erp",
					UserName = "erp_reader",
					Authentication = SqlServerAuthentication.SqlPassword,
					Instance = "EXAMPLE",
					Database = "erp",
					Password = new SecretRef(profileId, sqlServerId, SecretPurpose.Password),
					Tunnel = new EndpointRef(profileId, sshId),
				},
				new FtpEndpoint
				{
					Id = ftpId,
					Name = "files",
					UserName = "uploader",
					Security = FtpSecurity.ImplicitTls,
					Port = 990,
					Password = new SecretRef(profileId, ftpId, SecretPurpose.Password),
					ServerName = "ftp.example.test",
					RootCertificatePath = "/certs/ftp-root.pem",
					CertificatePin = SyntheticPin,
					DefaultRemoteFolder = "/incoming",
				},
				new TunnelEndpoint
				{
					Id = tunnelId,
					Name = "desktop over ssh",
					Host = "desktop.example.test",
					Port = 3389,
					Via = new EndpointRef(profileId, sshId),
					LocalPort = 13389,
				},
			],
		};
	}

	/// <summary>The password reference that belongs to <paramref name="endpoint"/> of <paramref name="profile"/>.</summary>
	public static SecretRef PasswordOf(HostProfile profile, ProfileEndpoint endpoint)
		=> new(profile.Id, endpoint.Id, SecretPurpose.Password);

	public static HostProfile WithEndpoints(HostProfile profile, params ProfileEndpoint[] endpoints)
		=> profile with { Endpoints = [.. endpoints] };

	public static ImmutableArray<ProfileProblem> Problems(HostProfile profile)
		=> ProfileValidator.Validate(ProfileValidator.Normalize(profile));

	/// <summary>
	/// Compares profiles by value. The record equality of <see cref="HostProfile"/> is not enough: an <see cref="ImmutableArray{T}"/>
	/// is equal only to the same array instance, not to one with the same items.
	/// </summary>
	public static void AssertSame(HostProfile expected, HostProfile actual)
	{
		Assert.AreEqual(expected.Id, actual.Id, "Id");
		Assert.AreEqual(expected.Name, actual.Name, "Name");
		Assert.AreEqual(expected.Address, actual.Address, "Address");
		Assert.AreEqual(expected.Environment, actual.Environment, "Environment");
		CollectionAssert.AreEqual(expected.Labels.ToArray(), actual.Labels.ToArray(), "Labels");
		Assert.AreEqual(expected.Notes, actual.Notes, "Notes");
		Assert.AreEqual(expected.DefaultLocalFolder, actual.DefaultLocalFolder, "DefaultLocalFolder");
		Assert.AreEqual(expected.PreferredLayout, actual.PreferredLayout, "PreferredLayout");
		Assert.AreEqual(expected.Version, actual.Version, "Version");
		Assert.AreEqual(expected.CreatedUtc, actual.CreatedUtc, "CreatedUtc");
		Assert.AreEqual(expected.ModifiedUtc, actual.ModifiedUtc, "ModifiedUtc");
		CollectionAssert.AreEqual(expected.Endpoints.ToArray(), actual.Endpoints.ToArray(), "Endpoints");
	}

	public static void AssertHasProblem(ImmutableArray<ProfileProblem> problems, string path)
		=> Assert.IsTrue(problems.Any(p => p.Path == path), $"Expected a problem at '{path}'. Found: {(problems.IsEmpty ? "none" : string.Join(" | ", problems))}");

	public static void AssertNoProblemAt(ImmutableArray<ProfileProblem> problems, string path)
		=> Assert.IsFalse(problems.Any(p => p.Path == path), $"Did not expect a problem at '{path}'. Found: {string.Join(" | ", problems)}");
}
