// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.NetworkTools.Workbench;

namespace FilenQ.NetworkTools.Tests;

/// <summary>What the boxes of the TCP tool turn into, and what is refused with a sentence.</summary>
[TestClass]
public sealed class TcpFormTests
{
	private static TcpToolRequest Build(TcpForm form)
	{
		Assert.IsTrue(form.TryBuild(out TcpToolRequest? request, out string? problem), problem);

		return request;
	}

	private static string Refused(TcpForm form)
	{
		Assert.IsFalse(form.TryBuild(out TcpToolRequest? request, out string? problem));
		Assert.IsNull(request);
		Assert.IsFalse(string.IsNullOrWhiteSpace(problem));

		return problem;
	}

	[TestMethod]
	public void A_target_with_its_port_and_empty_boxes_is_the_default_check()
	{
		TcpToolRequest request = Build(new TcpForm("example.com:22"));

		Assert.AreEqual("example.com:22", request.Target.ToString());
		Assert.AreEqual(TimeSpan.FromSeconds(5), request.Options.ConnectTimeout);
		Assert.AreEqual(TimeSpan.FromSeconds(30), request.Options.TotalTimeout);
		Assert.IsFalse(request.Options.ReadBanner);
	}

	[TestMethod]
	public void What_was_typed_around_the_target_and_the_seconds_is_trimmed()
	{
		TcpToolRequest request = Build(new TcpForm("  example.com:22\t", " 7 "));

		Assert.AreEqual("example.com:22", request.Target.ToString());
		Assert.AreEqual(TimeSpan.FromSeconds(7), request.Options.ConnectTimeout);
	}

	[TestMethod]
	public void An_address_of_version_6_in_brackets_is_a_target()
		=> Assert.AreEqual("[2001:db8::10]:22", Build(new TcpForm("[2001:db8::10]:22")).Target.ToString());

	[TestMethod]
	[DataRow("1", 30)]
	[DataRow("5", 30)]
	[DataRow("7", 30)]
	[DataRow("8", 32)]
	[DataRow("10", 40)]
	[DataRow("30", 120)]
	[DataRow("60", 120)]
	public void The_whole_check_may_take_four_connections_but_at_least_thirty_seconds_and_at_most_two_minutes(string seconds, int total)
	{
		TcpToolRequest request = Build(new TcpForm("example.com:22", seconds));

		Assert.AreEqual(TimeSpan.FromSeconds(int.Parse(seconds, System.Globalization.CultureInfo.InvariantCulture)), request.Options.ConnectTimeout);
		Assert.AreEqual(TimeSpan.FromSeconds(total), request.Options.TotalTimeout);
	}

	[TestMethod]
	public void The_banner_is_read_when_the_box_is_ticked()
		=> Assert.IsTrue(Build(new TcpForm("example.com:22", ReadBanner: true)).Options.ReadBanner);

	[TestMethod]
	public void An_empty_target_asks_for_the_host_and_the_port()
		=> Assert.AreEqual("Type the host and the port, as in example.com:22.", Refused(new TcpForm("  ")));

	[TestMethod]
	public void A_target_without_a_port_asks_for_it_and_does_not_guess()
		=> Assert.AreEqual("Add the port, as in example.com:22.", Refused(new TcpForm("example.com")));

	[TestMethod]
	[DataRow("example.com:0")]
	[DataRow("example.com:65536")]
	[DataRow("example.com:port")]
	[DataRow("bad host:22")]
	[DataRow("http://example.com:22")]
	public void A_text_that_is_not_a_host_with_a_port_is_refused_and_shown_back(string text)
		=> Assert.AreEqual($"\"{text}\" is not a host name or an address with a port. Write it in full, as in example.com:22.", Refused(new TcpForm(text)));

	[TestMethod]
	public void A_control_character_in_a_refused_text_is_not_shown_back_as_it_is()
	{
		string problem = Refused(new TcpForm("ex\u0007ample:22\u001b[31m"));

		Assert.IsFalse(problem.Any(static c => char.IsControl(c)));
		Assert.Contains("ex?ample", problem);
	}

	[TestMethod]
	public void A_long_refused_text_is_cut_before_it_is_shown_back()
		=> Assert.IsLessThan(220, Refused(new TcpForm(new string('x', 5000) + ":22 ")).Length);

	[TestMethod]
	[DataRow("0")]
	[DataRow("61")]
	[DataRow("-1")]
	[DataRow("+5")]
	[DataRow("1.5")]
	[DataRow("five")]
	[DataRow("99999999999")]
	public void A_time_that_is_not_a_whole_number_from_one_to_sixty_is_refused(string seconds)
		=> Assert.AreEqual("The time to connect must be a whole number from 1 to 60.", Refused(new TcpForm("example.com:22", seconds)));

	[TestMethod]
	public void The_target_is_read_before_the_seconds()
		=> Assert.AreEqual("Add the port, as in example.com:22.", Refused(new TcpForm("example.com", "0")));
}
