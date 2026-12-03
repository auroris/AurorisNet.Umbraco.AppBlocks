import { UmbLitElement } from "@umbraco-cms/backoffice/lit-element";
import { UMB_AUTH_CONTEXT } from "@umbraco-cms/backoffice/auth";
import { appBlocksRequest } from "../api.js";
import { dashboardStyles } from "./styles.js";
import { html } from "@umbraco-cms/backoffice/external/lit";

const secretStates = { none: "Not set", configuration: "Set in site configuration", saved: "Set here, encrypted", unreadable: "Saved, but cannot be read" };

export function renderAntiSpam(dashboard) {
        const editing = dashboard.antiSpam.find(service => service.alias === dashboard.antiSpamEditing);
        if (editing) return html`<uui-box class="panel"><h2>${editing.name} keys</h2><form class="form" data-anti-spam-keys @submit=${event => { event.preventDefault(); dashboard.saveAntiSpam(editing, Object.fromEntries(new FormData(event.target).entries())); }}>
            ${editing.siteKeyManaged ? html`<p>The site key is set in the site's configuration.</p>` : html`<label for="anti-spam-site-key">Site key</label><input id="anti-spam-site-key" name="siteKey" maxlength="256" pattern="[A-Za-z0-9_.:\\-]*" autocomplete="off" .value=${editing.siteKey ?? ""}><p class="hint">Public. Used by any Anti-spam block that leaves its own empty.</p>`}
            ${editing.secret === "configuration" ? html`<p>The secret key is set in the site's configuration.</p>` : html`<label for="anti-spam-secret">Secret key</label><input id="anti-spam-secret" name="secretKey" type="password" autocomplete="new-password" maxlength="1024" placeholder=${editing.secret === "none" ? "Enter the secret key" : "Leave blank to keep the saved secret key"}><p class="hint">Stored encrypted for this installation. Excluded from content exports. It is never shown again.</p>`}
            <div class="actions"><button type="submit" class="primary" ?disabled=${dashboard.busy}>Save keys</button>${editing.secret === "saved" || editing.secret === "unreadable" ? html`<button type="button" ?disabled=${dashboard.busy} @click=${() => dashboard.saveAntiSpam(editing, { removeSecret: true })}>Remove the saved secret key</button>` : ""}<button type="button" ?disabled=${dashboard.busy} @click=${() => dashboard.antiSpamEditing = undefined}>Cancel</button></div></form></uui-box>`;
        return html`<uui-box class="panel"><div class="toolbar"><div><h2>Anti-spam</h2><p>The keys behind the Anti-spam block, which editors place inside a form. A form using a service with no secret key refuses every submission. The honeypot needs no keys.</p></div></div>
            <div class="table"><table><thead><tr><th>Service</th><th>Site key</th><th>Secret key</th><th>Status</th><th></th></tr></thead><tbody>${dashboard.antiSpam.map(service => html`<tr data-service=${service.alias}><td><strong>${service.name}</strong></td><td>${service.siteKey ?? "On each block"}</td><td>${secretStates[service.secret] ?? service.secret}</td><td>${service.problem ? html`<span class="badge action">Refusing submissions</span><small role="alert">${service.problem}</small>` : service.secret === "configuration" || service.secret === "saved" ? html`<span class="badge ready">No problems seen</span>` : html`<span class="badge">Not set up</span>`}</td><td>${service.secret === "configuration" && service.siteKeyManaged ? "" : html`<button @click=${() => { dashboard.antiSpamEditing = service.alias; dashboard.message = undefined; dashboard.error = undefined; }}>Set keys</button>`}</td></tr>`)}</tbody></table></div>
            <p>A problem clears itself once the service answers again. These services load third-party scripts in the visitor's browser and may need cookie consent on some sites; consent handling stays with the site. This is not a rate limit: see the business rules.</p></uui-box>`;
    }

export default class AntiSpamWorkspace extends UmbLitElement {
    static styles = dashboardStyles;
    static properties = {
        antiSpam: { state: true }, antiSpamEditing: { state: true }, busy: { state: true },
        error: { state: true }, message: { state: true }, loading: { state: true },
    };

    constructor() {
        super();
        this.antiSpam = [];
        this.loading = true;
        this.consumeContext(UMB_AUTH_CONTEXT, auth => { if (auth) this.loadAntiSpam(); });
    }

    async loadAntiSpam() {
        this.loading = true; this.error = undefined;
        try { this.antiSpam = await appBlocksRequest("anti-spam"); }
        catch (error) { this.error = error.message; }
        finally { this.loading = false; }
    }
    async saveAntiSpam(service, changes) {
        this.busy = true; this.error = undefined; this.message = undefined;
        try {
            this.antiSpam = await appBlocksRequest("anti-spam", { service: service.alias, ...changes });
            this.antiSpamEditing = undefined; this.message = `${service.name} keys saved.`;
        } catch (error) { this.error = error.message; }
        finally { this.busy = false; }
    }
    render() {
        return html`<umb-body-layout>
            <div class="intro"><p>Forms and reports, connected to your data.</p><uui-button look="secondary" label="Refresh" ?disabled=${this.loading} @click=${this.loadAntiSpam}><umb-icon name="icon-refresh" aria-hidden="true"></umb-icon> Refresh</uui-button></div>
            <div aria-live="polite">${this.error ? html`<div class="error" role="alert">${this.error}</div>` : ""}${this.message ? html`<div class="notice">${this.message}</div>` : ""}</div>
            ${this.loading ? html`<p role="status">Loading AppBlocks…</p>` : renderAntiSpam(this)}
        </umb-body-layout>`;
    }
}
customElements.define("appblocks-anti-spam-workspace", AntiSpamWorkspace);
