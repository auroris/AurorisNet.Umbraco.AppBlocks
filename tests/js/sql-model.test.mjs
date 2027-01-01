import assert from "node:assert/strict";
import { test } from "node:test";
import { readFile } from "node:fs/promises";
import { bindsOf, functionSql, NoDiagram, parse, Query, SqlError, statementAt, tokenize, viewSql, waysToJoin } from "../../plugins/Sql/src/wwwroot/App_Plugins/AppBlocks/sql-model.js";
import { all } from "../../plugins/Sql/tests/ui/builder-statements.mjs";

const orders = `SELECT c.NAME, o.ORDER_ID,
       l.QUANTITY * l.PRICE AS LINE_TOTAL -- before tax
FROM ORDERS o
JOIN CUSTOMERS c ON c.ID = o.CUSTOMER_ID /* who */
LEFT JOIN LINES l ON l.ORDER_ID = o.ORDER_ID AND l.QUANTITY > 0
WHERE o.STATUS <> 'X' AND c.REGION BETWEEN 'A' AND 'M'
ORDER BY o.ORDER_ID DESC`;
/** The query after some edits. */
const edited = (sql, work, dialect = "sqlite") => { const query = new Query(sql, dialect); work(query); return query.sql; };

test("a query is described with the place of every part in the text", () => {
    const { select, order } = new Query(orders, "sqlserver");
    assert.deepEqual(select.items.map(item => [item.expression, item.name]), [["c.NAME", "NAME"], ["o.ORDER_ID", "ORDER_ID"], ["l.QUANTITY * l.PRICE", "LINE_TOTAL"]]);
    assert.deepEqual(select.from.map(entry => [entry.join, entry.source.table, entry.source.name]), [[null, "ORDERS", "o"], ["INNER", "CUSTOMERS", "c"], ["LEFT", "LINES", "l"]]);
    assert.deepEqual(select.where.conditions.map(condition => condition.text), ["o.STATUS <> 'X'", "c.REGION BETWEEN 'A' AND 'M'"]);
    assert.equal(order.items[0].direction, "DESC");
    for (const part of [...select.items, ...select.from.slice(1), select.where, order]) assert.equal(orders.slice(part.s, part.e), part.text);
});

test("arrows point at the table that may have no match", () => {
    const open = (sql, dialect = "oracle") => new Query(sql, dialect).joins().map(join => [join.type, ...Object.entries(join.open).filter(([, on]) => on).map(([side]) => join.link[side].table)].join(" "));
    const join = type => open(`SELECT * FROM A ${type} JOIN B ON A.X = B.X`);
    assert.deepEqual([...join("INNER"), ...join("LEFT OUTER"), ...join("RIGHT"), ...join("FULL")], ["INNER", "LEFT B", "RIGHT A", "FULL A B"]);
    assert.deepEqual(open("SELECT * FROM A LEFT JOIN B ON B.X = A.X"), ["LEFT B"], "Whichever side the column is written on");
    assert.deepEqual(open("SELECT * FROM A, B, C WHERE A.X = B.X (+) AND C.Y(+) = A.Y AND A.Z = C.Z"), ["LEFT B", "LEFT C", "INNER"], "Oracle's older way");
    const loose = sql => { const query = new Query(sql, "sqlite"); return query.sources.map((_, n) => n > 0 && query.loose(n)); };
    assert.deepEqual(loose("SELECT * FROM A, B, C CROSS JOIN D JOIN E JOIN F USING (X) WHERE B.X = A.X AND D.Y = C.Y"), [false, false, false, false, true, false], "A table nothing joins has no line, and says so");
});

test("an edit changes its own part of the text, and its opposite gives back the same text", () => {
    const query = new Query(orders, "sqlite"), customers = query.sources[1];
    query.addColumn(customers, "REGION");
    assert.equal(query.sql, orders.replace("LINE_TOTAL -- before tax", "LINE_TOTAL, -- before tax\n       c.REGION"));
    query.removeItem(3);
    assert.equal(query.sql, orders);
    query.addTable(["STAFF"], [{ own: "ID", table: "c", column: "REP" }]);
    assert.equal(query.sql, orders.replace("> 0", "> 0\nJOIN STAFF ON STAFF.ID = c.REP"));
    query.removeTable(3);
    assert.equal(query.sql, orders);
    for (const type of ["LEFT", "RIGHT", "FULL"]) { query.setJoin(1, type); assert.equal(query.sql, orders.replace("\nJOIN CUST", `\n${type} JOIN CUST`)); }
    query.setJoin(1, "INNER");
    assert.equal(query.sql, orders);
    query.addCondition("o.ORDER_ID > 5");
    query.setCondition(2, null);
    query.setSort(query.select.items[0], "ASC");
    assert.match(query.sql, /DESC, c\.NAME$/);
    query.setSort(query.select.items[0], null);
    query.rename(0, "ord");
    assert.ok(!/\bo\./.test(query.sql));
    query.rename(0, "o");
    query.setDistinct(true);
    assert.match(query.sql, /^SELECT DISTINCT c\.NAME/);
    query.setDistinct(false);
    query.moveItem(0, 1);
    query.moveItem(1, -1);
    assert.equal(query.sql, orders);
});

test("nothing ends up behind a comment", () => {
    const sql = "SELECT a, -- first\n       b, c\nFROM t -- all of it\nWHERE a = 1 -- one\nORDER BY a";
    assert.equal(edited(sql, query => query.removeItem(1)), "SELECT a, -- first\n       c\nFROM t -- all of it\nWHERE a = 1 -- one\nORDER BY a");
    assert.equal(edited(sql, query => { query.removeItem(2); query.removeItem(1); }), "SELECT a -- first\nFROM t -- all of it\nWHERE a = 1 -- one\nORDER BY a");
    assert.equal(edited(sql, query => query.setCondition(0, null)), "SELECT a, -- first\n       b, c\nFROM t -- all of it\n -- one\nORDER BY a");
    assert.equal(edited(sql, query => query.addCondition("b = 2")), "SELECT a, -- first\n       b, c\nFROM t -- all of it\nWHERE a = 1 AND b = 2 -- one\nORDER BY a");
});

test("removing what other joins lean on keeps the rest joined", () => {
    assert.equal(edited(orders, query => query.removeTable(0)), `SELECT c.NAME,
       l.QUANTITY * l.PRICE AS LINE_TOTAL -- before tax
FROM CUSTOMERS c
LEFT JOIN LINES l ON l.QUANTITY > 0
WHERE c.REGION BETWEEN 'A' AND 'M'`);
    assert.equal(edited("SELECT * FROM A JOIN B ON B.X = A.X", query => query.unlink(1, 0)), "SELECT * FROM A CROSS JOIN B");
    assert.equal(edited("SELECT * FROM A CROSS JOIN B", query => query.link("B", "X", "A", "X")), "SELECT * FROM A JOIN B ON B.X = A.X");
    assert.equal(edited("SELECT * FROM A LEFT JOIN B ON B.X = A.X OR B.Y = 1", query => query.link("A", "Z", "B", "Z")), "SELECT * FROM A LEFT JOIN B ON (B.X = A.X OR B.Y = 1) AND B.Z = A.Z");
    assert.equal(edited("SELECT * FROM A", query => query.removeTable(0)), "");
});

test("tables joined in WHERE go on being joined there", () => {
    const sql = "SELECT A.X FROM A, B WHERE A.X = B.X";
    assert.equal(edited(sql, query => query.addTable(["C"], [{ own: "Y", table: "A", column: "Y" }])), "SELECT A.X FROM A, B, C WHERE A.X = B.X AND C.Y = A.Y");
    assert.equal(edited(sql, query => query.removeTable(1)), "SELECT A.X FROM A");
});

test("a total groups by the columns that are not totalled, and stops with the last one", () => {
    const query = new Query("SELECT REGION, ID FROM CUSTOMERS", "sqlite");
    query.setAggregate(1, "COUNT");
    assert.equal(query.sql, "SELECT REGION, COUNT(ID) AS ID_COUNT FROM CUSTOMERS\nGROUP BY REGION");
    query.addColumn(query.sources[0], "NAME");
    query.addCondition("COUNT(ID) > 1", true);
    query.setSort(query.select.items[1], "DESC");
    assert.equal(query.sql, "SELECT REGION, COUNT(ID) AS ID_COUNT, NAME FROM CUSTOMERS\nGROUP BY REGION, NAME\nHAVING COUNT(ID) > 1\nORDER BY COUNT(ID) DESC");
    query.setAggregate(1, "SUM");
    assert.match(query.sql, /SUM\(ID\) AS ID_SUM.*\nGROUP BY REGION, NAME\nHAVING COUNT\(ID\) > 1\nORDER BY SUM\(ID\) DESC$/);
    query.setCondition(0, null, true);
    query.setAggregate(1, null);
    assert.equal(query.sql, "SELECT REGION, ID, NAME FROM CUSTOMERS\nORDER BY ID DESC");
    // A window function, a subquery, a constant and SQLite's MAX of two values total nothing.
    const plain = "SELECT SUM(A) OVER (PARTITION BY B) AS S, (SELECT MAX(X) FROM U) AS M, 'k' AS K, MAX(A, B) AS G FROM T";
    assert.equal(edited(plain, q => q.addColumn(q.sources[0], "C")), plain.replace(" FROM T", ", C FROM T"));
    assert.equal(edited("SELECT A, 'k' AS K, SUM(B) + 1 AS S FROM T GROUP BY A", q => q.addColumn(q.sources[0], "C")), "SELECT A, 'k' AS K, SUM(B) + 1 AS S, C FROM T GROUP BY A, C");
});

test("a second table gives the bare column names of the first its name, also inside expressions", () => {
    const sql = "SELECT CASE WHEN STATUS = 'NEW' THEN 1 ELSE 0 END AS STATE, UPPER(NAME) AS NAME, (SELECT MAX(ID) FROM T2) AS M FROM T WHERE STATUS IS NULL ORDER BY STATE, ID";
    const query = new Query(sql, "sqlite");
    query.read = name => name === "T" ? [{ name: "ID" }, { name: "STATUS" }, { name: "NAME" }] : null;
    query.addTable(["U"]);
    assert.equal(query.sql, "SELECT CASE WHEN T.STATUS = 'NEW' THEN 1 ELSE 0 END AS STATE, UPPER(T.NAME) AS NAME, (SELECT MAX(ID) FROM T2) AS M FROM T\nCROSS JOIN U WHERE T.STATUS IS NULL ORDER BY STATE, T.ID");
});

test("names are quoted where the database needs it, and as it folds them", () => {
    const made = dialect => edited("", query => {
        const fold = name => dialect === "postgres" ? name.toLowerCase() : name;
        query.addTable([fold("SALES"), fold("ORDER")]);
        query.addColumn(query.sources[0], fold("KEY"));
        query.addColumn(query.sources[0], "Unit price");
        query.setAlias(1, "Price, each");
        query.addTable([fold("SALES"), fold("ORDER")], [{ own: fold("KEY"), table: fold("ORDER"), column: fold("PARENT") }]);
    }, dialect);
    assert.equal(made("sqlserver"), "SELECT [ORDER].[KEY], [ORDER].[Unit price] AS [Price, each]\nFROM SALES.[ORDER]\nJOIN SALES.[ORDER] ORDER_2 ON ORDER_2.[KEY] = [ORDER].PARENT");
    assert.equal(made("postgres"), 'SELECT "order"."key", "order"."Unit price" AS "Price, each"\nFROM sales."order"\nJOIN sales."order" order_2 ON order_2."key" = "order".parent');
    // Written without quotes, these are small letters on PostgreSQL and capitals on Oracle, and quoting them as written would miss them.
    for (const dialect of ["postgres", "oracle"]) {
        const query = new Query("SELECT t.Total FROM (SELECT Sum(x) AS Total FROM a) t", dialect);
        assert.deepEqual(query.columns(query.select.from[0].source), [{ name: dialect === "oracle" ? "TOTAL" : "total" }]);
        assert.equal(query.reference("t", "total"), dialect === "oracle" ? 't."total"' : "t.total");
    }
    assert.equal(edited("SELECT X FROM Orders", query => query.addTable(["lines"]), "postgres"), "SELECT Orders.X FROM Orders\nCROSS JOIN lines");
});

test("WITH queries, branches and subqueries have a diagram each, and columns follow through them", () => {
    const query = new Query("WITH a (P, Q) AS (SELECT X, Y FROM T), b AS (SELECT T.*, 1 AS N FROM T) SELECT * FROM a JOIN b ON b.X = a.P JOIN (SELECT Z FROM V) d ON d.Z = b.N UNION ALL SELECT 1, 2 FROM W", "postgres");
    query.read = name => name === "T" ? [{ name: "X", type: "int" }, { name: "Y", type: "text" }] : null;
    assert.deepEqual(query.tabs.map(tab => tab.name), ["a", "b", "d", "Query 1", "Query 2 (UNION ALL)"]);
    assert.deepEqual(query.tables(), ["T", "V", "W"]);
    query.tab = 3;
    assert.deepEqual(query.sources.map(source => query.columns(source)), [[{ name: "p" }, { name: "q" }], [{ name: "X", type: "int" }, { name: "Y", type: "text" }, { name: "n" }], [{ name: "z" }]]);
    query.addColumn(query.sources[2], "z");
    assert.match(query.sql, /\) SELECT d\.z FROM a JOIN/);
    query.tab = 0;
    query.removeItem(1);
    assert.match(query.sql, /^WITH a \(P, Q\) AS \(SELECT X FROM T\)/);
});

test("what is wrong has a place, and what has no diagram says so", () => {
    const where = (sql, dialect = "sqlite") => { try { new Query(sql, dialect); } catch (error) { return [error.message, error.at, error instanceof NoDiagram]; } };
    assert.deepEqual(where("SELECT a,\n FROM t"), ["Something is missing before FROM", 11, false]);
    assert.deepEqual(where("SELECT (a FROM t"), ["( is not closed", 7, false]);
    assert.deepEqual(where("SELECT 'a FROM t"), ["' is not closed", 7, false]);
    assert.deepEqual(where("SELECT a FROM t JOIN u", "postgres"), ["Expected ON", 22, false]);
    assert.deepEqual(where("SELECT a FROM t WHERE"), ["Something is missing after WHERE", 21, false]);
    assert.deepEqual(where("DELETE FROM t"), ["DELETE has no diagram", 0, true]);
    assert.deepEqual(where("SELECT * FROM (a JOIN b ON a.x = b.x)"), ["Joins in brackets have no diagram", 14, true]);
    assert.deepEqual(where("SELECT * FROM t PIVOT (SUM(x) FOR y IN (1)) p", "sqlserver"), ["PIVOT has no diagram", 16, true]);
    assert.equal(parse("-- nothing", "sqlite"), null);
    assert.throws(() => edited(orders, query => query.setCondition(0, "o.STATUS = (")), SqlError);
    const query = new Query(orders, "sqlite");
    assert.throws(() => query.rename(0, "c"), /already used/);
    assert.equal(query.sql, orders, "An edit that fails leaves everything as it was");
});

test("each database's own writing is read", () => {
    const names = (sql, dialect) => new Query(sql, dialect).select.items.map(item => item.name ?? item.expression);
    assert.deepEqual(names("SELECT TOP (5) Total = a + b, [x y] z, N'a''b', @@VERSION FROM dbo.[t] WITH (NOLOCK) OPTION (RECOMPILE)", "sqlserver"), ["Total", "z", "N'a''b'", "@@VERSION"]);
    assert.deepEqual(names("SELECT DISTINCT ON (a) a, b::text, $x$it's$x$ AS s, E'\\'' AS e, c->>'k' FROM t LIMIT 5 OFFSET 2", "postgres"), ["a", "b::text", "s", "e", "c->>'k'"]);
    assert.deepEqual(names("SELECT q'[it's]' AS s, LEVEL, :PARAM.x AS p FROM t START WITH a IS NULL CONNECT BY PRIOR b = a ORDER SIBLINGS BY c", "oracle"), ["S", "LEVEL", "P"]);
    assert.deepEqual(names("SELECT EXTRACT(YEAR FROM d) AS y, a IS DISTINCT FROM b AS z FROM t FETCH FIRST 5 ROWS ONLY", "postgres"), ["y", "z"]);
    assert.equal(tokenize("/* a /* b */ c */ 1", "postgres").length, 1);
    assert.equal(tokenize("/* a /* b */ c", "oracle").length, 1);
});

test("the statement at the cursor is the one that is drawn", () => {
    const at = (sql, place, dialect) => { const { s, e } = statementAt(sql, place, dialect); return sql.slice(s, e).trim(); };
    const script = "UPDATE t SET a = ';';\nSELECT 1;\n\n-- end\n";
    assert.equal(at(script, 3, "sqlite"), "UPDATE t SET a = ';';");
    assert.equal(at(script, 25, "sqlite"), "SELECT 1;");
    assert.equal(at(script, script.length, "sqlite"), "SELECT 1;");
    assert.equal(at("SELECT 1\nGO\nSELECT 2", 15, "sqlserver"), "SELECT 2");
    assert.equal(at("SELECT 1\nGO\nSELECT 2", 15, "sqlite"), "SELECT 1\nGO\nSELECT 2");
    assert.equal(at("BEGIN x; END;\n/\nSELECT 4 / 2 FROM dual", 20, "oracle"), "SELECT 4 / 2 FROM dual");
});

test("a foreign key joins, and without one the names only suggest it", () => {
    const table = (name, key, columns, as = name) => ({ schema: null, name, key, as, columns: [...key, ...columns].map(column => ({ name: column })) });
    const links = [{ schema: null, table: "LINES", columns: ["O", "N"], toSchema: null, toTable: "BOXES", toColumns: ["ORDER_NO", "BOX_NO"] },
        { schema: null, table: "BOXES", columns: ["PACKER"], toSchema: null, toTable: "STAFF", toColumns: ["ID"] }, { schema: null, table: "BOXES", columns: ["CHECKER"], toSchema: null, toTable: "STAFF", toColumns: ["ID"] }];
    const boxes = table("BOXES", ["ORDER_NO", "BOX_NO"], ["PACKER", "CHECKER"], "b"), lines = table("LINES", [], ["O", "N"]), staff = table("STAFF", ["ID"], []);
    assert.deepEqual(waysToJoin(lines, [boxes], links), { declared: true, ways: [[{ own: "O", table: "b", column: "ORDER_NO" }, { own: "N", table: "b", column: "BOX_NO" }]] });
    assert.deepEqual(waysToJoin(boxes, [lines], links).ways, [[{ own: "ORDER_NO", table: "LINES", column: "O" }, { own: "BOX_NO", table: "LINES", column: "N" }]]);
    assert.equal(waysToJoin(staff, [boxes], links).ways.length, 2);
    const guess = (added, ...present) => { const { declared, ways } = waysToJoin(added, present, []); assert.equal(declared, false); return ways.map(([{ own, table: other, column }]) => `${own}=${other}.${column}`); };
    assert.deepEqual(guess(table("BBS_CATEGORY", ["KEY"], ["NAME"]), table("BBS_POST", ["KEY"], ["CATEGORY_KEY", "TITLE"])), ["KEY=BBS_POST.CATEGORY_KEY"]);
    assert.deepEqual(guess(table("Orders", ["Id"], ["CustomerId"]), table("Customers", ["Id"], ["Name"], "c")), ["CustomerId=c.Id"]);
    assert.deepEqual(guess(table("ORDERS", ["ORDER_ID"], ["CUSTOMER_ID"]), table("CUSTOMERS", ["CUSTOMER_ID"], ["NAME"])), ["CUSTOMER_ID=CUSTOMERS.CUSTOMER_ID"]);
    assert.deepEqual(guess(table("V_TOTALS", [], ["ORDER_ID", "NAME"]), table("ORDERS", ["ORDER_ID"], ["NAME"])), ["ORDER_ID=ORDERS.ORDER_ID"]);
    assert.deepEqual(guess(table("A", ["ID"], ["NAME"]), table("B", ["ID"], ["NAME"])), []);
});

test("a query is kept as a view under the name it is given", () => {
    const made = (name, dialect, replace = false) => viewSql("SELECT a FROM t -- all of it\n;\n", dialect, name, replace).sql;
    assert.equal(made("v_open", "sqlite"), "CREATE VIEW v_open AS\nSELECT a FROM t -- all of it");
    assert.equal(made("v_open", "sqlite", true), "BEGIN;\nDROP VIEW IF EXISTS v_open;\nCREATE VIEW v_open AS\nSELECT a FROM t -- all of it\n;\nCOMMIT;");
    assert.match(made("sales.Open orders", "sqlserver", true), /^CREATE OR ALTER VIEW sales\.\[Open orders\] AS\n/);
    assert.match(made("OpenOrders", "postgres", true), /^CREATE OR REPLACE VIEW OpenOrders AS\n/);
    assert.match(made("order", "oracle"), /^CREATE VIEW "order" AS\n/);
});

test("a query is a function, with its bind variables as parameters of the types they are compared with", () => {
    const sql = "SELECT o.ID, ':PARAM.x' AS S\nFROM ORDERS o\nWHERE o.PLACED BETWEEN :PARAM.from AND :PARAM.to AND :param.FROM IS NOT NULL AND o.STATUS IN (:PARAM.status, 'NEW') AND :APP.min < o.TOTAL AND o.NOTE LIKE :PARAM.note AND o.CHANGED < :NOW";
    const types = { ID: "int", PLACED: "date", STATUS: "varchar(20)", TOTAL: "decimal(10,2)" }, read = name => name === "ORDERS" ? Object.entries(types).map(([column, type]) => ({ name: column, type })) : null;
    assert.deepEqual(bindsOf(sql, "sqlserver"), [":PARAM.from", ":PARAM.to", ":PARAM.status", ":APP.min", ":PARAM.note", ":NOW"]);
    assert.equal(functionSql(sql, "sqlserver", "OpenOrders", [], read), "CREATE OR ALTER FUNCTION OpenOrders(@from date, @to date, @status varchar(20), @min decimal(10,2), @note nvarchar(4000), @NOW datetime2) RETURNS TABLE AS RETURN\n"
        + "SELECT o.ID, ':PARAM.x' AS S\nFROM ORDERS o\nWHERE o.PLACED BETWEEN @from AND @to AND @from IS NOT NULL AND o.STATUS IN (@status, 'NEW') AND @min < o.TOTAL AND o.NOTE LIKE @note AND o.CHANGED < @NOW;");
    assert.equal(functionSql("SELECT id, name AS \"Name\" FROM staff WHERE name = :PARAM.Name", "postgres", "ByName", [{ name: "id", type: "integer" }, { name: "Name", type: "text" }]),
        'CREATE OR REPLACE FUNCTION byname(name text) RETURNS TABLE (id integer, "Name" text)\nLANGUAGE sql STABLE AS $$\nSELECT id, name AS "Name" FROM staff WHERE name = byname.name\n$$;');
    assert.match(functionSql("SELECT '$$' AS a, :PARAM.x, :APP.x", "postgres", "f", []), /^CREATE OR REPLACE FUNCTION f\(x text, app_x text\) .* AS \$query\$\n.*f\.x, f\.app_x\n\$query\$;$/s);
});

// The plugin's database tests run the statements in this file, so it has to hold what the builder writes today.
test("the statements the databases are tested with are the builder's own", async () => {
    const file = new URL("../../plugins/Sql/tests/builder-statements.json", import.meta.url);
    assert.deepEqual(JSON.parse(await readFile(file, "utf8")), all(), "Run node plugins/Sql/tests/ui/builder-statements.mjs");
});
