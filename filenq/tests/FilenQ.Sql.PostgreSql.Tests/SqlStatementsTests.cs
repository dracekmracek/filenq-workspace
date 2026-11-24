// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace FilenQ.Sql.PostgreSql.Tests;

/// <summary>
/// What a session that keeps a transaction believes about a request is read from the first words of its statements. These tests need no server: they are the cases where
/// reading only the start of a statement could be fooled, and the forms of every statement that starts, ends or changes a block.
/// </summary>
[TestClass]
public sealed class SqlStatementsTests
{
	[TestMethod]
	[DataRow("begin")]
	[DataRow("BEGIN;")]
	[DataRow("  \n\tBeGiN  ;")]
	[DataRow("begin work")]
	[DataRow("begin transaction isolation level serializable")]
	[DataRow("start transaction read only")]
	[DataRow("commit")]
	[DataRow("COMMIT WORK")]
	[DataRow("end")]
	[DataRow("rollback")]
	[DataRow("abort")]
	[DataRow("savepoint a")]
	[DataRow("release savepoint a")]
	[DataRow("release a")]
	[DataRow("rollback to savepoint a")]
	[DataRow("rollback to a")]
	[DataRow("commit and chain")]
	[DataRow("commit prepared 'x'")]
	[DataRow("prepare transaction 'x'")]
	[DataRow("set transaction isolation level serializable")]
	[DataRow("SET  TRANSACTION snapshot '00000003-0000001B-1'")]
	public void A_statement_that_starts_ends_or_changes_a_block_controls_the_transaction(string sql)
		=> Assert.IsTrue(SqlStatements.Scan(sql).ControlsTransaction, sql);

	[TestMethod]
	[DataRow("select 1; begin")]
	[DataRow("select 1;\nbegin;")]
	[DataRow("select 1; select 2; commit")]
	[DataRow("(select 1); commit")]
	[DataRow("select 1;;; savepoint s")]
	[DataRow("begin; select 1")]
	[DataRow("commit; select 1; select 2")]
	[DataRow("savepoint s; select 1")]
	public void Any_statement_of_a_request_can_control_the_transaction_not_only_the_first(string sql)
		=> Assert.IsTrue(SqlStatements.Scan(sql).ControlsTransaction, sql);

	[TestMethod]
	[DataRow("/* a comment */ begin")]
	[DataRow("-- a comment\nbegin")]
	[DataRow("-- a comment\r\nbegin")]
	[DataRow("/* a /* nested */ comment */ begin")]
	[DataRow("/* one */ /* two */ -- three\n commit")]
	[DataRow("select 1 /* ; */; begin")]
	[DataRow("-- a comment\rbegin")]
	[DataRow("/* a * b */ begin")]
	public void A_comment_before_a_statement_does_not_hide_it(string sql)
		=> Assert.IsTrue(SqlStatements.Scan(sql).ControlsTransaction, sql);

	[TestMethod]
	[DataRow("select a$$b; begin")]
	[DataRow("select 'it''s'; begin")]
	[DataRow("select \"a\"\"b\"; begin")]
	[DataRow("select E'it\\'s'; begin")]
	[DataRow("select 'a\\'; begin")]
	[DataRow("select $$ x $$; begin")]
	[DataRow("select $tag$ ; $tag$; begin")]
	[DataRow("select $1; begin")]
	[DataRow("select $$a$$ ; $$b$$ ; commit")]
	[DataRow("select 5 - 3; begin")]
	[DataRow("select 4 / 2; begin")]
	[DataRow("select \"a\\\"; begin")]
	[DataRow("date'a\\'; begin")]
	[DataRow("'a;b'; begin")]
	[DataRow("e'a\\'b'; begin")]
	[DataRow("select $1$; begin")]
	public void What_is_quoted_ends_where_the_server_ends_it_so_the_statement_after_it_is_seen(string sql)
		=> Assert.IsTrue(SqlStatements.Scan(sql).ControlsTransaction, sql);

	[TestMethod]
	[DataRow("select 1")]
	[DataRow("select 'begin'")]
	[DataRow("select 'a; begin; commit'")]
	[DataRow("select \"begin\"; select 2")]
	[DataRow("select \"a;begin\"")]
	[DataRow("select $$begin; commit$$")]
	[DataRow("select $tag$ begin; $tag$")]
	[DataRow("select $tag$ $$ begin; $$ $tag$")]
	[DataRow("do $$ begin perform 1; end $$")]
	[DataRow("create function f() returns int as $$ begin return 1; end; $$ language plpgsql")]
	[DataRow("select 1 -- begin")]
	[DataRow("select 1 -- ; begin")]
	[DataRow("select 1 /* ; begin */")]
	[DataRow("select 1 /* /* ; */ begin; */")]
	[DataRow("select E'a\\'; begin; --'")]
	[DataRow("select 'a\\'; select 2")]
	[DataRow("select 'unterminated; begin")]
	[DataRow("select \"unterminated; begin")]
	[DataRow("select $$unterminated; begin")]
	[DataRow("select 1 /* unterminated; begin")]
	[DataRow("insert into t values ('it''s'); select 2")]
	[DataRow("set search_path = x")]
	[DataRow("set local statement_timeout = 1")]
	[DataRow("set session characteristics as transaction read only")]
	[DataRow("prepare p as select 1")]
	[DataRow("explain select 1")]
	[DataRow("with x as (select 1) select * from x")]
	[DataRow("select startdate, endcol from t")]
	[DataRow("select 1; select 2; select 3")]
	[DataRow("_commit")]
	[DataRow("commit_x")]
	[DataRow("commit2")]
	[DataRow("\u00e9abort")]
	[DataRow("\u20acbegin")]
	[DataRow("set")]
	[DataRow("prepare;")]
	[DataRow("do $fn$ begin; commit; end $fn$")]
	public void Other_statements_do_not_control_the_transaction_whatever_their_text_says(string sql)
		=> Assert.IsFalse(SqlStatements.Scan(sql).ControlsTransaction, sql);

	[TestMethod]
	[DataRow("")]
	[DataRow("   \n\t ")]
	[DataRow(";")]
	[DataRow(" ; ;; ")]
	[DataRow("-- only a comment")]
	[DataRow("/* only a comment */")]
	public void A_request_without_a_statement_controls_nothing_and_leaves_nothing_behind(string sql)
	{
		SqlTransactionWords words = SqlStatements.Scan(sql);

		Assert.IsFalse(words.ControlsTransaction);
		Assert.IsNull(words.StateAfterSuccess);
	}

	[TestMethod]
	[DataRow("begin")]
	[DataRow("BEGIN;")]
	[DataRow("begin work")]
	[DataRow("begin isolation level repeatable read read only")]
	[DataRow("start transaction")]
	[DataRow("START TRANSACTION READ WRITE;")]
	[DataRow("  \n ; begin ;; ")]
	[DataRow("/* x */ begin -- y")]
	public void A_request_that_is_only_a_begin_leaves_a_block_open_when_it_succeeds(string sql)
		=> Assert.AreEqual(PostgreSqlTransactionState.InTransaction, SqlStatements.Scan(sql).StateAfterSuccess, sql);

	[TestMethod]
	[DataRow("commit")]
	[DataRow("COMMIT;")]
	[DataRow("commit work")]
	[DataRow("commit transaction")]
	[DataRow("end")]
	[DataRow("end work;")]
	[DataRow("rollback")]
	[DataRow("rollback work")]
	[DataRow("ROLLBACK TRANSACTION ;")]
	[DataRow("abort")]
	[DataRow("abort transaction")]
	[DataRow("-- done\ncommit")]
	public void A_request_that_is_only_a_plain_commit_or_rollback_leaves_no_block_when_it_succeeds(string sql)
		=> Assert.AreEqual(PostgreSqlTransactionState.Idle, SqlStatements.Scan(sql).StateAfterSuccess, sql);

	[TestMethod]
	[DataRow("commit and chain")]
	[DataRow("commit work and chain")]
	[DataRow("rollback and no chain")]
	[DataRow("rollback to savepoint a")]
	[DataRow("rollback to a")]
	[DataRow("rollback work to a")]
	[DataRow("commit prepared 'x'")]
	[DataRow("rollback prepared 'x'")]
	[DataRow("end and chain")]
	[DataRow("savepoint a")]
	[DataRow("release savepoint a")]
	[DataRow("prepare transaction 'x'")]
	[DataRow("set transaction read only")]
	[DataRow("commit foo")]
	public void A_control_statement_that_may_leave_either_state_is_left_to_the_server_to_tell(string sql)
		=> Assert.IsNull(SqlStatements.Scan(sql).StateAfterSuccess, sql);

	[TestMethod]
	[DataRow("begin; commit")]
	[DataRow("begin; select 1")]
	[DataRow("select 1; begin")]
	[DataRow("commit; begin")]
	[DataRow("commit; commit")]
	[DataRow("select 1")]
	[DataRow("insert into t values (1)")]
	public void Only_a_request_of_one_statement_has_a_state_that_its_words_tell(string sql)
		=> Assert.IsNull(SqlStatements.Scan(sql).StateAfterSuccess, sql);

	[TestMethod]
	public void A_missing_text_is_refused()
		=> Assert.Throws<ArgumentNullException>(static () => SqlStatements.Scan(null!));

	[TestMethod]
	[DataRow("", 0)]
	[DataRow("   \r\n\t ", 0)]
	[DataRow(";", 0)]
	[DataRow(";;;", 0)]
	[DataRow("-- only a comment", 0)]
	[DataRow("/* only */ -- two\n-- comments", 0)]
	[DataRow("x", 1)]
	[DataRow("select 1", 1)]
	[DataRow("select 1;", 1)]
	[DataRow("select 1; ", 1)]
	[DataRow("select 1;x", 2)]
	[DataRow("select 1; 2", 2)]
	[DataRow("select 1;;", 1)]
	[DataRow("  select 1 ; -- the end", 1)]
	[DataRow("select 1; /* the end */", 1)]
	[DataRow("select 1; select 2", 2)]
	[DataRow("select 1;;select 2", 2)]
	[DataRow("select 1;\nselect 2;\nselect 3;", 3)]
	[DataRow("begin; select 1; commit", 3)]
	[DataRow("select ';'", 1)]
	[DataRow("select 'it''s; fine'", 1)]
	[DataRow("select E'\\';'", 1)]
	[DataRow("select \"a;b\" from t", 1)]
	[DataRow("select $$ ; $$", 1)]
	[DataRow("select $tag$ ; $$ ; $tag$", 1)]
	[DataRow("select /* ; */ 1", 1)]
	[DataRow("select 1 -- ; select 2", 1)]
	[DataRow("select 1 /* ; /* nested ; */ ; */", 1)]
	[DataRow("create function f() returns int language plpgsql as $body$ begin return 1; end $body$; select f()", 2)]
	public void The_statements_of_a_request_are_counted_where_the_driver_splits_it(string sql, int expected)
		=> Assert.AreEqual(expected, SqlStatements.CountStatements(sql), sql);

	[TestMethod]
	public void A_missing_text_is_not_counted()
		=> Assert.Throws<ArgumentNullException>(static () => SqlStatements.CountStatements(null!));
}
