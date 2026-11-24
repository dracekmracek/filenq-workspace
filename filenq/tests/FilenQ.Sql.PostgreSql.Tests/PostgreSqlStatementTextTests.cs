// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.TestSupport;

namespace FilenQ.Sql.PostgreSql.Tests;

/// <summary>
/// The question a window asks before it offers to export a result: is the text one statement. The answer must be the one that the session gives when it is handed the same text, and
/// the last test holds the two together against a real server.
/// </summary>
[TestClass]
public sealed class PostgreSqlStatementTextTests
{
	public TestContext TestContext { get; set; } = null!;

	private CancellationToken Token => TestContext.CancellationToken;

	[TestMethod]
	[DataRow("select 1")]
	[DataRow("select 1;")]
	[DataRow("  select 1  ;  ")]
	[DataRow("select 1 -- a comment after it")]
	[DataRow("/* a comment before it */ select 1")]
	[DataRow("select ';'")]
	[DataRow("select $$a;b$$")]
	[DataRow("select 1; -- nothing follows but this")]
	[DataRow("select 1;\n/* nor this */")]
	[DataRow("with t as (select 1 as n) select * from t")]
	public void One_statement_is_recognized_with_its_comments_quotes_and_semicolon(string sql)
		=> Assert.IsTrue(PostgreSqlStatementText.IsOneStatement(sql), sql);

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow(" \r\n\t ")]
	[DataRow(";")]
	[DataRow("-- only a comment")]
	[DataRow("/* only a comment */")]
	[DataRow("select 1; select 2")]
	[DataRow("select 1;; select 2")]
	[DataRow("select 1; /* a comment */ select 2")]
	[DataRow("select '\0'")]
	[DataRow("select 1;\0")]
	public void Nothing_text_with_a_nul_character_and_several_statements_are_not_one_statement(string? sql)
		=> Assert.IsFalse(PostgreSqlStatementText.IsOneStatement(sql), sql);

	[TestMethod]
	[Timeout(Integration.TimeoutMilliseconds)]
	public async Task A_text_is_called_one_statement_exactly_when_the_session_takes_it_to_stream()
	{
		PostgreSqlFixture pg = await SharedPostgreSql.GetAsync();
		await using PostgreSqlSession session = PostgreSqlSession.Create(PgTest.Options(pg));

		string?[] corpus =
		[
			"select 1",
			"select 1;",
			"  select 1  ;  ",
			"select 1 -- a comment after it",
			"/* a comment before it */ select 1",
			"select ';'",
			"select $$a;b$$",
			"select 1; -- nothing follows but this",
			"with t as (select 1 as n) select * from t",
			"select * from a_table_that_is_not_there",
			null,
			string.Empty,
			" \r\n\t ",
			";",
			"-- only a comment",
			"select 1; select 2",
			"select 1;; select 2",
			"select '\0'",
			"select 1;\0",
		];

		foreach (string? sql in corpus)
		{
			bool refused;

			try
			{
				await session.StreamStatementAsync(sql!, static (_, _) => Task.CompletedTask, cancellationToken: Token);
				refused = false;
			}
			catch (ArgumentException)
			{
				refused = true;
			}
			catch (PostgreSqlException)
			{
				// The text got to the server, which is where a statement that names nothing that exists fails.
				refused = false;
			}

			Assert.AreEqual(!refused, PostgreSqlStatementText.IsOneStatement(sql), $"the text {sql?.Replace("\0", "<NUL>", StringComparison.Ordinal) ?? "<null>"}");
		}
	}
}
