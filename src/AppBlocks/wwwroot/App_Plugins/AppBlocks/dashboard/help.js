import { html } from "@umbraco-cms/backoffice/external/lit";
import { umbExtensionsRegistry } from "@umbraco-cms/backoffice/extension-registry";
import { backofficePath } from "../api.js";

export function renderHelp(dashboard) {
    const hasCode = umbExtensionsRegistry.isRegistered("AppBlocks.Code.Workspace");
    const steps = [
        ["Connect your database", html`Verify or add your application database in <a href=${dashboard.viewUrl("connections")}>Connections</a>, and check companion plugin tables in <a href=${dashboard.viewUrl("setup")}>Database setup</a>.`],
        ["Choose a source", html`For SQL, publish a SQL data source backed by a table, <code>SELECT</code> query or registered procedure. For C#, implement <code>IFormResource</code> or derive from <code>FormResource&lt;TCreate, TUpdate&gt;</code>.${hasCode ? html` On a development site, open <a href=${`${backofficePath}/section/settings/workspace/appblocks-code`}>Settings → AppBlocks → Procedures &amp; C#</a> to author procedures or generate a form class or backing class from a table with the Class wizard.` : ""}`],
        ["Build the form", "Allow Forms container in your site's Block Grid or Block List. Add one to a page, add a Form, and select the data source or C# class in the Form Interface. Add its fields and Form actions."],
        ["Set access and publish", "Set access and allowed operations on the SQL data source or procedure, or check permissions in C# policies and resource operations. Umbraco Member Public Access also applies to the page."],
    ];
    return html`<uui-box class="panel"><p class="eyebrow">Getting started</p><h2>Choose what the form edits</h2><p>A form can bind to a published SQL data source or a registered C# form class. Its fields appear in the editor's field pickers.</p><div class="steps">
        ${steps.map(([title, body], index) => html`<article><span class="step">${index + 1}</span><div><h3>${title}</h3><p>${body}</p></div></article>`)}</div><div class="actions"><a href=${dashboard.viewUrl("business-rules")}>Read business rules</a></div></uui-box>`;
}
