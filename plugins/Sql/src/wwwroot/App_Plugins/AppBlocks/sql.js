import { UmbLitElement } from "@umbraco-cms/backoffice/lit-element";
import { html, css, nothing } from "@umbraco-cms/backoffice/external/lit";
import { UMB_AUTH_CONTEXT } from "@umbraco-cms/backoffice/auth";
import { umbConfirmModal } from "@umbraco-cms/backoffice/modal";
import "@umbraco-cms/backoffice/components";
// Defines umb-code-editor, the backoffice's Monaco, which the backoffice otherwise loads only for its own editors.
import "@umbraco-cms/backoffice/code-editor";
import { appBlocksRequest } from "./api.js";
import "./sql-builder.js";

// What was typed survives leaving the workspace and reloading the page, until the browser tab closes.
const storageKey = "appblocks-sql";
const stored = () => { try { return JSON.parse(sessionStorage.getItem(storageKey)) ?? {}; } catch { return {}; } };

// The editor may end its lines in two characters, which the builder's places in the text do not count.
const plain = text => text.replaceAll("\r\n", "\n");
/** A place in the text as the editor's line and column. */
const position = (text, at) => { const lines = text.slice(0, at).split("\n"); return { lineNumber: lines.length, column: lines.at(-1).length + 1 }; };

const count = (number, noun) => `${number.toLocaleString()} ${noun}${number === 1 ? "" : "s"}`;

/** What a statement did, in a few words: the rows it read or wrote, and the time it took. */
export function summary(outcome) {
    const last = outcome.results.at(-1);
    const what = outcome.affected !== null && outcome.affected !== undefined ? `${count(outcome.affected, "row")} changed`
        : last ? last.more ? `First ${count(last.rows.length, "row")}` : count(last.rows.length, "row") : "Done";
    return `${what} · ${outcome.milliseconds.toLocaleString()} ms`;
}

/**
 * The SQL workspace. Its tabs are the ways to write a statement. The connection, Run, the sample values and the results belong to all of
 * them, so they stay where they are when the tab changes.
 */
export default class SqlWorkspace extends UmbLitElement {
    static properties = {
        tab: { state: true }, wrong: { state: true }, connections: { state: true }, connection: { state: true }, rows: { state: true }, seconds: { state: true }, trial: { state: true },
        running: { state: true }, variables: { state: true }, samples: { state: true }, result: { state: true }, error: { state: true },
    };
    static styles = css`
        :host { display:block; height:100%; color:var(--uui-color-text); }
        * { box-sizing:border-box; }
        uui-tab-group { height:100%; }
        .screen { display:flex; flex-direction:column; height:100%; min-height:0; }
        .bar, .samples { display:flex; flex-wrap:wrap; align-items:center; gap:var(--uui-size-space-3) var(--uui-size-space-5); padding:var(--uui-size-space-4) var(--uui-size-layout-1); }
        .bar label, .samples label { display:inline-flex; align-items:center; gap:var(--uui-size-space-2); white-space:nowrap; }
        .bar uui-input { width:90px; }
        .bar .run { margin-inline-start:auto; display:flex; align-items:center; gap:var(--uui-size-space-5); }
        .samples { padding-top:0; }
        .samples code { font-size:13px; }
        .writing { flex:none; height:42%; min-height:120px; max-height:80%; resize:vertical; overflow:hidden; border-block:1px solid var(--uui-color-border); background:var(--uui-color-surface); }
        .writing.diagram { height:68%; min-height:320px; max-height:90%; }
        [hidden] { display:none; }
        .wrong { display:inline-block; width:8px; height:8px; margin-inline-start:8px; vertical-align:middle; border-radius:50%; background:var(--uui-color-danger); }
        umb-code-editor { display:block; height:100%; }
        .results { flex:1; min-height:0; overflow:auto; padding:0 var(--uui-size-layout-1) var(--uui-size-layout-1); }
        /* Space above the results rather than padding, which would leave rows showing above the header that stays in view. */
        .results::before { content:""; display:block; height:var(--uui-size-space-4); }
        section + section { margin-top:var(--uui-size-layout-1); }
        section > code { display:block; max-width:100%; margin-bottom:var(--uui-size-space-2); font-size:13px; overflow:hidden; text-overflow:ellipsis; white-space:nowrap; }
        .grid { width:fit-content; max-width:100%; max-height:60vh; overflow:auto; border:1px solid var(--uui-color-border); border-width:1px 0 0 1px; background:var(--uui-color-surface); margin-bottom:var(--uui-size-space-3); }
        section:only-child .grid:only-of-type { max-width:none; max-height:none; overflow:visible; }
        table { border-collapse:separate; border-spacing:0; font-size:13px; }
        th, td { padding:5px 12px; text-align:start; border-bottom:1px solid var(--uui-color-border); border-inline-end:1px solid var(--uui-color-border); white-space:nowrap; max-width:420px; overflow:hidden; text-overflow:ellipsis; }
        th { position:sticky; top:0; background:var(--uui-color-surface-alt); }
        td { font-variant-numeric:tabular-nums; }
        td.number, th.number { text-align:end; }
        .null { color:var(--uui-color-text-alt); font-style:italic; }
        .error { color:var(--uui-color-danger); white-space:pre-wrap; overflow-wrap:anywhere; margin:0 0 var(--uui-size-space-2); }
        .error button { border:0; padding:0; background:none; color:inherit; font:inherit; font-weight:600; text-decoration:underline; cursor:pointer; }
        p { margin:0 0 var(--uui-size-space-2); }
    `;
    constructor() {
        super();
        const kept = stored();
        this.tab = kept.tab ?? "builder";
        this.sql = kept.sql ?? "";
        this.connection = kept.connection;
        this.rows = kept.rows ?? 500;
        this.seconds = kept.seconds ?? 30;
        this.trial = false;
        this.connections = [];
        this.variables = [];
        this.samples = {};
        this.consumeContext(UMB_AUTH_CONTEXT, auth => { if (auth && !this.connections.length) void this.load(); });
    }
    async load() {
        try {
            this.connections = await appBlocksRequest("connections");
            if (!this.connections.some(c => c.name === this.connection)) this.connection = (this.connections.find(c => c.isDefault) ?? this.connections[0])?.name;
            if (this.tab === "builder") await this.show("builder");
        } catch (error) { this.error = error.message; }
    }
    keep() {
        try { sessionStorage.setItem(storageKey, JSON.stringify({ tab: this.tab, sql: this.sql, connection: this.connection, rows: this.rows, seconds: this.seconds })); }
        catch { /* A browser that refuses storage still runs the SQL. */ }
    }
    get builder() { return this.renderRoot.querySelector("appblocks-sql-builder"); }
    get monaco() { return this.renderRoot.querySelector("umb-code-editor")?.editor?.monacoEditor; }

    /** Moves to a tab. The other one follows: the builder draws the statement at the cursor, and the cursor goes to the statement drawn. */
    async show(tab) {
        const { builder } = this, drawn = this.tab === "builder" && builder.span, { sql, from } = this.source(), at = plain(sql.slice(0, from)).length;
        this.tab = tab;
        this.keep();
        await this.updateComplete;
        if (tab === "builder") {
            await builder.open(plain(this.sql), at);
            this.wrong = builder.wrong;
        } else if (drawn) {
            const model = this.monaco?.getModel(), cursor = model ? plain(model.getValue().slice(0, model.getOffsetAt(this.monaco.getPosition()))).length : at;
            if (cursor < drawn.s || cursor > drawn.e) this.place(at);
        }
    }
    /** Puts the cursor at a place in the builder's text. */
    place(at) {
        const cursor = position(this.builder.text, at);
        this.monaco?.setPosition(cursor);
        this.monaco?.revealLineInCenterIfOutsideViewport(cursor.lineNumber);
    }
    /** What the builder made of the text, written into the editor as an edit of its own, so that the editor's Undo knows it too. */
    drawn(text) {
        const model = this.monaco?.getModel(), was = plain(model?.getValue() ?? "");
        this.sql = text;
        this.keep();
        if (!model) return;
        let start = 0, end = 0;
        const shorter = Math.min(was.length, text.length);
        while (start < shorter && was[start] === text[start]) start++;
        while (end < shorter - start && was.at(-1 - end) === text.at(-1 - end)) end++;
        const from = position(was, start), to = position(was, was.length - end);
        this.monaco.pushUndoStop();
        this.monaco.executeEdits("appblocks-sql-builder", [{
            range: { startLineNumber: from.lineNumber, startColumn: from.column, endLineNumber: to.lineNumber, endColumn: to.column }, text: text.slice(start, text.length - end),
        }]);
        this.monaco.pushUndoStop();
    }
    /** What was typed. Once the builder has said the SQL is wrong, the mark on the tab goes when it no longer is. */
    typed(text) {
        this.sql = text;
        this.keep();
        if (this.wrong && this.tab === "sql" && this.builder.catalog) this.wrong = !!this.builder.reading(text, this.source().from).stale?.drawn;
    }

    /** The text, and the selection or the cursor in it as offsets. In the builder that is the statement it draws. */
    source() {
        const { builder } = this;
        if (this.tab === "builder" && builder?.span) return { sql: builder.text, from: builder.at, to: builder.at };
        const model = this.monaco?.getModel();
        if (!model) return { sql: this.sql, from: 0, to: this.sql.length };
        const selection = this.monaco.getSelection();
        return { sql: model.getValue(), from: model.getOffsetAt(selection.getStartPosition()), to: model.getOffsetAt(selection.getEndPosition()) };
    }

    async run(confirmed = false, source = this.source()) {
        if (this.running || !this.connection) return;
        const id = crypto.randomUUID();
        this.running = id; this.error = undefined;
        void this.mark();
        // A blank sample is NULL, except that the signed-in user's facts and the time then bind what they are.
        const samples = Object.fromEntries(this.variables.filter(v => this.samples[v.name] || !v.automatic).map(v => [v.name, this.samples[v.name] || null]));
        let result;
        try {
            result = await appBlocksRequest("sql/run", { id, connection: this.connection, ...source, samples, rows: Number(this.rows), seconds: Number(this.seconds), trial: this.trial, confirmed });
        } catch (error) { this.error = error.message; }
        finally { this.running = undefined; }
        if (!result) return;
        this.variables = result.variables;
        if (result.missing) {
            this.result = undefined;
            await this.updateComplete;
            this.renderRoot.querySelector(".samples uui-input")?.focus();
            return;
        }
        if (result.unfiltered) {
            const agreed = await umbConfirmModal(this, {
                headline: "Run without a WHERE?", color: "danger", confirmLabel: "Run",
                content: html`${result.unfiltered.map(text => html`<pre style="white-space:pre-wrap; overflow-wrap:anywhere">${text}</pre>`)}`,
            }).then(() => true, () => false);
            if (agreed) await this.run(true, source);
            return;
        }
        this.result = result;
        void this.mark(result.outcomes.find(outcome => outcome.error));
        // It may have made or changed a table, which the builder then reads again.
        this.builder.forget();
    }
    cancel() { void appBlocksRequest(`sql/cancel/${this.running}`, {}).catch(() => { /* It had just ended. */ }); }

    /** Marks the line a database's message is about, or takes the mark away. */
    async mark(outcome) {
        const model = this.monaco?.getModel();
        if (!model) return;
        const { monaco } = await import("@umbraco-cms/backoffice/external/monaco-editor");
        const line = outcome?.errorLine;
        monaco.editor.setModelMarkers(model, "appblocks-sql", !line || line > model.getLineCount() ? [] : [{
            severity: monaco.MarkerSeverity.Error, message: outcome.error, startLineNumber: line, endLineNumber: line,
            startColumn: model.getLineFirstNonWhitespaceColumn(line) || 1, endColumn: model.getLineMaxColumn(line),
        }]);
    }
    async reveal(line) {
        if (this.tab !== "sql") await this.show("sql");
        this.monaco?.revealLineInCenterIfOutsideViewport(line);
        this.monaco?.setPosition({ lineNumber: line, column: 1 });
        this.monaco?.focus();
    }

    render() {
        return html`<umb-body-layout main-no-padding>
            <uui-tab-group slot="header">
                <uui-tab label="Builder" ?active=${this.tab === "builder"} @click=${() => this.show("builder")}>Builder</uui-tab>
                <uui-tab label="SQL" ?active=${this.tab === "sql"} @click=${() => this.show("sql")}><span>SQL${this.wrong ? html`<span class="wrong" role="img" aria-label="Error"></span>` : nothing}</span></uui-tab>
            </uui-tab-group>
            <div class="screen" @keydown=${{ capture: true, handleEvent: event => this.shortcut(event) }}>
                <div class="bar">
                    <uui-select label="Connection" .options=${this.connections.map(c => ({ name: `${c.label} (${c.databaseType})`, value: c.name, selected: c.name === this.connection }))}
                        @change=${event => { this.connection = event.target.value; this.keep(); }}></uui-select>
                    <label>Rows <uui-input label="Rows" type="number" min="1" max="10000" .value=${String(this.rows)} @input=${event => { this.rows = event.target.value; this.keep(); }}></uui-input></label>
                    <label>Seconds <uui-input label="Seconds" type="number" min="1" max="3600" .value=${String(this.seconds)} @input=${event => { this.seconds = event.target.value; this.keep(); }}></uui-input></label>
                    <div class="run">
                        <uui-checkbox label="Try it first" title="Rolls back what it changes" ?checked=${this.trial} @change=${event => { this.trial = event.target.checked; }}>Try it first</uui-checkbox>
                        ${this.running ? html`<uui-button look="secondary" label="Cancel" @click=${this.cancel}>Cancel</uui-button>`
                            : html`<uui-button look="primary" label="Run" title="Ctrl+Enter" ?disabled=${!this.connection} @click=${() => this.run()}>Run</uui-button>`}
                    </div>
                </div>
                ${this.variables.length ? html`<div class="samples">${this.variables.map(v => html`<label><code>${v.name}</code>
                    <uui-input label=${v.name} .value=${this.samples[v.name] ?? ""} placeholder=${v.automatic ? v.value ?? "NULL" : "NULL"}
                        @input=${event => { this.samples = { ...this.samples, [v.name]: event.target.value }; }}></uui-input></label>`)}</div>` : nothing}
                <div class="writing diagram" ?hidden=${this.tab !== "builder"}>
                    <appblocks-sql-builder .connection=${this.connection} @sql-change=${event => this.drawn(event.detail.text)}
                        @sql-place=${async event => { await this.show("sql"); this.place(event.detail.at); this.monaco?.focus(); }}></appblocks-sql-builder>
                </div>
                <div class="writing" ?hidden=${this.tab !== "sql"}>
                    <umb-code-editor language="sql" label="SQL" .disableMinimap=${true} .code=${this.sql}
                        @input=${event => this.typed(event.target.code)}></umb-code-editor>
                </div>
                <div class="results" aria-live="polite">${this.renderResults()}</div>
            </div>
        </umb-body-layout>`;
    }
    shortcut(event) {
        if (event.key !== "Enter" || !(event.ctrlKey || event.metaKey) || event.shiftKey || event.altKey) return;
        // Before the editor sees it, which would otherwise insert a line.
        event.preventDefault(); event.stopPropagation();
        void this.run();
    }
    renderResults() {
        if (this.running) return html`<uui-loader-bar></uui-loader-bar>`;
        if (this.error) return html`<p class="error" role="alert">${this.error}</p>`;
        if (!this.result) return nothing;
        const { outcomes, error, cancelled, rolledBack } = this.result;
        return html`
            ${error ? html`<p class="error" role="alert">${error}</p>` : nothing}
            ${cancelled ? html`<p>Cancelled</p>` : rolledBack && !error ? html`<p>Rolled back</p>` : nothing}
            ${outcomes.map(outcome => html`<section>
                ${outcomes.length > 1 ? html`<code title=${outcome.text}>${outcome.text.trim().split("\n")[0]}</code>` : nothing}
                ${outcome.error ? nothing : html`<p>${summary(outcome)}</p>`}
                ${outcome.results.map(result => this.renderGrid(result))}
                ${outcome.error ? html`<p class="error" role="alert">${outcome.errorLine ? html`<button type="button" @click=${() => this.reveal(outcome.errorLine)}>Line ${outcome.errorLine}</button> ` : nothing}${outcome.error}</p>` : nothing}
            </section>`)}`;
    }
    renderGrid({ columns, rows }) {
        return html`<div class="grid"><table>
            <thead><tr>${columns.map(c => html`<th class=${c.number ? "number" : ""} title=${c.type}>${c.name}</th>`)}</tr></thead>
            <tbody>${rows.map(row => html`<tr>${row.map((value, i) => value === null ? html`<td class="null ${columns[i].number ? "number" : ""}">NULL</td>`
                : html`<td class=${columns[i].number ? "number" : ""} title=${value.length > 40 ? value : nothing}>${value}</td>`)}</tr>`)}</tbody>
        </table></div>`;
    }
}
customElements.define("appblocks-sql", SqlWorkspace);
