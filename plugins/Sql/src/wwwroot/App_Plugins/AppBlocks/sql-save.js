import { UmbLitElement } from "@umbraco-cms/backoffice/lit-element";
import { html, css, nothing } from "@umbraco-cms/backoffice/external/lit";
import { UmbId } from "@umbraco-cms/backoffice/id";
import "@umbraco-cms/backoffice/components";
import { appBlocksRequest, backofficePath, managementRequest } from "./api.js";
import { bindsOf, functionSql, viewSql } from "./sql-model.js";

// The SQL data source document type.
const sqlDataSource = "6a79805a-4170-811d-64a8-83ee1422bade";
const titles = { source: "New data source", view: "New view", function: "New function" };
/** What the name of a data source makes its alias: "Open orders" is openOrders. */
const aliasOf = name => (name.match(/[A-Za-z0-9]+/g) ?? []).map((word, i) => (i ? word[0].toUpperCase() : word[0].toLowerCase()) + word.slice(1)).join("").replace(/^\d+/, "");
/** Goes to another place in the backoffice, whose router hears of it. */
const go = path => history.pushState(null, "", backofficePath + path);

/** Runs SQL to its end, or throws what the database said. */
async function run(connection, sql, more = {}) {
    const result = await appBlocksRequest("sql/run", { id: UmbId.new(), connection, sql, from: 0, to: sql.length, ...more });
    const error = result.outcomes.find(outcome => outcome.error)?.error ?? result.error;
    if (error) throw new Error(error);
    return result;
}

/**
 * Asks what to call a query and keeps it: as an unpublished SQL data source, as a view, or as the source of a new function for the Code
 * plugin. Its data is { kind, sql, connection, dialect, read }, and it answers { result, written } for a view, which others do not.
 */
export default class SqlSave extends UmbLitElement {
    static properties = { name: { state: true }, alias: { state: true }, folders: { state: true }, folder: { state: true }, replace: { state: true }, error: { state: true }, busy: { state: true } };
    static styles = css`
        form { display:grid; gap:var(--uui-size-space-4); width:min(560px, 80vw); }
        /* Umbraco gives a primary button that is disabled the color of one that is not. */
        uui-button[disabled] { --uui-button-background-color-disabled:var(--uui-color-disabled); --uui-button-contrast-disabled:var(--uui-color-disabled-contrast); --uui-button-border-color-disabled:transparent; }
        label { display:grid; grid-template-columns:80px minmax(0,1fr); align-items:center; gap:var(--uui-size-space-3); }
        pre { max-height:40vh; margin:0; padding:var(--uui-size-space-4); overflow:auto; border:1px solid var(--uui-color-border); border-radius:var(--uui-border-radius); background:var(--uui-color-surface-alt); font:13px/1.5 ui-monospace, Consolas, monospace; }
        .error { margin:0; color:var(--uui-color-danger); white-space:pre-wrap; overflow-wrap:anywhere; }
    `;
    constructor() {
        super();
        this.name = "";
        this.replace = false;
        this.folders = [];
    }
    connectedCallback() {
        super.connectedCallback();
        if (this.data.kind === "source") void this.load();
        else if (this.data.kind === "view" && this.binds.length) this.error = `A view cannot hold ${this.binds.join(", ")}.`;
    }
    firstUpdated() { this.renderRoot.querySelector("uui-input").focus(); }
    get binds() { return bindsOf(this.data.sql, this.data.dialect); }
    async load() {
        try {
            this.folders = await appBlocksRequest("sql/folders");
            this.folder = this.folders[0]?.id;
            if (!this.folder) this.error = "Create a Data sources item in Content first.";
        } catch (error) { this.error = error.message; }
    }
    get view() { return viewSql(this.data.sql, this.data.dialect, this.name.trim(), this.replace); }
    get ready() {
        const name = this.name.trim();
        return !this.busy && !!name && ({
            source: () => !!this.folder && !!(this.alias ?? aliasOf(name)),
            view: () => !this.binds.length,
            function: () => /^[A-Za-z][A-Za-z0-9_]*$/.test(name),
        })[this.data.kind]();
    }

    async save(event) {
        event.preventDefault();
        if (!this.ready) return;
        this.busy = true;
        this.error = undefined;
        try { await { source: () => this.saveSource(), view: () => this.saveView(), function: () => this.saveFunction() }[this.data.kind](); }
        catch (error) { this.error = error.message; }
        finally { this.busy = false; }
    }
    /** Leaves it unpublished, with the access a new one starts with, and opens it. */
    async saveSource() {
        const { sql, connection } = this.data, name = this.name.trim(), id = UmbId.new();
        const errors = await appBlocksRequest("sql/check", { connection, sql });
        if (errors.length) throw new Error(errors.join("\n"));
        const values = { alias: this.alias ?? aliasOf(name), connection, source: sql, access: "Public" };
        await managementRequest("document", { method: "POST", text: true, body: {
            id, parent: { id: this.folder }, documentType: { id: sqlDataSource }, template: null, variants: [{ name, culture: null, segment: null }],
            values: Object.entries(values).map(([alias, value]) => ({ alias, value, culture: null, segment: null })),
        } });
        this.done();
        go(`/section/content/workspace/document/edit/${id}`);
    }
    async saveView() {
        const { written, sql } = this.view, result = await run(this.data.connection, sql);
        // What went around it, to replace another view, is of no interest.
        this.done({ written, result: { ...result, outcomes: result.outcomes.filter(outcome => /^CREATE/.test(outcome.text.trim())) } });
    }
    /** Leaves the function to the Code plugin's own editor, which registers it as it deploys it. */
    async saveFunction() {
        const { sql, connection, dialect, read } = this.data, name = this.name.trim();
        if (this.binds.some(bind => /^:USER_GROUPS$/i.test(bind))) throw new Error("A function cannot take :USER_GROUPS.");
        const columns = dialect !== "postgres" ? [] : (await run(connection, sql, { rows: 1, samples: Object.fromEntries(this.binds.map(bind => [bind, null])) })).outcomes[0].results[0].columns;
        sessionStorage.setItem("appblocks-new-procedure", JSON.stringify({ name, connection, code: functionSql(sql, dialect, name, columns, read) }));
        this.done();
        go("/section/settings/workspace/appblocks-code/view/procedures");
    }
    done(value) {
        this.modalContext.setValue(value);
        this.modalContext.submit();
    }

    render() {
        const { kind } = this.data, name = this.name.trim();
        return html`<uui-dialog-layout headline=${titles[kind]}>
            <form id="save" @submit=${this.save}>
                <label>Name <uui-input label="Name" .value=${this.name} @input=${event => { this.name = event.target.value; }}></uui-input></label>
                ${kind === "source" ? html`
                    <label>Alias <uui-input label="Alias" .value=${this.alias ?? aliasOf(name)} @input=${event => { this.alias = event.target.value; }}></uui-input></label>
                    ${this.folders.length > 1 ? html`<label>In <uui-select label="In" .options=${this.folders.map(({ id, name: value }) => ({ name: value, value: id, selected: id === this.folder }))}
                        @change=${event => { this.folder = event.target.value; }}></uui-select></label>` : nothing}` : nothing}
                ${kind === "view" ? html`<uui-checkbox label="Replace" ?checked=${this.replace} @change=${event => { this.replace = event.target.checked; }}>Replace</uui-checkbox>
                    ${name ? html`<pre>${this.view.sql}</pre>` : nothing}` : nothing}
                ${this.error ? html`<p class="error" role="alert">${this.error}</p>` : nothing}
            </form>
            <uui-button slot="actions" look="secondary" label="Cancel" @click=${() => this.modalContext.reject()}>Cancel</uui-button>
            <uui-button slot="actions" look="primary" label=${kind === "function" ? "Continue" : "Save"} ?disabled=${!this.ready} .state=${this.busy ? "waiting" : undefined} @click=${this.save}>${kind === "function" ? "Continue" : "Save"}</uui-button>
        </uui-dialog-layout>`;
    }
}
customElements.define("appblocks-sql-save", SqlSave);
