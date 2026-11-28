// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using FilenQ.NetworkTools.Dns;
using FilenQ.NetworkTools.Workbench;

namespace FilenQ.NetworkTools.Tests;

/// <summary>What the boxes of the DNS tool turn into, and what is refused with a sentence.</summary>
[TestClass]
public sealed class DnsFormTests
{
	private static DnsToolRequest Build(DnsForm form)
	{
		Assert.IsTrue(form.TryBuild(out DnsToolRequest? request, out string? problem), problem);

		return request;
	}

	private static string Refused(DnsForm form)
	{
		Assert.IsFalse(form.TryBuild(out DnsToolRequest? request, out string? problem));
		Assert.IsNull(request);
		Assert.IsFalse(string.IsNullOrWhiteSpace(problem));

		return problem;
	}

	[TestMethod]
	public void A_name_alone_asks_for_its_addresses_of_version_4_of_the_servers_of_this_computer()
	{
		DnsToolRequest request = Build(new DnsForm("example.com"));

		Assert.AreEqual("example.com. A", request.Question.ToString());
		Assert.IsNull(request.Options.Server);
		Assert.AreEqual(DnsTransportMode.UdpThenTcp, request.Options.Mode);
		Assert.IsTrue(request.Options.RecursionDesired);
		Assert.IsFalse(request.Options.DnssecOk);
	}

	[TestMethod]
	[DataRow("mx", "MX")]
	[DataRow(" TXT ", "TXT")]
	[DataRow("aaaa", "AAAA")]
	[DataRow("CAA", "CAA")]
	public void A_type_is_read_without_regard_to_case(string typed, string expected)
		=> Assert.AreEqual($"example.com. {expected}", Build(new DnsForm("example.com", typed)).Question.ToString());

	[TestMethod]
	[DataRow("")]
	[DataRow("   ")]
	[DataRow("\t")]
	public void A_type_of_nothing_or_of_spaces_is_the_default_type(string typed)
		=> Assert.AreEqual("example.com. A", Build(new DnsForm("example.com", typed)).Question.ToString());

	[TestMethod]
	[DataRow("TYPE99", "TYPE99")]
	[DataRow("type4660", "TYPE4660")]
	[DataRow("TYPE65", "HTTPS")]
	public void A_type_that_is_written_as_a_number_is_a_type_and_is_shown_by_its_name_when_it_has_one(string typed, string expected)
		=> Assert.AreEqual($"example.com. {expected}", Build(new DnsForm("example.com", typed)).Question.ToString());

	[TestMethod]
	[DataRow("WEBSITE")]
	[DataRow("TYPE0")]
	[DataRow("TYPE")]
	[DataRow("TYPE65536")]
	[DataRow("TYPE-1")]
	[DataRow("TYPE 1")]
	[DataRow("65")]
	public void A_type_that_is_none_is_refused_with_the_list_of_the_usual_ones(string typed)
		=> Assert.AreEqual("The type must be a name such as A, AAAA, MX, TXT, NS, CNAME, SOA, SRV, PTR or CAA, or TYPE and a number.", Refused(new DnsForm("example.com", typed)));

	[TestMethod]
	[DataRow("TYPE41")]
	[DataRow("TYPE249")]
	[DataRow("TYPE252")]
	[DataRow("TYPE65535")]
	public void A_type_that_cannot_be_asked_is_refused_with_the_sentence_of_the_tool(string typed)
	{
		Assert.IsTrue(DnsRecordTypes.TryParse(typed, out DnsRecordType type));
		Assert.IsFalse(DnsRecordTypes.CanBeAsked(type, out string? reason));
		Assert.AreEqual(reason, Refused(new DnsForm("example.com", typed)));
	}

	[TestMethod]
	public void A_name_is_trimmed()
		=> Assert.AreEqual("example.com. A", Build(new DnsForm("  example.com\t")).Question.ToString());

	[TestMethod]
	public void An_empty_name_asks_for_one()
		=> Assert.AreEqual("Type a name, such as example.com, or an address to find its name.", Refused(new DnsForm(" ")));

	[TestMethod]
	[DataRow("bad..name")]
	[DataRow("bad name.example")]
	public void A_name_that_is_not_a_name_is_refused_with_the_sentence_of_the_tool(string name)
	{
		Assert.IsFalse(DnsName.TryParse(name, out _, out string? expected));
		Assert.AreEqual(expected, Refused(new DnsForm(name)));
	}

	[TestMethod]
	public void An_address_of_version_4_is_looked_up_for_its_name_through_its_reverse_name()
	{
		DnsQuestion question = Build(new DnsForm("192.0.2.10")).Question;

		Assert.AreEqual("10.2.0.192.in-addr.arpa. PTR", question.ToString());
		Assert.AreEqual(DnsRecordType.PTR, question.Type);
	}

	[TestMethod]
	public void An_address_of_version_6_is_looked_up_the_same_way()
	{
		DnsQuestion question = Build(new DnsForm("2001:db8::10", "ptr")).Question;

		Assert.AreEqual(DnsRecordType.PTR, question.Type);
		Assert.EndsWith(".ip6.arpa. PTR", question.ToString());
	}

	[TestMethod]
	public void An_address_with_another_type_than_PTR_is_refused()
		=> Assert.AreEqual("An address is looked up for its name: leave the type empty or choose PTR.", Refused(new DnsForm("192.0.2.10", "A")));

	[TestMethod]
	public void A_server_that_is_an_address_is_asked_on_port_53()
		=> Assert.AreEqual(new IPEndPoint(IPAddress.Parse("1.1.1.1"), 53), Build(new DnsForm("example.com", Server: " 1.1.1.1 ")).Options.Server);

	[TestMethod]
	public void A_server_may_have_a_port_and_an_address_of_version_6_is_then_in_brackets()
	{
		Assert.AreEqual(new IPEndPoint(IPAddress.Parse("192.0.2.53"), 5353), Build(new DnsForm("example.com", Server: "192.0.2.53:5353")).Options.Server);
		Assert.AreEqual(new IPEndPoint(IPAddress.Parse("2001:4860:4860::8888"), 5353), Build(new DnsForm("example.com", Server: "[2001:4860:4860::8888]:5353")).Options.Server);
	}

	[TestMethod]
	[DataRow("dns.example.com")]
	[DataRow("1.1.1.1:0")]
	[DataRow("1.1.1.1:99999")]
	[DataRow("not a server")]
	public void A_server_that_is_not_an_address_with_a_port_is_refused(string server)
		=> Assert.AreEqual("The server must be an address with an optional port, such as 1.1.1.1 or [2001:4860:4860::8888]:53.", Refused(new DnsForm("example.com", Server: server)));

	[TestMethod]
	[DataRow("0.0.0.0")]
	[DataRow("255.255.255.255")]
	[DataRow("224.0.0.251")]
	[DataRow("::")]
	[DataRow("ff02::fb")]
	public void A_server_that_is_not_the_address_of_one_host_is_refused_with_the_sentence_of_the_tool(string server)
	{
		Assert.IsTrue(NetworkTarget.TryParse(server, DnsQueryOptions.DefaultPort, out NetworkTarget? target));
		Assert.IsFalse(DnsQueryOptions.IsAcceptableServer(new IPEndPoint(target.Address!, target.Port), out string? expected));
		Assert.AreEqual(expected, Refused(new DnsForm("example.com", Server: server)));
	}

	[TestMethod]
	public void A_choice_of_transport_that_is_none_of_the_known_ones_is_refused()
		=> Assert.AreEqual("Choose how to send the question.", Refused(new DnsForm("example.com", Mode: (DnsTransportMode)99)));

	[TestMethod]
	public void Every_choice_of_transport_that_exists_and_both_flags_are_passed_on()
	{
		foreach (DnsTransportMode mode in Enum.GetValues<DnsTransportMode>())
		{
			DnsToolRequest request = Build(new DnsForm("example.com", Mode: mode, RecursionDesired: false, DnssecOk: true));

			Assert.AreEqual(mode, request.Options.Mode);
			Assert.IsFalse(request.Options.RecursionDesired);
			Assert.IsTrue(request.Options.DnssecOk);
		}
	}

	[TestMethod]
	public void The_question_is_read_before_the_server_and_the_server_before_the_transport()
	{
		Assert.AreEqual("Type a name, such as example.com, or an address to find its name.", Refused(new DnsForm("", Server: "nonsense", Mode: (DnsTransportMode)99)));
		Assert.AreEqual("The server must be an address with an optional port, such as 1.1.1.1 or [2001:4860:4860::8888]:53.", Refused(new DnsForm("example.com", Server: "nonsense", Mode: (DnsTransportMode)99)));
	}
}
