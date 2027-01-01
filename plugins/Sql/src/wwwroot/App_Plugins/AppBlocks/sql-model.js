// The query behind the builder. The SQL text is the only truth: parse() describes it with the place of every part in the text, and each
// edit is a small change at one of those places, so whatever the diagram does not understand stays as it was typed.

const words = text => new Set(text.split(" "));
// Words that cannot be a name without quotes, so a name ends before them.
const keywords = words("SELECT FROM WHERE GROUP HAVING ORDER UNION EXCEPT INTERSECT MINUS LIMIT OFFSET FETCH FOR WINDOW QUALIFY JOIN INNER LEFT RIGHT FULL CROSS OUTER "
    + "NATURAL ON USING START CONNECT AND OR NOT IN IS NULL LIKE BETWEEN CASE WHEN THEN ELSE END AS BY DISTINCT ALL WITH EXISTS OVER APPLY COLLATE ESCAPE OPTION SET VALUES");
// Words that at least one of the databases keeps for itself. Quoting one that did not need it does no harm.
const reserved = words("ACCESS ADD ALTER ANALYSE ANALYZE ANY ARRAY ASC ASYMMETRIC AUDIT AUTHORIZATION BACKUP BEGIN BINARY BOTH BREAK BROWSE BULK CAST CHAR CHECK CHECKPOINT "
    + "CLOSE CLUSTER CLUSTERED COALESCE COLUMN COMMENT COMMIT COMPRESS COMPUTE CONCURRENTLY CONSTRAINT CONTAINS CONTINUE CONVERT CREATE CURRENT CURRENT_DATE CURRENT_ROLE "
    + "CURRENT_TIME CURRENT_TIMESTAMP CURRENT_USER CURSOR DATABASE DATE DBCC DEALLOCATE DECIMAL DECLARE DEFAULT DEFERRABLE DELETE DENY DESC DISK DISTRIBUTED DO DOUBLE DROP "
    + "DUMP ERRLVL EXCLUSIVE EXEC EXECUTE EXIT EXTERNAL FALSE FILE FILLFACTOR FLOAT FOREIGN FREETEXT FREEZE FUNCTION GLOB GOTO GRANT HOLDLOCK IDENTIFIED IDENTITY IF ILIKE "
    + "IMMEDIATE INCREMENT INDEX INDEXED INITIAL INITIALLY INSERT INTEGER INTO ISNULL KEY KILL KIND LABEL LATERAL LEADING LEVEL LINENO LINK LOAD LOCALTIME LOCALTIMESTAMP "
    + "LOCK LONG MATCH MAXEXTENTS MERGE MLSLABEL MODE MODIFY NATIONAL NOAUDIT NOCHECK NOCOMPRESS NOCYCLE NONCLUSTERED NOTHING NOTNULL NOWAIT NULLIF NUMBER OF OFF OFFLINE "
    + "OFFSETS ONLINE ONLY OPEN OPENDATASOURCE OPENQUERY OPENROWSET OPENXML OVERLAPS PCTFREE PERCENT PIVOT PLACING PLAN PRECISION PRIMARY PRINT PRIOR PRIVILEGES PROC "
    + "PROCEDURE PUBLIC RAISERROR RAW READ READTEXT RECONFIGURE REFERENCES REGEXP RENAME REPLICATION RESOURCE RESTORE RESTRICT RETURN RETURNING REVERT REVOKE ROLLBACK ROW "
    + "ROWCOUNT ROWGUIDCOL ROWID ROWNUM ROWS RULE SAVE SCHEMA SECURITYAUDIT SESSION SESSION_USER SETUSER SHARE SHUTDOWN SIMILAR SIZE SMALLINT SOME STATISTICS SUCCESSFUL "
    + "SYMMETRIC SYNONYM SYSDATE SYSTEM_USER TABLE TABLESAMPLE TEXTSIZE TO TOP TRAILING TRAN TRANSACTION TRIGGER TRUE TRUNCATE TRY_CONVERT UID UNIQUE UNPIVOT UPDATE "
    + "UPDATETEXT USE USER VALIDATE VALUE VARCHAR VARCHAR2 VARIADIC VARYING VERBOSE VIEW WAITFOR WHENEVER WHILE WITHIN WRITETEXT");
export const AGGREGATES = ["COUNT", "SUM", "AVG", "MIN", "MAX"];
const aggregates = new Set([...AGGREGATES, ...words("COUNT_BIG LISTAGG STRING_AGG GROUP_CONCAT ARRAY_AGG JSON_AGG JSONB_AGG XMLAGG MEDIAN STDDEV STDDEV_POP STDDEV_SAMP STDEV "
    + "STDEVP VARIANCE VAR VARP VAR_POP VAR_SAMP TOTAL BOOL_AND BOOL_OR EVERY CHECKSUM_AGG GROUPING CORR PERCENTILE_CONT PERCENTILE_DISC")]);
const joinWords = words("JOIN INNER LEFT RIGHT FULL CROSS OUTER NATURAL");

/** SQL that is not right, at a place in the text. */
export class SqlError extends Error { constructor(message, at) { super(message); this.at = at; } }
/** SQL that may well be right, and has no diagram. */
export class NoDiagram extends SqlError { }

// ---- reading ----

/** The parts of a statement: t is str, name (in quotes), word, num, bind or op; s and e are where it starts and ends; u is it in capitals. */
export function tokenize(sql, dialect) {
    const tokens = [], length = sql.length;
    const nested = dialect === "sqlserver" || dialect === "postgres", brackets = dialect === "sqlserver" || dialect === "sqlite";
    let at = 0;
    const push = (t, e, s = at) => { const v = sql.slice(s, e); tokens.push({ t, s, e, v, u: v.toUpperCase() }); at = e; };
    const quoted = (close, from = at + 1) => {
        for (;;) {
            const e = sql.indexOf(close, from);
            if (e < 0) throw new SqlError(`${sql[at]} is not closed`, at);
            if (sql[e + 1] !== close) return e + 1;
            from = e + 2;
        }
    };
    while (at < length) {
        const rest = pattern => { pattern.lastIndex = at; return pattern.exec(sql)?.[0].length; };
        const c = sql[at], d = sql[at + 1];
        let n;
        if (/\s/.test(c)) at++;
        else if (c === "-" && d === "-") { const e = sql.indexOf("\n", at); at = e < 0 ? length : e; }
        else if (c === "/" && d === "*") {
            let depth = 1, e = at + 2;
            while (depth && e < length) {
                if (sql.startsWith("*/", e)) { depth--; e += 2; }
                else if (nested && sql.startsWith("/*", e)) { depth++; e += 2; }
                else e++;
            }
            if (depth) throw new SqlError("/* is not closed", at);
            at = e;
        }
        else if (dialect === "oracle" && /q/i.test(c) && d === "'") {
            const open = sql[at + 2], close = { "[": "]", "(": ")", "{": "}", "<": ">" }[open] ?? open, e = sql.indexOf(close + "'", at + 3);
            if (e < 0) throw new SqlError("q' is not closed", at);
            push("str", e + 2);
        }
        else if (dialect === "postgres" && c === "$" && (n = rest(/\$(?:[\p{L}_][\p{L}\p{N}_]*)?\$/uy))) {
            const tag = sql.slice(at, at + n), e = sql.indexOf(tag, at + n);
            if (e < 0) throw new SqlError(`${tag} is not closed`, at);
            push("str", e + n);
        }
        else if (dialect === "postgres" && /e/i.test(c) && d === "'") {
            n = rest(/e'(?:[^'\\]|\\[^]|'')*'/iy);
            if (!n) throw new SqlError("' is not closed", at);
            push("str", at + n);
        }
        else if (c === "'") push("str", quoted("'"));
        else if (c === '"' || c === "`") push("name", quoted(c));
        else if (c === "[" && brackets) push("name", quoted("]"));
        else if ((c === "N" || c === "n") && d === "'") push("str", quoted("'", at + 2));
        else if (c === ":" && sql[at - 1] !== ":" && (n = rest(/:[A-Za-z_]\w*(?:\.\w+)?/y))) push("bind", at + n);
        else if (c === "@" && (n = rest(/@@?\w+/y))) push("bind", at + n);
        else if (c === "{" && (n = rest(/\{\{?\w+\}?\}/y))) push("bind", at + n);
        else if ((n = rest(/(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?/y))) push("num", at + n);
        else if ((n = rest(/[\p{L}_#][\p{L}\p{N}_#$]*/uy))) push("word", at + n);
        else push("op", at + (rest(/<>|<=|>=|!=|\|\||::|->>|->|=>/y) ?? 1));
    }
    return tokens;
}

/** A name without its quotes. */
const bare = ({ t, v }) => t !== "name" ? v : v[0] === "[" ? v.slice(1, -1).replaceAll("]]", "]") : v.slice(1, -1).replaceAll(v[0] + v[0], v[0]);
export const same = (a, b) => a != null && b != null && a.toUpperCase() === b.toUpperCase();
/** A name as the database keeps it: PostgreSQL and Oracle turn one without quotes into small or capital letters. */
const kept = (token, dialect) => token.t !== "word" ? bare(token) : dialect === "postgres" ? token.v.toLowerCase() : dialect === "oracle" ? token.u : token.v;
const isName = token => token?.t === "name" || token?.t === "word";

const clauseWords = words("FROM WHERE HAVING UNION EXCEPT INTERSECT MINUS LIMIT FETCH QUALIFY");
const comparisons = words("= <> != < > <= >= ^=");

class Parser {
    constructor(sql, dialect) {
        this.sql = sql;
        this.dialect = dialect;
        this.tokens = tokenize(sql, dialect);
        this.i = 0;
    }
    at(offset = 0) { return this.tokens[this.i + offset]; }
    before(i, word) { return this.tokens[i - 1]?.u === word; }
    fail(message, token = this.at()) { throw new SqlError(message, token?.s ?? this.sql.length); }
    undrawn(message, token = this.at()) { throw new NoDiagram(message, token?.s ?? 0); }
    /** Whether a word stands here as itself, not as a name after a dot or in quotes. */
    is(word, i = this.i) { const token = this.tokens[i]; return token?.t === "word" && token.u === word && !this.before(i, "."); }
    take(word) { return this.is(word) ? this.tokens[this.i++] : null; }
    expect(text) {
        const token = this.at();
        if (!token || token.u !== text || token.t === "name") this.fail(`Expected ${text}${token ? ` before ${token.v}` : ""}`);
        this.i++;
        return token;
    }
    /** From token a up to b: its place in the text, the text, and the tokens. */
    span(a, b) { const s = this.tokens[a].s, e = this.tokens[b - 1].e; return { s, e, text: this.sql.slice(s, e), a, b }; }
    close(i) {
        let depth = 0;
        for (let n = i; n < this.tokens.length; n++) {
            const { v } = this.tokens[n];
            if (v === "(") depth++;
            else if (v === ")" && --depth === 0) return n;
        }
        return this.fail("( is not closed", this.tokens[i]);
    }
    skipBrackets() { this.i = this.close(this.i) + 1; }

    /** Whether a clause begins here, or a join when those end what is being read. */
    stops(i, joins) {
        const token = this.tokens[i], next = this.tokens[i + 1];
        if (token.t !== "word" || this.before(i, ".") || this.before(i, "AS")) return false;
        switch (token.u) {
            // IS DISTINCT FROM is a comparison, and EXTRACT(YEAR FROM d) is inside brackets.
            case "FROM": return !(this.before(i, "DISTINCT") && ["IS", "NOT"].includes(this.tokens[i - 2]?.u));
            case "GROUP": case "ORDER": return next?.u === "BY";
            case "OFFSET": return next?.t === "num" || next?.t === "bind" || next?.v === "(";
            case "START": case "CONNECT": return next?.u === "WITH" || next?.u === "BY";
            case "WINDOW": return this.tokens[i + 2]?.u === "AS";
            case "FOR": return ["UPDATE", "XML", "JSON", "SHARE", "READ", "NO", "KEY"].includes(next?.u);
            case "OPTION": return next?.v === "(";
        }
        if (clauseWords.has(token.u)) return true;
        if (!joins) return false;
        if (token.u === "JOIN" || token.u === "NATURAL") return true;
        if (["INNER", "LEFT", "RIGHT", "FULL"].includes(token.u)) return ["JOIN", "OUTER", "LOOP", "HASH", "MERGE"].includes(next?.u);
        return (token.u === "CROSS" || token.u === "OUTER") && ["JOIN", "APPLY"].includes(next?.u);
    }
    /** An expression: up to the next clause, comma or closing bracket outside every bracket. */
    expression({ comma = true, joins = false } = {}) {
        const from = this.i;
        while (this.i < this.tokens.length) {
            const { v, t } = this.at();
            if (v === "(") { this.skipBrackets(); continue; }
            if (t === "op" && (v === ")" || v === ";" || comma && v === ",") || this.stops(this.i, joins)) break;
            this.i++;
        }
        if (this.i === from) this.fail(this.at() ? `Something is missing before ${this.at().v}` : `Something is missing after ${this.tokens[from - 1]?.v}`);
        return this.span(from, this.i);
    }
    list(read, options) {
        const items = [];
        do items.push(read(this.expression(options))); while (this.at()?.v === "," && ++this.i);
        return items;
    }

    /** COLUMN, TABLE.COLUMN or SCHEMA.TABLE.COLUMN between two tokens, and nothing else. */
    ref(a, b) {
        if ((b - a) % 2 === 0) return null;
        const names = [];
        for (let i = a; i < b; i++) {
            const token = this.tokens[i];
            if ((i - a) % 2) { if (token.v !== ".") return null; continue; }
            const star = token.v === "*" && i === b - 1 && i > a;
            if (!star && !(token.t === "name" || token.t === "word" && (i > a || !keywords.has(token.u)))) return null;
            names.push(bare(token));
        }
        return { table: names.at(-2) ?? null, column: names.at(-1) };
    }
    /** The conditions joined by AND. Null when an OR joins them, because they then belong together. */
    conditions({ a, b }) {
        const found = [];
        let start = a, between = 0, cases = 0;
        for (let i = a; i < b; i++) {
            const token = this.tokens[i];
            if (token.v === "(") { i = this.close(i); continue; }
            if (token.t !== "word" || this.before(i, ".")) continue;
            if (token.u === "CASE") cases++;
            else if (token.u === "END" && cases) cases--;
            else if (cases) continue;
            else if (token.u === "OR") return [{ ...this.span(a, b), or: true }];
            else if (token.u === "BETWEEN") between++;
            else if (token.u === "AND") {
                // The AND of BETWEEN x AND y.
                if (between) { between--; continue; }
                if (i === start) this.fail("Something is missing before AND", token);
                found.push(this.span(start, i));
                start = i + 1;
            }
        }
        if (start >= b) this.fail("Something is missing after AND", this.tokens[start]);
        found.push(this.span(start, b));
        return found.map(condition => this.condition(condition));
    }
    /** What a condition compares: two columns of two tables, which is a line on the diagram, or a column with something else. */
    condition(part) {
        const { a, b } = part, tokens = this.tokens;
        let operator = -1, several = false;
        for (let i = a; i < b; i++) {
            if (tokens[i].v === "(") { i = this.close(i); continue; }
            if (tokens[i].t !== "op" || !comparisons.has(tokens[i].v)) continue;
            several = operator >= 0;
            operator = i;
        }
        if (operator > a && !several) {
            // Oracle's (+) stands on the side that may have no match.
            const marked = end => ["(", "+", ")"].every((v, n) => tokens[end - 3 + n]?.v === v);
            const leftMarked = marked(operator), rightMarked = marked(b);
            const left = this.ref(a, operator - (leftMarked ? 3 : 0)), right = this.ref(operator + 1, b - (rightMarked ? 3 : 0));
            if (left?.table && right?.table && !same(left.table, right.table))
                return { ...part, link: { left, right, operator: tokens[operator].v, outer: leftMarked ? "left" : rightMarked ? "right" : null } };
        }
        for (let end = Math.min(b - 1, a + 5); end > a; end--) {
            const column = this.ref(a, end), next = tokens[end];
            if (column && (comparisons.has(next.v) || ["IN", "LIKE", "BETWEEN", "IS", "NOT", "ILIKE"].includes(next.u))) return { ...part, column, columnEnd: tokens[end - 1].e };
        }
        return part;
    }
    /** SQLite's MIN and MAX of several values compare those, and total nothing. */
    several(name, open) {
        if (!["MIN", "MAX"].includes(name.u)) return false;
        for (let i = open + 1, end = this.close(open); i < end; i++) {
            if (this.tokens[i].v === "(") i = this.close(i);
            else if (this.tokens[i].v === ",") return true;
        }
        return false;
    }
    /** Whether an expression totals rows. A window function and a subquery do not, whatever they hold. */
    totals(a, b) {
        for (let i = a; i < b; i++) {
            if (this.tokens[i].v !== "(") continue;
            const close = this.close(i), named = this.tokens[i - 1];
            if (["SELECT", "WITH"].includes(this.tokens[i + 1]?.u)) { i = close; continue; }
            if (i > a && named.t === "word" && aggregates.has(named.u) && !this.several(named, i)) {
                let after = close + 1;
                while (["FILTER", "WITHIN", "KEEP"].includes(this.tokens[after]?.u)) after = this.close(this.tokens[after].u === "WITHIN" ? after + 2 : after + 1) + 1;
                if (this.tokens[after]?.u !== "OVER") return true;
                i = close;
            }
        }
        return false;
    }

    query() {
        const start = this.i, query = { ctes: [], parts: [], order: null };
        if (this.take("WITH")) {
            this.take("RECURSIVE");
            do {
                const name = this.tokens[this.i++];
                if (!isName(name)) this.fail("Expected a name after WITH", name);
                let columns = null;
                if (this.at()?.v === "(") columns = this.names();
                this.expect("AS");
                if (this.take("NOT")) this.expect("MATERIALIZED"); else this.take("MATERIALIZED");
                this.expect("(");
                const inner = this.query();
                this.expect(")");
                query.ctes.push({ name: bare(name), columns, query: inner });
            } while (this.at()?.v === "," && ++this.i);
        }
        let operator = null;
        for (;;) {
            if (this.at()?.v === "(") {
                this.i++;
                const inner = this.query();
                this.expect(")");
                query.parts.push({ operator, query: inner });
            } else if (this.take("VALUES")) query.parts.push({ operator, values: this.expression({ comma: false }) });
            else query.parts.push({ operator, select: this.select() });
            query.parts.at(-1).e = this.tokens[this.i - 1].e;
            if (!["UNION", "EXCEPT", "INTERSECT", "MINUS"].some(word => this.is(word))) break;
            const from = this.i++;
            this.take("ALL") ?? this.take("DISTINCT");
            operator = this.span(from, this.i).text.toUpperCase().replace(/\s+/g, " ");
        }
        if (this.is("ORDER") && this.at(1)?.u === "BY") {
            const from = this.i;
            this.i += 2;
            if (this.at()?.u === "SIBLINGS") this.i++;
            const items = this.list(part => this.sort(part));
            query.order = { items, ...this.span(from, this.i) };
        }
        // LIMIT, FETCH, FOR UPDATE and the like stay as they are.
        if (this.at() && this.at().v !== ")" && this.at().v !== ";") {
            if (!["LIMIT", "OFFSET", "FETCH", "FOR", "OPTION", "WITH"].includes(this.at().u)) this.fail(`${this.at().v} does not belong here`);
            while (this.at() && this.at().v !== ")" && this.at().v !== ";") { if (this.at().v === "(") this.skipBrackets(); else this.i++; }
        }
        return Object.assign(query, this.span(start, this.i));
    }
    names() {
        const open = this.i;
        this.skipBrackets();
        return this.tokens.slice(open + 1, this.i - 1).filter(isName).map(token => kept(token, this.dialect));
    }
    sort(part) {
        let { b } = part, direction = "ASC";
        const tokens = this.tokens;
        if (tokens[b - 2]?.u === "NULLS") b -= 2;
        const nulls = b < part.b ? " " + this.span(b, part.b).text : "";
        if (b - 1 > part.a && ["ASC", "DESC"].includes(tokens[b - 1].u)) { direction = tokens[b - 1].u; b--; }
        return { ...part, expression: this.span(part.a, b).text, ref: this.ref(part.a, b), direction, nulls };
    }
    item(part) {
        const tokens = this.tokens;
        let { a, b } = part, alias = null;
        const last = tokens[b - 1], before = tokens[b - 2];
        const ends = before && (["name", "num", "str", "bind"].includes(before.t) || before.v === ")" || before.t === "word" && (!keywords.has(before.u) || ["END", "NULL"].includes(before.u)));
        if (b - a >= 3 && before.t === "word" && before.u === "AS") { alias = last; b -= 2; }
        else if (b - a >= 2 && ends && (last.t === "name" || last.t === "word" && !keywords.has(last.u))) { alias = last; b--; }
        else if (this.dialect === "sqlserver" && b - a >= 3 && tokens[a + 1].v === "=" && isName(tokens[a])) { alias = tokens[a]; a += 2; }
        const expression = this.span(a, b), ref = this.ref(a, b);
        const item = { ...part, expression: expression.text, es: expression.s, ee: expression.e, alias: alias && bare(alias), aliasText: alias?.v, ref, totals: this.totals(a, b) };
        item.star = tokens[b - 1].v === "*" && (b - a === 1 || !!ref);
        item.query = tokens.slice(a, b).some(token => token.t === "word" && token.u === "SELECT");
        item.windowed = tokens.slice(a, b).some(token => token.t === "word" && token.u === "OVER");
        item.constant = b - a === 1 && ["str", "num", "bind"].includes(tokens[a].t) || b - a === 1 && tokens[a].u === "NULL";
        if (!ref && !item.star && AGGREGATES.includes(tokens[a].u) && tokens[a].t === "word" && tokens[a + 1]?.v === "(" && this.close(a + 1) === b - 1 && !this.several(tokens[a], a + 1)) {
            const distinct = tokens[a + 2].u === "DISTINCT", from = a + 2 + (distinct ? 1 : 0);
            if (from < b - 1) Object.assign(item, { aggregate: tokens[a].u + (distinct ? " DISTINCT" : ""), argument: this.span(from, b - 1), argumentRef: this.ref(from, b - 1) });
        }
        item.name = item.star ? null : alias ? kept(alias, this.dialect) : ref ? kept(tokens[b - 1], this.dialect) : null;
        return item;
    }
    source() {
        const start = this.i, source = {};
        this.take("LATERAL");
        if (this.at()?.v === "(") {
            if (!["SELECT", "WITH", "(", "VALUES"].includes(this.at(1)?.u)) this.undrawn("Joins in brackets have no diagram");
            this.i++;
            source.kind = "query";
            source.query = this.query();
            this.expect(")");
        } else {
            const from = this.i;
            if (!isName(this.at()) || keywords.has(this.at().u) && this.at().t === "word") this.fail(this.at() ? `Expected a table before ${this.at().v}` : "Expected a table");
            this.i++;
            while (this.at()?.v === ".") { this.i += 2; if (!isName(this.at(-1))) this.fail("Expected a name after .", this.at(-1)); }
            source.kind = "table";
            source.path = this.tokens.slice(from, this.i).filter(token => token.v !== ".").map(bare);
            source.table = source.path.at(-1);
            source.tableText = this.at(-1).v;
            source.written = this.span(from, this.i).text;
            if (this.at()?.v === "(") { this.skipBrackets(); source.kind = "function"; }
        }
        source.bodyEnd = this.tokens[this.i - 1].e;
        const as = this.take("AS"), next = this.at();
        let alias = null;
        if (next && (next.t === "name" || next.t === "word" && (as || !keywords.has(next.u)))) {
            if (next.t === "word" && ["PIVOT", "UNPIVOT", "MATCH_RECOGNIZE", "MODEL", "TABLESAMPLE"].includes(next.u) && !as) this.undrawn(`${next.u} has no diagram`);
            alias = this.tokens[this.i++];
            if (this.at()?.v === "(") source.columns = this.names();
        } else if (as) this.fail("Expected a name after AS");
        source.aliasEnd = this.tokens[this.i - 1].e;
        if (this.at()?.t === "word" && ["PIVOT", "UNPIVOT", "MATCH_RECOGNIZE", "MODEL"].includes(this.at().u)) this.undrawn(`${this.at().u} has no diagram`);
        if (this.is("WITH") && this.at(1)?.v === "(") { this.i++; this.skipBrackets(); }
        source.alias = alias && bare(alias);
        source.name = source.alias ?? source.table ?? "";
        source.nameText = alias?.v ?? source.tableText ?? "";
        return Object.assign(source, this.span(start, this.i));
    }
    from() {
        const sources = [{ join: null, source: this.source(), on: [] }];
        for (;;) {
            const start = this.i, token = this.at();
            if (!token) break;
            if (token.v === ",") { this.i++; sources.push(this.joined(start, "COMMA")); continue; }
            if (!joinWords.has(token.u) || !this.stops(this.i, true)) break;
            const written = [];
            do written.push(this.tokens[this.i++].u); while (!["JOIN", "APPLY"].includes(written.at(-1)) && this.at());
            const type = written.includes("APPLY") ? written.join(" ") : written.includes("NATURAL") ? "NATURAL" : written.find(word => ["LEFT", "RIGHT", "FULL", "CROSS"].includes(word)) ?? "INNER";
            sources.push(this.joined(start, type));
        }
        return sources;
    }
    joined(start, join) {
        const word = this.span(start, this.i), entry = { join, word, source: this.source(), on: [] };
        if (this.take("ON")) { entry.condition = this.expression({ joins: true }); entry.on = this.conditions(entry.condition); }
        else if (this.take("USING")) { const from = this.i; entry.using = this.names(); entry.usingText = this.span(from, this.i).text; }
        // SQLite takes a join with no condition.
        else if (["INNER", "LEFT", "RIGHT", "FULL"].includes(join) && this.dialect !== "sqlite") this.fail(`Expected ON${this.at() ? ` before ${this.at().v}` : ""}`);
        return Object.assign(entry, this.span(start, this.i));
    }
    clause(name) {
        const start = this.i - 1, body = this.expression({ comma: false });
        return { name, body, conditions: this.conditions(body), ...this.span(start, this.i) };
    }
    select() {
        const start = this.i, select = { from: [], where: null, group: null, having: null, other: [] };
        this.expect("SELECT");
        for (;;) {
            if (this.is("DISTINCT") || this.is("UNIQUE")) {
                select.distinct = this.span(this.i, this.i + 1);
                this.i++;
                if (this.take("ON")) { this.skipBrackets(); select.distinct.on = true; }
            } else if (this.is("TOP") && (this.at(1)?.v === "(" || this.at(1)?.t === "num" || this.at(1)?.t === "bind")) {
                this.i++;
                if (this.at().v === "(") this.skipBrackets(); else this.i++;
                this.take("PERCENT");
                if (this.take("WITH")) this.i++;
            } else if (!this.take("ALL")) break;
        }
        const first = this.i;
        select.items = this.list(part => this.item(part));
        select.itemSpan = this.span(first, this.i);
        if (this.is("INTO")) this.undrawn("SELECT INTO has no diagram");
        if (this.take("FROM")) { const from = this.i; select.from = this.from(); select.fromSpan = this.span(from, this.i); }
        if (this.take("WHERE")) select.where = this.clause("WHERE");
        while (this.at() && ["START", "CONNECT"].includes(this.at().u) && this.stops(this.i)) {
            const from = this.i;
            this.i += 2;
            this.take("NOCYCLE");
            this.expression({ comma: false });
            select.other.push(this.span(from, this.i));
        }
        if (this.is("GROUP") && this.at(1)?.u === "BY") {
            const from = this.i;
            this.i += 2;
            const items = this.list(part => ({ ...part, ref: this.ref(part.a, part.b) }));
            select.group = { items, ...this.span(from, this.i) };
        }
        if (this.take("HAVING")) select.having = this.clause("HAVING");
        for (const word of ["WINDOW", "QUALIFY"]) if (this.is(word) && this.stops(this.i)) { const from = this.i++; this.expression({ comma: false }); select.other.push(this.span(from, this.i)); }
        return Object.assign(select, this.span(start, this.i));
    }
}

/** Reads one query. Null for text that holds none; a SqlError says where it stopped making sense. */
export function parse(sql, dialect) {
    const parser = new Parser(sql, dialect);
    while (parser.at()?.v === ";") parser.i++;
    const first = parser.at();
    if (!first) return null;
    if (!["SELECT", "WITH", "("].includes(first.u)) parser.undrawn(`${first.u} has no diagram`);
    const query = parser.query();
    while (parser.at()?.v === ";") parser.i++;
    if (parser.at()) parser.fail(`${parser.at().v} does not belong here`);
    return query;
}

/** Where the statement at a place in the text starts and ends. A place after the last one means that one. */
export function statementAt(sql, at, dialect) {
    const ends = [];
    let tokens = [];
    try { tokens = tokenize(sql, dialect); } catch { /* What is not closed runs on to the end, so nothing divides the text. */ }
    const line = dialect === "sqlserver" ? "GO" : dialect === "oracle" ? "/" : null;
    let start = 0, filled = false;
    const end = (e, next) => { ends.push({ s: start, e, filled }); start = next; filled = false; };
    for (const token of tokens) {
        const alone = line === token.u && !/\S/.test(sql.slice(sql.lastIndexOf("\n", token.s - 1) + 1, token.s)) && /^[ \t\r]*(?:\n|$)/.test(sql.slice(token.e));
        if (token.v === ";") end(token.e, token.e);
        else if (alone) end(token.s, token.e);
        else filled = true;
    }
    end(sql.length, sql.length);
    const full = ends.filter(part => part.filled);
    return full.find(part => at <= part.e) ?? full.at(-1) ?? { s: 0, e: sql.length };
}

/** Every SELECT of a query, each with a diagram of its own: the WITH queries, the branches of a UNION and the queries in FROM. */
function selects(query, label = "Query") {
    const found = query.ctes.flatMap(cte => selects(cte.query, cte.name));
    query.parts.forEach((part, i) => {
        const name = query.parts.length > 1 ? `${label} ${i + 1}${part.operator ? ` (${part.operator})` : ""}` : label;
        if (part.query) return found.push(...selects(part.query, name));
        if (!part.select) return;
        for (const { source } of part.select.from) if (source.query) found.push(...selects(source.query, source.alias || "Subquery"));
        found.push({ name, select: part.select, query, single: query.parts.length === 1 });
    });
    return found;
}
const allCtes = query => [...query.ctes, ...query.ctes.flatMap(cte => allCtes(cte.query)),
    ...query.parts.flatMap(part => part.query ? allCtes(part.query) : part.select?.from.flatMap(({ source }) => source.query ? allCtes(source.query) : []) ?? [])];

// ---- writing ----

/** A name as the SQL needs it: in quotes only where the database would otherwise read something else. */
export function quote(name, dialect) {
    const [open, close] = dialect === "sqlserver" ? "[]" : '""';
    const plain = /^[A-Za-z_][A-Za-z0-9_]*$/.test(name) && !keywords.has(name.toUpperCase()) && !reserved.has(name.toUpperCase())
        && (dialect === "oracle" ? name === name.toUpperCase() && name[0] !== "_" : dialect !== "postgres" || name === name.toLowerCase());
    return plain ? name : open + name.replaceAll(close, close + close) + close;
}
const simple = name => /^[A-Za-z][A-Za-z0-9_]*$/.test(name) && !keywords.has(name.toUpperCase()) && !reserved.has(name.toUpperCase());
/** An alias someone chose. Without quotes its case may be lost, which matters only where small and capital letters are mixed. */
const quoteAlias = (name, dialect) => simple(name) && (name === name.toUpperCase() || name === name.toLowerCase()) ? name : quote(name, dialect);
/** A table's alias is only ever read back by this query, so its case never matters. */
const quoteTableAlias = (name, dialect) => simple(name) ? name : quote(name, dialect);
const indentAt = (sql, at) => /^[ \t]*/.exec(sql.slice(sql.lastIndexOf("\n", at - 1) + 1, at))[0];
/** What stands between the last two of a list, to go before one more. */
const gap = (sql, items) => { const between = items.length > 1 ? sql.slice(items.at(-2).e, items.at(-1).s) : ""; return /^\s*,\s*$/.test(between) ? between : ", "; };

/** One query as it is edited. Every edit returns nothing and leaves the new text in `sql`, or throws and leaves everything as it was. */
export class Query {
    /**
     * `read` can be set to what gives the columns of a table, [{ name, type }], by its name in the SQL, or null while they are not known.
     * @param tab which of its SELECTs the edits are about; the outermost when left out.
     */
    constructor(sql, dialect, tab) { this.dialect = dialect; this.tab = tab; this.read = () => null; this.set(sql); }
    set(sql) {
        const query = parse(sql, this.dialect);
        this.sql = sql;
        this.query = query;
        this.tabs = query ? selects(query) : [];
        this.ctes = query ? allCtes(query) : [];
        if (!(this.tab >= 0 && this.tab < this.tabs.length)) this.tab = this.tabs.length - 1;
    }
    get current() { return this.tabs[this.tab]; }
    get select() { return this.current?.select; }
    get sources() { return this.select?.from.map(entry => entry.source) ?? []; }
    /** Whether a column needs no table in front of it. */
    get alone() { return this.select.from.length === 1; }
    get grouped() { return !!this.select.group || !!this.select.having || this.select.items.some(item => item.totals); }
    /** Sorting belongs to the whole of a UNION, so a branch has none. */
    get order() { return this.current?.single ? this.current.query.order : null; }

    /** Makes changes that are all about the text as it is now. */
    change(...edits) {
        const before = { sql: this.sql, tab: this.tab }, wasGrouped = !!this.select && this.grouped;
        const apply = list => this.set(list.sort((a, b) => b.s - a.s || b.e - a.e).reduce((text, edit) => text.slice(0, edit.s) + edit.text + text.slice(edit.e), this.sql));
        try {
            apply(edits.flat().filter(Boolean));
            const sorting = this.select && this.brokenSort(!wasGrouped && this.grouped);
            if (sorting) apply([sorting]);
        } catch (error) { this.tab = before.tab; this.set(before.sql); throw error; }
    }
    /** Several edits that succeed or fail together. */
    together(work) {
        const { sql, tab } = this;
        try { work(); } catch (error) { this.tab = tab; this.set(sql); throw error; }
    }
    /**
     * A grouped query can sort only by what it groups by or shows, and one that is not grouped by no total. An expression of someone's own
     * stays, except when the query has only now been grouped, by what it shows.
     */
    brokenSort(newlyGrouped) {
        const { order, select } = this;
        if (!order) return null;
        const total = item => select.items.some(shown => shown.totals && same(shown.expression, item.expression)) || AGGREGATES.some(name => new RegExp(`^${name}\\s*\\(`, "i").test(item.expression));
        const kept = order.items.filter(item => !this.grouped ? !total(item) : !item.ref && (!newlyGrouped || total(item) || /^\d+$/.test(item.expression))
            || select.items.some(shown => same(shown.expression, item.expression) || same(shown.alias, item.expression) || item.ref && !item.ref.table && same(shown.name, item.ref.column))
            || select.group?.items.some(group => same(group.text, item.expression)));
        return kept.length === order.items.length ? null : this.keep(order, kept, ", ");
    }

    // Pieces of edits.
    /** Takes a clause out with the line break before it, unless a comment ends the line above. */
    cut({ s, e }) {
        let from = s;
        while (from > 0 && /\s/.test(this.sql[from - 1])) from--;
        return { s: /--/.test(this.sql.slice(this.sql.lastIndexOf("\n", from - 1) + 1, from)) ? s : from, e, text: "" };
    }
    /** A clause's list with only some of it left. */
    keep(clause, items, between, all = clause.items) { return items.length ? { s: all[0].s, e: all.at(-1).e, text: items.map(item => item.text).join(between) } : this.cut(clause); }
    /** Where a new line can go: below a comment that ends the line, so the comment stays beside what it is about. */
    after(at) { return at + (/^[ \t]*--[^\n]*/.exec(this.sql.slice(at))?.[0].length ?? 0); }
    line(at, text) { const place = this.after(at); return { s: place, e: place, text: `\n${indentAt(this.sql, this.select.s)}${text}` }; }
    append(items, text) {
        const last = items.at(-1), place = this.after(last.e);
        if (place === last.e) return [{ s: place, e: place, text: gap(this.sql, items) + text }];
        return [{ s: last.e, e: last.e, text: "," }, { s: place, e: place, text: `\n${" ".repeat(last.s - this.sql.lastIndexOf("\n", last.s - 1) - 1)}${text}` }];
    }
    drop(items, i) {
        if (!i) return { s: items[0].s, e: items[1].s, text: "" };
        const before = items[i - 1].e, between = this.sql.slice(before, items[i].s), comment = between.search(/--/), comma = between.indexOf(",");
        if (comment < 0 || comma > comment) return { s: before, e: items[i].e, text: "" };
        // A comment after the comma stays. What follows must not end up behind it.
        if (i < items.length - 1) return { s: items[i].s, e: items[i + 1].s, text: "" };
        return [{ s: before + comma, e: before + comma + 1, text: "" }, { s: items[i].s - /\s*$/.exec(between)[0].length, e: items[i].e, text: "" }];
    }
    dropCondition(list, i) { return i ? { s: list[i - 1].e, e: list[i].e, text: "" } : { s: list[0].s, e: list[1].s, text: "" }; }
    /** One more condition. An OR goes into brackets first. */
    and(body, conditions, text) {
        return conditions[0]?.or ? [{ s: body.s, e: body.s, text: "(" }, { s: body.e, e: body.e, text: `) AND ${text}` }] : { s: body.e, e: body.e, text: ` AND ${text}` };
    }
    /**
     * Keeps GROUP BY to what the query shows without totalling it, once it totals anything. An expression someone wrote into GROUP BY stays.
     * @param items the columns as they will be.
     */
    grouping(items, having = this.select.having) {
        const { group, where, fromSpan, other } = this.select;
        // What someone wrote into GROUP BY, rather than what the query showed.
        const written = group?.items.filter(item => !item.ref && !this.select.items.some(shown => same(shown.expression, item.text))) ?? [];
        if (!having && !items.some(item => item.totals)) return group && !written.length ? [this.cut(group)] : [];
        const wanted = items.filter(item => !item.totals && !item.star && !item.constant && !item.query && !item.windowed).map(item => item.expression);
        if (!group) return wanted.length && fromSpan ? [this.line((other[0] ?? where ?? fromSpan).e, `GROUP BY ${wanted.join(", ")}`)] : [];
        const kept = group.items.filter(item => written.includes(item) || wanted.some(text => same(text, item.text)));
        const added = wanted.filter(text => !group.items.some(item => same(item.text, text)));
        if (!added.length && kept.length === group.items.length) return [];
        return [this.keep(group, [...kept, ...added.map(text => ({ text }))], gap(this.sql, group.items))];
    }
    /** Whether some SQL uses a table. */
    uses(text, name) {
        const tokens = tokenize(text, this.dialect);
        return tokens.some((token, i) => isName(token) && tokens[i + 1]?.v === "." && tokens[i - 1]?.v !== "." && same(bare(token), name));
    }

    // Columns.
    /** A column as this query writes it. */
    columnText(source, column) { return this.alone && !source.alias ? quote(column, this.dialect) : this.reference(source.name, column); }
    /** TABLE.COLUMN, with the table's name as the query has it. */
    reference(table, column) { return `${this.sources.find(source => same(source.name, table))?.nameText ?? quote(table, this.dialect)}.${quote(column, this.dialect)}`; }
    itemIndex(table, column) { return this.select.items.findIndex(({ ref }) => ref && same(ref.column, column) && (ref.table ? same(ref.table, table) : this.alone)); }
    addColumn(source, column) {
        const { items } = this.select, text = this.columnText(source, column), everything = items.length === 1 && items[0].star;
        const next = [...(everything ? [] : items), { expression: text }];
        this.change(everything ? { s: items[0].s, e: items[0].e, text } : this.append(items, text), this.grouped ? this.grouping(next) : []);
    }
    removeItem(i) {
        const { items } = this.select, item = items[i];
        const sorted = this.order?.items.filter(entry => !(item.alias && same(entry.expression, item.aliasText)) && !(this.grouped && same(entry.expression, item.expression)));
        this.change(items.length === 1 ? { s: item.s, e: item.e, text: "*" } : this.drop(items, i),
            sorted && sorted.length < this.order.items.length ? this.keep(this.order, sorted, ", ") : [],
            this.grouped ? this.grouping(items.filter(other => other !== item)) : []);
    }
    /** Moves a column one place up or down. */
    moveItem(i, by) {
        const { items } = this.select, [a, b] = by < 0 ? [items[i - 1], items[i]] : [items[i], items[i + 1]];
        this.change({ s: a.s, e: a.e, text: b.text }, { s: b.s, e: b.e, text: a.text });
    }
    setAlias(i, alias) {
        const item = this.select.items[i], text = alias && quoteAlias(alias, this.dialect);
        const sorted = item.alias && this.order?.items.find(entry => entry.ref && !entry.ref.table && same(entry.ref.column, item.alias));
        this.change({ s: item.s, e: item.e, text: item.expression + (text ? ` AS ${text}` : "") }, sorted && { s: sorted.s, e: sorted.s + sorted.expression.length, text: text || item.expression });
    }
    setExpression(i, text) { const item = this.select.items[i]; this.change({ s: item.es, e: item.ee, text }); }
    /** @param name COUNT, SUM and so on, "COUNT DISTINCT", or null for none. */
    setAggregate(i, name) {
        const { items } = this.select, item = items[i], base = item.aggregate ? item.argument.text : item.expression;
        const [word, distinct] = name?.split(" ") ?? [], expression = name ? `${word}(${distinct ? "DISTINCT " : ""}${base})` : base;
        const called = ({ column }, aggregate) => { const word = aggregate.split(" ")[0]; return `${column}_${column === column.toUpperCase() ? word : word.toLowerCase()}`; };
        // A total has no name of its own, so it gets one, and loses it again with the total.
        const ours = item.aggregate && item.argumentRef && item.alias === called(item.argumentRef, item.aggregate);
        const from = item.argumentRef ?? item.ref;
        const text = item.alias && !ours ? item.aliasText : name && from ? quoteAlias(called(from, name), this.dialect) : null;
        const sorted = this.sortOf(item);
        const next = items.map(other => other === item ? { ...other, expression, totals: !!name } : other);
        this.change({ s: item.s, e: item.e, text: expression + (text ? ` AS ${text}` : "") },
            sorted && { s: sorted.s, e: sorted.s + sorted.expression.length, text: same(sorted.expression, item.aliasText) && text ? text : expression }, this.grouping(next));
    }
    /** How the query sorts by a column, whether the SQL names the column or its alias. */
    sortOf({ expression, aliasText }) { return this.order?.items.find(entry => same(entry.expression, expression) || aliasText && same(entry.expression, aliasText)); }
    setSort(item, direction) {
        const { order } = this, now = this.sortOf(item), descending = direction === "DESC" ? " DESC" : "";
        if (now && direction) return this.change({ s: now.s, e: now.e, text: now.expression + descending + now.nulls });
        if (now) return this.change(order.items.length === 1 ? this.cut(order) : this.drop(order.items, order.items.indexOf(now)));
        if (!direction) return;
        if (order) this.change({ s: order.items.at(-1).e, e: order.items.at(-1).e, text: `, ${item.expression}${descending}` });
        else this.change(this.line(this.current.query.parts.at(-1).e, `ORDER BY ${item.expression}${descending}`));
    }
    setDistinct(on) {
        const { distinct, s } = this.select;
        if (!!distinct === on) return;
        if (distinct?.on) throw new Error("DISTINCT ON can only be changed in the SQL");
        this.change(on ? { s: s + 6, e: s + 6, text: " DISTINCT" } : { s: distinct.s - /\s*$/.exec(this.sql.slice(0, distinct.s))[0].length, e: distinct.e, text: "" });
    }

    // Tables and joins.
    /**
     * Adds a table, joined by pairs of columns or not at all.
     * @param path the name, with its schema first when it needs one.
     * @param pairs [{ own, table, column }]: a column of the new table, and the table and column it equals.
     * @returns the name the query gives it.
     */
    addTable(path, pairs = []) {
        const { dialect } = this, name = path.at(-1), written = path.map(part => quote(part, dialect)).join(".");
        if (!this.select) { this.tab = undefined; this.set(`SELECT *\nFROM ${written}`); return name; }
        const { from, fromSpan, itemSpan } = this.select;
        if (!from.length) { this.change(this.line(itemSpan.e, `FROM ${written}`)); return name; }
        const taken = new Set(this.sources.map(source => source.name.toUpperCase()));
        let me = name;
        for (let n = 2; taken.has(me.toUpperCase()); n++) me = `${name}_${n}`;
        const alias = me === name ? "" : " " + quote(me, dialect), on = pairs.map(pair => `${this.reference(me, pair.own)} = ${this.reference(pair.table, pair.column)}`).join(" AND ");
        this.together(() => {
            const qualify = this.alone ? this.qualify() : [];
            // JOIN binds before a comma does, so it would not see the tables before one.
            if (from.some(entry => entry.join === "COMMA")) {
                this.change({ s: fromSpan.e, e: fromSpan.e, text: `, ${written}${alias}` }, qualify);
                if (on) this.addCondition(on);
            } else this.change(this.line(fromSpan.e, `${on ? "" : "CROSS "}JOIN ${written}${alias}${on ? ` ON ${on}` : ""}`), qualify);
        });
        return me;
    }
    /**
     * A second table makes bare column names ambiguous, so they get their table's name. Inside an expression that takes knowing which words
     * are columns. A query inside this one is left alone, since its bare names may be its own.
     */
    qualify() {
        const { select } = this, [source] = this.sources, columns = this.columns(source).map(column => column.name);
        const aliases = select.items.filter(item => item.alias).map(item => item.alias), tokens = tokenize(this.sql, this.dialect), edits = [];
        const fix = ({ s, e }, sorting) => {
            const inside = tokens.filter(token => token.s >= s && token.e <= e);
            for (let i = 0; i < inside.length; i++) {
                const token = inside[i], name = isName(token) && bare(token);
                if (token.v === "(" && ["SELECT", "WITH"].includes(inside[i + 1]?.u)) {
                    for (let depth = 0; i < inside.length; i++) { if (inside[i].v === "(") depth++; else if (inside[i].v === ")" && !--depth) break; }
                    continue;
                }
                if (!name || inside[i - 1]?.v === "." || [".", "("].includes(inside[i + 1]?.v) || inside[i - 1]?.u === "AS") continue;
                if (sorting && inside.length === 1 && aliases.some(alias => same(alias, name))) continue;
                if (columns.some(column => same(column, name)) || inside.length === 1 && (token.t === "name" || !keywords.has(token.u))) edits.push({ s: token.s, e: token.s, text: `${source.nameText}.` });
            }
        };
        for (const item of select.items) { if (!item.star) fix({ s: item.es, e: item.ee }); if (item.argumentRef) fix(item.argument); }
        for (const clause of [select.where, select.having]) for (const condition of clause?.conditions ?? []) {
            fix(condition);
            if (condition.column) fix({ s: condition.s, e: condition.columnEnd });
        }
        for (const item of select.group?.items ?? []) fix(item);
        for (const entry of this.order?.items ?? []) fix({ s: entry.s, e: entry.s + entry.expression.length }, true);
        return edits.filter((edit, i) => edits.findIndex(other => other.s === edit.s) === i);
    }
    removeTable(n) {
        const { select, order } = this, { from } = select, name = from[n].source.name;
        if (from.length === 1) {
            if (this.tabs.length > 1) throw new Error("The last table of this part can only be removed in the SQL");
            this.tab = undefined;
            this.set("");
            return;
        }
        const free = part => !this.uses(part.text, name), rest = from.filter((_, i) => i !== n), edits = [];
        // A join nothing leans on goes by itself. Otherwise FROM is written again without what leaned on it.
        if (n && rest.every(entry => entry.on.every(free))) edits.push(this.cut(from[n]));
        else edits.push({ s: select.fromSpan.s, e: select.fromSpan.e, text: rest.map((entry, i) => {
            if (!i) return entry.source.text;
            if (entry.join === "COMMA") return `, ${entry.source.text}`;
            const on = entry.on.filter(free), word = entry.on.length && !on.length ? "CROSS JOIN" : entry.word.text;
            return `\n${indentAt(this.sql, select.s)}${word} ${entry.source.text}${on.length ? ` ON ${on.map(part => part.text).join(" AND ")}` : entry.using ? ` USING ${entry.usingText}` : ""}`;
        }).join("") });
        const items = select.items.filter(free), lost = select.items.filter(item => !free(item));
        if (lost.length) edits.push({ s: select.itemSpan.s, e: select.itemSpan.e, text: items.length ? items.map(item => item.text).join(gap(this.sql, select.items)) : "*" });
        for (const clause of [select.where, select.having]) {
            const kept = clause?.conditions.filter(free);
            if (clause && kept.length < clause.conditions.length) edits.push(this.keep(clause, kept, " AND ", clause.conditions));
        }
        const { group, having } = select, groups = group?.items.filter(free);
        if (group && having?.conditions.some(free) !== true && !items.some(item => item.totals)) edits.push(...this.grouping(items, null));
        else if (group && groups.length < group.items.length) edits.push(this.keep(group, groups, ", "));
        const sorts = order?.items.filter(entry => free(entry) && !lost.some(item => item.alias && same(item.alias, entry.ref?.column)));
        if (order && sorts.length < order.items.length) edits.push(this.keep(order, sorts, ", "));
        this.change(edits);
    }
    /** @param type INNER, LEFT, RIGHT or FULL. */
    setJoin(n, type) { const { word } = this.select.from[n]; this.change({ s: word.s, e: word.e, text: type === "INNER" ? "JOIN" : `${type} JOIN` }); }
    /** Joins a column to a column of another table. */
    link(tableA, columnA, tableB, columnB) {
        const { from } = this.select, a = from.findIndex(entry => same(entry.source.name, tableA)), b = from.findIndex(entry => same(entry.source.name, tableB));
        if (a === b) return;
        const n = Math.max(a, b), entry = from[n], [own, other] = a === n ? [[tableA, columnA], [tableB, columnB]] : [[tableB, columnB], [tableA, columnA]];
        const on = `${this.reference(...own)} = ${this.reference(...other)}`;
        if (from.slice(Math.min(a, b) + 1, n + 1).some(later => later.join === "COMMA") || !["INNER", "LEFT", "RIGHT", "FULL", "CROSS"].includes(entry.join)) this.addCondition(on);
        else if (entry.using) throw new Error("USING can only be changed in the SQL");
        else if (entry.condition) this.change(this.and(entry.condition, entry.on, on));
        else this.change({ s: entry.source.e, e: entry.source.e, text: ` ON ${on}` }, { s: entry.word.s, e: entry.word.e, text: "JOIN" });
    }
    setOn(n, k, text) { const { s, e } = this.select.from[n].on[k]; this.change({ s, e, text }); }
    /** Takes one condition off a join. Without any it joins every row to every row, and says so. */
    unlink(n, k) {
        const { on, source, condition, word } = this.select.from[n];
        this.change(on.length > 1 ? this.dropCondition(on, k) : [{ s: source.e, e: condition.e, text: "" }, { s: word.s, e: word.e, text: "CROSS JOIN" }]);
    }
    /** Gives a table another alias, or none, and carries it to every place that names the table. */
    rename(n, alias) {
        const { select, order, dialect } = this, { source } = select.from[n], next = alias || source.table;
        const text = alias ? quoteTableAlias(alias, dialect) : source.tableText;
        if (!next) throw new Error("A subquery needs an alias");
        if (select.from.some((entry, i) => i !== n && same(entry.source.name, next))) throw new Error(`${next} is already used`);
        if (source.columns) throw new Error("This alias names columns too, so it can only be changed in the SQL");
        const end = Math.max(select.e, order?.e ?? 0), tokens = tokenize(this.sql, dialect).filter(token => token.s >= select.s && token.e <= end);
        const edits = [{ s: source.bodyEnd, e: source.aliasEnd, text: alias ? " " + quoteTableAlias(alias, dialect) : "" }];
        tokens.forEach((token, i) => {
            if (!isName(token) || !same(bare(token), source.name) || token.s >= source.s && token.e <= source.aliasEnd || tokens[i - 1]?.v === ".") return;
            if (tokens[i + 1]?.v === ".") return edits.push({ s: token.s, e: token.e, text });
            // A query inside this one that has a table of the same name means its own, not this one.
            const inside = token.s < select.fromSpan.s || token.s > select.fromSpan.e;
            const named = ["FROM", "JOIN"].includes(tokens[i - 1]?.u) || ["FROM", "JOIN"].includes(tokens[i - (tokens[i - 1]?.u === "AS" ? 3 : 2)]?.u);
            if (inside && named) throw new Error(`A subquery uses ${source.name} too, so it can only be changed in the SQL`);
        });
        this.change(edits);
    }

    // Conditions. A condition on a total belongs in HAVING.
    addCondition(text, having = false) {
        const { select } = this, clause = having ? select.having : select.where;
        if (clause) return this.change(this.and(clause.body, clause.conditions, text));
        if (having) return this.change(this.line((select.group ?? select.other[0] ?? select.where ?? select.fromSpan).e, `HAVING ${text}`));
        this.change(this.line(select.fromSpan.e, `WHERE ${text}`));
    }
    /** @param text the condition as it should be, or null for none. */
    setCondition(i, text, having = false) {
        const clause = having ? this.select.having : this.select.where, { s, e } = clause.conditions[i];
        this.change(text ? { s, e, text } : clause.conditions.length === 1 ? this.cut(clause) : this.dropCondition(clause.conditions, i));
    }

    // What the diagram draws.
    /**
     * Every pair of joined columns. `open` names the ends whose table may have no match, which is where the arrows point. A join written in
     * FROM has `n` and `k`, one written in WHERE has `where`.
     */
    joins() {
        const found = [];
        this.select?.from.forEach((entry, n) => entry.on.forEach((condition, k) => {
            const { link } = condition;
            if (!link) return;
            const own = { left: same(link.left.table, entry.source.name), right: same(link.right.table, entry.source.name) }, mine = own.left || own.right;
            const open = !mine || entry.join === "INNER" ? {} : entry.join === "LEFT" ? own : entry.join === "RIGHT" ? { left: own.right, right: own.left } : { left: true, right: true };
            found.push({ key: `${n}.${k}`, n, k, condition, link, type: entry.join, open });
        }));
        this.select?.where?.conditions.forEach((condition, where) => {
            const { link } = condition;
            if (link) found.push({ key: `w${where}`, where, condition, link, type: link.outer ? "LEFT" : "INNER", open: link.outer ? { [link.outer]: true } : {} });
        });
        return found;
    }
    /** Whether nothing joins a table to those before it, so that every row meets every row. */
    loose(n) {
        const { join, on, using, source } = this.select.from[n];
        return ["COMMA", "CROSS", "INNER", "LEFT", "RIGHT", "FULL"].includes(join) && !on.length && !using
            && !this.joins().some(({ where, link }) => where !== undefined && [link.left, link.right].some(end => same(end.table, source.name)));
    }
    /** The table sources of every part of the query, as they are written. */
    tables() {
        const names = new Map();
        for (const { select } of this.tabs) for (const { source } of select.from)
            if (source.kind === "table" && !this.cte(source)) names.set(source.written, source);
        return [...names.keys()];
    }
    cte(source) { return source.path?.length === 1 ? this.ctes.find(cte => same(cte.name, source.table)) : undefined; }
    /** The columns of a source: a table's own, or what a query shows. */
    columns(source, depth = 0) {
        const shown = query => {
            const select = query?.parts[0].select;
            if (!select || depth > 8) return null;
            const typed = ({ name, ref }) => {
                const type = ref && select.from.filter(entry => !ref.table || same(entry.source.name, ref.table)).flatMap(entry => this.columns(entry.source, depth + 1)).find(column => same(column.name, ref.column))?.type;
                return type ? { name, type } : { name };
            };
            return select.items.flatMap(item => !item.star ? item.name ? [typed(item)] : []
                : select.from.filter(entry => !item.ref?.table || same(entry.source.name, item.ref.table)).flatMap(entry => this.columns(entry.source, depth + 1)).map(({ name, type }) => ({ name, type })));
        };
        const named = names => names.map(name => ({ name })), cte = this.cte(source);
        if (source.columns) return named(source.columns);
        if (cte?.columns) return named(cte.columns);
        const columns = source.query ? shown(source.query) : cte ? shown(cte.query) : source.kind === "table" ? this.read(source.written) : null;
        if (columns?.length) return columns;
        // Nothing says what it has, so the columns are those the SQL takes from it.
        const tokens = tokenize(this.sql, this.dialect), used = new Map();
        tokens.forEach((token, i) => { if (isName(token) && tokens[i + 1]?.v === "." && isName(tokens[i + 2]) && same(bare(token), source.name)) used.set(bare(tokens[i + 2]).toUpperCase(), kept(tokens[i + 2], this.dialect)); });
        return named([...used.values()]);
    }
}

// ---- joining by the catalog ----

const singular = text => text.replace(/IES$/, "Y").replace(/S$/, "");
/** Whether a column looks like it names a row of a table with this key: CUSTOMER_ID for CUSTOMERS.CUSTOMER_ID, or for CUSTOMER.ID. */
function pointsTo(column, table, key) {
    const c = column.toUpperCase(), k = key.toUpperCase(), plain = /^(ID|KEY|CODE|NAME|NO|NUMBER|UUID|GUID)$/.test(k);
    if (!plain) return c === k;
    if (!c.endsWith(k) || c === k) return false;
    const stem = singular(c.slice(0, -k.length).replace(/_$/, "")), name = singular(table.toUpperCase());
    return stem.length > 1 && (name === stem || name.endsWith("_" + stem));
}
/**
 * The ways to join a table to those on the canvas: by the foreign keys between them, or else by the names of their columns.
 * @param added the table to add, { schema, name, key, columns }, and `present` those there already, each with `as`, its name in the query.
 * @returns { declared, ways }, each way a list of pairs for Query.addTable.
 */
export function waysToJoin(added, present, links) {
    const is = (table, schema, name) => table.name === name && (table.schema ?? null) === (schema ?? null), declared = [], guessed = [];
    for (const table of present) for (const link of links) {
        const pairs = (own, other) => own.map((column, i) => ({ own: column, table: table.as, column: other[i] }));
        if (is(added, link.schema, link.table) && is(table, link.toSchema, link.toTable)) declared.push(pairs(link.columns, link.toColumns));
        if (is(added, link.toSchema, link.toTable) && is(table, link.schema, link.table)) declared.push(pairs(link.toColumns, link.columns));
    }
    if (declared.length) return { declared: true, ways: declared };
    for (const table of present) {
        const before = guessed.length;
        if (table.key?.length === 1) for (const { name } of added.columns) if (pointsTo(name, table.name, table.key[0])) guessed.push([{ own: name, table: table.as, column: table.key[0] }]);
        if (added.key?.length === 1) for (const { name } of table.columns)
            if (pointsTo(name, added.name, added.key[0]) && !guessed.slice(before).some(([pair]) => same(pair.own, added.key[0]) && same(pair.column, name))) guessed.push([{ own: added.key[0], table: table.as, column: name }]);
        // A view has no key, so there the same name on both sides has to do.
        if (guessed.length === before && !(table.key?.length && added.key?.length)) for (const { name } of added.columns)
            if (/(ID|KEY|CODE|UUID|GUID)$/i.test(name) && !/^(ID|KEY|CODE)$/i.test(name) && table.columns.some(column => same(column.name, name)))
                guessed.push([{ own: name, table: table.as, column: table.columns.find(column => same(column.name, name)).name }]);
    }
    return { declared: false, ways: guessed };
}

// ---- saving ----

/** A query as it stands inside another statement. */
const body = sql => sql.replace(/[\s;]+$/, "").trimStart();
/** Ends a statement, on a line of its own where a comment would swallow the semicolon. */
const ended = (sql, dialect) => sql + (tokenize(sql, dialect).at(-1).e < sql.length ? "\n;" : ";");
/** A name someone typed for a view or a function, which may have its schema in front. Without quotes the database settles its case. */
const typedName = (name, dialect) => name.split(".").map(part => simple(part.trim()) ? part.trim() : quote(part.trim(), dialect)).join(".");
const bound = token => token.t === "bind" && token.v[0] === ":";
/** The bind variables of a query, each once, as it writes them first. */
export const bindsOf = (sql, dialect) => tokenize(sql, dialect).filter(bound).map(token => token.v).filter((name, i, all) => all.findIndex(other => same(other, name)) === i);

/** Reads everything from a view or a table. */
export const readAll = written => `SELECT *\nFROM ${written}`;
/** The statements that keep a query as a view, and the view's name as they write it. */
export function viewSql(sql, dialect, name, replace) {
    const written = typedName(name, dialect), made = word => `CREATE ${word}VIEW ${written} AS\n${body(sql)}`;
    if (!replace) return { written, sql: made("") };
    // Only SQLite has no word for it, and there a view that cannot be made must leave the old one as it was.
    return { written, sql: dialect === "sqlite" ? `BEGIN;\nDROP VIEW IF EXISTS ${written};\n${ended(made(""), dialect)}\nCOMMIT;` : made(dialect === "sqlserver" ? "OR ALTER " : "OR REPLACE ") };
}

/** The bind variables as a function's parameters: what each is called, and its type where the query compares it with a column. */
function parametersOf(sql, dialect, read) {
    const tokens = tokenize(sql, dialect), time = dialect === "sqlserver" ? "datetime2" : "timestamp", text = dialect === "sqlserver" ? "nvarchar(4000)" : "text";
    let query = null;
    // Without a diagram there is nothing to say what table a column is of.
    try { query = new Query(sql, dialect); query.read = read; } catch { /* as above */ }
    const typeOf = names => {
        const [column, table] = names, sources = query?.tabs.flatMap(({ select }) => select.from.map(entry => entry.source)) ?? [];
        for (const source of sources) if (!table || same(source.name, table)) {
            const type = query.columns(source).find(({ name }) => same(name, column))?.type;
            if (type) return type;
        }
        return null;
    };
    const compares = token => comparisons.has(token?.v) || ["LIKE", "ILIKE", "IN", "BETWEEN"].includes(token?.u);
    const column = (i, by) => {
        const names = [];
        while (isName(tokens[i]) && !(tokens[i].t === "word" && keywords.has(tokens[i].u))) { names.push(bare(tokens[i])); if (tokens[i + by]?.v !== ".") break; i += 2 * by; }
        return names.length ? typeOf(by < 0 ? names : names.reverse()) : null;
    };
    const found = new Map();
    tokens.forEach((token, i) => {
        if (!bound(token)) return;
        let before = i - 1;
        if (tokens[before]?.v === "(") before--;
        // The second value of BETWEEN x AND y.
        if (tokens[before]?.u === "AND" && tokens[before - 2]?.u === "BETWEEN") before -= 2;
        const type = (compares(tokens[before]) ? column(before - 1 - (tokens[before - 1]?.u === "NOT"), -1) : null) ?? (comparisons.has(tokens[i + 1]?.v) ? column(i + 2, 1) : null);
        const entry = found.get(token.u);
        if (entry) { entry.type ??= type; return; }
        const last = token.v.slice(1).split(".").at(-1), taken = [...found.values()].some(other => same(other.name, last));
        found.set(token.u, { name: taken ? token.v.slice(1).replace(".", "_") : last, type, time: /^:NOW/.test(token.u) });
    });
    return new Map([...found].map(([key, { name, type, time: when }]) => [key, { name: dialect === "postgres" ? name.toLowerCase() : name, type: type ?? (when ? time : text) }]));
}

/**
 * A query as a table-valued function, with its bind variables as parameters.
 * @param columns what the query shows, [{ name, type }]. PostgreSQL has them in the statement.
 * @param read gives the columns of a table, as Query.read does.
 */
export function functionSql(sql, dialect, name, columns, read = () => null) {
    const parameters = parametersOf(body(sql), dialect, read), postgres = dialect === "postgres", made = postgres ? name.toLowerCase() : name;
    let text = body(sql);
    for (const token of tokenize(text, dialect).filter(bound).reverse()) {
        const parameter = parameters.get(token.u).name;
        // By the function's name too, because a column of the same name would come first.
        text = text.slice(0, token.s) + (postgres ? `${made}.${quote(parameter, dialect)}` : `@${parameter}`) + text.slice(token.e);
    }
    const list = [...parameters.values()].map(parameter => `${postgres ? quote(parameter.name, dialect) : "@" + parameter.name} ${parameter.type}`).join(", ");
    if (!postgres) return `CREATE OR ALTER FUNCTION ${made}(${list}) RETURNS TABLE AS RETURN\n${ended(text, dialect)}`;
    const tag = text.includes("$$") ? "$query$" : "$$";
    return `CREATE OR REPLACE FUNCTION ${made}(${list}) RETURNS TABLE (${columns.map(column => `${quote(column.name, dialect)} ${column.type}`).join(", ")})\nLANGUAGE sql STABLE AS ${tag}\n${text}\n${tag};`;
}
