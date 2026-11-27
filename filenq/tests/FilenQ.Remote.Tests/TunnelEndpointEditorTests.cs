// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using System.Text.Json;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;
using FilenQ.Profiles.Storage;
using FilenQ.TestSupport;
using FilenQ.TestSupport.Secrets;

namespace FilenQ.Remote.Tests;

/// <summary>
/// What a person typed in the form of a tunnel becomes a tunnel that the profile store accepts, the login that it goes through is one that exists and that this version can sign in to, and a save that
/// fails changes nothing.
/// </summary>
[TestClass]
public sealed class TunnelEndpointEditorTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token
		=> TestContext.CancellationToken;

	// ---- Plan: the entries ----

	[TestMethod]
	public void A_new_tunnel_becomes_a_tunnel_with_the_entries_that_were_typed()
	{
		(HostProfile gateway, SshEndpoint login) = Gateway();

		TunnelEndpointPlan plan = TunnelEndpointEditor.Plan(Holder(), null, new TunnelEndpointInput
		{
			Name = "  desktop  ",
			Host = " DESKTOP.Internal.Example. ",
			Port = 3389,
			LocalPort = 13389,
			Via = new EndpointRef(gateway.Id, login.Id),
		});

		TunnelEndpoint tunnel = Assert.IsInstanceOfType<TunnelEndpoint>(Assert.ContainsSingle(plan.Profile.Endpoints));
		Assert.AreEqual(plan.Tunnel, tunnel);
		Assert.AreEqual("desktop", tunnel.Name);
		Assert.AreEqual("desktop.internal.example", tunnel.Host);
		Assert.AreEqual(3389, tunnel.Port);
		Assert.AreEqual(13389, tunnel.LocalPort);
		Assert.AreEqual(new EndpointRef(gateway.Id, login.Id), tunnel.Via);
		Assert.IsNull(tunnel.UserName, "a tunnel has no account of its own");
		Assert.AreNotEqual(Guid.Empty, tunnel.Id);
		Assert.IsEmpty(tunnel.GetSecretReferences());
	}

	[TestMethod]
	public void A_tunnel_that_names_a_port_and_a_login_only_leads_to_the_host_that_holds_it_on_a_free_local_port()
	{
		(HostProfile gateway, SshEndpoint login) = Gateway();

		TunnelEndpoint tunnel = TunnelEndpointEditor.Plan(Holder(), null, new TunnelEndpointInput { Port = 5432, Via = new EndpointRef(gateway.Id, login.Id) }).Tunnel;

		Assert.IsNull(tunnel.Name);
		Assert.IsNull(tunnel.Host);
		Assert.AreEqual(0, tunnel.LocalPort);

		Assert.IsNull(TunnelEndpointEditor.Plan(Holder(), null, new TunnelEndpointInput { Host = "   ", Port = 5432, Via = new EndpointRef(gateway.Id, login.Id) }).Tunnel.Host);
		Assert.IsNull(TunnelEndpointEditor.Plan(Holder(), null, new TunnelEndpointInput { Host = "", Port = 5432, Via = new EndpointRef(gateway.Id, login.Id) }).Tunnel.Host);
	}

	[TestMethod]
	public void A_tunnel_that_is_changed_keeps_its_identity_and_its_place_among_the_endpoints()
	{
		(HostProfile gateway, SshEndpoint login) = Gateway();
		EndpointRef through = new(gateway.Id, login.Id);
		SshEndpoint other = Login("other");
		TunnelEndpoint first = Tunnel(through, "first");
		TunnelEndpoint second = Tunnel(through, "second");
		HostProfile holder = Holder(other, first, second);

		TunnelEndpointPlan plan = TunnelEndpointEditor.Plan(holder, second.Id, TunnelEndpointInput.From(second) with { Name = "renamed", LocalPort = 2222 });

		Assert.HasCount(3, plan.Profile.Endpoints);
		Assert.AreEqual(second.Id, plan.Tunnel.Id);
		Assert.AreEqual("renamed", plan.Tunnel.Name);
		Assert.AreEqual(2222, plan.Tunnel.LocalPort);
		Assert.AreEqual(plan.Tunnel, plan.Profile.Endpoints[2], "it stays where it was");
		Assert.AreEqual(first, plan.Profile.Endpoints[1], "and the others are not touched");
		Assert.AreEqual(other, plan.Profile.Endpoints[0]);
	}

	[TestMethod]
	public void A_tunnel_may_be_moved_to_another_login_and_nothing_else_of_it_changes()
	{
		(HostProfile gateway, SshEndpoint login) = Gateway();
		SshEndpoint spare = Login("spare");
		EndpointRef instead = new(gateway.Id, spare.Id);
		TunnelEndpoint tunnel = Tunnel(new EndpointRef(gateway.Id, login.Id), "desktop") with { Host = "desktop.example", LocalPort = 13389 };

		TunnelEndpointPlan plan = TunnelEndpointEditor.Plan(Holder(tunnel), tunnel.Id, TunnelEndpointInput.From(tunnel) with { Via = instead });

		Assert.AreEqual(instead, plan.Tunnel.Via);
		Assert.AreEqual(tunnel with { Via = instead }, plan.Tunnel, "the login is the one thing that changed");
	}

	[TestMethod]
	public void The_entries_of_a_tunnel_are_those_that_it_has()
	{
		(HostProfile gateway, SshEndpoint login) = Gateway();
		TunnelEndpoint tunnel = Tunnel(new EndpointRef(gateway.Id, login.Id), "desktop") with { Host = "desktop.example", Port = 3389, LocalPort = 13389 };

		TunnelEndpointInput input = TunnelEndpointInput.From(tunnel);

		Assert.AreEqual("desktop", input.Name);
		Assert.AreEqual("desktop.example", input.Host);
		Assert.AreEqual(3389, input.Port);
		Assert.AreEqual(13389, input.LocalPort);
		Assert.AreEqual(tunnel.Via, input.Via);
		Assert.AreEqual("tunnel", Assert.Throws<ArgumentNullException>(() => TunnelEndpointInput.From(null!)).ParamName);
	}

	[TestMethod]
	public void Changing_a_tunnel_that_the_host_does_not_have_is_an_error_of_the_caller_even_when_the_identity_is_that_of_another_endpoint()
	{
		(HostProfile gateway, SshEndpoint login) = Gateway();
		TunnelEndpoint tunnel = Tunnel(new EndpointRef(gateway.Id, login.Id), "desktop");
		SshEndpoint ssh = Login("ssh");
		HostProfile holder = Holder(ssh, tunnel);
		TunnelEndpointInput input = TunnelEndpointInput.From(tunnel);

		Assert.AreEqual("tunnelId", Assert.Throws<ArgumentException>(() => TunnelEndpointEditor.Plan(holder, Guid.NewGuid(), input)).ParamName);
		Assert.AreEqual("tunnelId", Assert.Throws<ArgumentException>(() => TunnelEndpointEditor.Plan(holder, ssh.Id, input)).ParamName, "an SSH login is not a tunnel");
		Assert.AreEqual("tunnelId", Assert.Throws<ArgumentException>(() => TunnelEndpointEditor.Plan(holder with { Endpoints = default }, tunnel.Id, input)).ParamName);
	}

	[TestMethod]
	public void A_host_that_has_no_endpoint_list_gets_its_first_tunnel()
	{
		(HostProfile gateway, SshEndpoint login) = Gateway();

		TunnelEndpointPlan plan = TunnelEndpointEditor.Plan(Holder() with { Endpoints = default }, null, new TunnelEndpointInput { Port = 3389, Via = new EndpointRef(gateway.Id, login.Id) });

		Assert.AreEqual(plan.Tunnel, Assert.ContainsSingle(plan.Profile.Endpoints));
		Assert.IsEmpty(TunnelEndpointEditor.Of(Holder() with { Endpoints = default }));
	}

	[TestMethod]
	public void Everything_that_is_wrong_is_reported_at_once()
	{
		SshEndpoint existing = Login("existing");

		ProfileValidationException failure = Assert.Throws<ProfileValidationException>(() => TunnelEndpointEditor.Plan(Holder(existing), null, new TunnelEndpointInput
		{
			Name = new string('n', 1000),
			Host = "not a host",
			Port = 0,
			LocalPort = 70000,
			Via = default,
		}));

		string[] paths = [.. failure.Problems.Select(problem => problem.Path).Order(StringComparer.Ordinal)];
		CollectionAssert.AreEqual(
			new[] { "Endpoints[1].Host", "Endpoints[1].LocalPort", "Endpoints[1].Name", "Endpoints[1].Port", "Endpoints[1].Via" },
			paths);
	}

	[TestMethod]
	public void One_problem_alone_refuses_the_tunnel_and_is_the_only_one_reported()
	{
		(HostProfile gateway, SshEndpoint login) = Gateway();

		ProfileValidationException failure = Assert.Throws<ProfileValidationException>(() => TunnelEndpointEditor.Plan(Holder(), null, new TunnelEndpointInput { Port = 70000, Via = new EndpointRef(gateway.Id, login.Id) }));

		Assert.AreEqual("Endpoints[0].Port", Assert.ContainsSingle(failure.Problems).Path);
	}

	[TestMethod]
	public void What_is_asked_for_is_checked()
	{
		HostProfile holder = Holder();

		Assert.AreEqual("profile", Assert.Throws<ArgumentNullException>(() => TunnelEndpointEditor.Plan(null!, null, new TunnelEndpointInput())).ParamName);
		Assert.AreEqual("input", Assert.Throws<ArgumentNullException>(() => TunnelEndpointEditor.Plan(holder, null, null!)).ParamName);
		Assert.AreEqual("profile", Assert.Throws<ArgumentNullException>(() => TunnelEndpointEditor.Of(null!)).ParamName);
		Assert.AreEqual("saved", Assert.Throws<ArgumentNullException>(() => TunnelEndpointEditor.ViaChoices(null!, holder)).ParamName);
		Assert.AreEqual("profile", Assert.Throws<ArgumentNullException>(() => TunnelEndpointEditor.ViaChoices([], null!)).ParamName);
	}

	// ---- The login that a tunnel goes through ----

	[TestMethod]
	public void A_tunnel_may_go_through_any_saved_ssh_login_even_one_of_its_own_host()
	{
		SshEndpoint own = Login("own");
		SshEndpoint gate = Login("gate");
		SshEndpoint interactive = Login("interactive", method: SshAuthMethod.KeyboardInteractive);
		SshEndpoint agent = Login("agent", method: SshAuthMethod.Agent);
		HostProfile holder = Holder(own);
		HostProfile bastion = Host("Bastion", gate, interactive, agent);

		ImmutableArray<JumpHostChoice> choices = TunnelEndpointEditor.ViaChoices([holder, bastion], holder);

		CollectionAssert.AreEqual(
			new[] { new EndpointRef(holder.Id, own.Id), new EndpointRef(bastion.Id, gate.Id), new EndpointRef(bastion.Id, interactive.Id), new EndpointRef(bastion.Id, agent.Id) },
			choices.Select(choice => choice.Login).ToArray(),
			"the one that signs in with keyboard-interactive authentication asks its questions of the person when the tunnel is opened, like any other");
		Assert.AreEqual("Bastion: gate (ops@bastion.example.test)", choices[1].Label);
	}

	[TestMethod]
	public void The_list_of_logins_keeps_the_one_that_the_tunnel_goes_through_now_even_when_it_cannot_be_chosen_any_more()
	{
		// A hand-edited file: a jump host whose own chain leads in a circle cannot carry a connection, and cannot be chosen.
		SshEndpoint gate = Login("gate");
		SshEndpoint loopA = Login("loop-a");
		SshEndpoint loopB = Login("loop-b");
		HostProfile bastion = Host("Bastion", gate, loopA, loopB);
		bastion = bastion with { Endpoints = [gate, loopA with { JumpHost = new EndpointRef(bastion.Id, loopB.Id) }, loopB with { JumpHost = new EndpointRef(bastion.Id, loopA.Id) }] };
		HostProfile holder = Holder();
		TunnelEndpoint viaGate = Tunnel(new EndpointRef(bastion.Id, gate.Id), "a");
		TunnelEndpoint viaLoop = Tunnel(new EndpointRef(bastion.Id, loopA.Id), "b");
		TunnelEndpoint viaMissing = Tunnel(new EndpointRef(Guid.NewGuid(), Guid.NewGuid()), "c");

		ImmutableArray<TunnelViaItem> added = TunnelEndpointEditor.ViaMenu([holder, bastion], holder, null);

		Assert.AreEqual(new TunnelViaItem(new EndpointRef(bastion.Id, gate.Id), "Bastion: gate (ops@bastion.example.test)", Kept: false), Assert.ContainsSingle(added));

		ImmutableArray<TunnelViaItem> same = TunnelEndpointEditor.ViaMenu([holder, bastion], holder, viaGate);

		CollectionAssert.AreEqual(added.ToArray(), same.ToArray(), "a login that can be chosen is in the list once and is not kept");

		ImmutableArray<TunnelViaItem> kept = TunnelEndpointEditor.ViaMenu([holder, bastion], holder, viaLoop);

		Assert.HasCount(2, kept);
		Assert.AreEqual(new TunnelViaItem(new EndpointRef(bastion.Id, loopA.Id), "Bastion: loop-a (ops@bastion.example.test)", Kept: true), kept[1], "the login stays what it is unless another is chosen");

		ImmutableArray<TunnelViaItem> gone = TunnelEndpointEditor.ViaMenu([holder, bastion], holder, viaMissing);

		Assert.HasCount(2, gone);
		Assert.AreEqual(new TunnelViaItem(viaMissing.Via, null, Kept: true), gone[1], "a login that is not saved has no label");

		ImmutableArray<TunnelViaItem> empty = TunnelEndpointEditor.ViaMenu([holder, bastion], holder, viaGate with { Via = default });

		CollectionAssert.AreEqual(added.ToArray(), empty.ToArray(), "a tunnel that names no login keeps nothing");
	}

	// ---- Save and remove ----

	[TestMethod]
	public async Task A_new_tunnel_is_saved_through_a_login_of_another_host_and_nothing_secret_is_written()
	{
		using Fixture fx = new();
		(HostProfile gateway, SshEndpoint login) = await fx.AddGatewayAsync();
		HostProfile holder = await fx.Store.AddAsync(Holder(), Token);

		TunnelEndpointSaved saved = await TunnelEndpointEditor.SaveAsync(fx.Store, holder, null, new TunnelEndpointInput { Name = "rdp", Host = "Desktop.Example", Port = 3389, LocalPort = 13389, Via = new EndpointRef(gateway.Id, login.Id) }, Token);

		Assert.AreEqual(holder.Version + 1, saved.Profile.Version);

		HostProfile stored = (await fx.Store.LoadAsync(Token)).Profiles.Single(profile => profile.Id == holder.Id);
		TunnelEndpoint tunnel = Assert.IsInstanceOfType<TunnelEndpoint>(Assert.ContainsSingle(stored.Endpoints));
		Assert.AreEqual(saved.Tunnel, tunnel);
		Assert.AreEqual("desktop.example", tunnel.Host);
		Assert.AreEqual(0, fx.Secrets.Operations.Count, "a tunnel has no secret of its own");

		using JsonDocument file = JsonDocument.Parse(await File.ReadAllTextAsync(fx.ProfilePath, Token));
		JsonElement endpoint = file.RootElement.GetProperty("profiles").EnumerateArray().Single(profile => profile.GetProperty("id").GetGuid() == holder.Id).GetProperty("endpoints")[0];

		Assert.AreEqual("tunnel", endpoint.GetProperty("kind").GetString());
		Assert.AreEqual(13389, endpoint.GetProperty("localPort").GetInt32());
		Assert.AreEqual(3389, endpoint.GetProperty("port").GetInt32());
		Assert.AreEqual(login.Id, endpoint.GetProperty("via").GetProperty("endpointId").GetGuid());
	}

	[TestMethod]
	public async Task A_tunnel_through_a_login_that_is_not_saved_is_refused_by_the_store_and_nothing_is_written()
	{
		using Fixture fx = new();
		HostProfile holder = await fx.Store.AddAsync(Holder(), Token);
		string before = await File.ReadAllTextAsync(fx.ProfilePath, Token);

		ProfileValidationException failure = await Assert.ThrowsAsync<ProfileValidationException>(async () => await TunnelEndpointEditor.SaveAsync(fx.Store, holder, null, new TunnelEndpointInput { Port = 3389, Via = new EndpointRef(Guid.NewGuid(), Guid.NewGuid()) }, Token));

		Assert.AreEqual("Profiles[0].Endpoints[0].Via", Assert.ContainsSingle(failure.Problems).Path);
		Assert.AreEqual(before, await File.ReadAllTextAsync(fx.ProfilePath, Token), "the file is as it was");
	}

	[TestMethod]
	public async Task A_host_that_was_changed_since_it_was_read_is_not_overwritten_by_a_tunnel()
	{
		using Fixture fx = new();
		(HostProfile gateway, SshEndpoint login) = await fx.AddGatewayAsync();
		HostProfile holder = await fx.Store.AddAsync(Holder(), Token);
		TunnelEndpointSaved saved = await TunnelEndpointEditor.SaveAsync(fx.Store, holder, null, new TunnelEndpointInput { Port = 3389, Via = new EndpointRef(gateway.Id, login.Id) }, Token);
		_ = await fx.Store.UpdateAsync(saved.Profile with { Notes = "changed by somebody else" }, Token);

		_ = await Assert.ThrowsAsync<ProfileConflictException>(async () => await TunnelEndpointEditor.SaveAsync(fx.Store, saved.Profile, null, new TunnelEndpointInput { Name = "database", Port = 5432, Via = new EndpointRef(gateway.Id, login.Id) }, Token));
		_ = await Assert.ThrowsAsync<ProfileConflictException>(async () => await TunnelEndpointEditor.RemoveAsync(fx.Store, saved.Profile, saved.Tunnel.Id, Token));

		HostProfile current = (await fx.Store.LoadAsync(Token)).Profiles.Single(profile => profile.Id == holder.Id);

		Assert.AreEqual(saved.Tunnel, Assert.ContainsSingle(TunnelEndpointEditor.Of(current)), "what somebody else saved is as it was, with the tunnel that was saved first");
	}

	[TestMethod]
	public async Task A_tunnel_that_is_removed_is_gone_and_the_login_that_it_went_through_may_then_be_removed()
	{
		using Fixture fx = new();
		(HostProfile gateway, SshEndpoint login) = await fx.AddGatewayAsync();
		HostProfile holder = await fx.Store.AddAsync(Holder(), Token);
		TunnelEndpointSaved first = await TunnelEndpointEditor.SaveAsync(fx.Store, holder, null, new TunnelEndpointInput { Name = "one", Port = 3389, Via = new EndpointRef(gateway.Id, login.Id) }, Token);
		TunnelEndpointSaved second = await TunnelEndpointEditor.SaveAsync(fx.Store, first.Profile, null, new TunnelEndpointInput { Name = "two", Port = 5432, Via = new EndpointRef(gateway.Id, login.Id) }, Token);

		Assert.HasCount(2, TunnelEndpointEditor.Of(second.Profile));

		_ = await Assert.ThrowsAsync<ProfileInUseException>(async () => await fx.Store.RemoveAsync(gateway.Id, Token));

		HostProfile afterFirst = await TunnelEndpointEditor.RemoveAsync(fx.Store, second.Profile, first.Tunnel.Id, Token);

		Assert.AreEqual(second.Tunnel, Assert.ContainsSingle(TunnelEndpointEditor.Of(afterFirst)));

		_ = await Assert.ThrowsAsync<ProfileInUseException>(async () => await fx.Store.RemoveAsync(gateway.Id, Token));

		HostProfile afterSecond = await TunnelEndpointEditor.RemoveAsync(fx.Store, afterFirst, second.Tunnel.Id, Token);

		Assert.IsEmpty(afterSecond.Endpoints);
		Assert.IsTrue((await fx.Store.RemoveAsync(gateway.Id, Token)).Removed, "nothing goes through the login any more");
		Assert.AreEqual("tunnelId", (await Assert.ThrowsAsync<ArgumentException>(async () => await TunnelEndpointEditor.RemoveAsync(fx.Store, afterSecond, Guid.NewGuid(), Token))).ParamName);
		Assert.AreEqual("tunnelId", (await Assert.ThrowsAsync<ArgumentException>(async () => await TunnelEndpointEditor.RemoveAsync(fx.Store, afterSecond with { Endpoints = default }, second.Tunnel.Id, Token))).ParamName, "a host that has no list of endpoints has no such tunnel");
		Assert.AreEqual("store", (await Assert.ThrowsAsync<ArgumentNullException>(async () => await TunnelEndpointEditor.RemoveAsync(null!, afterSecond, Guid.NewGuid(), Token))).ParamName);
		Assert.AreEqual("profile", (await Assert.ThrowsAsync<ArgumentNullException>(async () => await TunnelEndpointEditor.RemoveAsync(fx.Store, null!, Guid.NewGuid(), Token))).ParamName);
		Assert.AreEqual("store", (await Assert.ThrowsAsync<ArgumentNullException>(async () => await TunnelEndpointEditor.SaveAsync(null!, afterSecond, null, new TunnelEndpointInput(), Token))).ParamName);
	}

	// ---- Helpers ----

	private static (HostProfile Profile, SshEndpoint Login) Gateway()
	{
		SshEndpoint login = Login("gate");

		return (Host("Gateway", login), login);
	}

	private static HostProfile Holder(params ProfileEndpoint[] endpoints)
		=> new()
		{
			Id = Guid.NewGuid(),
			Name = "Workstation",
			Address = "workstation.example.test",
			Endpoints = [.. endpoints],
		};

	private static HostProfile Host(string name, params ProfileEndpoint[] endpoints)
		=> new()
		{
			Id = Guid.NewGuid(),
			Name = name,
			Address = $"{name.ToLowerInvariant()}.example.test",
			Endpoints = [.. endpoints],
		};

	private static SshEndpoint Login(string? name, SshAuthMethod method = SshAuthMethod.Password)
		=> new()
		{
			Id = Guid.NewGuid(),
			Name = name,
			UserName = "ops",
			Authentication = method,
		};

	private static TunnelEndpoint Tunnel(EndpointRef through, string name)
		=> new() { Id = Guid.NewGuid(), Name = name, Port = 3389, Via = through };

	/// <summary>A profile store over a temporary file and a secret store that remembers what was done to it.</summary>
	private sealed class Fixture : IDisposable
	{
		private readonly TempDirectory _directory = new("filenq-tunnels");

		public Fixture()
		{
			ProfilePath = _directory.Combine(ProfileStore.DefaultFileName);
			Store = new ProfileStore(ProfilePath, Secrets);
		}

		public string ProfilePath { get; }

		public ScriptedSecretStore Secrets { get; } = new();

		public ProfileStore Store { get; }

		/// <summary>A saved host with one SSH login that signs in with a key, so that nothing is stored for it.</summary>
		public async Task<(HostProfile Host, SshEndpoint Login)> AddGatewayAsync()
		{
			SshEndpoint login = Login("gate", SshAuthMethod.Agent);
			HostProfile gateway = await Store.AddAsync(Host("Gateway", login), CancellationToken.None);

			return (gateway, login);
		}

		public void Dispose()
		{
			Store.Dispose();
			_directory.Dispose();
		}
	}
}
