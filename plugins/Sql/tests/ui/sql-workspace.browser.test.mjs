import { umbracoAssets as assets } from "../../../../tests/ui/umbraco-assets.mjs";
import { backofficeRoute } from "../../../../tests/ui/backoffice-harness.mjs";
import assert from "node:assert/strict";
import { test, before, after } from "node:test";
import { readFile } from "node:fs/promises";
import { existsSync } from "node:fs";
import { resolve } from "node:path";
import { chromium } from "@playwright/test";

let browser;
before(async () => {
    browser = await chromium.launch({ headless: true, ...(existsSync(chromium.executablePath()) ? {} : { executablePath: process.env.BROWSER_PATH || "C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe" }) });
});
after(async () => browser?.close());

const connections = [
    { name: "AppBlocksDb", label: "AppBlocks database", databaseType: "SQLite", isDefault: true },
    { name: "Orders", label: "Orders", databaseType: "PostgreSQL", isDefault: false },
];
const answer = (outcomes, more = {}) => ({ variables: [], outcomes, missing: false, unfiltered: null, cancelled: false, rolledBack: false, error: null, ...more });
const outcome = more => ({ text: "SELECT 1", line: 1, results: [], affected: null, milliseconds: 12, error: null, errorLine: null, ...more });
const grid = { columns: [{ name: "id", type: "INTEGER", number: true }, { name: "name", type: "TEXT", number: false }], rows: [["1", "Bolt"], ["2", null]], more: false };

/** The workspace with Umbraco's own controls, against an in-memory management API. A text area stands in for Monaco. */
async function mount(run) {
    const page = await browser.newPage();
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
        }}</script><body style="margin:0;height:100vh"><script type="module">
            import View from "/sub/App_Plugins/AppBlocks/sql.js";
            document.body.append(new View());
        </script>` });
        if (path === "/lit.js") return js(await readFile(resolve(assets, "umbraco/backoffice/external/lit/index.js"), "utf8"));
        if (path === "/uui.js") return js(await readFile(resolve(assets, "umbraco/backoffice/external/uui/index.js"), "utf8") + `
            customElements.define("umb-body-layout", class extends HTMLElement {
                constructor() { super(); this.attachShadow({ mode: "open" }).innerHTML = "<slot name=header></slot><slot></slot>"; }
            });`);
        if (path === "/code-editor.js") return js(`import { LitElement, html } from "/lit.js";
            window.markers = [];
            customElements.define("umb-code-editor", class extends LitElement {
                static properties = { code: {}, label: {} };
                get area() { return this.renderRoot.querySelector("textarea"); }
                get editor() {
                    const area = this.area;
                    return { monacoEditor: {
                        getModel: () => ({ getValue: () => area.value, getOffsetAt: offset => offset, getLineCount: () => 99, getLineFirstNonWhitespaceColumn: () => 1, getLineMaxColumn: () => 9 }),
                        getSelection: () => ({ getStartPosition: () => area.selectionStart, getEndPosition: () => area.selectionEnd }),
                        revealLineInCenterIfOutsideViewport() {}, setPosition: position => { window.position = position; }, focus: () => area.focus(),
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
        if (path.includes("/appblocks/sql/cancel/")) { cancelled.push(path.split("/").at(-1)); return route.fulfill({ status: 200, body: "" }); }
        if (path.endsWith("/appblocks/sql/run")) { const body = route.request().postDataJSON(); runs.push(body); return json(await run(body, runs.length)); }
        return route.fulfill({ status: 404, body: "" });
    });
    await page.goto("http://localhost/sub/umbraco/section/settings");
    await page.getByRole("button", { name: "Run" }).waitFor();
    return { page, errors, runs, cancelled, editor: page.getByRole("textbox", { name: "SQL" }) };
}

test("the selection runs on the chosen connection and its rows show below", async () => {
    const { page, errors, runs, editor } = await mount(() => answer([outcome({ results: [grid] })]));
    await editor.fill("SELECT 1; SELECT 2");
    await editor.evaluate(area => area.setSelectionRange(10, 18));
    await page.getByLabel("Connection").selectOption("Orders");
    await page.getByRole("spinbutton", { name: "Rows" }).fill("20");
    await editor.press("Control+Enter");
    await page.getByRole("cell", { name: "Bolt" }).waitFor();
    assert.equal(await editor.inputValue(), "SELECT 1; SELECT 2", "Ctrl+Enter adds no line");
    const { id, ...sent } = runs[0];
    assert.match(id, /^[0-9a-f-]{36}$/);
    assert.deepEqual(sent, { connection: "Orders", sql: "SELECT 1; SELECT 2", from: 10, to: 18, samples: {}, rows: 20, seconds: 30, trial: false, confirmed: false });
    assert.equal(await page.locator("td.null").textContent(), "NULL");
    await page.getByText("2 rows · 12 ms").waitFor();
    await page.reload();
    await editor.waitFor();
    assert.equal(await editor.inputValue(), "SELECT 1; SELECT 2", "The text survives a reload");
    assert.equal(await page.getByLabel("Connection").inputValue(), "Orders");
    assert.deepEqual(errors, []);
});

test("a parameter asks for a sample, and a blank one is NULL", async () => {
    const variables = [{ name: ":USER_NAME", value: "jsmith", automatic: true }, { name: ":PARAM.id", value: null, automatic: false }, { name: ":PARAM.other", value: null, automatic: false }];
    const { page, runs, editor } = await mount((body, times) => times === 1 ? answer([], { variables, missing: true }) : answer([outcome({ results: [grid] })], { variables }));
    await editor.fill("SELECT :USER_NAME, :PARAM.id, :PARAM.other");
    await page.getByRole("button", { name: "Run" }).click();
    const sample = page.getByRole("textbox", { name: ":PARAM.id" });
    await sample.fill("7");
    assert.equal(await page.getByRole("textbox", { name: ":USER_NAME" }).getAttribute("placeholder"), "jsmith");
    await sample.press("Control+Enter");
    await page.getByRole("cell", { name: "Bolt" }).waitFor();
    assert.deepEqual(runs[1].samples, { ":PARAM.id": "7", ":PARAM.other": null });
});

test("an update with no WHERE asks once and runs only on yes", async () => {
    const { page, runs, editor } = await mount(body => body.confirmed ? answer([outcome({ affected: 3 })]) : answer([], { unfiltered: ["UPDATE t SET a = 1"] }));
    await editor.fill("UPDATE t SET a = 1");
    await page.getByRole("button", { name: "Run" }).click();
    await page.waitForFunction(() => window.question === "Run without a WHERE?");
    assert.equal(runs.length, 1);
    await page.evaluate(() => { window.agree = true; });
    await page.getByRole("button", { name: "Run" }).click();
    await page.getByText("3 rows changed · 12 ms").waitFor();
    assert.deepEqual(runs.map(run => run.confirmed), [false, false, true]);
});

test("an error names its line, which is marked and can be opened", async () => {
    const { page, editor } = await mount(() => answer([outcome({ text: "INSERT 1", affected: 1 }), outcome({ line: 2, error: "no such column: b", errorLine: 3 })]));
    await editor.fill("a\nb\nc");
    await page.getByRole("button", { name: "Run" }).click();
    await page.getByText("no such column: b").waitFor();
    await page.getByText("1 row changed · 12 ms").waitFor();
    await page.waitForFunction(() => window.markers[0]?.startLineNumber === 3);
    await page.getByRole("button", { name: "Line 3" }).click();
    assert.deepEqual(await page.evaluate(() => window.position), { lineNumber: 3, column: 1 });
});

test("a trial says it was rolled back, and Cancel stops the run in progress", async () => {
    let finish;
    const { page, runs, cancelled, editor } = await mount((body, times) => times === 1 ? answer([outcome({ affected: 2 })], { rolledBack: true })
        : new Promise(done => { finish = () => done(answer([], { cancelled: true })); }));
    await editor.fill("DELETE FROM t");
    await page.getByText("Try it first").click();
    await page.getByRole("button", { name: "Run" }).click();
    await page.getByText("Rolled back").waitFor();
    assert.equal(runs[0].trial, true);
    await page.getByRole("button", { name: "Run" }).click();
    await page.getByRole("button", { name: "Cancel" }).click();
    await page.waitForTimeout(100);
    assert.deepEqual(cancelled, [runs[1].id]);
    finish();
    await page.getByText("Cancelled").waitFor();
    await page.getByRole("button", { name: "Run" }).waitFor();
});
