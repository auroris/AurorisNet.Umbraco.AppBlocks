import { UmbLitElement } from "@umbraco-cms/backoffice/lit-element";
import { UMB_AUTH_CONTEXT } from "@umbraco-cms/backoffice/auth";
import { appBlocksRequest } from "../api.js";
import { dashboardStyles } from "./styles.js";
import { html } from "@umbraco-cms/backoffice/external/lit";

// The browser's own list of IANA zones, offered as suggestions; the server decides what it accepts.
const zones = (() => { try { return Intl.supportedValuesOf("timeZone"); } catch { return []; } })();

export default class TimeZoneWorkspace extends UmbLitElement {
    static styles = dashboardStyles;
    static properties = { setting: { state: true }, busy: { state: true }, error: { state: true }, message: { state: true }, loading: { state: true } };

    constructor() {
        super();
        this.loading = true;
        this.consumeContext(UMB_AUTH_CONTEXT, auth => { if (auth) this.load(); });
    }

    async load() {
        this.loading = true; this.error = undefined;
        try { this.setting = await appBlocksRequest("time-zone"); }
        catch (error) { this.error = error.message; }
        finally { this.loading = false; }
    }

    async save(timeZone) {
        this.busy = true; this.error = undefined; this.message = undefined;
        try {
            this.setting = await appBlocksRequest("time-zone", { timeZone });
            this.message = this.setting.timeZone ? `The site's time zone is ${this.setting.timeZone}.` : "The site's time zone is cleared.";
        } catch (error) { this.error = error.message; }
        finally { this.busy = false; }
    }

    renderSetting() {
        const setting = this.setting ?? { timeZone: null, configured: false };
        const intro = html`<h2>Time zone</h2><p>The clock that date-and-time fields, date-time text, the Today button and documents use. Without one, each visitor's browser uses its own, and documents use the web server's.</p>`;
        if (setting.configured) return html`<uui-box class="panel">${intro}<p data-time-zone-configured>The time zone is <strong>${setting.timeZone}</strong>, set in the site's configuration (<code>AppBlocks:TimeZone</code>), so it cannot be changed here.</p></uui-box>`;
        return html`<uui-box class="panel">${intro}<form class="form" data-time-zone @submit=${event => { event.preventDefault(); this.save(new FormData(event.target).get("timeZone")); }}>
            <label for="time-zone">IANA time zone</label>
            <input id="time-zone" name="timeZone" list="time-zones" autocomplete="off" placeholder="America/Edmonton" .value=${setting.timeZone ?? ""}>
            <datalist id="time-zones">${zones.map(zone => html`<option value=${zone}></option>`)}</datalist>
            <p class="hint">Kept in App_Data/AppBlocks/site.json on this server. A site with several servers sets AppBlocks:TimeZone in its configuration instead.</p>
            <div class="actions"><button type="submit" class="primary" ?disabled=${this.busy}>Save</button>${setting.timeZone ? html`<button type="button" ?disabled=${this.busy} @click=${() => this.save(null)}>Clear</button>` : ""}</div>
        </form></uui-box>`;
    }

    render() {
        return html`<umb-body-layout>
            <div aria-live="polite">${this.error ? html`<div class="error" role="alert">${this.error}</div>` : ""}${this.message ? html`<div class="notice">${this.message}</div>` : ""}</div>
            ${this.loading ? html`<p role="status">Loading AppBlocks…</p>` : this.renderSetting()}
        </umb-body-layout>`;
    }
}
customElements.define("appblocks-time-zone-workspace", TimeZoneWorkspace);
