// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Profiles;

namespace FilenQ.Databases.Tests;

/// <summary>What a person has to do before a connection may change data: a click for most hosts, the name of the host for a production host.</summary>
[TestClass]
public sealed class SqlWritePolicyTests
{
	[TestMethod]
	[DataRow(HostEnvironment.Unspecified)]
	[DataRow(HostEnvironment.Development)]
	[DataRow(HostEnvironment.Test)]
	public void A_host_that_is_not_production_asks_for_a_click(HostEnvironment environment)
	{
		(HostProfile profile, _) = SqlTestHosts.Make(environment);

		SqlWriteQuestion question = SqlWritePolicy.Question(profile);

		Assert.AreEqual(SqlWriteQuestionKind.Confirm, question.Kind);
		Assert.AreEqual(SqlTestHosts.ProfileName, question.ProfileName);
		Assert.AreEqual(environment, question.Environment);
	}

	[TestMethod]
	public void A_production_host_asks_for_its_name()
	{
		(HostProfile profile, _) = SqlTestHosts.Make(HostEnvironment.Production);

		SqlWriteQuestion question = SqlWritePolicy.Question(profile);

		Assert.AreEqual(SqlWriteQuestionKind.TypeName, question.Kind);
		Assert.AreEqual(SqlTestHosts.ProfileName, question.ProfileName);
		Assert.AreEqual(HostEnvironment.Production, question.Environment);
	}

	[TestMethod]
	public void The_name_that_is_asked_for_is_the_name_without_the_white_space_around_it()
	{
		(HostProfile profile, _) = SqlTestHosts.Make(HostEnvironment.Production, "  billing db \t");

		Assert.AreEqual("billing db", SqlWritePolicy.Question(profile).ProfileName);
	}

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow("no")]
	[DataRow("anything at all")]
	public void Any_answer_to_a_click_is_the_click_and_makes_a_consent_for_that_profile(string? typed)
	{
		(HostProfile profile, _) = SqlTestHosts.Make(HostEnvironment.Development);

		Assert.IsTrue(SqlWritePolicy.TryConsent(profile, typed, out SqlWriteConsent? consent));
		Assert.AreEqual(profile.Id, consent.ProfileId);
	}

	[TestMethod]
	public void The_name_of_a_production_host_typed_exactly_is_the_consent()
	{
		(HostProfile profile, _) = SqlTestHosts.Make(HostEnvironment.Production);

		Assert.IsTrue(SqlWritePolicy.TryConsent(profile, SqlTestHosts.ProfileName, out SqlWriteConsent? consent));
		Assert.AreEqual(profile.Id, consent.ProfileId);
	}

	[TestMethod]
	[DataRow(" reports-db")]
	[DataRow("reports-db ")]
	[DataRow("\treports-db\r\n")]
	public void White_space_around_the_name_that_was_typed_is_not_counted(string typed)
	{
		(HostProfile profile, _) = SqlTestHosts.Make(HostEnvironment.Production);

		Assert.IsTrue(SqlWritePolicy.TryConsent(profile, typed, out _));
	}

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow("   ")]
	[DataRow("REPORTS-DB")]
	[DataRow("Reports-Db")]
	[DataRow("reports")]
	[DataRow("reports-db-2")]
	[DataRow("reports db")]
	[DataRow("re ports-db")]
	[DataRow("yes")]
	[DataRow("reports-db\u200B")]
	[DataRow("reports\u2011db")]
	public void Anything_but_the_name_of_a_production_host_is_refused_and_makes_no_consent(string? typed)
	{
		(HostProfile profile, _) = SqlTestHosts.Make(HostEnvironment.Production);

		Assert.IsFalse(SqlWritePolicy.TryConsent(profile, typed, out SqlWriteConsent? consent));
		Assert.IsNull(consent);
	}

	[TestMethod]
	[DataRow("")]
	[DataRow("  ")]
	public void A_production_host_whose_name_is_nothing_cannot_be_agreed_to_by_typing_nothing(string name)
	{
		(HostProfile profile, _) = SqlTestHosts.Make(HostEnvironment.Production, name);

		Assert.IsFalse(SqlWritePolicy.TryConsent(profile, string.Empty, out SqlWriteConsent? consent));
		Assert.IsNull(consent);
		Assert.IsFalse(SqlWritePolicy.TryConsent(profile, name, out _));
		Assert.IsFalse(SqlWritePolicy.TryConsent(profile, null, out _));
	}

	[TestMethod]
	public void A_consent_is_for_the_profile_it_was_made_for_and_for_no_other()
	{
		(HostProfile one, _) = SqlTestHosts.Make(HostEnvironment.Development);
		(HostProfile other, _) = SqlTestHosts.Make(HostEnvironment.Development);

		Assert.IsTrue(SqlWritePolicy.TryConsent(one, null, out SqlWriteConsent? consent));
		Assert.AreEqual(one.Id, consent.ProfileId);
		Assert.AreNotEqual(other.Id, consent.ProfileId);
	}

	[TestMethod]
	public void A_consent_cannot_be_made_in_any_other_way()
	{
		Assert.IsEmpty(typeof(SqlWriteConsent).GetConstructors(), "no public constructor");
		Assert.IsTrue(typeof(SqlWriteConsent).IsSealed);
	}

	[TestMethod]
	public void A_profile_is_required()
	{
		_ = Assert.Throws<ArgumentNullException>(() => SqlWritePolicy.Question(null!));
		_ = Assert.Throws<ArgumentNullException>(() => SqlWritePolicy.TryConsent(null!, null, out _));
	}
}
