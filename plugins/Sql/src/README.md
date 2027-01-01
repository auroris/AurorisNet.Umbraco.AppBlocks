# SQL

**Settings → AppBlocks → SQL** builds, runs and saves SQL on any of the site's [connections](../../../docs/connections.md): SQLite, SQL Server, PostgreSQL, Oracle 11.2 and Oracle 12 or later. Reference `AurorisNet.Umbraco.AppBlocks.Sql` to add it. There is nothing to configure.

AppBlocks administrators can use it: Umbraco's Administrators, `appBlocksAdministrator` and the groups in `AppBlocks:AdministratorGroups`. They can run any statement the connection's database account may run, on Umbraco's own database too.

Umbraco's audit log records who ran something other than a query, and on which connection, but not the SQL.

## The builder

**Builder** and **SQL** are two views of one text. The builder draws the query at the cursor, and a change to the diagram changes only the part of the SQL it concerns. Comments and layout stay. **Undo** gives back the exact text.

| To | Do this |
| --- | --- |
| Add a table or view | Click it in the list, or drag it to the diagram. One foreign key between it and a table already there joins them. With several, or with none but matching column names, the builder asks. |
| Join two tables | Drag from the circle beside a column to a column of the other table |
| Change a join | Right-click its line: **Inner**, **Left**, **Right**, **Full**, **Remove** or **Properties** |
| Choose columns | Tick them. Until one is ticked the query is `SELECT *`. |
| Name, sort or total a column | Use the grid. With a function in it, the query groups by the other columns. |
| Set an alias, edit a join's condition, see types and keys | **Properties** on the right-click menu of a table, join or column. The one on the empty diagram has **Distinct**. |

An arrow points at the table that may have no match, so a left or right join has one and a full join has two. A table with a red `!` is joined to nothing.

The Menu key, Shift+F10 and a long press open the same menus. Delete removes the join or table that has the focus, and the arrow keys move a table.

Each query in `WITH`, each branch of a `UNION` and each subquery in `FROM` has its own diagram. Other subqueries, `CASE`, window functions, `CROSS APPLY` and `CONNECT BY` stay as text. `PIVOT`, `MODEL`, joins in brackets and statements other than queries have no diagram. When the SQL has a mistake, the builder shows it with its line and keeps the last diagram until it is corrected. **Run** works all the same.

Oracle lists the tables of the connection's own schema. A table of another schema can be typed in the SQL.

## Saving a query

**Save as** keeps the selected query, or the one at the cursor.

| Save as | What happens |
| --- | --- |
| Data source | Creates an unpublished SQL data source under a **Data sources** item in Content and opens it. It starts with public access, as every new one does. The same rules apply as when it is published, so what is wrong with the query is said first. |
| View | Shows the `CREATE VIEW` statement and runs it. **Replace** replaces a view of that name. A view cannot hold bind variables. |
| Function | On SQL Server and PostgreSQL with the [Code plugin](../../Code/src/README.md): opens **Procedures** with a table-valued function of the query, which **Save** there deploys. Each bind variable becomes a parameter with the type of the column it is compared with, or text. |

A data source calls the function as `PROCEDURE OpenOrders(region => :PARAM.region)`.

## On a field

**Build** opens the builder on the query of a SQL data source, an API endpoint, a list of values, a report definition or a report block, on the field's own connection. A table's name opens as a query of that table. **Use** puts the query in the field. The button shows for AppBlocks administrators only.

SQL Server takes no data source that starts with `WITH` or sorts without `TOP` or `OFFSET`. **Save as view** keeps such a query as a view and puts a query of the view in its place. A view has the same rule about sorting.

## What Run runs

**Run**, or Ctrl+Enter, runs the selected text. With nothing selected it runs the statement at the cursor. In the builder it runs the query on the diagram.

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
