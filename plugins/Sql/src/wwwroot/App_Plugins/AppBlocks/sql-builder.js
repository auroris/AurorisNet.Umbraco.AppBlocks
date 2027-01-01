import { UmbLitElement } from "@umbraco-cms/backoffice/lit-element";
import { html, css, live, nothing, repeat, svg } from "@umbraco-cms/backoffice/external/lit";
import "@umbraco-cms/backoffice/components";
import { appBlocksRequest } from "./api.js";
import { AGGREGATES, NoDiagram, Query, quote, same, SqlError, statementAt, waysToJoin } from "./sql-model.js";

// The size of a table on the canvas, which its lines are drawn from. A longer table scrolls inside its card.
const card = { width: 200, head: 32, row: 26, rows: 12 };
const joinTypes = ["INNER", "LEFT", "RIGHT", "FULL"];
const titled = text => text[0] + text.slice(1).toLowerCase();
const upper = text => text.toUpperCase();
const typing = element => element?.matches?.("textarea, select, input:not([type=checkbox])");
const option = (value, text, now) => html`<option value=${value} ?selected=${value === (now ?? "")}>${text}</option>`;
const functions = [["", ""], ...[...AGGREGATES, "COUNT DISTINCT"].map(name => [name, name])];
const directions = [["", ""], ["ASC", "Ascending"], ["DESC", "Descending"]];
const icon = path => html`<svg viewBox="0 0 24 24" width="18" height="18" aria-hidden="true"><path d=${path} fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" /></svg>`;
const undoIcon = icon("M9 14L4 9l5-5M4 9h10a6 6 0 0 1 0 12h-3"), redoIcon = icon("M15 14l5-5-5-5M20 9H10a6 6 0 0 0 0 12h3");

/** A join as its line draws it. An arrow points at the table that may have no match. */
const sign = type => {
    const left = type === "RIGHT" || type === "FULL", right = type === "LEFT" || type === "FULL";
    return html`<svg viewBox="0 0 34 14" width="34" height="14" aria-hidden="true">
        <path class="line" d="M${left ? 11 : 1} 7H${right ? 23 : 33}" stroke-dasharray=${type === "INNER" ? nothing : "4 3"} />
        ${left ? svg`<path class="tip" d="M1 7l10 -5.5v11z" />` : nothing}${right ? svg`<path class="tip" d="M33 7l-10 -5.5v11z" />` : nothing}</svg>`;
};

/** Follows a pointer until it is let go. `end` is told whether it was, rather than taken away. */
function track(move, end) {
    const stop = event => {
        removeEventListener("pointermove", move);
        removeEventListener("pointerup", stop);
        removeEventListener("pointercancel", stop);
        end?.(event.type === "pointerup");
    };
    addEventListener("pointermove", move);
    addEventListener("pointerup", stop);
    addEventListener("pointercancel", stop);
}

/**
 * A query as a diagram. It draws the statement at a place in the workspace's text, and every change to the diagram is a change to that
 * text, told in an `sql-change` event. Text it cannot read leaves the last diagram dimmed, and `sql-place` asks to be shown where.
 */
export default class SqlBuilder extends UmbLitElement {
    static properties = {
        connection: {}, query: { state: true }, stale: { state: true }, problem: { state: true }, filter: { state: true }, catalog: { state: true },
        menu: { state: true }, sheet: { state: true }, choice: { state: true }, pull: { state: true },
    };
    static styles = css`
        :host { display:block; height:100%; container-type:inline-size; }
        * { box-sizing:border-box; }
        button, input, select { font:inherit; color:inherit; }
        :focus-visible { outline:2px solid var(--uui-color-focus); outline-offset:1px; }
        .builder { display:grid; grid-template:auto minmax(0,1fr) minmax(0,36%) / 220px minmax(0,1fr); height:100%; }
        .top { grid-column:1 / -1; display:flex; flex-wrap:wrap; align-items:center; gap:var(--uui-size-space-2); padding:2px var(--uui-size-space-4); border-bottom:1px solid var(--uui-color-border); }
        .top .parts { display:flex; flex-wrap:wrap; gap:var(--uui-size-space-1); margin-inline-start:var(--uui-size-space-4); }
        .top uui-button[look=outline] { font-weight:700; }
        .problem { color:var(--uui-color-danger); margin:0; overflow-wrap:anywhere; }
        .problem button { border:0; padding:0; background:none; color:inherit; text-align:start; text-decoration:underline; cursor:pointer; }
        .plain, .plain button { color:var(--uui-color-text); }
        .field { min-height:30px; padding:2px 8px; border:1px solid var(--uui-color-border); border-radius:var(--uui-border-radius); background:var(--uui-color-surface); }
        .field:hover:not(:disabled) { border-color:var(--uui-color-border-emphasis); }
        .code { font:13px/1.4 ui-monospace, Consolas, monospace; }
        .mini { min-width:28px; min-height:28px; padding:0 6px; border:0; border-radius:var(--uui-border-radius); background:none; cursor:pointer; }
        .mini:hover:not(:disabled) { background:var(--uui-color-surface-emphasis); }
        .mini:disabled { opacity:.35; cursor:default; }
        [inert] { opacity:.5; }

        .tables { display:flex; flex-direction:column; min-height:0; border-inline-end:1px solid var(--uui-color-border); }
        .tables .field { margin:var(--uui-size-space-2); }
        .tables ul { flex:1; min-height:0; margin:0; padding:0 var(--uui-size-space-2) var(--uui-size-space-2); overflow:auto; list-style:none; }
        .tables li button { width:100%; padding:4px 8px; border:0; border-radius:var(--uui-border-radius); background:none; text-align:start; overflow-wrap:anywhere; cursor:pointer; }
        .tables li button:hover { background:var(--uui-color-surface-emphasis); }

        .stage { position:relative; overflow:auto; background:var(--uui-color-surface) radial-gradient(var(--uui-color-divider) 1px, transparent 1px) 0 0 / 20px 20px; user-select:none; -webkit-user-select:none; -webkit-touch-callout:none; }
        .stage > svg { position:absolute; inset:0 auto auto 0; pointer-events:none; }
        .line { stroke:var(--uui-color-text-alt); stroke-width:2; fill:none; }
        .tip { fill:var(--uui-color-text-alt); }
        .join { cursor:pointer; outline:none; }
        .join .hit { stroke:transparent; stroke-width:18; fill:none; pointer-events:stroke; }
        .join .tip, .join circle, .join text { pointer-events:all; }
        .join:is(:hover, :focus) .line { stroke:var(--uui-color-focus); stroke-width:3; }
        .join:is(:hover, :focus) .tip { fill:var(--uui-color-focus); }
        .join circle { fill:var(--uui-color-surface); stroke:var(--uui-color-text-alt); }
        .join text { font-size:13px; fill:var(--uui-color-text); text-anchor:middle; }
        .pull { stroke:var(--uui-color-focus); stroke-width:2; stroke-dasharray:5 4; }
        .card { position:absolute; width:200px; border:1px solid var(--uui-color-border-emphasis); border-radius:var(--uui-border-radius); background:var(--uui-color-surface); font-size:14px; }
        .card header { display:flex; align-items:center; height:31px; padding-inline-start:10px; border-bottom:1px solid var(--uui-color-border); background:var(--uui-color-surface-alt); font-weight:700; cursor:grab; touch-action:none; }
        .card header span { flex:1; overflow:hidden; text-overflow:ellipsis; white-space:nowrap; }
        .card header i { font-style:normal; font-weight:400; }
        .card header b { color:var(--uui-color-danger); padding:0 4px; }
        .card .columns { max-height:${card.rows * card.row}px; overflow:hidden auto; scrollbar-width:thin; }
        .column { display:flex; align-items:center; gap:6px; height:26px; padding:0 4px 0 8px; }
        .column label { flex:1; display:flex; align-items:center; gap:6px; min-width:0; overflow:hidden; white-space:nowrap; }
        .column span { overflow:hidden; text-overflow:ellipsis; }
        .column.key span { font-weight:700; }
        .column.over { background:var(--uui-color-surface-emphasis); }
        input[type=checkbox] { appearance:none; flex:none; display:grid; place-items:center; width:16px; height:16px; margin:0; border:1px solid var(--uui-color-border-emphasis); border-radius:3px; background:var(--uui-color-surface); }
        input[type=checkbox]:checked { border-color:var(--uui-color-selected); background:var(--uui-color-selected); }
        input[type=checkbox]:checked::before { content:""; width:4px; height:8px; margin-top:-2px; border:solid var(--uui-color-selected-contrast); border-width:0 2px 2px 0; transform:rotate(45deg); }
        input[type=checkbox]:disabled { opacity:.5; }
        .grip { flex:none; display:grid; place-items:center; width:22px; height:22px; cursor:crosshair; touch-action:none; }
        .grip::before { content:""; width:9px; height:9px; border:2px solid var(--uui-color-text-alt); border-radius:50%; }
        .grip:hover::before, .over .grip::before { border-color:var(--uui-color-focus); background:var(--uui-color-focus); }
        .choice { position:sticky; inset-inline-end:var(--uui-size-space-3); top:var(--uui-size-space-3); z-index:1; width:fit-content; max-width:calc(100% - 24px); margin:var(--uui-size-space-3) var(--uui-size-space-3) 0 auto; padding:var(--uui-size-space-4); border:1px solid var(--uui-color-border-emphasis); border-radius:var(--uui-border-radius); background:var(--uui-color-surface); box-shadow:var(--uui-shadow-depth-3); }
        .choice p { margin:0 0 var(--uui-size-space-3); font-weight:700; }
        .choice div { display:grid; justify-items:start; gap:var(--uui-size-space-2); }

        .lists { grid-column:1 / -1; display:grid; grid-template-columns:minmax(0,1.3fr) minmax(0,1fr); border-top:1px solid var(--uui-color-border); }
        .lists > section { overflow:auto; padding:var(--uui-size-space-2) var(--uui-size-space-4); }
        .lists > section + section { border-inline-start:1px solid var(--uui-color-border); }
        h3 { margin:var(--uui-size-space-1) 0 var(--uui-size-space-2); font-size:13px; line-height:1.4; }
        table { width:100%; border-collapse:collapse; font-size:14px; }
        th { padding:2px 6px 4px; font-size:13px; text-align:start; white-space:nowrap; }
        td { padding:3px 6px; border-top:1px solid var(--uui-color-divider); }
        td .code { display:inline-block; min-width:90px; overflow-wrap:anywhere; }
        td input.field { width:100%; min-width:90px; }
        td:last-child { width:1%; white-space:nowrap; text-align:end; }
        .condition { display:flex; gap:var(--uui-size-space-1); margin-bottom:var(--uui-size-space-1); }
        .condition input { flex:1 1 120px; min-width:0; }
        .condition select { flex:0 1 auto; min-width:0; max-width:55%; }

        .menu { position:fixed; inset:auto; margin:0; padding:4px; max-width:calc(100vw - 8px); border:1px solid var(--uui-color-border); border-radius:var(--uui-border-radius); background:var(--uui-color-surface); color:var(--uui-color-text); box-shadow:var(--uui-shadow-depth-3); }
        .menu button { display:flex; align-items:center; gap:10px; width:100%; min-height:30px; padding:3px 14px 3px 10px; border:0; border-radius:var(--uui-border-radius); background:none; text-align:start; white-space:nowrap; outline:none; cursor:pointer; }
        .menu button:is(:hover, :focus):not(:disabled) { background:var(--uui-color-surface-emphasis); }
        .menu button:disabled { opacity:.45; cursor:default; }
        .menu [aria-checked]::before { content:""; flex:none; width:8px; height:8px; border-radius:50%; }
        .menu [aria-checked=true]::before { background:var(--uui-color-selected); }
        .menu hr { margin:4px 0; border:0; border-top:1px solid var(--uui-color-divider); }

        dialog { width:min(460px, calc(100vw - 24px)); max-height:calc(100vh - 24px); padding:var(--uui-size-space-5); overflow:auto; border:0; border-radius:calc(var(--uui-border-radius) * 2); background:var(--uui-color-surface); color:var(--uui-color-text); box-shadow:var(--uui-shadow-depth-5); }
        dialog::backdrop { background:rgb(0 0 0 / 40%); }
        dialog form { display:grid; gap:var(--uui-size-space-3); }
        dialog h2 { margin:0; font-size:18px; line-height:1.3; overflow-wrap:anywhere; }
        dialog label:not(.tick), dialog dl div { display:grid; grid-template-columns:90px minmax(0,1fr); align-items:center; gap:var(--uui-size-space-3); }
        dialog .tick { display:flex; align-items:center; gap:var(--uui-size-space-3); }
        dialog dl { display:grid; gap:var(--uui-size-space-2); margin:0; }
        dialog dd { margin:0; overflow-wrap:anywhere; }
        dialog .scroll { max-height:40vh; overflow:auto; }
        dialog td:last-child { width:auto; text-align:start; white-space:normal; }
        dialog .buttons { display:flex; justify-content:flex-end; gap:var(--uui-size-space-2); }

        @container (max-width: 760px) {
            .builder { grid-template:auto 110px minmax(0,1fr) minmax(0,40%) / minmax(0,1fr); }
            .tables { border-inline-end:0; border-bottom:1px solid var(--uui-color-border); }
            .tables ul { display:flex; flex-wrap:wrap; align-content:start; }
            .tables li button { width:auto; }
            .lists { grid-template-columns:minmax(0,1fr); overflow:auto; }
            .lists > section { overflow:auto hidden; }
            .lists > section + section { border-inline-start:0; border-top:1px solid var(--uui-color-border); }
        }
    `;
    constructor() {
        super();
        this.filter = "";
        this.text = "";
        this.place = 0;
        this.positions = {};
        this.scrolled = {};
        this.past = [];
        this.future = [];
        /** What the connection says of each table, by its name as the SQL has it: its columns, or null for none such. */
        this.known = new Map();
        this.outside = event => { if (!event.composedPath().includes(this.renderRoot.querySelector(".menu"))) this.closeMenu(); };
        // A blur inside the page is only the focus going to the menu.
        this.away = event => { if (event.type !== "blur" || event.target === window) this.closeMenu(); };
    }
    connectedCallback() {
        super.connectedCallback();
        addEventListener("pointerdown", this.outside, true);
        for (const name of ["scroll", "resize", "blur"]) addEventListener(name, this.away, true);
    }
    disconnectedCallback() {
        super.disconnectedCallback();
        removeEventListener("pointerdown", this.outside, true);
        for (const name of ["scroll", "resize", "blur"]) removeEventListener(name, this.away, true);
    }

    // ---- the text ----

    /** Reads the connection's tables, unless they are read already. */
    async load() {
        const { connection } = this;
        if (this.loaded === connection) return;
        const catalog = await appBlocksRequest(`sql/catalog?connection=${encodeURIComponent(connection)}`);
        if (connection !== this.connection) return;
        this.loaded = connection;
        this.catalog = catalog;
        this.known = new Map();
    }
    /** Draws the statement at a place in the text. */
    async open(text, at) {
        const turn = this.turn = (this.turn ?? 0) + 1, { connection } = this;
        if (!connection) return;
        try {
            await this.load();
            if (turn !== this.turn) return;
            const reading = this.reading(text, at);
            if (reading.query) await this.learn(reading.query.tables());
            if (turn !== this.turn) return;
            // What was typed since is one step to undo here.
            if (this.query && text !== this.text) this.remember();
            this.show(text, reading);
        } catch (error) {
            if (turn === this.turn) { this.loaded = undefined; this.catalog = undefined; this.query = undefined; this.problem = error.message; }
        }
    }
    /** Has the next open() read the tables again, after something ran that may have changed them. */
    forget() { this.loaded = undefined; }
    /** Reads the statement at a place: the query, or what is wrong. */
    reading(text, at) {
        const part = statementAt(text, at, this.catalog.dialect);
        try {
            const query = new Query(text.slice(part.s, part.e), this.catalog.dialect, part.s === this.span?.s ? this.query?.tab : undefined);
            query.read = name => this.known.get(name)?.columns ?? null;
            return { part, query };
        } catch (error) {
            if (!(error instanceof SqlError)) throw error;
            const place = part.s + error.at;
            return { part, stale: { place, drawn: !(error instanceof NoDiagram), message: error.message, line: text.slice(0, place).split("\n").length } };
        }
    }
    show(text, { part, query, stale }) {
        this.text = text;
        this.span = part;
        this.stale = stale;
        this.problem = this.choice = this.menu = undefined;
        if (query) this.query = query;
        else if (!this.query) this.query = new Query("", this.catalog.dialect);
        this.requestUpdate();
    }
    /** Whether the SQL says something that is not right, rather than something without a diagram. */
    get wrong() { return !!this.stale?.drawn; }
    /** Where the statement is, for the workspace to run it. */
    get at() { return this.span ? this.span.s + (this.stale ? this.text.slice(this.span.s).search(/\S/) : this.query?.query?.s ?? 0) : 0; }

    async learn(names) {
        const missing = names.filter(name => !this.known.has(name));
        if (!missing.length) return;
        const tables = new URLSearchParams([["connection", this.connection], ...missing.map(name => ["table", name])]);
        const found = await appBlocksRequest(`sql/columns?${tables}`);
        missing.forEach((name, i) => this.known.set(name, found[i]));
    }

    remember() { this.past = [...this.past.slice(-99), { text: this.text, at: this.span.s, tab: this.query.tab }]; this.future = []; }
    /** Makes a change to the query and to the text. Returns what was wrong with it, and then nothing has changed. */
    attempt(work) {
        const { query, text, span: part } = this, before = query.sql, tab = query.tab;
        try { query.together(() => work(query)); }
        catch (error) { this.requestUpdate(); return error.message; }
        if (query.sql !== before) {
            this.past = [...this.past.slice(-99), { text, at: part.s, tab }];
            this.future = [];
            this.write(text.slice(0, part.s) + query.sql + text.slice(part.e), { s: part.s, e: part.s + query.sql.length });
        }
        this.problem = undefined;
        this.requestUpdate();
        return "";
    }
    change(work) { this.problem = this.attempt(work) || undefined; }
    write(text, part) {
        this.text = text;
        this.span = part;
        this.dispatchEvent(new CustomEvent("sql-change", { detail: { text } }));
    }
    step(from, to) {
        if (!from.length) return;
        const { text, at, tab } = from.at(-1);
        to.push({ text: this.text, at: this.span.s, tab: this.query.tab });
        from.pop();
        const reading = this.reading(text, at);
        if (reading.query && tab < reading.query.tabs.length) reading.query.tab = tab;
        this.show(text, reading);
        this.write(text, reading.part);
    }
    undo() { this.step(this.past, this.future); }
    redo() { this.step(this.future, this.past); }

    // ---- what the connection knows ----

    /** The catalog's table for a source of the query. */
    tableOf(source) {
        const found = source?.kind === "table" && !this.query.cte(source) ? this.known.get(source.written) : null;
        return found && this.catalog.tables.find(table => table.name === found.name && (table.schema ?? null) === (found.schema ?? null));
    }
    columnsOf(source) { return this.query.columns(source); }
    isKey(source, column) { return !!this.tableOf(source)?.key.some(name => same(name, column)); }
    /** What a column refers to by a foreign key. */
    referencesOf(table, column) {
        return !table ? [] : this.catalog.links.filter(link => link.table === table.name && (link.schema ?? null) === (table.schema ?? null))
            .flatMap(link => link.columns.flatMap((name, i) => same(name, column) ? [`${link.toTable}.${link.toColumns[i]}`] : []));
    }
    titleOf(table) { return table.bare || !table.schema ? table.name : `${table.schema}.${table.name}`; }
    pathOf(table) { return table.bare || !table.schema ? [table.name] : [table.schema, table.name]; }
    /** The table a field names, as it may be typed there: with the case of its letters wrong, or with no quotes where SQL needs them. */
    tableNamed(text) {
        const names = text.split(".").map(name => name.trim().replace(/^["[`](.*)["\]`]$/, "$1")), found = this.catalog.tables.filter(table => same(table.name, names.at(-1)) && (names.length > 1 ? same(table.schema, names.at(-2)) : table.bare));
        return found.find(table => table.name === names.at(-1)) ?? found[0];
    }
    writtenOf(table) { return this.pathOf(table).map(part => quote(part, this.catalog.dialect)).join("."); }

    /** Adds a table: joined by the one foreign key there is, or else by what the person chooses. */
    async add(table, place) {
        const written = this.writtenOf(table), { query } = this;
        try { await this.learn([written]); } catch (error) { this.problem = error.message; return; }
        if (query !== this.query) return;
        const present = query.sources.map(source => ({ source, table: this.tableOf(source) })).filter(entry => entry.table)
            .map(entry => ({ ...entry.table, as: entry.source.name, columns: this.columnsOf(entry.source) }));
        const { declared, ways } = waysToJoin({ ...table, columns: this.known.get(written)?.columns ?? [] }, present, this.catalog.links);
        const join = pairs => {
            this.choice = undefined;
            this.change(() => {
                const name = query.addTable(this.pathOf(table), pairs);
                if (place) this.positions[this.key(name)] = place;
            });
        };
        if (!ways.length || declared && ways.length === 1) return join(ways[0] ?? []);
        this.choice = { table: table.name, ways: ways.slice(0, 8), join };
    }

    // ---- where things are ----

    key(name) { return `${this.query.current?.name}|${upper(name)}`; }
    heightOf(source) { return card.head + Math.min(card.rows, this.columnsOf(source).length) * card.row; }
    /** Finds a place for every table that has none: to the right of the one it is joined to, below whatever is there. */
    arrange() {
        const { query } = this, from = query?.select?.from ?? [], heights = new Map(from.map(({ source }) => [source, this.heightOf(source)]));
        from.forEach(({ source, on }, i) => {
            const key = this.key(source.name);
            if (this.positions[key]) return;
            const link = on.find(condition => condition.link)?.link, other = link && [link.left, link.right].find(end => !same(end.table, source.name));
            const beside = (other && this.positions[this.key(other.table)]) ?? (i ? this.positions[this.key(from[i - 1].source.name)] : null);
            const x = beside ? beside.x + card.width + 70 : 24;
            let y = beside?.y ?? 24;
            const taken = () => from.some(entry => {
                const there = this.positions[this.key(entry.source.name)];
                return there && Math.abs(there.x - x) < card.width + 15 && y < there.y + heights.get(entry.source) + 14 && there.y < y + heights.get(source) + 14;
            });
            while (taken()) y += card.row;
            this.positions[key] = { x, y };
        });
    }
    /** The end of a line: beside the column, or at the edge of the card when the column is scrolled out of it. */
    anchor(table, column) {
        const source = this.query.sources.find(item => same(item.name, table));
        if (!source) return null;
        const { x, y } = this.positions[this.key(source.name)], columns = this.columnsOf(source), row = columns.findIndex(item => same(item.name, column));
        const bottom = card.head + Math.min(card.rows, columns.length) * card.row, middle = card.head + row * card.row + card.row / 2 - (this.scrolled[this.key(source.name)] ?? 0);
        return { x, y: y + (row < 0 ? card.head / 2 : Math.min(bottom - 4, Math.max(card.head + 4, middle))) };
    }

    // ---- menus ----

    openMenu(element, x, y) {
        const items = this.menus[element.dataset.menu]?.(element);
        if (items) this.menu = { items, x, y, radio: element.dataset.menu === "join", from: element.dataset.key ?? element.querySelector("[data-key]")?.dataset.key };
    }
    closeMenu(back) {
        if (!this.menu) return;
        const { from } = this.menu;
        this.menu = undefined;
        if (back) this.focusOn(from);
    }
    async focusOn(key) {
        if (!key) return;
        await this.updateComplete;
        [...this.renderRoot.querySelectorAll("[data-key]")].find(element => element.dataset.key === key)?.focus({ preventScroll: true });
    }
    /** What has a menu at this element: nothing inside a text box, which keeps the browser's own. */
    withMenu(element) { return this.stale || typing(element) ? null : element?.closest?.("[data-menu]"); }
    menus = {
        join: element => {
            const join = this.query.joins().find(item => item.key === element.dataset.join), { link, n, k } = join;
            const types = n !== undefined && joinTypes.includes(join.type) ? [...this.typeItems(n, link), null] : [];
            return [...types, { text: "Remove", run: () => this.change(query => n !== undefined ? query.unlink(n, k) : query.setCondition(join.where, null)) },
                { text: "Properties", run: () => this.joinSheet(join) }];
        },
        table: element => {
            const n = Number(element.dataset.n), source = this.query.sources[n];
            const missing = this.columnsOf(source).filter(column => this.query.itemIndex(source.name, column.name) < 0);
            return [{ text: "Select all", off: !missing.length, run: () => this.change(query => missing.forEach(column => query.addColumn(query.sources[n], column.name))) },
                { text: "Remove", run: () => this.change(query => query.removeTable(n)) }, null, { text: "Properties", run: () => this.tableSheet(n) }];
        },
        column: element => {
            const source = this.query.sources[element.dataset.n], { column } = element.dataset, expression = this.query.columnText(source, column), i = this.query.itemIndex(source.name, column);
            const item = this.query.select.items[i] ?? { expression }, now = this.query.sortOf(item)?.direction;
            return [...directions.slice(1).map(([value, text]) => ({ text, on: now === value, off: !this.query.current.single, run: () => this.change(query => query.setSort(item, now === value ? null : value)) })),
                { text: "Add condition", run: () => { this.renderRoot.querySelector("#column").value = expression; this.renderRoot.querySelector("#test").focus(); } },
                null, { text: "Properties", run: () => this.columnSheet(i, source, column) }];
        },
        item: element => {
            const i = Number(element.dataset.n), item = this.query.select.items[i];
            const source = item.ref && this.query.sources.find(other => item.ref.table ? same(other.name, item.ref.table) : this.query.alone);
            return [{ text: "Remove", off: item.star, run: () => this.change(query => query.removeItem(i)) }, { text: "Properties", off: item.star, run: () => this.columnSheet(i, source, item.ref?.column) }];
        },
        listed: element => {
            const table = this.catalog.tables[element.dataset.table];
            return [{ text: "Add", run: () => this.add(table) }, { text: "Properties", run: () => this.listedSheet(table) }];
        },
        canvas: () => [{ text: "Arrange", off: !this.query.select, run: () => {
            for (const source of this.query.sources) delete this.positions[this.key(source.name)];
            this.requestUpdate();
        } }, { text: "Properties", off: !this.query.select, run: () => this.querySheet() }],
    };
    /** The join's own table stands on the right in the SQL, and its line may run the other way. The sign faces as the line does. */
    typeItems(n, link) {
        const { join, source } = this.query.select.from[n], other = this.query.sources.find(item => same(item.name, same(link.left.table, source.name) ? link.right.table : link.left.table));
        const every = { LEFT: `, all ${this.labelOf(other)}`, RIGHT: `, all ${this.labelOf(source)}` };
        const turned = this.positions[this.key(source.name)].x < this.positions[this.key(other.name)].x ? { LEFT: "RIGHT", RIGHT: "LEFT" } : {};
        return joinTypes.map(type => ({ text: titled(type) + (every[type] ?? ""), icon: sign(turned[type] ?? type), on: join === type, run: () => this.change(query => query.setJoin(n, type)) }));
    }
    /** What a person calls a source: the table, or its alias when the table is there twice. */
    labelOf(source) { return source.table && this.query.sources.filter(other => same(other.table, source.table)).length < 2 ? source.table : source.name; }

    // ---- input ----

    context(event) {
        if (event.target.closest(".menu, dialog")) return;
        // The menu a long press or the Menu key opened is already there.
        if (this.held > Date.now()) return event.preventDefault();
        const element = this.withMenu(event.target);
        if (!element) return;
        event.preventDefault();
        this.openMenu(element, event.clientX, event.clientY);
    }
    press(event) {
        this.held = 0;
        const element = event.pointerType && event.pointerType !== "mouse" && !event.target.closest(".menu, dialog") ? this.withMenu(event.target) : null;
        if (!element) return;
        const { clientX: x, clientY: y } = event;
        const stop = () => { clearTimeout(timer); for (const name of ["pointerup", "pointercancel"]) removeEventListener(name, stop); removeEventListener("pointermove", far); };
        const far = move => { if (Math.hypot(move.clientX - x, move.clientY - y) > 8) stop(); };
        const timer = setTimeout(() => {
            stop();
            // Ends a drag the same press began.
            dispatchEvent(new Event("pointercancel"));
            this.held = Date.now() + 2000;
            this.openMenu(element, x, y);
        }, 500);
        for (const name of ["pointerup", "pointercancel"]) addEventListener(name, stop);
        addEventListener("pointermove", far);
    }
    /** The click that ends a long press is not one. */
    swallow(event) { if (this.held > Date.now() && event.detail && !event.target.closest(".menu")) { this.held = 0; event.preventDefault(); event.stopPropagation(); } }
    keys(event) {
        const { target, key } = event;
        if (this.sheet || target.closest(".menu")) return;
        if ((event.ctrlKey || event.metaKey) && !event.altKey && !typing(target) && ["z", "y"].includes(key.toLowerCase())) {
            event.preventDefault();
            return key.toLowerCase() === "y" || event.shiftKey ? this.redo() : this.undo();
        }
        const element = this.withMenu(target);
        if (!element) return;
        const box = target.getBoundingClientRect(), join = element.dataset.menu === "join", middle = [box.left + box.width / 2, box.top + box.height / 2];
        if (key === "ContextMenu" || event.shiftKey && key === "F10") {
            event.preventDefault();
            this.held = Date.now() + 600;
            return this.openMenu(element, ...(join ? middle : [box.left + 12, box.bottom]));
        }
        if (target !== element) return;
        if (join && (key === "Enter" || key === " ")) { event.preventDefault(); this.openMenu(element, ...middle); }
        else if (key === "Delete") { event.preventDefault(); this.menus[element.dataset.menu](element).find(item => item?.text === "Remove" && !item.off)?.run(); }
        else if (element.dataset.menu === "table" && key.startsWith("Arrow")) {
            event.preventDefault();
            const place = this.positions[this.key(this.query.sources[element.dataset.n].name)], by = event.shiftKey ? 40 : 10;
            place.x = Math.max(0, place.x + (key === "ArrowRight" ? by : key === "ArrowLeft" ? -by : 0));
            place.y = Math.max(0, place.y + (key === "ArrowDown" ? by : key === "ArrowUp" ? -by : 0));
            this.requestUpdate();
        }
    }
    menuKeys(event) {
        event.stopPropagation();
        const buttons = [...this.renderRoot.querySelectorAll(".menu button:not(:disabled)")], i = buttons.indexOf(this.renderRoot.activeElement);
        const to = { ArrowDown: i + 1, ArrowUp: i - 1, Home: 0, End: -1 }[event.key];
        if (to !== undefined) { event.preventDefault(); buttons.at(to % buttons.length)?.focus(); }
        else if (event.key === "Escape" || event.key === "Tab") { event.preventDefault(); this.closeMenu(true); }
    }
    /** A place on the canvas, from one on the screen. */
    onStage({ clientX, clientY }) {
        const stage = this.renderRoot.querySelector(".stage"), box = stage.getBoundingClientRect();
        return { x: clientX - box.left + stage.scrollLeft, y: clientY - box.top + stage.scrollTop };
    }
    move(event, source) {
        if (event.button || event.target.closest("button")) return;
        const place = this.positions[this.key(source.name)], start = this.onStage(event), { x, y } = place;
        track(moved => {
            const now = this.onStage(moved);
            place.x = Math.max(0, x + now.x - start.x);
            place.y = Math.max(0, y + now.y - start.y);
            this.requestUpdate();
        });
    }
    /** Pulls a line from a column to a column of another table. */
    drag(event, source, column) {
        if (event.button) return;
        event.preventDefault();
        const from = this.anchor(source.name, column);
        let over = null;
        track(moved => {
            const element = this.renderRoot.elementFromPoint(moved.clientX, moved.clientY)?.closest?.(".column");
            over = element && !same(element.dataset.table, source.name) ? element.dataset : null;
            this.pull = { from: { x: from.x + card.width, y: from.y }, to: this.onStage(moved), over };
        }, dropped => {
            this.pull = undefined;
            if (dropped && over) this.change(query => query.link(source.name, column, over.table, over.column));
        });
    }
    drop(event) {
        event.preventDefault();
        const table = this.catalog?.tables[event.dataTransfer.getData("application/x-appblocks-table")], { x, y } = this.onStage(event);
        if (table) void this.add(table, { x: Math.max(4, x - 60), y: Math.max(4, y - 14) });
    }
    addCondition(event) {
        event.preventDefault();
        const column = this.renderRoot.querySelector("#column"), test = this.renderRoot.querySelector("#test"), text = test.value.trim();
        if (!text) return test.focus();
        this.change(query => query.addCondition(`${column.value} ${text}`, "total" in column.selectedOptions[0].dataset));
        if (!this.problem) test.value = "";
    }

    // ---- properties ----

    /** @param fields [{ name, label, value, options, tick }] to edit, which `save` is given the values of. Without `save` there is nothing to. */
    openSheet(title, { facts = [], columns, fields = [], save }) { this.sheet = { title, facts, columns, fields, save, from: this.menu?.from ?? this.lastMenu }; }
    async closeSheet() { const { from } = this.sheet; this.sheet = undefined; await this.focusOn(from); }
    saveSheet(event) {
        event.preventDefault();
        event.stopPropagation();
        const { save, fields } = this.sheet;
        if (!save) return this.closeSheet();
        const values = Object.fromEntries(fields.map(({ name, tick }) => { const field = event.target.elements[name]; return [name, tick ? field.checked : field.value.trim()]; }));
        const error = this.attempt(query => save(values, query));
        if (error) this.sheet = { ...this.sheet, error }; else void this.closeSheet();
    }
    typeField(join, label = "Type") { return joinTypes.includes(join) ? [{ name: "type", label, value: join, options: joinTypes.map(type => [type, titled(type)]) }] : []; }
    joinSheet({ n, where, link, condition }) {
        const title = ["left", "right"].map(end => this.labelOf(this.query.sources.find(source => same(source.name, link[end].table)))).join(" and ");
        if (n === undefined) return this.openSheet(title, { fields: [{ name: "on", label: "On", value: condition.text, code: true }], save: ({ on }, query) => query.setCondition(where, on || null) });
        const { join, on } = this.query.select.from[n], was = on.map(part => part.text);
        this.openSheet(title, { fields: [...this.typeField(join), ...was.map((value, k) => ({ name: `on${k}`, label: k ? "And" : "On", value, code: true }))], save: (values, query) => {
            if (values.type && values.type !== join) query.setJoin(n, values.type);
            for (let k = was.length - 1; k >= 0; k--) { const text = values[`on${k}`]; if (!text) query.unlink(n, k); else if (text !== was[k]) query.setOn(n, k, text); }
        } });
    }
    columnFacts(columns, table) { return columns.map(({ name, type }) => ({ name, type, key: [table?.key.some(part => same(part, name)) && "Primary", ...this.referencesOf(table, name)].filter(Boolean).join(", ") })); }
    tableSheet(n) {
        const { source, join } = this.query.select.from[n];
        this.openSheet(source.table ?? "Subquery", {
            fields: [{ name: "alias", label: "Alias", value: source.alias ?? "" }, ...(this.query.select.from[n].condition ? this.typeField(join, "Join") : [])],
            columns: this.columnFacts(this.columnsOf(source), this.tableOf(source)),
            save: ({ alias, type }, query) => {
                if (type && type !== join) query.setJoin(n, type);
                if (alias === (source.alias ?? "")) return;
                const was = this.key(source.name);
                query.rename(n, alias || null);
                const { name } = query.sources[n];
                this.positions[this.key(name)] = this.positions[was];
                this.sheet.from = `t:${name}`;
            },
        });
    }
    async listedSheet(table) {
        const written = this.writtenOf(table);
        try { await this.learn([written]); } catch (error) { this.problem = error.message; return; }
        this.openSheet(this.titleOf(table), { columns: this.columnFacts(this.known.get(written)?.columns ?? [], table) });
    }
    /** @param i the column's place in the grid, or -1 for one the query does not return. */
    columnSheet(i, source, column) {
        const item = this.query.select.items[i], table = this.tableOf(source), type = source && this.columnsOf(source).find(other => same(other.name, column))?.type;
        const facts = [["Type", type], ["Key", source && column && this.isKey(source, column) && "Primary"], ["References", this.referencesOf(table, column ?? "").join(", ")]].filter(([, value]) => value);
        if (!item) return this.openSheet(`${source.name}.${column}`, { facts });
        const direction = this.query.sortOf(item)?.direction ?? "", aggregate = item.aggregate ?? "";
        this.openSheet(item.expression, {
            facts,
            fields: [...(item.ref ? [] : [{ name: "expression", label: "Expression", value: item.expression, code: true }]), { name: "alias", label: "Name", value: item.alias ?? "", hint: item.ref?.column },
                ...(this.canTotal(item) ? [{ name: "aggregate", label: "Function", value: aggregate, options: functions }] : []),
                ...(this.query.current.single ? [{ name: "direction", label: "Sort", value: direction, options: directions }] : [])],
            save: (values, query) => {
                if (values.expression !== undefined && values.expression !== item.expression) query.setExpression(i, values.expression);
                if (values.aggregate !== undefined && values.aggregate !== aggregate) query.setAggregate(i, values.aggregate || null);
                if (values.alias !== (item.alias ?? "")) query.setAlias(i, values.alias || null);
                if (values.direction !== undefined && values.direction !== direction) query.setSort(query.select.items[i], values.direction || null);
            },
        });
    }
    querySheet() { this.openSheet(this.query.current.name, { fields: [{ name: "distinct", label: "Distinct", value: !!this.query.select.distinct, tick: true }], save: ({ distinct }, query) => query.setDistinct(distinct) }); }
    /** Whether a function could go around an expression: not around COUNT(*), a total inside a larger expression, or a window function. */
    canTotal(item) { return !item.star && !item.windowed && (item.aggregate ? item.argument.text !== "*" : !item.totals); }

    // ---- drawing ----

    willUpdate(changed) {
        if (changed.has("connection") && changed.get("connection") && this.span) void this.open(this.text, this.span.s);
        if (this.query) this.arrange();
        if (this.menu) this.lastMenu = this.menu.from;
    }
    updated() {
        const menu = this.renderRoot.querySelector(".menu"), sheet = this.renderRoot.querySelector("dialog");
        if (menu && !menu.matches(":popover-open")) {
            menu.showPopover();
            menu.style.left = `${Math.max(4, Math.min(this.menu.x, innerWidth - menu.offsetWidth - 4))}px`;
            menu.style.top = `${Math.max(4, Math.min(this.menu.y, innerHeight - menu.offsetHeight - 4))}px`;
            (menu.querySelector('[aria-checked="true"]') ?? menu.querySelector("button:not(:disabled)"))?.focus();
        }
        if (sheet && !sheet.open) sheet.showModal();
    }
    render() {
        const { query, stale } = this, off = !!stale;
        return html`<div class="builder" @contextmenu=${this.context} @pointerdown=${{ capture: true, handleEvent: event => this.press(event) }} @click=${{ capture: true, handleEvent: event => this.swallow(event) }} @keydown=${this.keys}>
            <div class="top">
                <uui-button compact label="Undo" title="Undo" ?disabled=${!this.past.length} @click=${this.undo}>${undoIcon}</uui-button>
                <uui-button compact label="Redo" title="Redo" ?disabled=${!this.future.length} @click=${this.redo}>${redoIcon}</uui-button>
                ${query?.tabs.length > 1 ? html`<div class="parts" ?inert=${off}>${query.tabs.map((tab, i) => html`<uui-button compact look=${i === query.tab ? "outline" : "default"} label=${tab.name} aria-pressed=${i === query.tab}
                    @click=${() => { query.tab = i; this.choice = undefined; this.requestUpdate(); }}>${tab.name}</uui-button>`)}</div>` : nothing}
                ${stale ? html`<p class="problem ${stale.drawn ? "" : "plain"}" role="alert"><button type="button" @click=${() => this.dispatchEvent(new CustomEvent("sql-place", { detail: { at: stale.place } }))}>${stale.drawn ? `Line ${stale.line}: ` : ""}${stale.message}</button></p>`
                    : this.problem ? html`<p class="problem" role="alert">${this.problem}</p>` : nothing}
            </div>
            <div class="tables" ?inert=${off}>${this.renderTables()}</div>
            <div class="stage" data-menu="canvas" data-key="canvas" tabindex="0" role="group" aria-label="Diagram" ?inert=${off}
                @dragover=${event => event.preventDefault()} @drop=${this.drop}>${query?.select ? this.renderDiagram() : nothing}${this.renderChoice()}</div>
            <div class="lists" ?inert=${off}><section aria-label="Columns">${query?.select ? this.renderItems() : nothing}</section><section aria-label="Conditions">${query?.select?.from.length ? this.renderConditions() : nothing}</section></div>
        </div>${this.renderMenu()}${this.renderSheet()}`;
    }
    renderTables() {
        const tables = this.catalog?.tables ?? [], wanted = upper(this.filter.trim());
        return html`${tables.length > 12 ? html`<input class="field" type="search" aria-label="Find a table" placeholder="Find" .value=${this.filter} @input=${event => { this.filter = event.target.value; }}>` : nothing}
            <ul aria-label="Tables">${tables.map((table, i) => wanted && !upper(this.titleOf(table)).includes(wanted) ? nothing
                : html`<li><button type="button" draggable="true" data-menu="listed" data-key="l:${i}" data-table=${i} aria-haspopup="menu" @click=${() => this.add(table)}
                    @dragstart=${event => event.dataTransfer.setData("application/x-appblocks-table", String(i))}>${this.titleOf(table)}</button></li>`)}</ul>`;
    }
    renderChoice() {
        if (!this.choice) return nothing;
        const { table, ways, join } = this.choice;
        return html`<div class="choice" role="group" aria-label="Join ${table} on" @keydown=${event => { if (event.key === "Escape") { event.stopPropagation(); this.choice = undefined; } }}><p>Join ${table} on</p><div>
            ${ways.map(pairs => { const text = pairs.map(({ own, table: other, column }) => `${own} = ${other}.${column}`).join(" and "); return html`<uui-button look="secondary" label=${text} @click=${() => join(pairs)}>${text}</uui-button>`; })}
            <uui-button look="secondary" label="No join" @click=${() => join([])}>No join</uui-button></div></div>`;
    }
    renderDiagram() {
        const { query, pull } = this, { sources, select } = query;
        const edges = sources.map(source => { const { x, y } = this.positions[this.key(source.name)]; return [x + card.width + 80, y + this.heightOf(source) + 30]; });
        return html`<svg width=${Math.max(0, ...edges.map(edge => edge[0]))} height=${Math.max(0, ...edges.map(edge => edge[1]))}>
                ${query.joins().map(join => this.renderJoin(join))}
                ${pull ? svg`<path class="pull" d="M${pull.from.x} ${pull.from.y}L${pull.to.x} ${pull.to.y}" />` : nothing}</svg>
            ${repeat(sources, source => this.key(source.name), (source, n) => {
                const key = this.key(source.name), { x, y } = this.positions[key], table = this.tableOf(source);
                // SELECT * alone is a query with no column chosen yet.
                const all = select.items.length > 1 || select.items[0].ref ? select.items.some(item => item.star && (!item.ref?.table || same(item.ref.table, source.name))) : false;
                return html`<div class="card" style="left:${x}px;top:${y}px">
                    <header data-menu="table" data-n=${n} data-key="t:${source.name}" tabindex="0" role="group" aria-haspopup="menu" aria-label=${source.name} @pointerdown=${event => this.move(event, source)}>
                        <span title=${source.written ?? nothing}>${source.table ?? "Subquery"}${source.alias ? html` <i>${source.alias}</i>` : nothing}</span>
                        ${n && query.loose(n) ? html`<b role="img" aria-label="Not joined" title="Not joined">!</b>` : nothing}
                        <button type="button" class="mini" aria-label="Remove ${source.name}" @click=${() => this.change(now => now.removeTable(n))}>×</button>
                    </header>
                    <div class="columns" @scroll=${event => { this.scrolled[key] = event.target.scrollTop; this.requestUpdate(); }}>${this.columnsOf(source).map(({ name, type }) => {
                        const at = query.itemIndex(source.name, name), isKey = table?.key.some(part => same(part, name));
                        return html`<div class="column ${isKey ? "key" : ""} ${pull?.over && same(pull.over.table, source.name) && pull.over.column === name ? "over" : ""}" data-menu="column" data-n=${n} data-table=${source.name} data-column=${name}>
                            <label title=${type ? `${name} ${type}` : name}><input type="checkbox" data-key="c:${source.name}.${name}" aria-haspopup="menu" .checked=${live(all || at >= 0)} ?disabled=${all}
                                @change=${() => this.change(now => at >= 0 ? now.removeItem(at) : now.addColumn(now.sources[n], name))}><span>${name}</span></label>
                            <span class="grip" @pointerdown=${event => this.drag(event, source, name)}></span></div>`;
                    })}</div></div>`;
            })}`;
    }
    renderJoin({ key, type, condition, link, open }) {
        let a = this.anchor(link.left.table, link.left.column), b = this.anchor(link.right.table, link.right.column), openA = open.left, openB = open.right, { operator } = link;
        if (!a || !b) return nothing;
        if (a.x > b.x) { [a, b, openA, openB] = [b, a, openB, openA]; if (/^[<>]=?$/.test(operator)) operator = (operator[0] === "<" ? ">" : "<") + operator.slice(1); }
        // Between two cards the line runs across. When one stands above the other it bends around their right side.
        const stacked = b.x - a.x < card.width + 20, x1 = a.x + card.width, x2 = stacked ? b.x + card.width : b.x, way = stacked ? 1 : -1, bend = stacked ? 60 : 44;
        const s1 = x1 + (openA ? 10 : 0), s2 = x2 + (openB ? 10 * way : 0), path = `M${s1} ${a.y}C${x1 + bend} ${a.y} ${x2 + bend * way} ${b.y} ${s2} ${b.y}`;
        const tip = (x, y, side) => svg`<path class="tip" d="M${x} ${y}l${12 * side} -6.5v13z" />`, middle = { x: (s1 + 3 * (x1 + bend) + 3 * (x2 + bend * way) + s2) / 8, y: (a.y + b.y) / 2 };
        return svg`<g class="join" tabindex="0" role="button" aria-haspopup="menu" data-menu="join" data-join=${key} data-key="j:${key}" aria-label="${titled(type)} join, ${condition.text}"><title>${condition.text}</title>
            <path class="hit" d=${path} /><path class="line" d=${path} stroke-dasharray=${openA || openB ? "7 4" : nothing} />${openA ? tip(x1, a.y, 1) : nothing}${openB ? tip(x2, b.y, way) : nothing}
            ${operator === "=" ? nothing : svg`<circle cx=${middle.x} cy=${middle.y} r="12" /><text x=${middle.x} y=${middle.y + 4.5}>${operator}</text>`}</g>`;
    }
    renderItems() {
        const { query } = this, { items } = query.select;
        return html`<table><thead><tr><th>Column</th><th>Name</th><th>Function</th><th>Sort</th><th></th></tr></thead><tbody>${items.map((item, i) => {
            const label = `of column ${i + 1}`, fixed = !this.canTotal(item);
            return html`<tr data-menu="item" data-n=${i}><td><span class="code">${item.expression}</span></td>
                ${item.star ? html`<td></td><td></td><td></td>` : html`
                <td><input class="field" data-key="n${i}" .value=${live(item.alias ?? "")} placeholder=${item.ref?.column ?? nothing} aria-label="Name ${label}" @change=${event => this.change(now => now.setAlias(i, event.target.value.trim() || null))}></td>
                <td>${fixed ? nothing : html`<select class="field" data-key="f${i}" .value=${live(item.aggregate ?? "")} aria-label="Function ${label}" @change=${event => this.change(now => now.setAggregate(i, event.target.value || null))}>${functions.map(([value, text]) => option(value, text, item.aggregate))}</select>`}</td>
                <td><select class="field" data-key="s${i}" .value=${live(query.sortOf(item)?.direction ?? "")} ?disabled=${!query.current.single} aria-label="Sort ${label}" @change=${event => this.change(now => now.setSort(now.select.items[i], event.target.value || null))}>${directions.map(([value, text]) => option(value, text, query.sortOf(item)?.direction))}</select></td>`}
                <td><button type="button" class="mini" data-key="u${i}" ?disabled=${!i} aria-label="Move up" @click=${() => { this.change(now => now.moveItem(i, -1)); void this.focusOn(`u${i - 1}`); }}>↑</button
                    ><button type="button" class="mini" data-key="d${i}" ?disabled=${i === items.length - 1} aria-label="Move down" @click=${() => { this.change(now => now.moveItem(i, 1)); void this.focusOn(`d${i + 1}`); }}>↓</button
                    ><button type="button" class="mini" ?disabled=${item.star} aria-label="Remove ${item.expression}" @click=${() => this.change(now => now.removeItem(i))}>×</button></td></tr>`;
        })}</tbody></table>`;
    }
    renderConditions() {
        const { query } = this, { where, having, items } = query.select;
        const list = (clause, isHaving) => clause?.conditions.map((condition, i) => html`<div class="condition">
            <input class="field code" .value=${live(condition.text)} aria-label="${isHaving ? "Having" : "Condition"} ${i + 1}" @change=${event => this.change(now => now.setCondition(i, event.target.value.trim() || null, isHaving))}>
            <button type="button" class="mini" aria-label="Remove ${condition.text}" @click=${() => this.change(now => now.setCondition(i, null, isHaving))}>×</button></div>`) ?? nothing;
        return html`<h3>Conditions</h3>${list(where, false)}${having ? html`<h3>Having</h3>${list(having, true)}` : nothing}
            <form class="condition" @submit=${this.addCondition}>
                <select id="column" class="field code" aria-label="Column">${query.sources.flatMap(source => this.columnsOf(source).map(({ name }) => html`<option>${query.columnText(source, name)}</option>`))}
                    ${items.filter(item => item.totals).map(item => html`<option data-total>${item.expression}</option>`)}</select>
                <input id="test" class="field code" aria-label="Test" title="= 'NORTH', > 100, IS NULL">
                <button class="mini" aria-label="Add condition">+</button></form>`;
    }
    renderMenu() {
        if (!this.menu) return nothing;
        const { items, radio } = this.menu;
        return html`<div class="menu" popover="manual" role="menu" @keydown=${this.menuKeys} @contextmenu=${event => event.preventDefault()}>${items.map(item => !item ? html`<hr>`
            : html`<button type="button" tabindex="-1" role=${item.on === undefined ? "menuitem" : radio ? "menuitemradio" : "menuitemcheckbox"} aria-checked=${item.on ?? nothing} ?disabled=${item.off}
                @click=${() => { this.closeMenu(true); item.run(); }}>${item.icon ?? nothing}${item.text}</button>`)}</div>`;
    }
    renderSheet() {
        if (!this.sheet) return nothing;
        const { title, facts, fields, columns, save, error } = this.sheet;
        return html`<dialog aria-labelledby="title" @cancel=${event => { event.preventDefault(); void this.closeSheet(); }}><form @submit=${this.saveSheet}>
            <h2 id="title">${title}</h2>
            ${facts.length ? html`<dl>${facts.map(([name, value]) => html`<div><dt>${name}</dt><dd>${value}</dd></div>`)}</dl>` : nothing}
            ${fields.map(({ name, label, value, options, tick, code, hint }) => tick ? html`<label class="tick"><input type="checkbox" name=${name} .checked=${value}>${label}</label>`
                : html`<label>${label}${options ? html`<select class="field" name=${name}>${options.map(([of, text]) => option(of, text, value))}</select>`
                    : html`<input class="field ${code ? "code" : ""}" name=${name} .value=${value} placeholder=${hint ?? nothing} autocomplete="off">`}</label>`)}
            ${columns ? html`<div class="scroll"><table><thead><tr><th>Column</th><th>Type</th><th>Key</th></tr></thead><tbody>${columns.map(({ name, type, key }) => html`<tr><td>${name}</td><td>${type}</td><td>${key}</td></tr>`)}</tbody></table></div>` : nothing}
            ${error ? html`<p class="problem" role="alert">${error}</p>` : nothing}
            <div class="buttons">${save ? html`<uui-button look="secondary" label="Cancel" @click=${() => this.closeSheet()}>Cancel</uui-button><uui-button look="primary" type="submit" label="OK">OK</uui-button>`
                : html`<uui-button look="primary" type="submit" label="Close">Close</uui-button>`}</div></form></dialog>`;
    }
}
customElements.define("appblocks-sql-builder", SqlBuilder);
