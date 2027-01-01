import { umbracoAssets as assets } from "../../../../tests/ui/umbraco-assets.mjs";
import { backofficeRoute } from "../../../../tests/ui/backoffice-harness.mjs";
import { before, after } from "node:test";
import { readFile } from "node:fs/promises";
import { existsSync } from "node:fs";
import { resolve } from "node:path";
import { chromium } from "@playwright/test";

import { catalog, columns } from "./builder-catalog.mjs";

let browser;
before(async () => {
    browser = await chromium.launch({ headless: true, ...(existsSync(chromium.executablePath()) ? {} : { executablePath: process.env.BROWSER_PATH || "C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe" }) });
});
after(async () => browser?.close());

export const connections = [
    { name: "AppBlocksDb", label: "AppBlocks database", databaseType: "SQLite", isDefault: true },
    { name: "Orders", label: "Orders", databaseType: "PostgreSQL", isDefault: false },
];
export const answer = (outcomes, more = {}) => ({ variables: [], outcomes, missing: false, unfiltered: null, cancelled: false, rolledBack: false, error: null, ...more });
export const outcome = more => ({ text: "SELECT 1", line: 1, results: [], affected: null, milliseconds: 12, error: null, errorLine: null, ...more });
export const grid = { columns: [{ name: "id", type: "INTEGER", number: true }, { name: "name", type: "TEXT", number: false }], rows: [["1", "Bolt"], ["2", null]], more: false };

/**
 * The workspace with Umbraco's own controls, against an in-memory management API. A text area stands in for Monaco.
 * @param tab the tab it opens on.
 */
export async function mount(run = () => answer([outcome({ results: [grid] })]), { tab = "SQL", ...options } = {}) {
    const page = await browser.newPage({ viewport: { width: 1300, height: 900 }, ...options });
    const errors = [], runs = [], cancelled = [];
    page.on("pageerror", error => errors.push(error.message));
    await page.route("**/*", async route => {
        if (await backofficeRoute(route, assets, "sql-token")) return;
        const url = new URL(route.request().url()), path = url.pathname;
        const js = body => route.fulfill({ contentType: "text/javascript", body });
        const json = body => route.fulfill({ contentType: "application/json", body: JSON.stringify(body) });
        if (path === "/sub/umbraco/section/settings") return route.fulfill({ contentType: "text/html", body: `<!doctype html><script type="importmap">{"imports":{
            "@umbraco-cms/backoffice/http-client":"/http-client.js", "@umbraco-cms/backoffice/external/lit":"/lit.js", "@umbraco-cms/backoffice/lit-element":"/umb.js",
            "@umbraco-cms/backoffice/auth":"/umb.js", "@umbraco-cms/backoffice/modal":"/umb.js", "@umbraco-cms/backoffice/components":"/uui.js",
            "@umbraco-cms/backoffice/code-editor":"/code-editor.js", "@umbraco-cms/backoffice/external/monaco-editor":"/umb.js"
        }}</script><style>:root { --uui-color-text:#1b264f; --uui-color-surface:#fff; --uui-color-border:#d8d7d9; --uui-color-focus:#3879ff; }</style><body style="margin:0;height:100vh"><script type="module">
            import View from "/sub/App_Plugins/AppBlocks/sql.js";
            document.body.append(new View());
        </script>` });
        if (path === "/lit.js") return js(await readFile(resolve(assets, "umbraco/backoffice/external/lit/index.js"), "utf8"));
        if (path === "/uui.js") return js(await readFile(resolve(assets, "umbraco/backoffice/external/uui/index.js"), "utf8") + `
            customElements.define("umb-body-layout", class extends HTMLElement {
                constructor() { super(); this.attachShadow({ mode: "open" }).innerHTML = "<div style='display:flex;flex-direction:column;height:100vh'><div style='height:60px'><slot name=header></slot></div><div style='flex:1;min-height:0'><slot></slot></div></div>"; }
            });`);
        if (path === "/code-editor.js") return js(`import { LitElement, html } from "/lit.js";
            window.markers = [];
            customElements.define("umb-code-editor", class extends LitElement {
                static properties = { code: {}, label: {} };
                get area() { return this.renderRoot.querySelector("textarea"); }
                get editor() {
                    const area = this.area, offset = ({ lineNumber, column }) => area.value.split("\\n").slice(0, lineNumber - 1).reduce((sum, line) => sum + line.length + 1, column - 1);
                    return { monacoEditor: {
                        getModel: () => ({ getValue: () => area.value, getOffsetAt: offset => offset, getLineCount: () => 99, getLineFirstNonWhitespaceColumn: () => 1, getLineMaxColumn: () => 9 }),
                        getSelection: () => ({ getStartPosition: () => area.selectionStart, getEndPosition: () => area.selectionEnd }),
                        revealLineInCenterIfOutsideViewport() {}, pushUndoStop() {}, getPosition: () => area.selectionStart,
                        setPosition: position => { window.position = position; area.setSelectionRange(offset(position), offset(position)); },
                        executeEdits: (source, [{ range, text }]) => {
                            const from = offset({ lineNumber: range.startLineNumber, column: range.startColumn }), to = offset({ lineNumber: range.endLineNumber, column: range.endColumn });
                            area.value = area.value.slice(0, from) + text + area.value.slice(to);
                            area.dispatchEvent(new Event("input", { bubbles: true, composed: true }));
                        }, focus: () => area.focus(),
                    } };
                }
                render() { return html\`<textarea aria-label=\${this.label} .value=\${this.code ?? ""} @input=\${event => { this.code = event.target.value; }}></textarea>\`; }
            });`);
        if (path === "/umb.js") return js(`import { LitElement } from "/lit.js";
            export class UmbLitElement extends LitElement { consumeContext(token, callback) { queueMicrotask(() => callback({})); } }
            export const UMB_AUTH_CONTEXT = "auth";
            export const umbConfirmModal = (host, data) => { window.question = data.headline; return window.agree ? Promise.resolve() : Promise.reject(); };
            export const monaco = { MarkerSeverity: { Error: 8 }, editor: { setModelMarkers: (model, owner, markers) => { window.markers = markers; } } };`);
        if (path.endsWith("/appblocks/connections")) return json(connections);
        if (path.endsWith("/appblocks/sql/catalog")) return json(catalog);
        if (path.endsWith("/appblocks/sql/columns")) return json(url.searchParams.getAll("table").map(columns));
        if (path.includes("/appblocks/sql/cancel/")) { cancelled.push(path.split("/").at(-1)); return route.fulfill({ status: 200, body: "" }); }
        if (path.endsWith("/appblocks/sql/run")) { const body = route.request().postDataJSON(); runs.push(body); return json(await run(body, runs.length)); }
        return route.fulfill({ status: 404, body: "" });
    });
    await page.goto("http://localhost/sub/umbraco/section/settings");
    await page.getByRole("button", { name: "Run" }).waitFor();
    const show = name => page.locator("uui-tab", { hasText: name }).click();
    await show(tab);
    return { page, errors, runs, cancelled, show, editor: page.getByRole("textbox", { name: "SQL" }) };
}
