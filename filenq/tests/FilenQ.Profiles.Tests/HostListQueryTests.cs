// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Collections.Immutable;
using FilenQ.Profiles.Endpoints;

namespace FilenQ.Profiles.Tests;

[TestClass]
public sealed class HostListQueryTests
{
	private static ImmutableArray<HostProfile> Sample()
		=> [
			Samples.Profile(1, "web-2") with { Address = "web2.example.test", Labels = ["eu", "prod"] },
			// Its address sorts after the others, so a list ordered by address is not mistaken for one ordered by name.
			Samples.Profile(2, "Database") with { Address = "zz-db.example.test", Labels = ["us"] },
			Samples.Profile(3, "web-1") with { Address = "web1.example.test", Labels = ["us", "prod"] },
			Samples.Profile(4, "backup") with { Address = "10.1.2.3" },
		];

	private static string[] Names(HostListPage page)
		=> [.. page.Shown.Select(profile => profile.Name)];

	// ---- Select ----

	[TestMethod]
	public void Select_orders_by_name_ignoring_case_and_counts_everything()
	{
		HostListPage page = HostListQuery.Select(Sample(), filter: null, maxRows: 100);

		CollectionAssert.AreEqual(new[] { "backup", "Database", "web-1", "web-2" }, Names(page));
		Assert.AreEqual(4, page.Matched);
		Assert.AreEqual(4, page.Total);
		Assert.IsFalse(page.IsCut);
	}

	[TestMethod]
	[DataRow("")]
	[DataRow("   ")]
	[DataRow("\t \n")]
	public void A_blank_filter_matches_every_host(string filter)
	{
		HostListPage page = HostListQuery.Select(Sample(), filter, maxRows: 100);

		Assert.AreEqual(4, page.Matched);
		Assert.HasCount(4, page.Shown);
	}

	[TestMethod]
	[DataRow("WEB", new[] { "web-1", "web-2" }, DisplayName = "name, ignoring case")]
	[DataRow("web2.example", new[] { "web-2" }, DisplayName = "address")]
	[DataRow("10.1.2", new[] { "backup" }, DisplayName = "address that is an IP literal")]
	[DataRow("prod", new[] { "web-1", "web-2" }, DisplayName = "label")]
	[DataRow("EU", new[] { "web-2" }, DisplayName = "label, ignoring case")]
	[DataRow("  data  ", new[] { "Database" }, DisplayName = "spaces around the filter are ignored")]
	[DataRow("nothing-like-this", new string[0], DisplayName = "no match")]
	public void The_filter_looks_in_name_address_and_labels(string filter, string[] expectedNames)
	{
		HostListPage page = HostListQuery.Select(Sample(), filter, maxRows: 100);

		CollectionAssert.AreEqual(expectedNames, Names(page));
		Assert.AreEqual(expectedNames.Length, page.Matched);
		Assert.AreEqual(4, page.Total, "the total does not depend on the filter");
	}

	[TestMethod]
	[DataRow("web prod", new[] { "web-1", "web-2" }, DisplayName = "name and label")]
	[DataRow("prod   eu", new[] { "web-2" }, DisplayName = "two labels, any amount of space between")]
	[DataRow("web us", new[] { "web-1" }, DisplayName = "name and a label of one host only")]
	[DataRow("web db", new string[0], DisplayName = "every term has to be found")]
	public void Every_term_of_the_filter_has_to_be_found(string filter, string[] expectedNames)
	{
		HostListPage page = HostListQuery.Select(Sample(), filter, maxRows: 100);

		CollectionAssert.AreEqual(expectedNames, Names(page));
	}

	[TestMethod]
	public void Select_cuts_to_the_rows_asked_for_and_still_reports_how_many_match()
	{
		ImmutableArray<HostProfile> many = [.. Enumerable.Range(1, 25).Select(number => Samples.Profile(number, $"host-{number:00}"))];

		HostListPage page = HostListQuery.Select(many, filter: "host-1", maxRows: 5);

		// host-01 .. host-25: "host-1" matches host-10 .. host-19, which are ten.
		Assert.AreEqual(10, page.Matched);
		Assert.AreEqual(25, page.Total);
		CollectionAssert.AreEqual(new[] { "host-10", "host-11", "host-12", "host-13", "host-14" }, Names(page), "the first matches in name order");
		Assert.IsTrue(page.IsCut);
	}

	[TestMethod]
	public void Select_with_exactly_as_many_matches_as_rows_is_not_cut()
	{
		HostListPage page = HostListQuery.Select(Sample(), filter: "prod", maxRows: 2);

		Assert.HasCount(2, page.Shown);
		Assert.AreEqual(2, page.Matched);
		Assert.IsFalse(page.IsCut);
	}

	[TestMethod]
	public void Select_of_no_profiles_is_empty_and_does_not_fail_on_a_default_array()
	{
		HostListPage fromDefault = HostListQuery.Select(default, filter: "x", maxRows: 10);
		HostListPage fromEmpty = HostListQuery.Select([], filter: null, maxRows: 10);

		foreach (HostListPage page in new[] { fromDefault, fromEmpty })
		{
			Assert.IsEmpty(page.Shown);
			Assert.AreEqual(0, page.Matched);
			Assert.AreEqual(0, page.Total);
			Assert.IsFalse(page.IsCut);
		}
	}

	[TestMethod]
	public void A_profile_whose_labels_are_a_default_array_can_still_be_filtered()
	{
		// An array that was never assigned is the default value of the type, and it throws when it is enumerated.
		ImmutableArray<HostProfile> profiles = [Samples.Profile(1, "alpha") with { Labels = default }];

		Assert.AreEqual(1, HostListQuery.Select(profiles, "alpha", 10).Matched);
		Assert.AreEqual(0, HostListQuery.Select(profiles, "prod", 10).Matched);
	}

	[TestMethod]
	[DataRow(0)]
	[DataRow(-1)]
	public void Select_refuses_a_row_limit_that_would_show_nothing(int maxRows)
		=> Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => HostListQuery.Select(Sample(), null, maxRows));

	[TestMethod]
	public void Select_handles_the_largest_store_without_trouble()
	{
		// ProfileLimits.MaxProfiles is the most a store holds; the filter must be linear in it and the result bounded.
		ImmutableArray<HostProfile> all = [.. Enumerable.Range(1, ProfileLimits.MaxProfiles).Select(number => Samples.Profile(number, $"server-{number:00000}") with { Labels = ["bulk"] })];

		HostListPage page = HostListQuery.Select(all, "server-0 bulk", maxRows: 500);

		Assert.AreEqual(ProfileLimits.MaxProfiles, page.Total);
		Assert.HasCount(500, page.Shown);
		Assert.AreEqual("server-00001", page.Shown[0].Name);
		Assert.IsTrue(page.IsCut);
	}

	// ---- DescribeDetails ----

	[TestMethod]
	public void Details_list_the_kind_and_port_of_each_connection_then_the_labels()
	{
		HostProfile profile = Samples.Full(1);

		string details = HostListQuery.DescribeDetails(profile, noConnectionsText: "none");

		Assert.AreEqual($"ssh {profile.Endpoints[0].Port} \u00B7 rdp {profile.Endpoints[1].Port} \u00B7 postgresql {profile.Endpoints[2].Port} \u00B7 sqlserver {profile.Endpoints[3].Port} \u00B7 ftp {profile.Endpoints[4].Port} \u00B7 tunnel {profile.Endpoints[5].Port} \u00B7 web, eu", details);
	}

	[TestMethod]
	public void Details_say_so_when_a_host_has_no_connection()
	{
		HostProfile bare = Samples.Profile(1);
		HostProfile labelled = bare with { Labels = ["lab"] };

		Assert.AreEqual("none yet", HostListQuery.DescribeDetails(bare, "none yet"));
		Assert.AreEqual("none yet \u00B7 lab", HostListQuery.DescribeDetails(labelled, "none yet"));
	}

	[TestMethod]
	public void Details_count_the_connections_that_are_not_spelled_out()
	{
		HostProfile profile = Samples.Profile(1) with
		{
			Endpoints = [.. Enumerable.Range(1, 9).Select(number => Samples.Ssh(number) with { Port = 2200 + number })],
		};

		Assert.AreEqual("ssh 2201 \u00B7 ssh 2202 \u00B7 ssh 2203 \u00B7 +6", HostListQuery.DescribeDetails(profile, "none", maxEndpointsShown: 3));
		Assert.AreEqual("ssh 2201 \u00B7 ssh 2202 \u00B7 ssh 2203 \u00B7 ssh 2204 \u00B7 ssh 2205 \u00B7 ssh 2206 \u00B7 +3", HostListQuery.DescribeDetails(profile, "none"), "six are spelled out by default");
	}

	[TestMethod]
	public void Details_do_not_count_when_every_connection_is_spelled_out()
	{
		HostProfile profile = Samples.Profile(1) with
		{
			Endpoints = [.. Enumerable.Range(1, 3).Select(number => Samples.Ssh(number) with { Port = 2200 + number })],
		};

		Assert.AreEqual("ssh 2201 \u00B7 ssh 2202 \u00B7 ssh 2203", HostListQuery.DescribeDetails(profile, "none", maxEndpointsShown: 3), "exactly as many as may be shown: nothing is left to count");
		Assert.AreEqual("+3", HostListQuery.DescribeDetails(profile, "none", maxEndpointsShown: 0), "none spelled out: all are counted, and the host is not said to have no connection");
	}

	[TestMethod]
	public void Details_do_not_fail_on_arrays_that_were_never_assigned()
	{
		HostProfile profile = Samples.Profile(1) with { Endpoints = default, Labels = default };

		Assert.AreEqual("none", HostListQuery.DescribeDetails(profile, "none"));
	}

	[TestMethod]
	public void Details_check_their_arguments()
	{
		Assert.ThrowsExactly<ArgumentNullException>(() => HostListQuery.DescribeDetails(null!, "none"));
		Assert.ThrowsExactly<ArgumentNullException>(() => HostListQuery.DescribeDetails(Samples.Profile(1), null!));
		Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => HostListQuery.DescribeDetails(Samples.Profile(1), "none", maxEndpointsShown: -1));
	}
}
