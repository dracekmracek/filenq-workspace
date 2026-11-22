// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Text.Json;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Secrets;
using FilenQ.Profiles.Storage;
using FilenQ.TestSupport;

namespace FilenQ.Databases.Tests;

/// <summary>
/// What a person typed in the form of a PostgreSQL endpoint becomes an endpoint that the profile store accepts, a password that an endpoint already refers to is not lost by
/// editing, every problem is told at once, and a save that fails changes nothing.
/// </summary>
[TestClass]
public sealed class PostgreSqlEndpointEditorTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	// ---- Plan: the entries ----

	[TestMethod]
	public void A_new_endpoint_becomes_an_endpoint_with_the_entries_that_were_typed()
	{
		HostProfile host = Host();

		PostgreSqlEndpointPlan plan = PostgreSqlEndpointEditor.Plan(host, null, new PostgreSqlEndpointInput
		{
			Name = "  reports  ",
			Host = " DB.Internal.Example ",
			Port = 6432,
			UserName = " app ",
			Database = " appdb ",
			ServerName = " DB.Example.Test ",
			RootCertificatePath = " /etc/ssl/own-ca.pem ",
		});

		PostgreSqlEndpoint endpoint = Assert.IsInstanceOfType<PostgreSqlEndpoint>(Assert.ContainsSingle(plan.Profile.Endpoints));
		Assert.AreEqual(plan.Endpoint, endpoint);
		Assert.AreNotEqual(Guid.Empty, endpoint.Id);
		Assert.AreEqual("reports", endpoint.Name);
		Assert.AreEqual("db.internal.example", endpoint.Host);
		Assert.AreEqual(6432, endpoint.Port);
		Assert.AreEqual("app", endpoint.UserName);
		Assert.AreEqual("appdb", endpoint.Database);
		Assert.AreEqual("db.example.test", endpoint.ServerName);
		Assert.AreEqual("/etc/ssl/own-ca.pem", endpoint.RootCertificatePath);
		Assert.IsNull(endpoint.Password);
		Assert.IsNull(endpoint.Tunnel);
	}

	[TestMethod]
	public void An_endpoint_without_entries_for_the_optional_parts_has_none_of_them()
	{
		PostgreSqlEndpoint endpoint = PostgreSqlEndpointEditor.Plan(Host(), null, new PostgreSqlEndpointInput { Name = "  ", Host = " ", UserName = "app", Database = "appdb", ServerName = "", RootCertificatePath = "  " }).Endpoint;

		Assert.IsNull(endpoint.Name);
		Assert.IsNull(endpoint.Host);
		Assert.IsNull(endpoint.ServerName);
		Assert.IsNull(endpoint.RootCertificatePath);
		Assert.AreEqual(PostgreSqlEndpoints.DefaultPort, endpoint.Port);
	}

	[TestMethod]
	public void A_new_endpoint_is_added_after_the_endpoints_the_host_has_and_leaves_them_as_they_are()
	{
		SshEndpoint login = Login("admin");
		RdpEndpoint desktop = new() { Id = HostProfile.NewId(), Port = 3389, UserName = "Administrator" };
		HostProfile host = Host(login, desktop);

		PostgreSqlEndpointPlan plan = PostgreSqlEndpointEditor.Plan(host, null, Valid());

		Assert.HasCount(3, plan.Profile.Endpoints);
		Assert.AreEqual(Json(login), Json(plan.Profile.Endpoints[0]));
		Assert.AreEqual(Json(desktop), Json(plan.Profile.Endpoints[1]));
		Assert.AreEqual(plan.Endpoint, plan.Profile.Endpoints[2]);
		Assert.HasCount(2, host.Endpoints);
	}

	[TestMethod]
	public void Changing_an_endpoint_keeps_its_identity_and_its_password_and_leaves_the_other_endpoints_as_they_are()
	{
		HostProfile host = Host(Login("admin"));
		PostgreSqlEndpoint first = PostgreSqlEndpointEditor.Plan(host, null, Valid() with { Name = "first" }).Endpoint;
		host = host with { Endpoints = host.Endpoints.Add(first with { Password = new SecretRef(host.Id, first.Id, SecretPurpose.Password) }) };
		PostgreSqlEndpoint other = PostgreSqlEndpointEditor.Plan(host, null, Valid() with { Name = "other", Database = "other" }).Endpoint;
		host = host with { Endpoints = host.Endpoints.Add(other) };

		PostgreSqlEndpointPlan plan = PostgreSqlEndpointEditor.Plan(host, first.Id, PostgreSqlEndpointInput.From(host, (PostgreSqlEndpoint)host.Endpoints[1]) with { Database = "changed", Port = 6543 });

		Assert.AreEqual(first.Id, plan.Endpoint.Id);
		Assert.AreEqual(new SecretRef(host.Id, first.Id, SecretPurpose.Password), plan.Endpoint.Password);
		Assert.AreEqual("changed", plan.Endpoint.Database);
		Assert.AreEqual(6543, plan.Endpoint.Port);
		Assert.HasCount(3, plan.Profile.Endpoints);
		Assert.AreEqual(plan.Endpoint, plan.Profile.Endpoints[1]);
		Assert.AreEqual(Json(host.Endpoints[0]), Json(plan.Profile.Endpoints[0]));
		Assert.AreEqual(Json(other), Json(plan.Profile.Endpoints[2]));
	}

	[TestMethod]
	public void A_new_form_starts_with_the_port_of_postgresql()
		=> Assert.AreEqual(5432, new PostgreSqlEndpointInput().Port);

	[TestMethod]
	public void The_entries_of_an_endpoint_read_back_into_the_form_and_save_as_the_same_endpoint()
	{
		SshEndpoint jump = Login("jump");
		HostProfile host = Host(jump);
		PostgreSqlEndpoint original = PostgreSqlEndpointEditor.Plan(host, null, new PostgreSqlEndpointInput
		{
			Name = "reports",
			Host = "db.internal.example",
			Port = 6432,
			UserName = "app",
			Database = "appdb",
			ServerName = "db.example.test",
			RootCertificatePath = "/etc/ssl/own-ca.pem",
			Tunnel = PostgreSqlTunnelInput.Through(jump.Id),
		}).Endpoint;
		host = host with { Endpoints = host.Endpoints.Add(original) };

		PostgreSqlEndpoint again = PostgreSqlEndpointEditor.Plan(host, original.Id, PostgreSqlEndpointInput.From(host, original)).Endpoint;

		Assert.AreEqual(Json(original), Json(again));
	}

	// ---- Plan: the way to connect ----

	[TestMethod]
	public void A_connection_through_a_login_of_the_host_refers_to_that_login()
	{
		SshEndpoint jump = Login("jump");
		HostProfile host = Host(jump, Login("other"));

		PostgreSqlEndpoint endpoint = PostgreSqlEndpointEditor.Plan(host, null, Valid() with { Tunnel = PostgreSqlTunnelInput.Through(jump.Id) }).Endpoint;

		Assert.AreEqual(new EndpointRef(host.Id, jump.Id), endpoint.Tunnel);
	}

	[TestMethod]
	public void A_direct_connection_has_no_tunnel_even_when_the_endpoint_had_one()
	{
		SshEndpoint jump = Login("jump");
		HostProfile host = WithEndpoint(Host(jump), Valid() with { Tunnel = PostgreSqlTunnelInput.Through(jump.Id) }, out PostgreSqlEndpoint tunneled);

		PostgreSqlEndpoint direct = PostgreSqlEndpointEditor.Plan(host, tunneled.Id, PostgreSqlEndpointInput.From(host, tunneled) with { Tunnel = PostgreSqlTunnelInput.None }).Endpoint;

		Assert.IsNull(direct.Tunnel);
	}

	[TestMethod]
	public void Keeping_the_tunnel_keeps_a_login_of_another_host_that_the_form_cannot_offer()
	{
		SshEndpoint elsewhere = Login("elsewhere");
		HostProfile other = Host(elsewhere) with { Name = "other-host" };
		HostProfile host = Host();
		PostgreSqlEndpoint existing = new()
		{
			Id = HostProfile.NewId(),
			Port = 5432,
			UserName = "app",
			Database = "appdb",
			Tunnel = new EndpointRef(other.Id, elsewhere.Id),
		};
		host = host with { Endpoints = [existing] };

		PostgreSqlEndpointInput form = PostgreSqlEndpointInput.From(host, existing);

		Assert.AreEqual(PostgreSqlTunnelInput.Keep, form.Tunnel);
		PostgreSqlEndpoint changed = PostgreSqlEndpointEditor.Plan(host, existing.Id, form with { Database = "changed" }).Endpoint;
		Assert.AreEqual(new EndpointRef(other.Id, elsewhere.Id), changed.Tunnel);
		Assert.AreEqual("changed", changed.Database);
	}

	[TestMethod]
	public void Keeping_the_tunnel_of_a_new_endpoint_means_no_tunnel()
		=> Assert.IsNull(PostgreSqlEndpointEditor.Plan(Host(Login("jump")), null, Valid() with { Tunnel = PostgreSqlTunnelInput.Keep }).Endpoint.Tunnel);

	[TestMethod]
	public void A_form_for_an_endpoint_without_a_tunnel_chooses_a_direct_connection()
	{
		HostProfile host = WithEndpoint(Host(), Valid(), out PostgreSqlEndpoint endpoint);

		Assert.AreEqual(PostgreSqlTunnelInput.None, PostgreSqlEndpointInput.From(host, endpoint).Tunnel);
	}

	[TestMethod]
	public void A_form_for_an_endpoint_that_goes_through_a_login_of_the_host_chooses_that_login()
	{
		SshEndpoint jump = Login("jump");
		HostProfile host = WithEndpoint(Host(jump), Valid() with { Tunnel = PostgreSqlTunnelInput.Through(jump.Id) }, out PostgreSqlEndpoint endpoint);

		Assert.AreEqual(PostgreSqlTunnelInput.Through(jump.Id), PostgreSqlEndpointInput.From(host, endpoint).Tunnel);
	}

	[TestMethod]
	public void A_connection_through_something_that_is_not_a_login_of_the_host_is_refused()
	{
		RdpEndpoint desktop = new() { Id = HostProfile.NewId(), Port = 3389 };
		HostProfile host = Host(Login("jump"), desktop);

		foreach (Guid notALogin in new[] { Guid.NewGuid(), desktop.Id, Guid.Empty })
		{
			ProfileValidationException refused = Assert.Throws<ProfileValidationException>(() => PostgreSqlEndpointEditor.Plan(host, null, Valid() with { Tunnel = PostgreSqlTunnelInput.Through(notALogin) }));

			ProfileProblem problem = Assert.ContainsSingle(refused.Problems);
			Assert.AreEqual("Endpoints[2].Tunnel", problem.Path);
		}
	}

	[TestMethod]
	public void A_way_to_connect_that_is_not_known_is_refused()
	{
		ProfileValidationException refused = Assert.Throws<ProfileValidationException>(() => PostgreSqlEndpointEditor.Plan(Host(), null, Valid() with { Tunnel = new PostgreSqlTunnelInput((PostgreSqlTunnelKind)99) }));

		Assert.AreEqual("Endpoints[0].Tunnel", Assert.ContainsSingle(refused.Problems).Path);
	}

	// ---- Plan: refusals ----

	[TestMethod]
	public void An_endpoint_without_an_account_is_refused_because_the_connector_would_refuse_to_open_it()
	{
		foreach (string? userName in new[] { null, "", "   " })
		{
			ProfileValidationException refused = Assert.Throws<ProfileValidationException>(() => PostgreSqlEndpointEditor.Plan(Host(), null, Valid() with { UserName = userName }));

			Assert.AreEqual("Endpoints[0].UserName", Assert.ContainsSingle(refused.Problems).Path);
		}
	}

	[TestMethod]
	public void An_endpoint_without_a_database_is_refused()
	{
		foreach (string? database in new[] { null, "", "   " })
		{
			ProfileValidationException refused = Assert.Throws<ProfileValidationException>(() => PostgreSqlEndpointEditor.Plan(Host(), null, Valid() with { Database = database }));

			Assert.AreEqual("Endpoints[0].Database", Assert.ContainsSingle(refused.Problems).Path);
		}
	}

	[TestMethod]
	public void A_port_outside_the_range_of_ports_is_refused()
	{
		foreach (int port in new[] { 0, -1, 65536 })
		{
			ProfileValidationException refused = Assert.Throws<ProfileValidationException>(() => PostgreSqlEndpointEditor.Plan(Host(), null, Valid() with { Port = port }));

			Assert.AreEqual("Endpoints[0].Port", Assert.ContainsSingle(refused.Problems).Path);
		}
	}

	[TestMethod]
	public void A_name_for_the_certificate_that_is_no_name_is_refused()
	{
		ProfileValidationException refused = Assert.Throws<ProfileValidationException>(() => PostgreSqlEndpointEditor.Plan(Host(), null, Valid() with { ServerName = "not a name!" }));

		Assert.AreEqual("Endpoints[0].ServerName", Assert.ContainsSingle(refused.Problems).Path);
	}

	[TestMethod]
	public void A_second_endpoint_needs_a_name_of_its_own_to_be_told_apart()
	{
		HostProfile host = WithEndpoint(Host(), Valid(), out _);

		ProfileValidationException refused = Assert.Throws<ProfileValidationException>(() => PostgreSqlEndpointEditor.Plan(host, null, Valid() with { Database = "other" }));

		Assert.AreEqual("Endpoints[1].Name", Assert.ContainsSingle(refused.Problems).Path);
		Assert.HasCount(2, PostgreSqlEndpointEditor.Plan(host, null, Valid() with { Database = "other", Name = "other" }).Profile.Endpoints);
	}

	[TestMethod]
	public void Every_problem_is_told_at_once_and_not_only_the_first()
	{
		ProfileValidationException refused = Assert.Throws<ProfileValidationException>(() => PostgreSqlEndpointEditor.Plan(Host(), null, new PostgreSqlEndpointInput { Port = 0, ServerName = "not a name!" }));

		string[] paths = [.. refused.Problems.Select(problem => problem.Path)];
		CollectionAssert.IsSubsetOf(new[] { "Endpoints[0].UserName", "Endpoints[0].Database", "Endpoints[0].Port", "Endpoints[0].ServerName" }, paths);
	}

	[TestMethod]
	public void An_endpoint_that_the_host_does_not_have_cannot_be_changed_or_removed()
	{
		SshEndpoint login = Login("admin");
		HostProfile host = Host(login);

		foreach (Guid notAnEndpoint in new[] { Guid.NewGuid(), login.Id, Guid.Empty })
		{
			ArgumentException refused = Assert.Throws<ArgumentException>(() => PostgreSqlEndpointEditor.Plan(host, notAnEndpoint, Valid()));

			Assert.AreEqual("endpointId", refused.ParamName);
		}
	}

	[TestMethod]
	public void Changing_the_second_of_two_databases_changes_that_one_and_not_the_first()
	{
		SshEndpoint login = Login("admin");
		HostProfile host = WithEndpoint(Host(login), Valid() with { Name = "first" }, out PostgreSqlEndpoint first);
		host = WithEndpoint(host, Valid() with { Name = "second", Database = "other" }, out PostgreSqlEndpoint second);

		PostgreSqlEndpointPlan plan = PostgreSqlEndpointEditor.Plan(host, second.Id, PostgreSqlEndpointInput.From(host, second) with { Database = "changed" });

		Assert.AreEqual(second.Id, plan.Endpoint.Id);
		Assert.AreEqual("changed", plan.Endpoint.Database);
		Assert.HasCount(3, plan.Profile.Endpoints);
		Assert.AreEqual(Json(login), Json(plan.Profile.Endpoints[0]));
		Assert.AreEqual(Json(first), Json(plan.Profile.Endpoints[1]));
		Assert.AreEqual(plan.Endpoint, plan.Profile.Endpoints[2]);
	}

	[TestMethod]
	public void Changing_an_endpoint_replaces_every_entry_and_an_entry_that_was_cleared_stays_cleared()
	{
		HostProfile host = WithEndpoint(
			Host(),
			new PostgreSqlEndpointInput
			{
				Name = "old-name",
				Host = "old.host.example",
				Port = 5433,
				UserName = "old-user",
				Database = "old-db",
				ServerName = "old.cert.example",
				RootCertificatePath = "/etc/ssl/old-ca.pem",
			},
			out PostgreSqlEndpoint existing);

		PostgreSqlEndpoint changed = PostgreSqlEndpointEditor.Plan(host, existing.Id, new PostgreSqlEndpointInput
		{
			Name = "new-name",
			Host = "new.host.example",
			Port = 6544,
			UserName = "new-user",
			Database = "new-db",
			ServerName = "new.cert.example",
			RootCertificatePath = "/etc/ssl/new-ca.pem",
		}).Endpoint;

		Assert.AreEqual(existing.Id, changed.Id);
		Assert.AreEqual("new-name", changed.Name);
		Assert.AreEqual("new.host.example", changed.Host);
		Assert.AreEqual(6544, changed.Port);
		Assert.AreEqual("new-user", changed.UserName);
		Assert.AreEqual("new-db", changed.Database);
		Assert.AreEqual("new.cert.example", changed.ServerName);
		Assert.AreEqual("/etc/ssl/new-ca.pem", changed.RootCertificatePath);

		PostgreSqlEndpoint cleared = PostgreSqlEndpointEditor.Plan(host, existing.Id, new PostgreSqlEndpointInput { UserName = "new-user", Database = "new-db" }).Endpoint;

		Assert.AreEqual(existing.Id, cleared.Id);
		Assert.IsNull(cleared.Name, "an entry that was emptied in the form is not kept from before");
		Assert.IsNull(cleared.Host);
		Assert.AreEqual(PostgreSqlEndpoints.DefaultPort, cleared.Port);
		Assert.IsNull(cleared.ServerName);
		Assert.IsNull(cleared.RootCertificatePath);
	}

	[TestMethod]
	public async Task A_missing_argument_is_refused_and_says_which_one_it_is()
	{
		using Fixture fixture = await Fixture.CreateAsync(Token);

		Assert.AreEqual("profile", Assert.Throws<ArgumentNullException>(() => PostgreSqlEndpointEditor.Plan(null!, null, Valid())).ParamName);
		Assert.AreEqual("input", Assert.Throws<ArgumentNullException>(() => PostgreSqlEndpointEditor.Plan(fixture.Host, null, null!)).ParamName);
		Assert.AreEqual("store", (await Assert.ThrowsAsync<ArgumentNullException>(async () => await PostgreSqlEndpointEditor.SaveAsync(null!, fixture.Host, null, Valid(), Token))).ParamName);
		Assert.AreEqual("store", (await Assert.ThrowsAsync<ArgumentNullException>(async () => await PostgreSqlEndpointEditor.RemoveAsync(null!, fixture.Host, Guid.NewGuid(), Token))).ParamName);
		Assert.AreEqual("profile", (await Assert.ThrowsAsync<ArgumentNullException>(async () => await PostgreSqlEndpointEditor.RemoveAsync(fixture.Store, null!, Guid.NewGuid(), Token))).ParamName);
		Assert.AreEqual("profile", Assert.Throws<ArgumentNullException>(() => PostgreSqlEndpointInput.From(null!, new PostgreSqlEndpoint { Id = HostProfile.NewId(), Database = "x" })).ParamName);
		Assert.AreEqual("endpoint", Assert.Throws<ArgumentNullException>(() => PostgreSqlEndpointInput.From(fixture.Host, null!)).ParamName);
	}

	[TestMethod]
	public void Planning_does_not_change_the_host_that_was_given()
	{
		HostProfile host = Host(Login("admin"));
		string before = Json(host);

		_ = PostgreSqlEndpointEditor.Plan(host, null, Valid());

		Assert.AreEqual(before, Json(host));
	}

	[TestMethod]
	public void A_host_without_a_list_of_endpoints_gets_one()
	{
		HostProfile host = Host() with { Endpoints = default };

		Assert.ContainsSingle(PostgreSqlEndpointEditor.Plan(host, null, Valid()).Profile.Endpoints);
	}

	// ---- Save and remove with a real store ----

	[TestMethod]
	public async Task A_saved_endpoint_is_in_the_store_with_the_entries_that_were_typed()
	{
		using Fixture fixture = await Fixture.CreateAsync(Token);

		PostgreSqlEndpointSaved saved = await PostgreSqlEndpointEditor.SaveAsync(fixture.Store, fixture.Host, null, Valid() with { Name = "reports", Host = "DB.Internal" }, Token);

		Assert.AreEqual(2, saved.Profile.Version);
		Assert.AreEqual("db.internal", saved.Endpoint.Host);
		ProfileStoreSnapshot snapshot = await fixture.Store.LoadAsync(Token);
		HostProfile stored = Assert.ContainsSingle(snapshot.Profiles);
		Assert.AreEqual(Json(saved.Profile), Json(stored));
		Assert.AreEqual(Json(saved.Endpoint), Json(Assert.ContainsSingle(PostgreSqlEndpoints.Of(stored))));
	}

	[TestMethod]
	public async Task A_save_that_has_problems_writes_nothing()
	{
		using Fixture fixture = await Fixture.CreateAsync(Token);

		_ = await Assert.ThrowsAsync<ProfileValidationException>(async () => await PostgreSqlEndpointEditor.SaveAsync(fixture.Store, fixture.Host, null, Valid() with { Database = null }, Token));

		HostProfile stored = Assert.ContainsSingle((await fixture.Store.LoadAsync(Token)).Profiles);
		Assert.AreEqual(fixture.Host.Version, stored.Version);
		Assert.IsEmpty(stored.Endpoints);
	}

	[TestMethod]
	public async Task A_save_of_a_host_that_was_changed_in_the_meantime_is_a_conflict_and_changes_nothing()
	{
		using Fixture fixture = await Fixture.CreateAsync(Token);
		_ = await PostgreSqlEndpointEditor.SaveAsync(fixture.Store, fixture.Host, null, Valid() with { Name = "first" }, Token);

		_ = await Assert.ThrowsAsync<ProfileConflictException>(async () => await PostgreSqlEndpointEditor.SaveAsync(fixture.Store, fixture.Host, null, Valid() with { Name = "second", Database = "other" }, Token));

		HostProfile stored = Assert.ContainsSingle((await fixture.Store.LoadAsync(Token)).Profiles);
		Assert.ContainsSingle(PostgreSqlEndpoints.Of(stored));
	}

	[TestMethod]
	public async Task A_save_of_a_host_that_was_removed_in_the_meantime_says_so()
	{
		using Fixture fixture = await Fixture.CreateAsync(Token);
		_ = await fixture.Store.RemoveAsync(fixture.Host.Id, Token);

		_ = await Assert.ThrowsAsync<ProfileNotFoundException>(async () => await PostgreSqlEndpointEditor.SaveAsync(fixture.Store, fixture.Host, null, Valid(), Token));
	}

	[TestMethod]
	public async Task A_changed_endpoint_keeps_the_password_that_the_secret_store_holds_for_it()
	{
		using Fixture fixture = await Fixture.CreateAsync(Token);
		PostgreSqlEndpointSaved first = await PostgreSqlEndpointEditor.SaveAsync(fixture.Store, fixture.Host, null, Valid(), Token);
		SecretRef reference = new(first.Profile.Id, first.Endpoint.Id, SecretPurpose.Password);
		await fixture.Secrets.SetAsync(reference, "kept", Token);
		HostProfile withPassword = await fixture.Store.UpdateAsync(first.Profile with { Endpoints = [first.Endpoint with { Password = reference }] }, Token);

		PostgreSqlEndpointSaved changed = await PostgreSqlEndpointEditor.SaveAsync(fixture.Store, withPassword, first.Endpoint.Id, PostgreSqlEndpointInput.From(withPassword, (PostgreSqlEndpoint)withPassword.Endpoints[0]) with { Database = "changed" }, Token);

		Assert.AreEqual(reference, changed.Endpoint.Password);
		Assert.AreEqual("kept", await fixture.Secrets.GetAsync(reference, Token));
	}

	[TestMethod]
	public async Task A_removed_endpoint_is_gone_and_takes_its_password_with_it_and_leaves_the_others()
	{
		using Fixture fixture = await Fixture.CreateAsync(Token);
		PostgreSqlEndpointSaved first = await PostgreSqlEndpointEditor.SaveAsync(fixture.Store, fixture.Host, null, Valid() with { Name = "first" }, Token);
		PostgreSqlEndpointSaved second = await PostgreSqlEndpointEditor.SaveAsync(fixture.Store, first.Profile, null, Valid() with { Name = "second", Database = "other" }, Token);
		SecretRef reference = new(second.Profile.Id, first.Endpoint.Id, SecretPurpose.Password);
		await fixture.Secrets.SetAsync(reference, "to be deleted", Token);
		HostProfile withPassword = await fixture.Store.UpdateAsync(second.Profile with { Endpoints = [first.Endpoint with { Password = reference }, second.Endpoint] }, Token);

		HostProfile removed = await PostgreSqlEndpointEditor.RemoveAsync(fixture.Store, withPassword, first.Endpoint.Id, Token);

		Assert.AreEqual(second.Endpoint.Id, Assert.ContainsSingle(removed.Endpoints).Id);
		Assert.IsNull(await fixture.Secrets.GetAsync(reference, Token));
		Assert.AreEqual(Json(removed), Json(Assert.ContainsSingle((await fixture.Store.LoadAsync(Token)).Profiles)));
	}

	[TestMethod]
	public async Task Removing_the_second_of_two_databases_removes_that_one_and_leaves_the_first()
	{
		using Fixture fixture = await Fixture.CreateAsync(Token);
		PostgreSqlEndpointSaved first = await PostgreSqlEndpointEditor.SaveAsync(fixture.Store, fixture.Host, null, Valid() with { Name = "first" }, Token);
		PostgreSqlEndpointSaved second = await PostgreSqlEndpointEditor.SaveAsync(fixture.Store, first.Profile, null, Valid() with { Name = "second", Database = "other" }, Token);

		HostProfile removed = await PostgreSqlEndpointEditor.RemoveAsync(fixture.Store, second.Profile, second.Endpoint.Id, Token);

		Assert.AreEqual(first.Endpoint.Id, Assert.ContainsSingle(removed.Endpoints).Id);
		Assert.AreEqual(first.Endpoint.Id, Assert.ContainsSingle(PostgreSqlEndpoints.Of(Assert.ContainsSingle((await fixture.Store.LoadAsync(Token)).Profiles))).Id);
	}

	[TestMethod]
	public async Task Removing_an_endpoint_that_the_host_does_not_have_is_refused_and_changes_nothing()
	{
		using Fixture fixture = await Fixture.CreateAsync(Token);

		_ = await Assert.ThrowsAsync<ArgumentException>(async () => await PostgreSqlEndpointEditor.RemoveAsync(fixture.Store, fixture.Host, Guid.NewGuid(), Token));

		Assert.AreEqual(fixture.Host.Version, Assert.ContainsSingle((await fixture.Store.LoadAsync(Token)).Profiles).Version);
	}

	// ---- helpers ----

	private static HostProfile Host(params ProfileEndpoint[] endpoints)
		=> new() { Id = HostProfile.NewId(), Name = "db-host", Address = "db.example.test", Endpoints = [.. endpoints] };

	private static SshEndpoint Login(string name)
		=> new() { Id = HostProfile.NewId(), Name = name, Port = 22, UserName = "root" };

	private static PostgreSqlEndpointInput Valid()
		=> new() { UserName = "app", Database = "appdb" };

	private static HostProfile WithEndpoint(HostProfile host, PostgreSqlEndpointInput input, out PostgreSqlEndpoint endpoint)
	{
		endpoint = PostgreSqlEndpointEditor.Plan(host, null, input).Endpoint;

		return host with { Endpoints = host.Endpoints.Add(endpoint) };
	}

	private static string Json(object value)
		=> JsonSerializer.Serialize(value, value.GetType() == typeof(HostProfile) ? typeof(HostProfile) : typeof(ProfileEndpoint));

	private sealed class Fixture : IDisposable
	{
		private readonly TempDirectory _directory;

		private Fixture(TempDirectory directory, ProfileStore store, InMemorySecretStore secrets, HostProfile host)
		{
			_directory = directory;
			Store = store;
			Secrets = secrets;
			Host = host;
		}

		public ProfileStore Store { get; }

		public InMemorySecretStore Secrets { get; }

		/// <summary>The host as the store returned it when it was added.</summary>
		public HostProfile Host { get; }

		public static async Task<Fixture> CreateAsync(CancellationToken cancellationToken)
		{
			TempDirectory directory = new("filenq-endpoint-editor");
			InMemorySecretStore secrets = new();
			ProfileStore store = new(directory.Combine("hosts.json"), secrets);
			HostProfile host = await store.AddAsync(PostgreSqlEndpointEditorTests.Host(), cancellationToken);

			return new Fixture(directory, store, secrets, host);
		}

		public void Dispose()
		{
			Store.Dispose();
			_directory.Dispose();
		}
	}
}
