// Statements built by random edits, the same ones every time, for the plugin's tests to run on each database. Run this file to write them
// to builder-statements.json after a change to what the builder writes.
import { writeFile } from "node:fs/promises";
import { fileURLToPath } from "node:url";
import { functionSql, Query, readAll, viewSql, waysToJoin } from "../../src/wwwroot/App_Plugins/AppBlocks/sql-model.js";

const columns = {
    AB_STAFF: ["STAFF_ID", "NAME", "MANAGER_ID"], AB_CUSTOMERS: ["CUSTOMER_ID", "NAME", "REGION", "REP_ID"],
    AB_ORDERS: ["ORDER_ID", "CUSTOMER_ID", "STATUS", "TAKEN_BY"], AB_LINES: ["ORDER_ID", "LINE_NO", "QUANTITY", "KEY"],
};
const keys = { AB_STAFF: ["STAFF_ID"], AB_CUSTOMERS: ["CUSTOMER_ID"], AB_ORDERS: ["ORDER_ID"], AB_LINES: ["ORDER_ID", "LINE_NO"] };
const link = (table, column, toTable, toColumn) => ({ schema: null, table, columns: [column], toSchema: null, toTable, toColumns: [toColumn] });
const links = [link("AB_STAFF", "MANAGER_ID", "AB_STAFF", "STAFF_ID"), link("AB_CUSTOMERS", "REP_ID", "AB_STAFF", "STAFF_ID"), link("AB_ORDERS", "CUSTOMER_ID", "AB_CUSTOMERS", "CUSTOMER_ID"),
    link("AB_ORDERS", "TAKEN_BY", "AB_STAFF", "STAFF_ID"), link("AB_LINES", "ORDER_ID", "AB_ORDERS", "ORDER_ID")];
const texts = new Set(["NAME", "REGION", "STATUS"]);
const starts = ["", "", "SELECT o.ORDER_ID, c.NAME\nFROM AB_ORDERS o, AB_CUSTOMERS c\nWHERE o.CUSTOMER_ID = c.CUSTOMER_ID",
    "SELECT c.REGION, COUNT(*) AS N, MAX(o.ORDER_ID) + 1 AS M\nFROM AB_CUSTOMERS c\nLEFT JOIN AB_ORDERS o ON o.CUSTOMER_ID = c.CUSTOMER_ID\nWHERE c.REGION = 'N' OR c.NAME LIKE 'A%'\nGROUP BY c.REGION\nHAVING COUNT(*) > 1\nORDER BY N DESC",
    "SELECT CASE WHEN STATUS = 'NEW' THEN 1 ELSE 0 END AS IS_NEW, -- first\n       TAKEN_BY\nFROM AB_ORDERS",
    "WITH t AS (SELECT CUSTOMER_ID, COUNT(*) AS N FROM AB_ORDERS GROUP BY CUSTOMER_ID)\nSELECT t.N FROM t"];

function walk(dialect, seed) {
    let state = seed;
    const below = n => { state = (Math.imul(state, 1103515245) + 12345) & 0x7fffffff; return Math.floor(state / 0x80000000 * n); };
    const pick = list => list[below(list.length)], fold = name => dialect === "postgres" ? name.toLowerCase() : name;
    const known = table => columns[table?.toUpperCase()]?.map(name => ({ name: fold(name) })) ?? null;
    const query = new Query(pick(starts), dialect);
    query.read = written => known(written);
    const edits = [
        () => {
            if (query.sources.length > 3) return;
            const name = pick(Object.keys(columns)), folded = list => list.map(fold), present = query.sources.filter(source => known(source.table)).map(source => ({ name: fold(source.table.toUpperCase()), as: source.name, key: folded(keys[source.table.toUpperCase()]), columns: known(source.table) }));
            const { ways } = waysToJoin({ name: fold(name), key: folded(keys[name]), columns: known(name) }, present, links.map(entry => ({ ...entry, table: fold(entry.table), columns: folded(entry.columns), toTable: fold(entry.toTable), toColumns: folded(entry.toColumns) })));
            query.addTable([fold(name)], ways.length ? pick(ways) : []);
        },
        ...Array(3).fill(() => { const source = pick(query.sources), column = pick(query.columns(source)).name; if (query.itemIndex(source.name, column) < 0) query.addColumn(source, column); }),
        () => { if (!query.select.items[0].star) query.removeItem(below(query.select.items.length)); },
        () => { const i = below(query.select.items.length), item = query.select.items[i], ref = item.argumentRef ?? item.ref; if (ref && !item.star) query.setAggregate(i, pick([null, "COUNT", "MIN", "COUNT DISTINCT", texts.has(ref.column.toUpperCase()) ? "MAX" : "SUM"])); },
        () => { const source = pick(query.sources); query.addCondition(`${query.columnText(source, pick(query.columns(source)).name)} IS NOT NULL`); },
        () => { const total = query.select.items.find(item => item.totals); if (total) query.addCondition(`${total.expression} IS NOT NULL`, true); },
        () => { if (query.sources.length > 1) query.removeTable(below(query.sources.length)); },
        () => { const n = below(query.sources.length); if (query.select.from[n].condition) query.setJoin(n, pick(["INNER", "LEFT", "RIGHT", "FULL"])); },
        () => { const i = below(query.select.items.length); if (!query.select.items[i].star) query.setAlias(i, pick([null, `Total ${i}`, `COLUMN_${i}`])); },
        () => { const item = pick(query.select.items); if (!item.star) query.setSort(item, pick(["ASC", "DESC", null])); },
        () => { const n = below(query.sources.length), alias = pick(["x", "y", "Big name"]); if (!query.sources.some(source => source.name === alias)) query.rename(n, alias); },
        () => { const n = 1 + below(query.sources.length); if (query.select.from[n]?.on.length) query.unlink(n, 0); },
    ];
    const made = [];
    for (let step = 0; step < 14; step++) {
        const before = query.sql;
        if (query.select) pick(edits)(); else edits[0]();
        // A condition on a total outlives the total it was about, and then the query has nothing to group.
        if (query.sql !== before && !(query.select?.having && !query.select.items.some(item => item.totals))) made.push(query.sql);
    }
    return made;
}

/** By dialect: the last statements of as many walks. */
export function statements(walks = 24) {
    return Object.fromEntries(["sqlite", "sqlserver", "postgres", "oracle"].map(dialect => [dialect,
        [...new Set(Array.from({ length: walks }, (_, seed) => walk(dialect, seed * 7919 + 11).slice(-2)).flat())].filter(sql => sql)]));
}

const kept = `-- kept
WITH o AS (SELECT CUSTOMER_ID, STATUS, TAKEN_BY FROM AB_ORDERS)
SELECT c.NAME, o.TAKEN_BY
FROM AB_CUSTOMERS c
JOIN o ON o.CUSTOMER_ID = c.CUSTOMER_ID`;
/** By dialect: a query kept as a view and replaced, and as a function where there are such, each then read and dropped. */
export const saved = Object.fromEntries(["sqlite", "sqlserver", "postgres", "oracle"].map(dialect => {
    const view = viewSql(kept + " -- last\n;", dialect, "AB_KEPT", false), list = [view.sql, viewSql(kept + " -- last", dialect, "AB_KEPT", true).sql, readAll(view.written), `DROP VIEW ${view.written}`];
    const int = dialect === "postgres" ? "integer" : "int", text = dialect === "postgres" ? "character varying(50)" : "varchar(50)";
    const types = { ORDER_ID: int, CUSTOMER_ID: int, STATUS: text, TAKEN_BY: int, NAME: text, REGION: text, REP_ID: int };
    const read = name => columns[name.toUpperCase()]?.map(column => ({ name: column, type: types[column] })) ?? null;
    if (["sqlserver", "postgres"].includes(dialect)) list.push(
        functionSql(`${kept}\nWHERE c.REGION = :PARAM.region AND (:PARAM.taken IS NULL OR o.TAKEN_BY IN (:PARAM.taken, 3)) AND c.NAME <> :USER_NAME AND :NOW > '2020-01-01' -- last`, dialect, "AbKept",
            [{ name: "name", type: text }, { name: "taken_by", type: int }], read),
        `SELECT * FROM ${dialect === "sqlserver" ? "dbo." : ""}AbKept('N', 1, 'x', '2026-01-01')`, "DROP FUNCTION AbKept");
    return [dialect, list];
}));
export const all = walks => ({ ...statements(walks), saved });

if (process.argv[1] === fileURLToPath(import.meta.url))
    await writeFile(new URL("../builder-statements.json", import.meta.url), JSON.stringify(all(Number(process.argv[2]) || undefined), null, 1) + "\n");
