import { html } from "@umbraco-cms/backoffice/external/lit";

const tableStates = { ready: "In place", missing: "Not found", noAccess: "No read and write access" };

const featureStates = { ready: "Ready", automatic: "Created on first use", action: "Needs setup", unsupported: "Not supported here", unreachable: "Cannot connect", siteManaged: "Managed by the site" };

export function renderSetup(dashboard) {
        return html`<div class="setup"><p>AppBlocks stores feature data in its own tables and creates them on first use when the database account has permission. Otherwise, grant the permission or run the setup script below; both take effect immediately without a restart.</p>
            ${dashboard.setupLoading && !dashboard.setup.length ? html`<p role="status">Checking the databases…</p>` : dashboard.setup.map(feature => renderFeature(dashboard, feature))}</div>`;
    }

function renderFeature(dashboard, feature) {
        const needed = feature.state !== "ready" && feature.state !== "automatic";
        const remedies = feature.grantText || feature.hasScript ? html`<details ?open=${needed}><summary>${needed ? "How to set this up" : "Setting this up by hand"}</summary>
            ${feature.grantText ? html`<h3>Option 1: let AppBlocks create the tables</h3><p>${feature.grantText}</p>${feature.grantSql ? html`<pre tabindex="0"><code>${feature.grantSql}</code></pre>` : ""}` : ""}
            ${feature.hasScript ? html`<h3>Option 2: create the tables yourself</h3><p>Run this SQL script as a database owner. The site’s database account then needs only read and write access to these tables.</p>
                <div class="actions"><button ?disabled=${dashboard.busy} @click=${() => dashboard.showScript(feature)}>View script</button><button ?disabled=${dashboard.busy} @click=${() => dashboard.downloadScript(feature)}>Download script</button></div>
                ${dashboard.script?.alias === feature.alias ? html`<pre tabindex="0" aria-label="Script"><code>${dashboard.script.text}</code></pre>` : ""}` : ""}
            </details>` : "";
        return html`<uui-box class="panel" data-feature=${feature.alias}><div class="toolbar"><div><h2>${feature.title}</h2><p>${feature.summary}</p></div><span class="badge ${feature.state}">${featureStates[feature.state] ?? feature.state}</span></div>
            <dl class="setup-facts"><dt>Connection</dt><dd>${feature.connection}</dd><dt>Database type</dt><dd>${feature.databaseType}</dd></dl>
            ${feature.tables.length ? html`<div class="table"><table><thead><tr><th>Table</th><th>State</th></tr></thead><tbody>${feature.tables.map(table => html`<tr><td><strong>${table.name}</strong>${table.required ? "" : html`<small>Used only by the saved report administration page.</small>`}</td><td>${tableStates[table.state] ?? table.state}</td></tr>`)}</tbody></table></div>` : ""}
            <p>${feature.lost}</p>${remedies}</uui-box>`;
    }
