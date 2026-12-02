import { renderHelp } from "./dashboard/help.js";
import { renderAntiSpam } from "./dashboard/anti-spam.js";
import { renderDefinitions } from "./dashboard/definitions.js";
import { renderSetup } from "./dashboard/setup.js";
import { renderConnections } from "./dashboard/connections.js";
import { renderForms } from "./dashboard/forms.js";
import { UmbLitElement } from "@umbraco-cms/backoffice/lit-element";
import { html, css } from "@umbraco-cms/backoffice/external/lit";
import { UMB_AUTH_CONTEXT } from "@umbraco-cms/backoffice/auth";
import "@umbraco-cms/backoffice/components";
import { appBlocksRequest, download, backofficePath } from "./api.js";
import "./business-rules.js";


export default class AppBlocksDashboard extends UmbLitElement {
    static properties = {
        tab: { state: true }, forms: { state: true }, connections: { state: true }, kinds: { state: true }, issues: { state: true },
        error: { state: true }, message: { state: true }, busy: { state: true }, loading: { state: true },
        editing: { state: true }, sample: { state: true }, selectedForm: { state: true }, search: { state: true },
        setup: { state: true }, setupLoading: { state: true }, script: { state: true }, antiSpam: { state: true }, antiSpamEditing: { state: true },
        definitions: { state: true }, definitionsLoading: { state: true }, notes: { state: true },
    };
    static styles = css`
        :host { display:block; height:100%; min-height:0; color:var(--uui-color-text); container-type:inline-size; }
        * { box-sizing:border-box; }
        h2 { margin:0 0 10px; font-size:18px; } h3 { margin:0 0 8px; }
        p { margin:4px 0 16px; line-height:1.6; color:var(--uui-color-text-alt); } .eyebrow { font-size:12px; font-weight:700; color:var(--uui-color-text-alt); margin:0 0 10px; }
        .intro { display:flex; align-items:center; justify-content:space-between; gap:16px; margin-bottom:var(--uui-size-space-5); }
        .intro p { margin:0; } .intro uui-button { flex-shrink:0; }
        button { border:1px solid var(--uui-color-border); border-radius:var(--uui-border-radius); padding:9px 15px; background:var(--uui-color-surface); color:inherit; cursor:pointer; font:inherit; }
        button:hover { border-color:var(--uui-color-interactive); background:var(--uui-color-surface-emphasis); }
        button.primary { background:var(--uui-color-interactive); border-color:var(--uui-color-interactive); color:var(--uui-color-interactive-contrast); }
        button.primary:hover { background:var(--uui-color-interactive-emphasis); }
        button:disabled { opacity:.6; cursor:wait; } :focus-visible { outline:2px solid var(--uui-color-focus); outline-offset:3px; }
        a { color:var(--uui-color-interactive); } .toolbar { display:flex; align-items:center; justify-content:space-between; flex-wrap:wrap; gap:16px; margin-bottom:20px; }
        input, select, textarea { width:100%; border:1px solid var(--uui-color-border); border-radius:var(--uui-border-radius); background:var(--uui-color-surface); color:inherit; padding:10px; font:inherit; }
        .search { max-width:300px; } table { width:100%; border-collapse:collapse; } th { text-align:left; font-size:12px; color:var(--uui-color-text-alt); font-weight:600; }
        th, td { padding:14px 10px; border-bottom:1px solid var(--uui-color-border); } td:first-child { padding-left:0; } .table { overflow:auto; }
        td small { display:block; color:var(--uui-color-text-alt); margin-top:5px; } td small.problem { color:var(--uui-color-danger); } .badge { font-size:11px; border-radius:var(--uui-border-radius); padding:4px 8px; background:var(--uui-color-surface-alt); color:var(--uui-color-text); white-space:nowrap; }
        .empty { text-align:center; padding:48px 20px; max-width:600px; margin:auto; } .empty p { margin-bottom:24px; }
        .error, .notice { padding:14px 18px; border-left:3px solid; background:var(--uui-color-surface); margin-bottom:18px; line-height:1.5; } .error { color:var(--uui-color-danger); } .notice { color:var(--uui-color-positive); }
        .form { max-width:680px; } label { display:block; margin:18px 0 6px; font-weight:600; } .hint { margin-top:6px; font-size:12px; }
        .actions { display:flex; flex-wrap:wrap; gap:10px; margin-top:22px; } pre { overflow:auto; padding:24px; background:#202331; color:#e6e8f0; border-radius:8px; font:12px/1.65 ui-monospace,monospace; tab-size:4; max-height:65vh; }
        .setup { display:grid; gap:var(--uui-size-space-5); } .setup-facts { display:grid; grid-template-columns:max-content 1fr; gap:6px 16px; margin:0 0 16px; } .setup-facts dt { font-weight:600; } .setup-facts dd { margin:0; }
        .setup .table { margin-bottom:16px; } .setup summary { cursor:pointer; font-weight:600; margin-bottom:12px; } .setup pre { margin:8px 0 0; padding:16px; } .setup h3 { margin-top:20px; } .setup .actions { margin-top:10px; }
        .badge.ready { background:var(--uui-color-positive); color:var(--uui-color-positive-contrast); } .badge.action, .badge.unsupported, .badge.unreachable { background:var(--uui-color-warning); color:var(--uui-color-warning-contrast); }
        .steps { display:grid; gap:20px; max-width:800px; } .steps article { display:grid; grid-template-columns:30px 1fr; gap:15px; } .step { width:28px; height:28px; display:grid; place-items:center; border-radius:50%; background:var(--uui-color-surface-alt); color:var(--uui-color-text); }
    `;
    constructor() {
        super(); this.tab = "forms"; this.setup = []; this.antiSpam = []; this.forms = []; this.connections = []; this.kinds = []; this.issues = []; this.search = ""; this.loading = true;
        this.consumeContext(UMB_AUTH_CONTEXT, auth => { if (auth) { this.auth = auth; this.load(); } });
    }
    set manifest(value) { this.tab = value.meta.pathname; if (this.auth) this.load(); }
    viewUrl(tab) { return `${backofficePath}/section/settings/workspace/appblocks/view/${tab}`; }
    async load() {
        this.error = undefined; this.loading = true;
        try {
            if (this.tab === "forms") {
                const result = await appBlocksRequest("forms"); this.forms = result.forms; this.issues = result.problems;
            }
            if (this.tab === "connections") [this.connections, this.kinds] = await Promise.all([appBlocksRequest("connections"), appBlocksRequest("database-kinds")]);
            if (this.tab === "setup") await this.loadSetup();
            if (this.tab === "definitions") await this.loadDefinitions();
            if (this.tab === "anti-spam") await this.loadAntiSpam();
        } catch (error) { this.error = error.message; }
        finally { this.loading = false; }
    }
    async loadDefinitions() {
        this.definitionsLoading = true;
        try { this.definitions = await appBlocksRequest("definitions"); }
        catch (error) { this.error = error.message; }
        finally { this.definitionsLoading = false; }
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
        this.setupLoading = true;
        try { this.setup = await appBlocksRequest("database-setup"); }
        catch (error) { this.error = error.message; }
        finally { this.setupLoading = false; }
    }
    async loadAntiSpam() {
        try { this.antiSpam = await appBlocksRequest("anti-spam"); }
        catch (error) { this.error = error.message; }
    }
    async saveAntiSpam(service, changes) {
        this.busy = true; this.error = undefined; this.message = undefined;
        try {
            this.antiSpam = await appBlocksRequest("anti-spam", { service: service.alias, ...changes });
            this.antiSpamEditing = undefined; this.message = `${service.name} keys saved.`;
        } catch (error) { this.error = error.message; }
        finally { this.busy = false; }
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
            ${this.loading ? html`<p role="status">Loading AppBlocks…</p>` : this.tab === "forms" ? renderForms(this) : this.tab === "connections" ? renderConnections(this) : this.tab === "setup" ? renderSetup(this) : this.tab === "definitions" ? renderDefinitions(this) : this.tab === "anti-spam" ? renderAntiSpam(this) : this.tab === "help" ? renderHelp(this) : this.tab === "business-rules" ? html`<appblocks-business-rules></appblocks-business-rules>` : ""}
        </umb-body-layout>`;
    }
}
customElements.define("appblocks-dashboard", AppBlocksDashboard);
