// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

namespace Files.App.Workspace.Sql
{
	/// <summary>
	/// Every text the SQL tab shows. As with <see cref="Hosts.HostsText"/>, FilenQ's own texts are not in the upstream resource file, so they are English only for now; this
	/// class is the single place to move them from.
	/// </summary>
	/// <remarks>The members are static properties, not constants, because a page can bind to them with <c>x:Bind</c>.</remarks>
	internal static class SqlTabText
	{
		public static string TabHeader => "SQL";

		public static string Cancel => "Cancel";

		public static string Connect => "Connect";

		public static string ConnectAgain => "Connect again";

		public static string Run => "Run";

		public static string RunTip => "Run the statements (F5 or Ctrl+Enter). If text is selected, only the selection is run.";

		public static string Stop => "Stop";

		public static string Stopping => "Stopping...";

		public static string AllowChanges => "Allow changes";

		public static string AllowChangesTip => "The connection is read-only until you allow changes: the server refuses statements that change data. Allowing or forbidding changes closes the connection and opens it again, so what the session holds (temporary tables, settings) is gone; it cannot be done while a transaction is open, so commit it or roll it back first. This is a safety net, not a security boundary: what the account may do is decided by its permissions on the server.";

		public static string Begin => "Begin";

		public static string BeginTip => "Open a transaction. What you run from now on is kept only when you commit it, and nobody else sees it before that.";

		public static string Commit => "Commit";

		public static string CommitTip => "Keep everything the transaction did.";

		public static string Rollback => "Roll back";

		public static string RollbackTip => "Take back everything the transaction did.";

		public static string InTransaction => "IN A TRANSACTION";

		public static string InTransactionTip => "A transaction is open and not committed. Closing this tab, or losing the connection, rolls it back.";

		public static string TransactionFailed => "TRANSACTION FAILED";

		public static string TransactionFailedTip => "A statement in the transaction failed, so the server refuses everything but a rollback. Roll it back to go on.";

		public static string ReadOnly => "READ-ONLY";

		public static string CanChangeData => "CAN CHANGE DATA";

		public static string Production => "PRODUCTION";

		public static string ConsentTitle => "Allow changes?";

		public static string ConsentTitleProduction => "Allow changes on a production host?";

		/// <summary>A format: {0} is the name of the host.</summary>
		public static string ConsentMessage => "Statements in this window will be able to change data and structure on {0}: INSERT, UPDATE, DELETE, DROP and whatever else the account may do. The connection is closed and opened again, so what the session holds, such as temporary tables, is gone. This is agreed for this connection only: the next one is read-only again.";

		/// <summary>A format: {0} is the name of the host.</summary>
		public static string ConsentTypeName => "{0} is marked as a production host. To go on, type its name.";

		public static string ConsentNameHeader => "Name of the host";

		public static string ConsentAllow => "Allow changes";

		public static string ConsentKeep => "Keep read-only";

		public static string NotConnectedTitle => "This SQL window is not connected";

		public static string NotConnectedMessage => "A SQL window that was restored, duplicated or moved to another window does not connect by itself, because it would ask for host keys and passwords that nobody expected. Connect when you want it.";

		/// <summary>A format: {0} is the database, as the list of hosts shows it.</summary>
		public static string Connecting => "Connecting to {0}...";

		public static string HostGoneTitle => "The database of this window is not in the list";

		public static string HostGoneMessage => "The host or the database that this window belonged to was removed. Open a SQL window from the Hosts tab.";

		public static string UnknownTitle => "This SQL window cannot be opened again";

		public static string UnknownMessage => "The tab does not say which database it belonged to. Open a SQL window from the Hosts tab.";

		public static string HostsUnreadableTitle => "The saved hosts could not be read";

		public static string HostsUnreadableMessage => "Open the Hosts tab to see what is wrong with the list, then connect again.";

		/// <summary>A format: {0} is the database, {1} the server, {2} the port, {3} the user.</summary>
		public static string Target => "{0} on {1}:{2} as {3}";

		/// <summary>A format: {0} is the address of the SSH server that carries the connection.</summary>
		public static string ThroughSsh => "through SSH on {0}";

		/// <summary>A format: {0} is the version of the server.</summary>
		public static string Server => "PostgreSQL {0}";

		/// <summary>A format: {0} is the TLS protocol and the cipher that the connection uses.</summary>
		public static string Encrypted => "encrypted with {0}";

		public static string EncryptedUnknown => "encrypted";

		public static string NotConnectedShort => "Not connected";

		public static string StatusNotConnected => "Not connected.";

		public static string StatusConnecting => "Connecting...";

		public static string StatusReady => "Ready.";

		public static string StatusLost => "The connection was lost.";

		public static string StatusRunning => "Running the statement...";

		public static string StatusStopping => "Stopping the statement...";

		/// <summary>A format: {0} is a number of milliseconds.</summary>
		public static string Milliseconds => "{0:N0} ms";

		/// <summary>A format: {0} is a number of seconds.</summary>
		public static string Seconds => "{0:N1} s";

		/// <summary>A format: {0} is a number of minutes and {1} a number of seconds.</summary>
		public static string Minutes => "{0:N0} min {1:N0} s";

		/// <summary>A format: {0} is the number of results.</summary>
		public static string StatusResults => "{0:N0} results.";

		/// <summary>A format: {0} is the number of the statement and {1} how long it took.</summary>
		public static string StatusRan => "Statement {0} ran in {1}.";

		/// <summary>A format: {0} is the number of the statement and {1} how long it took.</summary>
		public static string StatusFailed => "Statement {0} failed after {1}.";

		/// <summary>A format: {0} is the number of the statement and {1} how long it took.</summary>
		public static string StatusStopped => "Statement {0} was stopped after {1}.";

		/// <summary>A format: {0} is the number of rows.</summary>
		public static string StatusRows => "{0:N0} rows.";

		public static string StatusOneRow => "1 row.";

		/// <summary>A format: {0} is the number of rows that the statement changed.</summary>
		public static string StatusChanged => "{0:N0} rows changed.";

		public static string StatusNoRows => "No rows were returned.";

		/// <summary>A format: {0} is the number of the statement.</summary>
		public static string NoticeStopped => "Statement {0} was stopped.";

		public static string NoticeStoppedWritable => " If it changes data, look at the data before you run it again: the server may or may not have finished it.";

		public static string NoticeNothingToRun => "There is no statement to run. Type one in the editor.";

		/// <summary>A format: {0} is the most characters that are sent at once.</summary>
		public static string NoticeTooLong => "The text is longer than {0:N0} characters, which is the most that is sent at once. Run part of it.";

		public static string NoticeNotReady => "The window is not ready to run a statement.";

		public static string NoticeAlreadyInTransaction => "A transaction is open already. Commit it or roll it back first.";

		public static string NoticeNoTransaction => "No transaction is open.";

		public static string NoticeTransactionFailed => "The transaction failed, so it cannot be committed. Roll it back.";

		public static string NoticeTransactionOpen => "A transaction is open. Commit it or roll it back before you connect again.";

		/// <summary>A format: {0} is the number of the rows that are shown.</summary>
		public static string NoteRowsCut => "Only the first {0:N0} rows are shown; the rest was not downloaded. Narrow the statement (WHERE, LIMIT) to see what is missing.";

		/// <summary>A format: {0} is the most characters of a value that are read.</summary>
		public static string NoteValuesCut => "Some values were longer than {0:N0} characters and were cut when they were read.";

		/// <summary>A format: {0} is the most result sets that are read.</summary>
		public static string NoteResultSetsCut => "The request had more than {0:N0} results; the rest was not downloaded.";

		public static string NoteStoppedWritable => "A limit stopped the request while changes were allowed. Whether its changes were kept depends on whether the server had finished: look at the data before you run it again.";

		public static string NoteNoRows => "No statement returned rows.";

		/// <summary>A format: {0} is the number of the result, {1} the number of rows.</summary>
		public static string ResultItem => "Result {0}: {1:N0} rows";

		/// <summary>A format: {0} is the number of the result, {1} the number of rows.</summary>
		public static string ResultItemOneRow => "Result {0}: 1 row";

		public static string CopyRows => "Copy rows";

		public static string CopyRowsWithHeader => "Copy rows with header";

		/// <summary>A format: {0} is the number of rows.</summary>
		public static string Copied => "Copied {0:N0} rows. They are not kept in the clipboard history.";

		public static string CopyFailed => "The clipboard could not be written. Try again.";

		public static string NothingSelected => "No rows are selected. Click a row, or press Ctrl+A to select all of them.";

		/// <summary>A format: {0} is the name of the column and {1} its type.</summary>
		public static string ValueOf => "{0} ({1})";

		public static string ValueCut => "This value was longer than the limit and was cut when it was read.";

		public static string CloseValue => "Close";

		public static string EditorName => "SQL statements";

		public static string EditorPlaceholder => "Type SQL here. Run it with F5 or Ctrl+Enter.";

		// ---- The views of the work area ----

		public static string ViewQuery => "Query";

		public static string ViewStructure => "Structure";

		public static string ViewRows => "Rows";

		/// <summary>A format: {0} is the name of the table that is open.</summary>
		public static string ViewRowsOf => "Rows: {0}";

		public static string ViewSwitchName => "What the window shows";

		// ---- The list of objects ----

		public static string ObjectsName => "Objects of the database";

		public static string ObjectsFilterName => "Filter the objects by name";

		public static string ObjectsFilterPlaceholder => "Filter by name";

		public static string ObjectsSystemSchemas => "System";

		public static string ObjectsSystemSchemasTip => "Show the schemas of PostgreSQL itself, such as pg_catalog and information_schema.";

		public static string ObjectsRefreshTip => "Read the list of objects again.";

		public static string ObjectsNotConnected => "Not connected.";

		public static string ObjectsLoading => "Reading the objects...";

		public static string ObjectsFailedTitle => "The objects could not be read";

		public static string ObjectsTryAgain => "Try again";

		public static string ObjectsRowLoading => "Reading...";

		public static string ObjectsRowFailed => "These could not be read.";

		public static string ObjectsRowNoRelations => "Nothing here.";

		public static string ObjectsRowNoMatch => "Nothing matches the filter.";

		/// <summary>A format: {0} is the most relations that are listed for a schema.</summary>
		public static string ObjectsRowRelationsCut => "Only the first {0:N0} are listed. Type part of a name in the filter to find the others.";

		/// <summary>A format: {0} is the most schemas that are listed.</summary>
		public static string ObjectsRowSchemasCut => "Only the first {0:N0} schemas are listed.";

		public static string ObjectsRowNoSchemas => "No schemas to show. The schemas of PostgreSQL itself are hidden; the System button shows them.";

		public static string GroupTables => "Tables";

		public static string GroupViews => "Views";

		public static string GroupMaterializedViews => "Materialized views";

		public static string GroupForeignTables => "Foreign tables";

		public static string GroupSequences => "Sequences";

		/// <summary>A format: {0} is the name of the object.</summary>
		public static string ObjectsExpandedName => "{0}, open";

		/// <summary>A format: {0} is the name of the object.</summary>
		public static string ObjectsCollapsedName => "{0}, closed";

		public static string OpenRows => "Show the rows";

		public static string CopyName => "Copy the name";

		public static string NameCopied => "The name was copied.";

		// ---- The structure of an object ----

		public static string StructureHint => "Select a table, a view or a sequence in the list to see how it is made.";

		public static string StructureSchemaHint => "Open the schema and select a table, a view or a sequence to see how it is made.";

		public static string StructureLoading => "Reading the structure...";

		public static string StructureMissing => "This object is not there any more: it was dropped or renamed. Refresh the list of objects.";

		public static string StructureFailedTitle => "The structure could not be read";

		public static string StructureColumns => "Columns";

		public static string StructureIndexes => "Indexes";

		public static string StructureConstraints => "Constraints";

		public static string StructureDefinition => "Query of the view";

		public static string StructureNoColumns => "No columns.";

		public static string StructureNoIndexes => "No indexes.";

		public static string StructureNoConstraints => "No constraints.";

		public static string StructureCut => "Some of what is listed here was cut at the limits of this window, so the lists are not complete.";

		public static string KindTable => "Table";

		public static string KindPartitionedTable => "Partitioned table";

		public static string KindPartition => "Partition";

		public static string KindForeignTable => "Foreign table";

		public static string KindView => "View";

		public static string KindMaterializedView => "Materialized view";

		public static string KindSequence => "Sequence";

		public static string KindSchema => "Schema";

		public static string KindSystemSchema => "System schema";

		/// <summary>A format: {0} is the name of the owner.</summary>
		public static string FactOwner => "Owner: {0}";

		/// <summary>A format: {0} is the number of rows that the server estimates.</summary>
		public static string FactRowsEstimated => "About {0:N0} rows, as the server estimates; the number of rows is not counted.";

		/// <summary>A format: {0} is the size, with its unit.</summary>
		public static string FactSize => "Size on disk: {0}, with its indexes.";

		public static string FlagNotNull => "NOT NULL";

		public static string FlagPrimaryKey => "PRIMARY KEY";

		public static string FlagIdentityAlways => "IDENTITY ALWAYS";

		public static string FlagIdentityByDefault => "IDENTITY BY DEFAULT";

		/// <summary>A format: {0} is the expression that makes the value.</summary>
		public static string FlagGenerated => "GENERATED {0}";

		/// <summary>A format: {0} is the expression that gives the value when none is given.</summary>
		public static string FlagDefault => "DEFAULT {0}";

		public static string FlagUnique => "UNIQUE";

		public static string FlagPrimary => "PRIMARY KEY";

		public static string FlagInvalid => "NOT USABLE";

		public static string ConstraintPrimaryKey => "Primary key";

		public static string ConstraintForeignKey => "Foreign key";

		public static string ConstraintUnique => "Unique";

		public static string ConstraintCheck => "Check";

		public static string ConstraintExclusion => "Exclusion";

		public static string ConstraintNotNull => "Not null";

		public static string ConstraintOther => "Other";

		// ---- The rows of a table ----

		public static string TableFirst => "First page";

		public static string TablePrevious => "Previous page";

		public static string TableNext => "Next page";

		public static string TableRefresh => "Read this page again";

		public static string TableClose => "Close the table";

		public static string TablePageSize => "Rows per page";

		/// <summary>A format: {0} is the number of the first row of the page and {1} the number of the last one.</summary>
		public static string TablePosition => "Rows {0:N0} to {1:N0}.";

		/// <summary>A format: {0} is the number of the first row of the page and {1} the number of the last one.</summary>
		public static string TablePositionMore => "Rows {0:N0} to {1:N0}, and more after them.";

		public static string TableLoading => "Reading the rows...";

		public static string TableNotConnected => "Not connected.";

		public static string TableMissingTitle => "This table is not there any more";

		public static string TableMissingMessage => "It was dropped or renamed since it was opened. Refresh the list of objects.";

		public static string TableNoteEmpty => "The table has no rows.";

		public static string TableNotePastTheEnd => "There are no rows from here on: rows were removed since the page before was read. Go back to the first page.";

		public static string TableNoteNoOrder => "The server promises no order of these rows: this has no primary key. When rows change while you go from page to page, a row can show up twice or not at all.";

		/// <summary>A format: {0} is the number of rows that the page holds.</summary>
		public static string TableNoteShortened => "The rows are so wide that only {0:N0} of them fit into one page. The next page goes on right after them.";

		public static string TableNoteTransaction => "A transaction is open in this window. These rows are what is saved on the server; what the transaction changed is not in them.";

		// ---- Export to CSV ----

		public static string ExportRows => "Export to CSV...";

		public static string TableExport => "Export all rows of this table to a CSV file";

		public static string ExportResult => "Export";

		public static string ExportResultTip => "Run the statement of this result again and write all of its rows to a CSV file, not only the rows that are shown here.";

		public static string ExportTitle => "Export to CSV";

		/// <summary>A format: {0} is the name of the table or view.</summary>
		public static string ExportSourceTable => "All rows of {0}, as they are saved on the server.";

		public static string ExportSourceStatement => "All rows that the statement of this result returns. The statement is run again, read-only, so the rows can differ from those in the grid if the data changed since, or if the statement is not repeatable.";

		public static string ExportProductionNote => "This is a production database. Nothing is changed in it, but the rows leave the server as a file on this computer.";

		public static string ExportFileHeader => "File";

		public static string ExportFilePlaceholder => "C:\\Users\\you\\Documents\\rows.csv";

		public static string ExportChooseFolder => "Choose folder...";

		public static string ExportSeparatorHeader => "Separator";

		public static string ExportSeparatorComma => "Comma (,)";

		public static string ExportSeparatorSemicolon => "Semicolon (;)";

		public static string ExportSeparatorTab => "Tab";

		public static string ExportLineEndHeader => "Line ends";

		public static string ExportLineEndWindows => "Windows (CR LF)";

		public static string ExportLineEndUnix => "Unix (LF)";

		public static string ExportHeaderRow => "The first row holds the names of the columns";

		public static string ExportByteOrderMark => "Start the file with a byte order mark";

		public static string ExportByteOrderMarkNote => "Excel needs it to show accented letters; other programs take it for a part of the first name.";

		public static string ExportGuard => "Write text that starts with = + - or @ as text";

		public static string ExportGuardNote => "A column of text can hold what other people typed, such as =HYPERLINK(...), which a spreadsheet would run when the file is opened. Switch this off only for programs that read the file and are not spreadsheets. Numbers and dates are never changed.";

		public static string ExportStart => "Export";

		public static string ExportPathEmpty => "Enter the file to write.";

		public static string ExportPathNotFull => "Enter the whole path of the file, such as C:\\Users\\you\\Documents\\rows.csv.";

		public static string ExportDialogFailed => "The export could not be set up. Check the path and try again; if it happens again, the log tells what it was.";

		public static string ExportExists => "A file with this name exists.";

		public static string ExportReplace => "Replace it when the export is complete. If the export fails, the file stays as it is.";

		/// <summary>A format: {0} is the name of the table or view.</summary>
		public static string ExportRunningTable => "Exporting {0}";

		public static string ExportRunningStatement => "Exporting the result";

		/// <summary>A format: {0} is the number of rows written, {1} the size written, {2} how long it has taken.</summary>
		public static string ExportProgress => "{0:N0} rows, {1}, {2} so far.";

		public static string ExportDone => "Export finished";

		/// <summary>A format: {0} is the number of rows, {1} the size, {2} the path of the file.</summary>
		public static string ExportDoneMessage => "{0:N0} rows, {1}, written to {2}.";

		public static string ExportStoppedAtRowsTitle => "The export stopped at its limit of rows";

		/// <summary>A format: {0} is the number of rows, {1} the size, {2} the path of the file.</summary>
		public static string ExportStoppedAtRowsMessage => "The file has the first {0:N0} rows ({1}) and there are more. It is a whole file and is at {2}.";

		public static string ExportStoppedAtBytesTitle => "The export stopped at its limit of size";

		/// <summary>A format: {0} is the number of rows, {1} the size, {2} the path of the file.</summary>
		public static string ExportStoppedAtBytesMessage => "The file has the first {0:N0} rows ({1}) and there are more. It is a whole file and is at {2}.";

		/// <summary>A format: {0} is the number of values.</summary>
		public static string ExportGuarded => "{0:N0} values that start with = + - or @ were written as text, so that a spreadsheet does not run them.";

		public static string ExportCanceledTitle => "The export was stopped";

		public static string ExportCanceledMessage => "No file was kept. A file that was to be replaced is as it was.";

		public static string ExportShowFolder => "Show in folder";

		public static string ExportClose => "Close";
	}
}
