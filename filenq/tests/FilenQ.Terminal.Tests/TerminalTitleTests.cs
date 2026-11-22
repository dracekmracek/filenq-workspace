// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Terminal.Tests;

[TestClass]
public sealed class TerminalTitleTests
{
	[TestMethod]
	public void The_usual_port_is_left_out()
		=> Assert.AreEqual("root@example.org", TerminalTitle.Format("root", "example.org", 22));

	[TestMethod]
	public void Another_port_follows_the_host()
		=> Assert.AreEqual("anna@192.0.2.7:2222", TerminalTitle.Format("anna", "192.0.2.7", 2222));

	[TestMethod]
	public void An_IPv6_address_is_in_brackets_so_that_its_colons_are_not_taken_for_a_port()
	{
		Assert.AreEqual("anna@[2001:db8::1]", TerminalTitle.Format("anna", "2001:db8::1", 22));
		Assert.AreEqual("anna@[2001:db8::1]:2200", TerminalTitle.Format("anna", "2001:db8::1", 2200));
	}

	[TestMethod]
	public void An_IPv6_address_that_is_in_brackets_already_is_not_put_in_brackets_twice()
		=> Assert.AreEqual("anna@[::1]:2200", TerminalTitle.Format("anna", "[::1]", 2200));
}
