import { renderHelp } from "./dashboard/help.js";
import { dashboardStyles } from "./dashboard/styles.js";
import { renderDefinitions } from "./dashboard/definitions.js";
import { renderSetup } from "./dashboard/setup.js";
import { renderConnections } from "./dashboard/connections.js";
import { renderForms } from "./dashboard/forms.js";
import { UmbLitElement } from "@umbraco-cms/backoffice/lit-element";
import { html } from "@umbraco-cms/backoffice/external/lit";
import { UMB_AUTH_CONTEXT } from "@umbraco-cms/backoffice/auth";
import "@umbraco-cms/backoffice/components";
import { appBlocksRequest, download, backofficePath } from "./api.js";
import "./business-rules.js";


export default class AppBlocksDashboard extends UmbLitElement {
    static properties = {
        tab: { state: true }, forms: { state: true }, connections: { state: true }, kinds: { state: true }, issues: { state: true },
        error: { state: true }, message: { state: true }, busy: { state: true }, loading: { state: true },
        editing: { state: true }, sample: { state: true }, selectedForm: { state: true }, search: { state: true },
        setup: { state: true }, setupLoading: { state: true }, script: { state: true },
        definitions: { state: true }, definitionsLoading: { state: true }, notes: { state: true },
    };
    static styles = dashboardStyles;
    constructor() {
        super(); this.tab = "forms"; this.setup = []; this.forms = []; this.connections = []; this.kinds = []; this.issues = []; this.search = ""; this.loading = true;
        this.consumeContext(UMB_AUTH_CONTEXT, auth => { if (auth) { this.auth = auth; this.load(); } });
    }
    set manifest(value) { this.tab = value.meta.pathname; if (this.auth) this.load(); }
    viewUrl(tab) { return `${backofficePath}/section/settings/workspace/appblocks/view/${tab}`; }
    // A new request of a kind makes the answers to earlier ones of that kind stale, as does leaving the page: switching tabs
    // or refreshing while a slow answer is under way must not let it overwrite the newer one.
    latest(kind) {
        this.requests ??= {};
        const ticket = (this.requests[kind] ?? 0) + 1;
        this.requests[kind] = ticket;
        return () => this.requests[kind] === ticket && this.isConnected;
    }
    disconnectedCallback() { super.disconnectedCallback(); this.requests = {}; }
    // A load the page interrupted by leaving starts again when it comes back.
    connectedCallback() { super.connectedCallback(); if (this.auth && this.loading) this.load(); }
    async load() {
        const current = this.latest("load");
        this.error = undefined; this.loading = true;
        try {
            if (this.tab === "forms") {
                const result = await appBlocksRequest("forms");
                if (current()) { this.forms = result.forms; this.issues = result.problems; }
            }
            if (this.tab === "connections") {
                const [connections, kinds] = await Promise.all([appBlocksRequest("connections"), appBlocksRequest("database-kinds")]);
                if (current()) [this.connections, this.kinds] = [connections, kinds];
            }
            if (this.tab === "setup") await this.loadSetup();
            if (this.tab === "definitions") await this.loadDefinitions();
        } catch (error) { if (current()) this.error = error.message; }
        finally { if (current()) this.loading = false; }
    }
    async loadDefinitions() {
        const current = this.latest("definitions");
        this.definitionsLoading = true;
        try { const definitions = await appBlocksRequest("definitions"); if (current()) this.definitions = definitions; }
        catch (error) { if (current()) this.error = error.message; }
        finally { if (current()) this.definitionsLoading = false; }
    }
    async changeDefinitions(action, question, done) {
        if (!confirm(question)) return;
        this.busy = true; this.error = undefined; this.message = undefined; this.notes = [];
        try {
            const change = await appBlocksRequest(`definitions/${action}`, {});
            this.message = done(change); this.notes = change.notes;
            await this.loadDefinitions();
        } catch (error) { this.error = error.message; }
        finally { this.busy = false; }
    }
    // Only when the tab is open: looking is read-only, but it does connect to each feature's database.
    async loadSetup() {
        const current = this.latest("setup");
        this.setupLoading = true;
        try { const setup = await appBlocksRequest("database-setup"); if (current()) this.setup = setup; }
        catch (error) { if (current()) this.error = error.message; }
        finally { if (current()) this.setupLoading = false; }
    }
    async scriptOf(feature) {
        if (this.script?.alias === feature.alias) return this.script.text;
        return appBlocksRequest(`database-setup/${feature.alias}/script`, undefined, true);
    }
    async showScript(feature) {
        this.busy = true; this.error = undefined;
        try { this.script = { alias: feature.alias, text: await this.scriptOf(feature) }; }
        catch (error) { this.error = error.message; }
        finally { this.busy = false; }
    }
    async downloadScript(feature) {
        this.busy = true; this.error = undefined;
        try { download(await this.scriptOf(feature), `appblocks-${feature.alias}-${feature.provider}.sql`, "application/sql"); }
        catch (error) { this.error = error.message; }
        finally { this.busy = false; }
    }
    async showSample(form) {
        this.busy = true; this.error = undefined;
        try {
            this.sample = await appBlocksRequest(`forms/${form.pageKey}/${form.formKey}/sample${form.culture ? `?culture=${encodeURIComponent(form.culture)}` : ""}`, undefined, true);
            this.selectedForm = form;
        } catch (error) { this.error = error.message; }
        finally { this.busy = false; }
    }
    edit(connection) {
        this.editing = { name: connection?.name ?? "", provider: connection?.provider ?? this.kinds[0]?.provider, connectionString: "", existing: !!connection };
        this.message = undefined; this.error = undefined;
    }
    async saveConnection(test) {
        const form = this.renderRoot.querySelector("form");
        if (!form?.reportValidity()) return;
        const data = new FormData(form); const body = Object.fromEntries(data.entries());
        this.busy = true; this.error = undefined; this.message = undefined;
        try {
            const result = await appBlocksRequest(test ? "connections/test" : "connections", body);
            if (test) this.message = result.message;
            else { this.connections = result; this.editing = undefined; this.message = "Connection saved. It is available to forms and reports now."; }
        } catch (error) { this.error = error.message; }
        finally { this.busy = false; }
    }
    render() {
        return html`<umb-body-layout>
            ${!["help", "business-rules"].includes(this.tab) ? html`<div class="intro"><p>Forms and reports, connected to your data.</p><uui-button look="secondary" label="Refresh" ?disabled=${this.loading} @click=${this.load}><umb-icon name="icon-refresh" aria-hidden="true"></umb-icon> Refresh</uui-button></div>` : ""}
            <div aria-live="polite">${this.error ? html`<div class="error" role="alert">${this.error}</div>` : ""}${this.message ? html`<div class="notice">${this.message}</div>` : ""}</div>
            ${this.loading ? html`<p role="status">Loading AppBlocks…</p>` : this.tab === "forms" ? renderForms(this) : this.tab === "connections" ? renderConnections(this) : this.tab === "setup" ? renderSetup(this) : this.tab === "definitions" ? renderDefinitions(this) : this.tab === "help" ? renderHelp(this) : this.tab === "business-rules" ? html`<appblocks-business-rules></appblocks-business-rules>` : ""}
        </umb-body-layout>`;
    }
}
customElements.define("appblocks-dashboard", AppBlocksDashboard);
