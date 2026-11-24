// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Secrets;
using FilenQ.TestSupport;

namespace FilenQ.Databases.Tests;

/// <summary>
/// What the connector makes of a profile and an endpoint before anything is connected: what it refuses, what it finds, and that it refuses before it asks anybody
/// anything or touches the network. No server is needed.
/// </summary>
[TestClass]
public sealed class DatabaseConnectorPlanTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	[TestMethod]
	public void An_endpoint_without_an_address_uses_the_address_of_the_profile_both_to_dial_and_to_check_in_the_certificate()
	{
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = Offline(host: null, profileAddress: "db.example.test");

		DatabaseConnector.Plan plan = harness.Connector.CreatePlan(profile, endpoint);

		Assert.AreEqual("db.example.test", plan.Host);
		Assert.AreEqual("db.example.test", plan.TlsName);
		Assert.AreEqual("db.example.test", plan.Target.Host);
		Assert.AreEqual(5432, plan.Port, "the port of a new endpoint is the usual one");
		Assert.IsNull(plan.Tunnel);
		Assert.IsNull(plan.Target.SshHost);
	}

	[TestMethod]
	public void The_name_that_the_certificate_must_carry_is_the_server_name_when_there_is_one_and_a_blank_one_is_none()
	{
		DbHarness harness = new();

		(HostProfile profile, PostgreSqlEndpoint endpoint) = Offline(host: "10.0.0.5", serverName: "db.example.test");
		DatabaseConnector.Plan named = harness.Connector.CreatePlan(profile, endpoint);

		Assert.AreEqual("10.0.0.5", named.Host, "what is dialed is the address");
		Assert.AreEqual("db.example.test", named.TlsName, "what the certificate must carry is the name");

		foreach (string? blank in new[] { null, string.Empty, "   " })
		{
			(HostProfile otherProfile, PostgreSqlEndpoint otherEndpoint) = Offline(host: "10.0.0.5", serverName: blank);

			Assert.AreEqual("10.0.0.5", harness.Connector.CreatePlan(otherProfile, otherEndpoint).TlsName, $"'{blank}' names nothing, so the address is the name that is checked");
		}
	}

	[TestMethod]
	public void The_target_has_names_addresses_and_the_kind_of_host_and_nothing_secret()
	{
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = Offline(
			host: "db.example.test",
			customize: endpoint => endpoint with
			{
				Name = "reporting",
				Port = 6543,
				UserName = "reader",
				Database = "sales",
				Password = new SecretRef(Guid.NewGuid(), Guid.NewGuid(), SecretPurpose.Password),
			},
			environment: HostEnvironment.Production);

		DatabaseTarget target = harness.Connector.CreatePlan(profile, endpoint).Target;

		Assert.AreEqual(new DatabaseTarget(profile.Name, "reporting", HostEnvironment.Production, "db.example.test", 6543, "sales", "reader", null), target);
		Assert.IsFalse(typeof(DatabaseTarget).GetProperties().Any(property => property.Name.Contains("Password", StringComparison.OrdinalIgnoreCase) || property.Name.Contains("Secret", StringComparison.OrdinalIgnoreCase)), "a window that shows the target must not be able to show a secret");
	}

	[TestMethod]
	public void An_endpoint_without_a_name_has_no_name_in_the_target_and_a_blank_certificate_path_and_an_empty_secret_are_none()
	{
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = Offline(
			customize: endpoint => endpoint with { Name = "  ", RootCertificatePath = "   ", Password = default(SecretRef) });

		DatabaseConnector.Plan plan = harness.Connector.CreatePlan(profile, endpoint);

		Assert.IsNull(plan.Target.EndpointName);
		Assert.IsNull(plan.RootCertificatePath);
		Assert.IsNull(plan.Password);
	}

	[TestMethod]
	public void The_ssh_login_of_the_same_profile_is_found_even_when_the_profile_is_not_known_to_the_connector_yet()
	{
		DbHarness harness = new();
		SshEndpoint ssh = Ssh("jump.example.test", 2222);
		Guid profileId = Guid.NewGuid();
		PostgreSqlEndpoint endpoint = Postgres(tunnel: new EndpointRef(profileId, ssh.Id));
		HostProfile profile = Profile(profileId, "db.example.test", ssh, endpoint);

		DatabaseConnector.Plan plan = harness.Connector.CreatePlan(profile, endpoint);

		Assert.IsNotNull(plan.Tunnel);
		Assert.AreSame(profile, plan.Tunnel.Profile);
		Assert.AreEqual(ssh, plan.Tunnel.Endpoint);
		Assert.AreEqual("jump.example.test", plan.Target.SshHost);
		Assert.AreEqual("db.example.test", plan.Target.Host, "the target is the database, not the jump host");
	}

	[TestMethod]
	public void The_ssh_login_of_another_profile_is_found_by_its_identity_and_a_login_without_an_address_has_the_address_of_its_profile()
	{
		DbHarness harness = new();
		SshEndpoint ssh = Ssh(host: null, 22);
		HostProfile jumpHost = harness.Know(Profile(Guid.NewGuid(), "bastion.example.test", ssh));
		PostgreSqlEndpoint endpoint = Postgres(tunnel: new EndpointRef(jumpHost.Id, ssh.Id));
		HostProfile profile = Profile(Guid.NewGuid(), "db.example.test", endpoint);

		DatabaseConnector.Plan plan = harness.Connector.CreatePlan(profile, endpoint);

		Assert.IsNotNull(plan.Tunnel);
		Assert.AreSame(jumpHost, plan.Tunnel.Profile);
		Assert.AreEqual("bastion.example.test", plan.Target.SshHost);
	}

	[TestMethod]
	public async Task An_endpoint_that_cannot_be_connected_as_it_is_ends_in_an_invalid_profile_and_nobody_is_asked()
	{
		DbHarness harness = new();
		SshEndpoint unknownJump = Ssh("jump.example.test", 22);
		RdpEndpoint rdp = new() { Id = Guid.NewGuid() };
		SqlServerEndpoint sqlServer = new() { Id = Guid.NewGuid() };
		Guid profileId = Guid.NewGuid();
		(string Why, HostProfile Profile, PostgreSqlEndpoint Endpoint)[] cases =
		[
			Case("the endpoint is not in the profile", Profile(profileId, "db.example.test"), Postgres()),
			Case("no user", profileId, Postgres(userName: null)),
			Case("a blank user", profileId, Postgres(userName: "  ")),
			Case("no database", profileId, Postgres(database: string.Empty)),
			Case("a blank database", profileId, Postgres(database: "   ")),
			Case("port zero", profileId, Postgres(port: 0)),
			Case("a port beyond the last", profileId, Postgres(port: 65536)),
			Case("an empty tunnel reference", profileId, Postgres(tunnel: default(EndpointRef))),
			Case("a tunnel to a profile nobody knows", profileId, Postgres(tunnel: new EndpointRef(Guid.NewGuid(), unknownJump.Id))),
			Case("a tunnel to an endpoint that is not in its profile", profileId, Postgres(tunnel: new EndpointRef(profileId, Guid.NewGuid()))),
			Case("a tunnel to a remote desktop", profileId, Postgres(tunnel: new EndpointRef(profileId, rdp.Id)), rdp),
			Case("a tunnel to another database", profileId, Postgres(tunnel: new EndpointRef(profileId, sqlServer.Id)), sqlServer),
		];

		foreach ((string why, HostProfile profile, PostgreSqlEndpoint endpoint) in cases)
		{
			DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token));

			Assert.AreEqual(DatabaseFailureReason.InvalidProfile, failure.Reason, why);
			Assert.IsFalse(string.IsNullOrWhiteSpace(failure.Message), why);
			Assert.IsNull(failure.SqlState, why);
		}

		Assert.AreEqual(0, harness.Interaction.Questions);
		Assert.AreEqual(0, harness.Ssh.Questions);
		Assert.AreEqual(0, harness.CountingSecrets.Reads);
		Assert.AreEqual(cases.Length, harness.Logger.Messages.Count(message => message.Contains("InvalidProfile", StringComparison.Ordinal)), "each refusal is logged with its reason");
	}

	[TestMethod]
	public async Task A_profile_that_cannot_be_connected_is_found_out_before_the_file_of_authorities_is_looked_at()
	{
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = Offline(
			userName: null,
			customize: endpoint => endpoint with { RootCertificatePath = Path.Combine(Path.GetTempPath(), "filenq-no-such-authority.pem") });

		DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(DatabaseFailureReason.InvalidProfile, failure.Reason);
	}

	[TestMethod]
	public async Task A_file_of_authorities_that_cannot_be_used_ends_the_connection_before_the_network_is_touched_and_before_anyone_is_asked()
	{
		using TempDirectory folder = new("filenq-db-no-authority");
		string missing = folder.Combine("missing-authority.pem");
		DbHarness harness = new();

		// The address does not answer on this port. A connection would be refused and say so; what is expected is that none is tried.
		(HostProfile profile, PostgreSqlEndpoint endpoint) = Offline(
			host: "127.0.0.1",
			customize: endpoint => endpoint with { Port = TestDatabases.ClosedPort(), RootCertificatePath = missing, Password = new SecretRef(Guid.NewGuid(), Guid.NewGuid(), SecretPurpose.Password) });

		DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(DatabaseFailureReason.RootCertificateUnusable, failure.Reason);
		Assert.AreEqual(0, harness.Interaction.Questions);
		Assert.AreEqual(0, harness.CountingSecrets.Reads, "a password is not read for a server that cannot be verified");
		Assert.DoesNotContain(folder.Path, harness.Logger.AllText, StringComparison.Ordinal, "the folder of the file is not logged");
		Assert.Contains("RootCertificateUnusable", harness.Logger.AllText, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task A_value_that_the_driver_refuses_is_an_invalid_profile_and_no_connection_is_made()
	{
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = Offline(host: "127.0.0.1", serverName: new string('a', 300));

		DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: Token));

		Assert.AreEqual(DatabaseFailureReason.InvalidProfile, failure.Reason);
		Assert.IsInstanceOfType<ArgumentException>(failure.InnerException);
		Assert.AreEqual(0, harness.Interaction.Questions);
	}

	[TestMethod]
	public async Task A_canceled_token_is_a_cancellation_and_not_a_failure_of_the_database()
	{
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = Offline(userName: null);
		using CancellationTokenSource canceled = new();

		await canceled.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(() => harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, cancellationToken: canceled.Token));
	}

	[TestMethod]
	public async Task A_connector_and_a_connection_cannot_be_made_from_nothing()
	{
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = Offline();

		Assert.Throws<ArgumentNullException>(() => new DatabaseConnector(null!, harness.Secrets, harness.Interaction, _ => null));
		Assert.Throws<ArgumentNullException>(() => new DatabaseConnector(harness.Remote, null!, harness.Interaction, _ => null));
		Assert.Throws<ArgumentNullException>(() => new DatabaseConnector(harness.Remote, harness.Secrets, null!, _ => null));
		Assert.Throws<ArgumentNullException>(() => new DatabaseConnector(harness.Remote, harness.Secrets, harness.Interaction, null!));
		await Assert.ThrowsAsync<ArgumentNullException>(() => harness.Connector.ConnectPostgreSqlAsync(null!, endpoint, cancellationToken: Token));
		await Assert.ThrowsAsync<ArgumentNullException>(() => harness.Connector.ConnectPostgreSqlAsync(profile, null!, cancellationToken: Token));
	}

	[TestMethod]
	public async Task An_option_that_the_driver_would_refuse_is_a_mistake_of_the_caller_found_before_the_profile_is_looked_at()
	{
		DbHarness harness = new();
		(HostProfile profile, PostgreSqlEndpoint endpoint) = Offline(userName: null);

		DatabaseConnectOptions[] mistakes =
		[
			new() { MaxConnections = 0 },
			new() { MaxConnections = 65 },
			new() { ConnectTimeout = TimeSpan.Zero },
			new() { ConnectTimeout = TimeSpan.FromMilliseconds(999) },
			new() { ConnectTimeout = TimeSpan.FromMinutes(5) + TimeSpan.FromMilliseconds(1) },
		];

		foreach (DatabaseConnectOptions options in mistakes)
			await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, options, Token));

		// The limits themselves are fine; this profile is what is wrong with them.
		foreach (DatabaseConnectOptions options in new DatabaseConnectOptions[] { new() { MaxConnections = 1 }, new() { MaxConnections = 64 }, new() { ConnectTimeout = TimeSpan.FromSeconds(1) }, new() { ConnectTimeout = TimeSpan.FromMinutes(5) } })
		{
			DatabaseConnectionException failure = await Assert.ThrowsAsync<DatabaseConnectionException>(() => harness.Connector.ConnectPostgreSqlAsync(profile, endpoint, options, Token));

			Assert.AreEqual(DatabaseFailureReason.InvalidProfile, failure.Reason);
		}
	}

	[TestMethod]
	public void A_server_may_refuse_three_passwords_and_a_connection_is_careful_unless_it_is_told_otherwise()
	{
		Assert.AreEqual(3, DatabaseConnector.MaxPasswordAttempts);

		DatabaseConnectOptions options = new();

		Assert.IsFalse(options.AllowWrites, "a connection does not change data unless it is asked to");
		Assert.AreEqual(3, options.MaxConnections);
		Assert.AreEqual(TimeSpan.FromSeconds(15), options.ConnectTimeout);
	}

	private static (HostProfile Profile, PostgreSqlEndpoint Endpoint) Offline(
		string? host = "db.example.test",
		string profileAddress = "db.example.test",
		string? serverName = null,
		string? userName = "app",
		Func<PostgreSqlEndpoint, PostgreSqlEndpoint>? customize = null,
		HostEnvironment environment = HostEnvironment.Unspecified)
	{
		PostgreSqlEndpoint baseEndpoint = Postgres(host: host, serverName: serverName, userName: userName);
		PostgreSqlEndpoint endpoint = customize?.Invoke(baseEndpoint) ?? baseEndpoint;

		return (Profile(Guid.NewGuid(), profileAddress, environment, endpoint), endpoint);
	}

	private static (string Why, HostProfile Profile, PostgreSqlEndpoint Endpoint) Case(string why, HostProfile profile, PostgreSqlEndpoint endpoint)
		=> (why, profile, endpoint);

	/// <summary>A profile with the identity <paramref name="profileId"/> that holds the endpoint and the others given.</summary>
	private static (string Why, HostProfile Profile, PostgreSqlEndpoint Endpoint) Case(string why, Guid profileId, PostgreSqlEndpoint endpoint, params ProfileEndpoint[] others)
		=> (why, Profile(profileId, "db.example.test", [.. others, endpoint]), endpoint);

	private static HostProfile Profile(Guid id, string address, params ProfileEndpoint[] endpoints)
		=> Profile(id, address, HostEnvironment.Unspecified, endpoints);

	private static HostProfile Profile(Guid id, string address, HostEnvironment environment, params ProfileEndpoint[] endpoints)
		=> new() { Id = id, Name = "database host", Address = address, Environment = environment, Endpoints = [.. endpoints] };

	private static SshEndpoint Ssh(string? host, int port)
		=> new() { Id = Guid.NewGuid(), Host = host, Port = port, UserName = "admin", Authentication = SshAuthMethod.PrivateKey, PrivateKeyPath = "/synthetic/key" };

	private static PostgreSqlEndpoint Postgres(
		string? host = "db.example.test",
		string? serverName = null,
		string? userName = "app",
		string database = "main",
		int port = 5432,
		EndpointRef? tunnel = null,
		string? rootCertificatePath = null)
		=> new()
		{
			Id = Guid.NewGuid(),
			Host = host,
			Port = port,
			UserName = userName,
			Database = database,
			ServerName = serverName,
			Tunnel = tunnel,
			RootCertificatePath = rootCertificatePath,
		};
}
