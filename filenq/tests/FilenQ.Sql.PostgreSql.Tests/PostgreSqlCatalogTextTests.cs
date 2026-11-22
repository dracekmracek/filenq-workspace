// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Sql.PostgreSql.Tests;

/// <summary>The parts of a catalog request that are text and letters of the catalog, and need no server. The requests themselves are in <see cref="PostgreSqlCatalogTests"/>.</summary>
[TestClass]
public sealed class PostgreSqlCatalogTextTests
{
	[TestMethod]
	[DataRow("", "")]
	[DataRow("abc", "abc")]
	[DataRow("a%b", "a!%b")]
	[DataRow("a_b", "a!_b")]
	[DataRow("a!b", "a!!b")]
	[DataRow("%_!", "!%!_!!")]
	[DataRow("100%", "100!%")]
	[DataRow("a\\b", "a\\b")]
	[DataRow("it's", "it's")]
	[DataRow("\u011b%", "\u011b!%")]
	public void A_filter_has_its_wildcards_and_its_escape_character_escaped_and_nothing_else(string text, string expected)
		=> Assert.AreEqual(expected, PostgreSqlSession.EscapeFilter(text));

	[TestMethod]
	public void A_text_of_the_bound_is_kept_and_a_longer_one_is_cut_and_marked()
	{
		string exact = new('a', PostgreSqlCatalogLimits.MaxTextLength);

		Assert.AreEqual(string.Empty, PostgreSqlSession.Cut(string.Empty));
		Assert.AreEqual("short", PostgreSqlSession.Cut("short"));
		Assert.AreEqual(exact, PostgreSqlSession.Cut(exact));
		Assert.AreEqual(exact + "\u2026", PostgreSqlSession.Cut(exact + "b"));
		Assert.AreEqual(exact + "\u2026", PostgreSqlSession.Cut(exact + new string('c', 5_000)));
	}

	[TestMethod]
	[DataRow("r", PostgreSqlRelationKind.Table)]
	[DataRow("p", PostgreSqlRelationKind.PartitionedTable)]
	[DataRow("f", PostgreSqlRelationKind.ForeignTable)]
	[DataRow("v", PostgreSqlRelationKind.View)]
	[DataRow("m", PostgreSqlRelationKind.MaterializedView)]
	[DataRow("S", PostgreSqlRelationKind.Sequence)]
	public void The_letters_of_relkind_name_the_kinds_of_relation(string relkind, PostgreSqlRelationKind expected)
		=> Assert.AreEqual(expected, PostgreSqlSession.RelationKindOf(relkind));

	[TestMethod]
	[DataRow(PostgreSqlRelationKind.Table, true)]
	[DataRow(PostgreSqlRelationKind.PartitionedTable, true)]
	[DataRow(PostgreSqlRelationKind.ForeignTable, true)]
	[DataRow(PostgreSqlRelationKind.View, true)]
	[DataRow(PostgreSqlRelationKind.MaterializedView, true)]
	[DataRow(PostgreSqlRelationKind.Sequence, false)]
	public void Every_kind_of_relation_that_has_rows_can_be_browsed_and_a_sequence_cannot(PostgreSqlRelationKind kind, bool expected)
		=> Assert.AreEqual(expected, new PostgreSqlRelationInfo("s", "r", kind, "owner", null, false, null).CanBrowse);

	[TestMethod]
	[DataRow("i")]
	[DataRow("c")]
	[DataRow("t")]
	[DataRow("s")]
	[DataRow("")]
	public void A_kind_of_relation_that_the_query_does_not_ask_for_is_an_error_and_not_taken_for_a_sequence(string relkind)
		=> _ = Assert.Throws<InvalidOperationException>(() => _ = PostgreSqlSession.RelationKindOf(relkind));

	[TestMethod]
	[DataRow("", PostgreSqlIdentityKind.None)]
	[DataRow("a", PostgreSqlIdentityKind.Always)]
	[DataRow("d", PostgreSqlIdentityKind.ByDefault)]
	[DataRow("x", PostgreSqlIdentityKind.None)]
	public void The_letters_of_attidentity_name_the_kinds_of_identity(string attidentity, PostgreSqlIdentityKind expected)
		=> Assert.AreEqual(expected, PostgreSqlSession.IdentityOf(attidentity));

	[TestMethod]
	[DataRow("p", PostgreSqlConstraintKind.PrimaryKey)]
	[DataRow("f", PostgreSqlConstraintKind.ForeignKey)]
	[DataRow("u", PostgreSqlConstraintKind.Unique)]
	[DataRow("c", PostgreSqlConstraintKind.Check)]
	[DataRow("x", PostgreSqlConstraintKind.Exclusion)]
	[DataRow("n", PostgreSqlConstraintKind.NotNull)]
	[DataRow("t", PostgreSqlConstraintKind.Other)]
	[DataRow("z", PostgreSqlConstraintKind.Other)]
	[DataRow("", PostgreSqlConstraintKind.Other)]
	public void The_letters_of_contype_name_the_kinds_of_constraint(string contype, PostgreSqlConstraintKind expected)
		=> Assert.AreEqual(expected, PostgreSqlSession.ConstraintKindOf(contype));
}
