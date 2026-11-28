// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Workspace.Tiles;

namespace FilenQ.Workspace.Tests;

[TestClass]
public sealed class TileContentTests
{
	[TestMethod]
	public void An_empty_tile_is_valid_and_has_no_host_and_no_place()
	{
		Assert.IsNull(TileContent.Empty.FindProblem());
		Assert.AreEqual(TileKind.Empty, TileContent.Empty.Kind);
		Assert.AreEqual(HostBindingMode.None, TileContent.Empty.Host.Mode);
		Assert.IsNull(TileContent.Empty.Location);
	}

	[TestMethod]
	public void Of_gives_the_kind_the_host_and_the_place_that_it_is_given()
	{
		TileContent content = TileContent.Of(TileKind.Terminal, HostBinding.Pinned(L.HostA), "/var/log");

		Assert.AreEqual(TileKind.Terminal, content.Kind);
		Assert.AreEqual(HostBinding.Pinned(L.HostA), content.Host);
		Assert.AreEqual("/var/log", content.Location);
		Assert.IsNull(content.FindProblem());
	}

	[TestMethod]
	public void Contents_with_the_same_kind_host_and_place_are_equal()
	{
		Assert.AreEqual(L.Terminal(HostBinding.Linked, "/tmp"), L.Terminal(HostBinding.Linked, "/tmp"));
		Assert.AreNotEqual(L.Terminal(HostBinding.Linked, "/tmp"), L.Terminal(HostBinding.Linked, "/var"));
		Assert.AreNotEqual(L.Terminal(HostBinding.Linked), L.Terminal(HostBinding.Pinned(L.HostA)));
		Assert.AreNotEqual(L.Terminal(HostBinding.Pinned(L.HostA)), L.Terminal(HostBinding.Pinned(L.HostB)));
		Assert.AreNotEqual(L.Terminal(), L.Files());
	}

	[TestMethod]
	public void A_host_binding_is_none_linked_or_pinned_to_a_profile()
	{
		Assert.AreEqual(HostBindingMode.None, HostBinding.None.Mode);
		Assert.AreEqual(Guid.Empty, HostBinding.None.Profile);
		Assert.AreEqual(HostBindingMode.Linked, HostBinding.Linked.Mode);
		Assert.AreEqual(Guid.Empty, HostBinding.Linked.Profile);
		Assert.AreEqual(HostBindingMode.Pinned, HostBinding.Pinned(L.HostA).Mode);
		Assert.AreEqual(L.HostA, HostBinding.Pinned(L.HostA).Profile);
		Assert.AreEqual(default, HostBinding.None);
	}

	[TestMethod]
	public void A_pinned_host_binding_can_name_one_endpoint_of_its_profile_and_no_other_binding_can()
	{
		Assert.AreEqual(L.EndpointA, HostBinding.Pinned(L.HostA, L.EndpointA).Endpoint);
		Assert.AreEqual(L.HostA, HostBinding.Pinned(L.HostA, L.EndpointA).Profile);
		Assert.AreEqual(Guid.Empty, HostBinding.Pinned(L.HostA).Endpoint, "No endpoint named: the host decides.");
		Assert.AreEqual(Guid.Empty, HostBinding.Linked.Endpoint);
		Assert.AreEqual(Guid.Empty, HostBinding.None.Endpoint);
		Assert.AreNotEqual(HostBinding.Pinned(L.HostA, L.EndpointA), HostBinding.Pinned(L.HostA, L.EndpointB));
		Assert.AreNotEqual(HostBinding.Pinned(L.HostA, L.EndpointA), HostBinding.Pinned(L.HostA));
		Assert.AreEqual(HostBinding.Pinned(L.HostA, L.EndpointA), HostBinding.Pinned(L.HostA, L.EndpointA));
		Assert.AreNotEqual(L.Sql(HostBinding.Pinned(L.HostA, L.EndpointA)), L.Sql(HostBinding.Pinned(L.HostA, L.EndpointB)));
	}

	public static IEnumerable<object?[]> ValidContents()
	{
		yield return [TileContent.Empty];
		yield return [L.Files()];
		yield return [L.Files(@"C:\Users\Žluťoučký\Dokumenty")];
		yield return [TileContent.Of(TileKind.Files, HostBinding.Linked, "/srv")];
		yield return [TileContent.Of(TileKind.Files, HostBinding.Pinned(L.HostA), "/srv")];
		yield return [TileContent.Of(TileKind.Sql, HostBinding.Pinned(L.HostA, L.EndpointA), "public.orders")];
		yield return [TileContent.Of(TileKind.RemoteDesktop, HostBinding.Pinned(L.HostA, L.EndpointB))];
		yield return [L.Hosts()];
		yield return [L.Terminal()];
		yield return [L.Terminal(HostBinding.Linked)];
		yield return [L.Terminal(HostBinding.Pinned(L.HostB), "/var/log")];
		yield return [L.Sql()];
		yield return [L.Sql(HostBinding.Linked, "orders")];
		yield return [TileContent.Of(TileKind.Transfers)];
		yield return [TileContent.Of(TileKind.RemoteDesktop)];
		yield return [TileContent.Of(TileKind.RemoteDesktop, HostBinding.Pinned(L.HostA))];
		yield return [L.Files(new string('a', TileLimits.MaxLocationLength))];
		yield return [L.Files("a\U0001F600b")];
		yield return [L.Files("\U0001F600")];
		yield return [L.Files("a\uFFFDb")];
		yield return [L.Files("ftp://anonymous:@host/pub")];
		yield return [L.Files(":p@host")];
		yield return [L.Files("sftp://deploy@host/srv")];
		yield return [L.Files("sftp://deploy@host:2222/srv")];
		yield return [L.Files("sftp://host:2222/srv")];
		yield return [L.Files("ftp://[::1]:21/pub")];
		yield return [L.Files("ftp://user@host/pub:a@b")];
		yield return [L.Files("https://host/path?next=a:b@c")];
		yield return [L.Files("https://host/a:b@c")];
		yield return [L.Files("https://host?a:b@c")];
		yield return [L.Files("https://host#a:b@c")];
		yield return [L.Files("https://host\\a:b@c")];
		yield return [L.Files("/srv/a://user:pw@host")];
		yield return [L.Files("://user:pw@host")];
		yield return [L.Files("1a://user:pw@host")];
		yield return [L.Files("+a://user:pw@host")];
		yield return [L.Files("-a://user:pw@host")];
		yield return [L.Files(".a://user:pw@host")];
		yield return [L.Files("a_b://user:pw@host")];
		yield return [L.Files("a b://user:pw@host")];
		yield return [L.Files("\u00E9://user:pw@host")];
		yield return [L.Files("C:\\Users\\a:b@c")];
		yield return [L.Files("ftp://:@host/")];
		yield return [L.Files("file:///home/a:b@c")];
		yield return [L.Sql(HostBinding.Linked, "Host=db;User=app")];
	}

	[TestMethod]
	[DynamicData(nameof(ValidContents))]
	public void A_content_that_a_layout_can_hold_has_no_problem(TileContent content)
		=> Assert.IsNull(content.FindProblem());

	public static IEnumerable<object?[]> InvalidContents()
	{
		yield return [new TileContent { Kind = (TileKind)7 }, "not one of the known tools"];
		yield return [new TileContent { Kind = (TileKind)(-1) }, "not one of the known tools"];
		yield return [new TileContent { Kind = TileKind.Terminal, Host = new HostBinding((HostBindingMode)3, Guid.Empty) }, "known ways"];
		yield return [L.Terminal(HostBinding.Pinned(Guid.Empty)), "identity of the host"];
		yield return [L.Terminal(HostBinding.Pinned(Guid.Empty), "/var/log"), "identity of the host"];
		yield return [TileContent.Of(TileKind.Files, HostBinding.Pinned(Guid.Empty), "/srv"), "identity of the host"];
		yield return [TileContent.Of(TileKind.RemoteDesktop, HostBinding.Pinned(Guid.Empty)), "identity of the host"];
		yield return [TileContent.Of(TileKind.Empty, HostBinding.Pinned(Guid.Empty)), "identity of the host"];
		yield return [L.Terminal(new HostBinding(HostBindingMode.Linked, L.HostA)), "Only a tile that stays"];
		yield return [L.Terminal(new HostBinding(HostBindingMode.None, L.HostA)), "Only a tile that stays"];
		yield return [L.Terminal(new HostBinding(HostBindingMode.Linked, Guid.Empty, L.EndpointA)), "identity of an endpoint"];
		yield return [L.Terminal(new HostBinding(HostBindingMode.None, Guid.Empty, L.EndpointA)), "identity of an endpoint"];
		yield return [TileContent.Of(TileKind.Hosts, HostBinding.Pinned(L.HostA, L.EndpointA)), "does not work on a host"];
		yield return [TileContent.Of(TileKind.Hosts, HostBinding.Linked), "does not work on a host"];
		yield return [TileContent.Of(TileKind.Empty, HostBinding.Pinned(L.HostA)), "does not work on a host"];
		yield return [TileContent.Of(TileKind.Transfers, HostBinding.Linked), "does not work on a host"];
		yield return [TileContent.Of(TileKind.Hosts, HostBinding.None, "x"), "no place to start in"];
		yield return [TileContent.Of(TileKind.Empty, HostBinding.None, "x"), "no place to start in"];
		yield return [TileContent.Of(TileKind.Transfers, HostBinding.None, "x"), "no place to start in"];
		yield return [TileContent.Of(TileKind.RemoteDesktop, HostBinding.Linked, "x"), "no place to start in"];
		yield return [L.Files(string.Empty), "is empty"];
		yield return [L.Files(new string('a', TileLimits.MaxLocationLength + 1)), "longer than"];
		yield return [L.Files("a\nb"), "control character"];
		yield return [L.Files("a\0b"), "control character"];
		yield return [L.Files("a\u007Fb"), "control character"];
		yield return [L.Files("a\u0085b"), "control character"];
		yield return [L.Files("a\tb"), "control character"];
		yield return [L.Files("a\uD800b"), "not valid Unicode"];
		yield return [L.Files("a\uDC00b"), "not valid Unicode"];
		yield return [L.Files("\uD83D"), "not valid Unicode"];
		yield return [L.Files("\uDE00\uD83D"), "not valid Unicode"];
		yield return [L.Files("a\uD83D\uD83Db"), "not valid Unicode"];
		yield return [L.Files("ftp://user:secret@host/pub"), "password written in it"];
		yield return [L.Files("FTP://User:Secret@Host/"), "password written in it"];
		yield return [L.Files("sftp://root:hunter2@10.0.0.1:22/etc"), "password written in it"];
		yield return [L.Files("ftp://user:p@ss@host/"), "password written in it"];
		yield return [L.Files("ftp://a@b:c@host/"), "password written in it"];
		yield return [L.Files("ftp://user:%73ecret@host/"), "password written in it"];
		yield return [L.Files("ftp://:secret@host/"), "password written in it"];
		yield return [L.Files("ftp://user::@host/"), "password written in it"];
		yield return [L.Files("a://u:p@h"), "password written in it"];
		yield return [L.Files("a1://u:p@h"), "password written in it"];
		yield return [L.Files("a+b://u:p@h"), "password written in it"];
		yield return [L.Files("a-b://u:p@h"), "password written in it"];
		yield return [L.Files("a.b://u:p@h"), "password written in it"];
		yield return [L.Files("svn+ssh://user:secret@host/path"), "password written in it"];
		yield return [L.Files("ftp://user:secret@host"), "password written in it"];
		yield return [L.Files("ftp://user:secret@host/dir/x://y"), "password written in it"];
		yield return [L.Files("https://user:secret@host?x=1"), "password written in it"];
		yield return [L.Files("https://user:secret@host#frag"), "password written in it"];
		yield return [L.Files("https://user:secret@host\\path"), "password written in it"];
		yield return [L.Terminal(HostBinding.Linked, "ssh://deploy:hunter2@host/var/log"), "password written in it"];
		yield return [L.Sql(HostBinding.Linked, "postgres://app:hunter2@db/orders"), "password written in it"];
	}

	[TestMethod]
	[DynamicData(nameof(InvalidContents))]
	public void A_content_that_a_layout_cannot_hold_says_why(TileContent content, string expected)
	{
		string? problem = content.FindProblem();

		Assert.IsNotNull(problem);
		StringAssert.Contains(problem, expected);
	}

	[TestMethod]
	public void A_problem_never_quotes_the_place_that_was_refused()
	{
		const string Secret = "C:\\Users\\hunter2\\\u0007";
		string? problem = L.Files(Secret).FindProblem();

		Assert.IsNotNull(problem);
		Assert.IsFalse(problem.Contains("hunter2", StringComparison.Ordinal), problem);
	}

	[TestMethod]
	public void A_problem_never_quotes_the_password_that_was_refused()
	{
		string? problem = L.Files("sftp://deploy:hunter2@host/srv").FindProblem();

		Assert.IsNotNull(problem);
		Assert.IsFalse(problem.Contains("hunter2", StringComparison.Ordinal), problem);
		Assert.IsFalse(problem.Contains("deploy", StringComparison.Ordinal), problem);
	}

	[TestMethod]
	[DataRow(TileKind.Files, TileKind.Terminal, true)]
	[DataRow(TileKind.Terminal, TileKind.Sql, true)]
	[DataRow(TileKind.Sql, TileKind.RemoteDesktop, true)]
	[DataRow(TileKind.Terminal, TileKind.Files, true)]
	[DataRow(TileKind.Terminal, TileKind.Hosts, false)]
	[DataRow(TileKind.Sql, TileKind.Transfers, false)]
	[DataRow(TileKind.Files, TileKind.Empty, false)]
	public void Another_tool_keeps_the_host_when_it_can_use_one_and_drops_the_place(TileKind from, TileKind to, bool hostKept)
	{
		TileContent content = TileContent.Of(from, HostBinding.Pinned(L.HostA), TileKinds.Of(from).UsesLocation ? "somewhere" : null);

		TileContent changed = content.WithKind(to);

		Assert.AreEqual(to, changed.Kind);
		Assert.AreEqual(hostKept ? HostBinding.Pinned(L.HostA) : HostBinding.None, changed.Host);
		Assert.IsNull(changed.Location, "A folder is not a database.");
		Assert.IsNull(changed.FindProblem());
	}

	[TestMethod]
	[DataRow(TileKind.Sql, TileKind.Terminal)]
	[DataRow(TileKind.Terminal, TileKind.Files)]
	[DataRow(TileKind.RemoteDesktop, TileKind.Sql)]
	public void Another_tool_keeps_the_profile_of_a_pinned_host_and_never_the_endpoint(TileKind from, TileKind to)
	{
		TileContent content = TileContent.Of(from, HostBinding.Pinned(L.HostA, L.EndpointA));

		TileContent changed = content.WithKind(to);

		Assert.AreEqual(HostBinding.Pinned(L.HostA), changed.Host, "An endpoint serves one tool.");
		Assert.IsNull(changed.FindProblem());
	}

	[TestMethod]
	public void A_linked_host_stays_linked_in_another_tool_that_uses_a_host()
		=> Assert.AreEqual(HostBinding.Linked, L.Terminal(HostBinding.Linked).WithKind(TileKind.Sql).Host);

	[TestMethod]
	public void A_tool_that_does_not_exist_is_a_content_that_a_layout_refuses_and_not_a_fault()
	{
		TileContent changed = L.Terminal(HostBinding.Linked).WithKind((TileKind)42);

		Assert.AreEqual((TileKind)42, changed.Kind);
		Assert.AreEqual(HostBinding.None, changed.Host);
		Assert.IsNotNull(changed.FindProblem());
	}
}
