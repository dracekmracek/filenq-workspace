// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Profiles;
using FilenQ.Profiles.Endpoints;

namespace FilenQ.Remote.Tests;

/// <summary>
/// Which saved logins a login may go through. The rules are the ones the profile store enforces when a host is saved, whatever way a login signs in.
/// </summary>
[TestClass]
public sealed class JumpHostChoicesTests
{
	[TestMethod]
	public void A_login_may_go_through_any_other_saved_login_in_the_order_of_the_saved_hosts()
	{
		SshEndpoint edited = Login("edited");
		SshEndpoint sibling = Login("sibling");
		SshEndpoint gate = Login("gate");
		SshEndpoint key = Login(null, method: SshAuthMethod.PrivateKey);
		SshEndpoint agent = Login("agent", method: SshAuthMethod.Agent);
		SshEndpoint interactive = Login("interactive", method: SshAuthMethod.KeyboardInteractive);
		HostProfile own = Host("Own", edited, sibling);
		HostProfile bastion = Host("Bastion", gate, agent);
		HostProfile other = Host("Other", key, interactive);

		ImmutableArray<JumpHostChoice> choices = JumpHostChoices.For([own, bastion, other], own, edited.Id);

		CollectionAssert.AreEqual(
			new[] { Ref(own, sibling), Ref(bastion, gate), Ref(bastion, agent), Ref(other, key), Ref(other, interactive) },
			choices.Select(choice => choice.Login).ToArray(),
			"not the login itself; one that signs in with an agent or with questions can be gone through");
		CollectionAssert.AreEqual(
			new[] { "Own: sibling (ops@own.example.test)", "Bastion: gate (ops@bastion.example.test)", "Bastion: agent (ops@bastion.example.test)", "Other: ops@other.example.test", "Other: interactive (ops@other.example.test)" },
			choices.Select(choice => choice.Label).ToArray());
	}

	[TestMethod]
	public void A_login_that_is_about_to_be_added_may_go_through_every_saved_login()
	{
		SshEndpoint first = Login("first");
		SshEndpoint second = Login("second");
		HostProfile own = Host("Own", first);
		HostProfile other = Host("Other", second);

		ImmutableArray<JumpHostChoice> choices = JumpHostChoices.For([own, other], own, null);

		CollectionAssert.AreEqual(new[] { Ref(own, first), Ref(other, second) }, choices.Select(choice => choice.Login).ToArray());
	}

	[TestMethod]
	public void The_host_that_is_edited_is_used_as_it_is_given_and_not_as_it_was_saved()
	{
		SshEndpoint saved = Login("saved");
		SshEndpoint added = Login("added");
		SshEndpoint edited = Login("edited");
		HostProfile savedHost = Host("Own", saved, edited);
		HostProfile editedHost = savedHost with { Endpoints = [saved, edited, added] };
		HostProfile other = Host("Other", Login("other"));

		ImmutableArray<JumpHostChoice> choices = JumpHostChoices.For([savedHost, other], editedHost, edited.Id);

		CollectionAssert.AreEqual(
			new[] { Ref(savedHost, saved), Ref(savedHost, added), Ref(other, SshLogins.Of(other)[0]) },
			choices.Select(choice => choice.Login).ToArray());
	}

	[TestMethod]
	public void A_host_that_is_not_saved_yet_offers_its_own_other_logins()
	{
		SshEndpoint edited = Login("edited");
		SshEndpoint sibling = Login("sibling");
		HostProfile own = Host("Own", edited, sibling);
		HostProfile other = Host("Other", Login("other"));

		ImmutableArray<JumpHostChoice> choices = JumpHostChoices.For([other], own, edited.Id);

		CollectionAssert.AreEqual(
			new[] { Ref(other, SshLogins.Of(other)[0]), Ref(own, sibling) },
			choices.Select(choice => choice.Login).ToArray());
	}

	[TestMethod]
	public void A_login_cannot_go_through_a_login_that_leads_back_to_it()
	{
		SshEndpoint a = Login("a");
		SshEndpoint b = Login("b");
		SshEndpoint c = Login("c");
		SshEndpoint d = Login("d");
		HostProfile hostA = Host("A", a);
		HostProfile hostB = Host("B", b);
		HostProfile hostC = Host("C", c);
		HostProfile hostD = Host("D", d);

		// a goes through b, and b goes through c.
		hostA = hostA with { Endpoints = [a with { JumpHost = Ref(hostB, b) }] };
		hostB = hostB with { Endpoints = [b with { JumpHost = Ref(hostC, c) }] };

		HostProfile[] saved = [hostA, hostB, hostC, hostD];

		CollectionAssert.AreEqual(
			new[] { Ref(hostD, d) },
			JumpHostChoices.For(saved, hostC, c.Id).Select(choice => choice.Login).ToArray(),
			"c may not go through a or b, which go through it, and not through itself");
		CollectionAssert.AreEqual(
			new[] { Ref(hostC, c), Ref(hostD, d) },
			JumpHostChoices.For(saved, hostB, b.Id).Select(choice => choice.Login).ToArray(),
			"b may not go through a, which goes through it");
	}

	[TestMethod]
	public void A_chain_may_have_five_jump_hosts_and_not_six()
	{
		// chain[0] goes through chain[1], and so on: the chain of chain[0] has four jump hosts, the chain of the one in front of it five.
		(HostProfile Host, SshEndpoint Login)[] chain = Chain(6);
		HostProfile own = Host("Own", Login("own"));
		HostProfile[] saved = [own, .. chain.Select(link => link.Host)];

		EndpointRef[] offered = JumpHostChoices.For(saved, own, null).Select(choice => choice.Login).ToArray();

		// chain[1] has four jump hosts of its own, so the new login would have five. chain[0] has five: the new login would have six.
		CollectionAssert.Contains(offered, Ref(chain[1].Host, chain[1].Login));
		CollectionAssert.DoesNotContain(offered, Ref(chain[0].Host, chain[0].Login));
	}

	[TestMethod]
	public void A_login_that_others_go_through_counts_what_they_would_be_given()
	{
		// x goes through the edited login, which has a jump host of its own, r4 has four jump hosts and r3 has three.
		(HostProfile Host, SshEndpoint Login)[] r4Chain = Chain(5);
		(HostProfile Host, SshEndpoint Login)[] r3Chain = Chain(4);
		SshEndpoint edited = Login("edited");
		HostProfile editedHost = Host("Edited", edited);
		SshEndpoint x = Login("x", via: Ref(editedHost, edited));
		HostProfile xHost = Host("X", x);
		HostProfile[] saved = [editedHost, xHost, .. r4Chain.Select(link => link.Host), .. r3Chain.Select(link => link.Host)];

		EndpointRef[] offered = JumpHostChoices.For(saved, editedHost, edited.Id).Select(choice => choice.Login).ToArray();

		// x's chain would be: the edited login, the candidate and the candidate's own jump hosts.
		CollectionAssert.DoesNotContain(offered, Ref(r4Chain[0].Host, r4Chain[0].Login), "1 + 1 + 4 is six jump hosts for x");
		CollectionAssert.Contains(offered, Ref(r3Chain[0].Host, r3Chain[0].Login), "1 + 1 + 3 is five");
	}

	[TestMethod]
	public void A_login_whose_own_chain_cannot_be_followed_is_not_offered_and_one_behind_a_login_that_asks_questions_is()
	{
		SshEndpoint own = Login("own");
		HostProfile ownHost = Host("Own", own);

		SshEndpoint interactive = Login("interactive", method: SshAuthMethod.KeyboardInteractive);
		HostProfile interactiveHost = Host("Interactive", interactive);
		SshEndpoint behindInteractive = Login("behind-interactive", via: Ref(interactiveHost, interactive));
		HostProfile behindInteractiveHost = Host("BehindInteractive", behindInteractive);

		SshEndpoint missing = Login("missing", via: new EndpointRef(Guid.NewGuid(), Guid.NewGuid()));
		HostProfile missingHost = Host("Missing", missing);

		SshEndpoint emptyReference = Login("empty-reference", via: default(EndpointRef));
		HostProfile emptyHost = Host("Empty", emptyReference);

		SshEndpoint loopA = Login("loop-a");
		SshEndpoint loopB = Login("loop-b");
		HostProfile loopAHost = Host("LoopA", loopA);
		HostProfile loopBHost = Host("LoopB", loopB);
		loopAHost = loopAHost with { Endpoints = [loopA with { JumpHost = Ref(loopBHost, loopB) }] };
		loopBHost = loopBHost with { Endpoints = [loopB with { JumpHost = Ref(loopAHost, loopA) }] };

		SshEndpoint fine = Login("fine");
		HostProfile fineHost = Host("Fine", fine);

		ImmutableArray<JumpHostChoice> choices = JumpHostChoices.For([ownHost, interactiveHost, behindInteractiveHost, missingHost, emptyHost, loopAHost, loopBHost, fineHost], ownHost, own.Id);

		CollectionAssert.AreEqual(new[] { Ref(interactiveHost, interactive), Ref(behindInteractiveHost, behindInteractive), Ref(fineHost, fine) }, choices.Select(choice => choice.Login).ToArray());
	}

	[TestMethod]
	public void The_saved_login_that_a_jump_host_names_is_found_whatever_its_method_and_a_missing_one_is_not()
	{
		SshEndpoint agent = Login("agent", method: SshAuthMethod.Agent);
		HostProfile host = Host("Bastion", agent, Login("other"));
		RdpEndpoint desktop = new() { Id = Guid.NewGuid(), Name = "desktop", Port = 3389 };
		HostProfile withDesktop = Host("Desktop", Login("x")) with { Endpoints = [desktop] };

		JumpHostChoice? found = JumpHostChoices.Find([host, withDesktop], Ref(host, agent));

		Assert.AreEqual(new JumpHostChoice(Ref(host, agent), "Bastion: agent (ops@bastion.example.test)"), found);
		Assert.IsNull(JumpHostChoices.Find([host, withDesktop], new EndpointRef(host.Id, Guid.NewGuid())), "no such login on the host");
		Assert.IsNull(JumpHostChoices.Find([host, withDesktop], new EndpointRef(Guid.NewGuid(), agent.Id)), "no such host");
		Assert.IsNull(JumpHostChoices.Find([host, withDesktop], new EndpointRef(withDesktop.Id, desktop.Id)), "not an SSH login");
	}

	[TestMethod]
	public void A_login_that_is_listed_twice_by_a_file_that_was_edited_by_hand_is_offered_once_the_first_one_counts_and_nothing_fails()
	{
		SshEndpoint edited = Login("edited");
		SshEndpoint gate = Login("gate");
		HostProfile bastion = Host("Bastion", gate, gate);
		SshEndpoint gateThroughItself = gate with { JumpHost = Ref(bastion, gate) };
		bastion = bastion with { Endpoints = [gate, gate, gateThroughItself] };
		SshEndpoint through = Login("through", via: Ref(bastion, gate));
		HostProfile own = Host("Own", edited, through);
		HostProfile again = bastion with { };

		ImmutableArray<JumpHostChoice> choices = JumpHostChoices.For([own, bastion, again], own, edited.Id);

		CollectionAssert.AreEqual(
			new[] { Ref(own, through), Ref(bastion, gate) },
			choices.Select(choice => choice.Login).ToArray(),
			"the first of the entries with one reference decides where a chain through it goes");
	}

	[TestMethod]
	public void The_menu_starts_with_no_jump_host_then_what_may_be_chosen_and_starts_on_no_jump_host_for_a_login_that_has_none()
	{
		SshEndpoint edited = Login("edited");
		SshEndpoint gate = Login("gate");
		SshEndpoint interactive = Login("interactive", method: SshAuthMethod.KeyboardInteractive);
		HostProfile own = Host("Own", edited);
		HostProfile bastion = Host("Bastion", gate, interactive);
		JumpHostItem direct = new(JumpHostItemKind.Direct, SshJumpHostInput.None, null);
		JumpHostItem viaGate = new(JumpHostItemKind.Login, SshJumpHostInput.Through(Ref(bastion, gate)), "Bastion: gate (ops@bastion.example.test)");
		JumpHostItem viaInteractive = new(JumpHostItemKind.Login, SshJumpHostInput.Through(Ref(bastion, interactive)), "Bastion: interactive (ops@bastion.example.test)");

		JumpHostMenu changed = JumpHostChoices.Menu([own, bastion], own, edited);

		CollectionAssert.AreEqual(new[] { direct, viaGate, viaInteractive }, changed.Items.ToArray(), "a login that asks questions is in it like any other");
		Assert.AreEqual(0, changed.Selected);

		JumpHostMenu added = JumpHostChoices.Menu([own, bastion], own, null);

		CollectionAssert.AreEqual(
			new[] { direct, new JumpHostItem(JumpHostItemKind.Login, SshJumpHostInput.Through(Ref(own, edited)), "Own: edited (ops@own.example.test)"), viaGate, viaInteractive },
			added.Items.ToArray(),
			"a login that is about to be added may go through the logins that its host has");
		Assert.AreEqual(0, added.Selected);
	}

	[TestMethod]
	public void The_menu_starts_on_the_jump_host_that_the_login_has()
	{
		SshEndpoint gate = Login("gate");
		SshEndpoint spare = Login("spare");
		HostProfile bastion = Host("Bastion", gate, spare);
		SshEndpoint through = Login("through", via: Ref(bastion, spare));
		HostProfile own = Host("Own", through);

		JumpHostMenu menu = JumpHostChoices.Menu([bastion, own], own, through);

		Assert.AreEqual(3, menu.Items.Length, "no jump host, the gate and the spare login; nothing is added for a jump host that can be chosen");
		Assert.AreEqual(2, menu.Selected);
		Assert.AreEqual(new JumpHostItem(JumpHostItemKind.Login, SshJumpHostInput.Through(Ref(bastion, spare)), "Bastion: spare (ops@bastion.example.test)"), menu.Items[menu.Selected]);
		Assert.IsFalse(menu.Items.Any(item => item.Kind == JumpHostItemKind.Kept));
	}

	[TestMethod]
	public void A_jump_host_that_cannot_be_chosen_is_kept_as_the_last_entry_and_the_menu_starts_on_it()
	{
		// A hand-edited file: a jump host whose own chain leads in a circle cannot carry a connection, and cannot be chosen.
		SshEndpoint loopA = Login("loop-a");
		SshEndpoint loopB = Login("loop-b");
		SshEndpoint gate = Login("gate");
		HostProfile bastion = Host("Bastion", loopA, loopB, gate);
		bastion = bastion with { Endpoints = [loopA with { JumpHost = Ref(bastion, loopB) }, loopB with { JumpHost = Ref(bastion, loopA) }, gate] };
		SshEndpoint throughLoop = Login("through-loop", via: Ref(bastion, loopA));
		SshEndpoint throughMissing = Login("through-missing", via: new EndpointRef(Guid.NewGuid(), Guid.NewGuid()));
		HostProfile own = Host("Own", throughLoop, throughMissing);

		JumpHostMenu loopMenu = JumpHostChoices.Menu([bastion, own], own, throughLoop);

		Assert.AreEqual(loopMenu.Items.Length - 1, loopMenu.Selected);
		Assert.AreEqual(new JumpHostItem(JumpHostItemKind.Kept, SshJumpHostInput.Through(Ref(bastion, loopA)), "Bastion: loop-a (ops@bastion.example.test)"), loopMenu.Items[loopMenu.Selected], "the login is named, so that the person sees what it is");
		Assert.AreEqual(1, loopMenu.Items.Count(item => item.Kind == JumpHostItemKind.Kept));

		JumpHostMenu missingMenu = JumpHostChoices.Menu([bastion, own], own, throughMissing);

		Assert.AreEqual(missingMenu.Items.Length - 1, missingMenu.Selected);
		JumpHostItem kept = missingMenu.Items[missingMenu.Selected];
		Assert.AreEqual(JumpHostItemKind.Kept, kept.Kind);
		Assert.AreEqual(SshJumpHostInput.Through(throughMissing.JumpHost!.Value), kept.Input);
		Assert.IsNull(kept.Label, "a login that is not saved has no name to show");
	}

	[TestMethod]
	public void A_jump_host_reference_that_refers_to_nothing_is_shown_as_no_jump_host()
	{
		SshEndpoint broken = Login("broken", via: default(EndpointRef));
		HostProfile own = Host("Own", broken);

		JumpHostMenu menu = JumpHostChoices.Menu([own], own, broken);

		Assert.AreEqual(0, menu.Selected);
		Assert.AreEqual(JumpHostItemKind.Direct, menu.Items[0].Kind);
		Assert.IsFalse(menu.Items.Any(item => item.Kind == JumpHostItemKind.Kept));
	}

	[TestMethod]
	public void Missing_arguments_are_refused()
	{
		HostProfile host = Host("Own", Login("own"));

		Assert.AreEqual("saved", Assert.Throws<ArgumentNullException>(() => JumpHostChoices.For(null!, host, null)).ParamName);
		Assert.AreEqual("profile", Assert.Throws<ArgumentNullException>(() => JumpHostChoices.For([], null!, null)).ParamName);
		Assert.AreEqual("saved", Assert.Throws<ArgumentNullException>(() => JumpHostChoices.Find(null!, default)).ParamName);
		Assert.AreEqual("saved", Assert.Throws<ArgumentNullException>(() => JumpHostChoices.Menu(null!, host, null)).ParamName);
		Assert.AreEqual("profile", Assert.Throws<ArgumentNullException>(() => JumpHostChoices.Menu([], null!, null)).ParamName);
	}

	/// <summary>
	/// The list and the profile store must agree: a login is offered exactly when saving the host with it as the jump host passes the validation of the set.
	/// Sets of up to eight hosts are made at random, with chains of up to five jump hosts in them, and every pair of a login and a candidate is tried.
	/// </summary>
	[TestMethod]
	public void What_is_offered_is_what_the_validation_of_the_whole_set_accepts()
	{
		Random random = new(20261122);
		int sets = 0;
		int pairs = 0;
		int accepted = 0;
		int refusedForLength = 0;
		int refusedForCycle = 0;

		for (int attempt = 0; attempt < 2000 && sets < 150; attempt++)
		{
			List<HostProfile> saved = RandomValidSet(random);

			if (saved.Count == 0)
				continue;

			sets++;

			foreach (HostProfile host in saved)
			{
				foreach (SshEndpoint login in SshLogins.Of(host))
				{
					HashSet<EndpointRef> offered = [.. JumpHostChoices.For(saved, host, login.Id).Select(choice => choice.Login)];

					foreach (HostProfile candidateHost in saved)
					{
						foreach (SshEndpoint candidate in SshLogins.Of(candidateHost))
						{
							EndpointRef reference = Ref(candidateHost, candidate);

							if (reference == Ref(host, login))
							{
								Assert.DoesNotContain(reference, offered, "never itself");
								continue;
							}

							HostProfile edited = host with { Endpoints = [.. host.Endpoints.Select(endpoint => endpoint.Id == login.Id ? login with { JumpHost = reference } : endpoint)] };
							List<HostProfile> changed = [.. saved.Select(entry => entry.Id == host.Id ? edited : entry)];
							ImmutableArray<ProfileProblem> problems = ProfileValidator.ValidateSet(changed);
							bool storeAccepts = problems.IsEmpty;

							pairs++;

							if (storeAccepts)
								accepted++;

							if (problems.Any(problem => problem.Message.Contains("longer than", StringComparison.Ordinal)))
								refusedForLength++;

							if (problems.Any(problem => problem.Message.Contains("cycle", StringComparison.Ordinal)))
								refusedForCycle++;

							Assert.AreEqual(storeAccepts, offered.Contains(reference), $"set {sets}: {Describe(saved, host, login, candidateHost, candidate)}");
						}
					}
				}
			}
		}

		string counts = $"sets {sets}, pairs {pairs}, accepted {accepted}, too long {refusedForLength}, cycles {refusedForCycle}";

		Assert.IsGreaterThanOrEqualTo(150, sets, $"enough sets were made: {counts}");
		Assert.IsGreaterThan(1000, accepted, $"the sets include plenty of choices that are valid: {counts}");
		Assert.IsGreaterThan(100, refusedForLength, $"the sets include plenty of choices that make a chain too long, for the login or for one that goes through it: {counts}");
		Assert.IsGreaterThan(300, refusedForCycle, $"the sets include plenty of choices that make a cycle: {counts}");
		Assert.IsGreaterThan(2000, pairs, counts);
	}

	private static List<HostProfile> RandomValidSet(Random random)
	{
		int count = random.Next(5, 10);
		List<(HostProfile Host, SshEndpoint Login)> entries = [];

		for (int index = 0; index < count; index++)
		{
			SshEndpoint login = Login($"login{index}");
			entries.Add((Host($"Host{index}", login), login));
		}

		// A path of four to six logins, each through the next, so that chains are as long as the rules allow; the others go through a member of the path or
		// directly. Most sets that come out of this are valid; the others are dropped.
		int[] order = [.. Enumerable.Range(0, count).OrderBy(_ => random.Next())];
		int pathLength = random.Next(4, Math.Min(count, 6) + 1);
		EndpointRef?[] via = new EndpointRef?[count];

		for (int position = 0; position + 1 < pathLength; position++)
			via[order[position]] = Ref(entries[order[position + 1]].Host, entries[order[position + 1]].Login);

		for (int position = pathLength; position < count; position++)
		{
			if (random.NextDouble() < 0.5)
			{
				(HostProfile host, SshEndpoint login) = entries[order[random.Next(pathLength)]];
				via[order[position]] = Ref(host, login);
			}
		}

		List<HostProfile> saved = [];

		for (int index = 0; index < count; index++)
		{
			(HostProfile host, SshEndpoint login) = entries[index];
			saved.Add(host with { Endpoints = [login with { JumpHost = via[index] }] });
		}

		return ProfileValidator.ValidateSet(saved).IsEmpty ? saved : [];
	}

	private static string Describe(List<HostProfile> saved, HostProfile host, SshEndpoint login, HostProfile candidateHost, SshEndpoint candidate)
	{
		string Name(HostProfile entry)
			=> entry.Name;

		string links = string.Join(", ", saved.Select(entry => $"{Name(entry)}->{(SshLogins.Of(entry)[0].JumpHost is { } jump ? Name(saved.Single(other => other.Id == jump.ProfileId)) : "-")}"));

		return $"{Name(host)}/{login.Name} through {Name(candidateHost)}/{candidate.Name} in [{links}]";
	}

	private static (HostProfile Host, SshEndpoint Login)[] Chain(int length)
	{
		// The last of the array is the outermost: each login goes through the next one.
		(HostProfile Host, SshEndpoint Login)[] links = new (HostProfile, SshEndpoint)[length];

		for (int index = length - 1; index >= 0; index--)
		{
			EndpointRef? via = index == length - 1 ? null : Ref(links[index + 1].Host, links[index + 1].Login);
			SshEndpoint login = Login($"link{index}", via: via);
			links[index] = (Host($"Link{index}-{Guid.NewGuid():N}", login), login);
		}

		return links;
	}

	private static EndpointRef Ref(HostProfile host, SshEndpoint login)
		=> new(host.Id, login.Id);

	private static HostProfile Host(string name, params ProfileEndpoint[] endpoints)
		=> new()
		{
			Id = Guid.NewGuid(),
			Name = name,
			Address = $"{name.ToLowerInvariant()}.example.test",
			Endpoints = [.. endpoints],
		};

	private static SshEndpoint Login(string? name, EndpointRef? via = null, SshAuthMethod method = SshAuthMethod.Password)
		=> new()
		{
			Id = Guid.NewGuid(),
			Name = name,
			UserName = "ops",
			Authentication = method,
			PrivateKeyPath = method == SshAuthMethod.PrivateKey ? "/keys/id" : null,
			JumpHost = via,
		};
}
