# SQL

**Settings → AppBlocks → SQL** runs SQL on any of the site's [connections](../../../docs/connections.md): SQLite, SQL Server, PostgreSQL, Oracle 11.2 and Oracle 12 or later. Reference `AurorisNet.Umbraco.AppBlocks.Sql` to add it. There is nothing to configure.

AppBlocks administrators can use it: Umbraco's Administrators, `appBlocksAdministrator` and the groups in `AppBlocks:AdministratorGroups`. They can run any statement the connection's database account may run, on Umbraco's own database too.

Umbraco's audit log records who ran something other than a query, and on which connection, but not the SQL.

## What Run runs

**Run**, or Ctrl+Enter, runs the selected text. With nothing selected it runs the statement at the cursor.

| Database | What ends a statement |
| --- | --- |
| SQLite, PostgreSQL | A semicolon, outside the body of a trigger or a `BEGIN ATOMIC` function |
| SQL Server | A semicolon, outside `BEGIN … END`. A procedure, function or trigger runs to the end of its batch. |
| Oracle | A semicolon. A PL/SQL block, procedure, function, package, trigger or type ends at a line with only `/`. |

A selection runs statement by statement and stops at the first error. On SQL Server it runs as one batch, or several separated by lines with only `GO`, so a variable declared in the selection is known to all of it. SQL Server goes on with a batch after some errors, such as a duplicate key.

Each statement commits by itself. A selection can hold its own `BEGIN` and `COMMIT`. A transaction that is still open when the run ends is rolled back, and the result says so.

An `UPDATE` or `DELETE` with no `WHERE` asks before it runs.

**Try it first** runs everything in one transaction and rolls it back. Oracle commits `CREATE`, `ALTER`, `DROP` and similar statements by itself, so there they are refused. So is a `COMMIT` in the text. What a database keeps outside transactions, such as the next number of a sequence, moves on all the same.

## Results

Each result shows its first rows, 500 unless **Rows** says otherwise, up to 10,000. A statement may run for 30 seconds, or what **Seconds** says, up to an hour. **Cancel** stops the run. Statements that had finished before it stay committed.

A query is not read past the rows it shows. On PostgreSQL it runs through a cursor, so what its functions wrote for those rows is kept. Values longer than 4,000 characters and binary values longer than 64 bytes are cut.

When a database says which line its error is about, that line is marked in the editor. SQLite and most Oracle errors do not say. For a PL/SQL object that does not compile, the result shows the compiler's messages.

## Bind variables

The statement can use the [bind variables](../../../docs/data-sources.md) of a data source. The user's facts and the time bind what they are for the signed-in User. `:PARAM.`, `:FIELD.`, `:APP.`, `:ARG.` and `:REPORT.` names ask for a value first. An empty one is `NULL`. Separate the names of `:USER_GROUPS` with commas.

`CREATE`, `ALTER` and `DROP` are sent as written, except on SQL Server, so `:NEW` and `:OLD` in a trigger are the trigger's own.
