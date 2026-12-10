import { runtimeAsset } from "../../../../tests/ui/runtime-assets.mjs";
import { umbracoAssets } from "../../../../tests/ui/umbraco-assets.mjs";
import { backofficeRoute } from "../../../../tests/ui/backoffice-harness.mjs";
import assert from "node:assert/strict";
import { test, before, after } from "node:test";
import { readFile } from "node:fs/promises";
import { existsSync } from "node:fs";
import { resolve } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import { chromium } from "@playwright/test";

const root = fileURLToPath(new URL("../../../../", import.meta.url));
const reportsRoot = process.env.INTERACTIVE_REPORTS_ROOT || resolve(root, "../AurorisNet.InteractiveReports");
const { reportState, hydratedResult } = await import(pathToFileURL(resolve(reportsRoot, "tests/ui/report-state-fixture.js")));
let browser;
before(async () => {
    const edge = "C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe";
    browser = await chromium.launch({ headless: true, ...(existsSync(chromium.executablePath()) ? {} : { executablePath: process.env.BROWSER_PATH || edge }) });
});
after(async () => browser?.close());

const november = { from: "2026-11-01", to: "2026-11-30" };
const firstCutoff = "2026-11-20T12:00:00.000Z";
const schema = title => ({
    title, defaultState: reportState(), columns: [{ name: "ID", label: "ID", type: "number" }],
    parameters: [{ name: "period", type: "period", label: "Office dates", required: true, default: november, choices: null }],
    timeZone: "America/Edmonton", today: "2026-11-20",
    features: ["search", "download", "pagination"], limits: { defaultPageSize: 25, maxPageSize: 100, maxRows: 0 },
    capabilities: { aggregateFunctions: {}, expressionFunctions: [] },
});

/** A template as InteractiveReportBody.cshtml renders it. */
function template(id, report, title, { source = "", downloadOnly = false, apiBase = "/sub/api/reports" } = {}) {
    return `<section class="app-block-report" data-form-panels="panel"><template data-app-report data-state-key="${report}" data-report-id="${id}" data-parameter-source="${source}">
        <interactive-report id="${id}" report="${report}" report-title="${title}" api-base="${apiBase}" download-base="/sub/api/download"
            ${source ? `parameter-source="${source}"` : ""} ${downloadOnly ? "download-only" : ""}></interactive-report></template></section>`;
}

/**
 * A summary with the parameter bar, a report and a CSV button that follow it, the follower first in the document, over the real
 * reports.js and widget and a server that answers as told. The summary's first result waits until the test releases it.
 */
async function mount({ sourceApi = "/sub/api/reports", truncated = false, width = null } = {}) {
    const page = await browser.newPage({ viewport: { width: 1280, height: 900 }, acceptDownloads: true });
    const asked = [], queries = [], exports = [], errors = [];
    let release;
    const firstLoad = new Promise(done => { release = done; });
    page.on("pageerror", error => errors.push(error.message));
    await page.route("**/*", async route => {
        const url = new URL(route.request().url());
        const path = url.pathname;
        const json = value => route.fulfill({ contentType: "application/json", body: JSON.stringify(value) });
        // With a width, each report sits in its own column of that width, as the narrowest grid span places it.
        const column = html => width ? `<div class="column" style="width:${width}px;margin-bottom:16px">${html}</div>` : html;
        if (path === "/sub/reporting") return route.fulfill({ contentType: "text/html", body: `<!doctype html><html><head>
            <link rel="stylesheet" href="/sub/App_Plugins/ApplicationBlocks/report.css"></head><body>
            ${column(template("app-report-follower", "follower", "Cases by service", { source: "app-report-summary" }))}
            ${column(template("app-report-summary", "summary", "Summary", { apiBase: sourceApi }))}
            ${column(template("app-report-csv", "csv", "Cases CSV", { source: "app-report-summary", downloadOnly: true }))}
            <dialog id="panel"></dialog>
            <script type="module" src="/sub/App_Plugins/ApplicationBlocks/reports.js"></script></body></html>` });
        const asset = await runtimeAsset(path);
        if (asset) return route.fulfill(asset);
        asked.push(path);
        if (path === "/sub/api/reports/ui/ir.js") return route.fulfill({ contentType: "text/javascript", body: await readFile(resolve(reportsRoot, "src/InteractiveReport.Client.Json/Ui/dist/ir.js"), "utf8") });
        const [, family, action] = /\/sub\/api\/(?:reports|download)\/(\w+)\/(\w+)$/.exec(path) ?? [];
        if (action === "schema") return json(schema({ summary: "Summary", follower: "Cases by service", csv: "Cases CSV" }[family]));
        if (action === "default" && family === "summary") {
            await firstLoad;
            return json({ summary: null, result: hydratedResult({ ...reportState(), parameters: { period: november }, asOf: firstCutoff }) });
        }
        if (action === "query") {
            const document = JSON.parse(route.request().postData());
            queries.push({ family, document });
            return json(hydratedResult({ ...document, asOf: document.asOf ?? "2026-11-21T08:00:00.000Z" }));
        }
        if (action === "csv") {
            exports.push({ family, document: JSON.parse(route.request().postData()) });
            return route.fulfill({ contentType: "text/csv", body: "ID\r\n1\r\n",
                headers: { "Content-Disposition": 'attachment; filename="Cases CSV.csv"', ...(truncated ? { "X-IR-Truncated": "true" } : {}) } });
        }
        if (path.endsWith("/whoami")) return json({ identity: "reader" });
        if (/\/sub\/api\/reports\/\w+$/.test(path)) return json([]);
        return route.fulfill({ status: 404, contentType: "application/json", body: "{}" });
    });
    await page.goto("http://app.test/sub/reporting");
    return { page, asked, queries, exports, errors, release };
}

const csvButton = page => page.locator("#app-report-csv").getByRole("button", { name: "Cases CSV" });
const until = async (predicate, message) => {
    for (let i = 0; i < 200 && !predicate(); i++) await new Promise(done => setTimeout(done, 25));
    assert.ok(predicate(), message);
};

test("a follower placed first, a summary and a CSV button share the summary's parameters and cutoff", async () => {
    const { page, queries, exports, errors, release, asked } = await mount();
    try {
        // Every report reaches the document, the follower without a "source missing" banner, and the button waits for the summary's result.
        await page.waitForFunction(() => !document.querySelector("template[data-app-report]") && document.querySelectorAll("interactive-report").length === 3);
        assert.deepEqual(await page.locator("interactive-report").evaluateAll(reports => reports.map(report => report.id)), ["app-report-follower", "app-report-summary", "app-report-csv"]);
        await csvButton(page).waitFor();
        assert.ok(await csvButton(page).isDisabled());
        assert.equal(queries.length, 0);
        release();
        await until(() => queries.some(q => q.family === "follower"), "the follower ran with the summary's values");
        const followed = queries.find(q => q.family === "follower").document;
        assert.deepEqual(followed.parameters.period, november);
        assert.equal(followed.asOf, firstCutoff);
        assert.equal(await page.locator("#app-report-follower").getByText(/was not found/).count(), 0);
        await page.waitForFunction(() => !document.getElementById("app-report-csv").shadowRoot.querySelector("button").disabled);
        const download = page.waitForEvent("download");
        await csvButton(page).click();
        assert.equal((await download).suggestedFilename(), "Cases CSV.csv");
        assert.deepEqual(exports[0].document.parameters.period, november);
        assert.equal(exports[0].document.asOf, firstCutoff);
        // A CSV button prints nothing, so it never asks what printing offers.
        assert.ok(!asked.some(path => path.startsWith("/sub/api/reports/csv/print")), asked.join(" "));

        // Apply runs the summary, and the follower follows with the new values.
        const bar = page.locator("#app-report-summary");
        await bar.getByLabel("From").fill("2026-10-01");
        await bar.getByLabel("To").fill("2026-10-31");
        await bar.getByRole("button", { name: "Apply" }).click();
        await until(() => queries.some(q => q.family === "follower" && q.document.parameters.period.from === "2026-10-01"), "the follower ran with the applied period");
        assert.ok(queries.some(q => q.family === "summary" && q.document.parameters.period.from === "2026-10-01"));
        assert.ok(!queries.some(q => q.family === "csv"));
        assert.deepEqual(errors, []);
    } finally { await page.close(); }
});

test("a CSV button saves no file from a result cut at the row limit", async () => {
    const { page, release } = await mount({ truncated: true });
    try {
        release();
        await page.waitForFunction(() => !document.getElementById("app-report-csv")?.shadowRoot?.querySelector("button")?.disabled);
        let saved = false;
        page.on("download", () => { saved = true; });
        await csvButton(page).click();
        await page.locator("#app-report-csv").getByText("The file was cut at the row limit.").waitFor();
        assert.equal(saved, false);
    } finally { await page.close(); }
});

test("a summary whose widget fails to load still lets its follower mount, which shows the widget's banner", async () => {
    const { page, release } = await mount({ sourceApi: "/broken/api/reports" });
    try {
        release();
        // The summary's template stays, and the follower is not left waiting for it.
        await page.locator("#app-report-follower").getByText("Report parameter source “app-report-summary” was not found.").waitFor();
        assert.equal(await page.locator("template[data-report-id=app-report-summary]").count(), 1);
    } finally { await page.close(); }
});

test("after a panel form saves, and after returning from a form page, the summary runs with a fresh cutoff and the same parameters", async () => {
    const { page, queries, release } = await mount();
    try {
        release();
        await until(() => queries.some(q => q.family === "follower"), "the page loaded");
        // A form panel the page would mount; this one only answers the report.
        await page.evaluate(() => {
            document.getElementById("panel").toggleAttribute("data-app-form-panel", true);
            document.getElementById("panel").addEventListener("app-form:open", event => { event.preventDefault(); window.afterSave = event.detail.afterSave; });
            document.getElementById("app-report-summary").dispatchEvent(new CustomEvent("ir-edit", { detail: { url: "#panel" }, cancelable: true }));
        });
        const before = queries.length;
        await page.evaluate(() => window.afterSave());
        await until(() => queries.slice(before).some(q => q.family === "summary"), "the summary ran again");
        const refreshed = queries.slice(before).find(q => q.family === "summary").document;
        assert.deepEqual(refreshed.parameters.period, november);
        assert.equal(refreshed.asOf, undefined);

        // Leaving for a form page keeps the parameters, not the cutoff, for the return.
        await page.evaluate(() => document.getElementById("app-report-summary").dispatchEvent(new CustomEvent("ir-edit", { detail: { url: "/sub/form?id=1" }, cancelable: true })));
        const stored = JSON.parse(await page.evaluate(() => sessionStorage.getItem("app-report:summary")));
        assert.deepEqual(stored.parameters.period, november);
        assert.equal(stored.asOf, undefined);
        const returned = queries.length;
        await page.reload();
        await until(() => queries.slice(returned).some(q => q.family === "summary"), "the summary ran on return");
        const restored = queries.slice(returned).find(q => q.family === "summary").document;
        assert.deepEqual(restored.parameters.period, november);
        assert.equal(restored.asOf, undefined);
    } finally { await page.close(); }
});

/** The block's starting-view editor, with the block's and the page's values as Umbraco's contexts would give them. */
async function editor({ block, documentBlocks }) {
    const page = await browser.newPage();
    const previews = [], errors = [];
    page.on("pageerror", error => errors.push(error.message));
    await page.route("**/*", async route => {
        if (await backofficeRoute(route, umbracoAssets, "editor-token")) return;
        const path = new URL(route.request().url()).pathname;
        const js = body => route.fulfill({ contentType: "text/javascript", body });
        if (path === "/sub/editor") return route.fulfill({ contentType: "text/html", body: `<script type="importmap">{"imports":{
            "@umbraco-cms/backoffice/http-client":"/http-client.js", "@umbraco-cms/backoffice/repository":"/repository.js",
            "@umbraco-cms/backoffice/lit-element":"/umb.js", "@umbraco-cms/backoffice/external/lit":"/lit.js", "@umbraco-cms/backoffice/event":"/umb.js",
            "@umbraco-cms/backoffice/auth":"/umb.js", "@umbraco-cms/backoffice/property":"/umb.js", "@umbraco-cms/backoffice/document":"/umb.js",
            "@umbraco-cms/backoffice/block":"/umb.js", "@umbraco-cms/backoffice/modal":"/umb.js"
        }}</script><script>
            const observable = value => ({ subscribe: callback => callback(value) });
            const block = ${JSON.stringify(block)};
            window.contexts = {
                auth: { isAuthorized: observable(true) },
                dataset: { propertyValueByAlias: async alias => observable(block[alias]) },
                document: { data: observable({ values: [{ alias: "content", value: { contentData: ${JSON.stringify(documentBlocks)} } }] }) },
                blocks: { contents: observable([]) },
            };
        </script><script type="module">
            import "/sub/App_Plugins/ApplicationBlocks/report-state.js";
            const editor = document.createElement("app-report-state");
            editor.value = "";
            document.body.append(editor);
            window.editor = editor;
        </script>` });
        if (path === "/lit.js") return js(await readFile(resolve(umbracoAssets, "umbraco/backoffice/external/lit/index.js"), "utf8"));
        if (path === "/umb.js") return js(`import { LitElement } from "/lit.js";
            export class UmbLitElement extends LitElement {
                consumeContext(token, callback) { queueMicrotask(() => callback(window.contexts[token])); }
                observe(source, callback) { source?.subscribe(callback); }
                async getContext(token) { return window.contexts[token]; }
            }
            export const UMB_AUTH_CONTEXT = "auth", UMB_PROPERTY_DATASET_CONTEXT = "dataset", UMB_DOCUMENT_WORKSPACE_CONTEXT = "document",
                UMB_BLOCK_MANAGER_CONTEXT = "blocks", UMB_MODAL_CONTEXT = "modal";
            export class UmbChangeEvent extends Event { constructor() { super("change", { bubbles: true }); } }`);
        if (path.endsWith("/application-blocks/catalogue")) return route.fulfill({ contentType: "application/json", body: JSON.stringify({ canPreview: true }) });
        if (path.endsWith("/appblocks/report-preview")) {
            previews.push(JSON.parse(route.request().postData()));
            return route.fulfill({ status: 422, contentType: "application/problem+json", body: JSON.stringify({ title: "Not now", detail: "Not now" }) });
        }
        return route.fulfill({ status: 404, body: "" });
    });
    await page.goto("http://app.test/sub/editor");
    await page.waitForFunction(() => window.editor?.shadowRoot?.querySelector("button"));
    return { page, previews, errors };
}

test("the starting view's preview declares the parameters of the report it follows, and Use this view drops parameter values and the cutoff", async () => {
    const parameters = { layout: { "Umbraco.BlockList": [{ contentKey: "p1" }] }, contentData: [{ key: "p1", values: [{ alias: "name", value: "period" }, { alias: "type", value: "Period" }] }] };
    const { page, previews, errors } = await editor({
        block: { dataSource: "cases", parameterSource: "summary-key" },
        documentBlocks: [{ key: "summary-key", values: [{ alias: "heading", value: "Summary" }, { alias: "parameters", value: parameters }] }],
    });
    try {
        await page.getByRole("button", { name: "Configure view" }).click();
        await until(() => previews.length === 1, "the preview was asked for");
        assert.deepEqual(previews[0], { dataSource: "cases", parameters: JSON.stringify(parameters) });

        const value = await page.evaluate(() => {
            const report = document.createElement("interactive-report");
            report.getReportDocument = () => ({ activeTable: "base", tables: { base: { from: "definition", composables: [], schema: [{ name: "ID" }] } },
                page: { index: 3, size: 25 }, parameters: { period: { from: "2026-11-01", to: "2026-11-30" } }, asOf: "2026-11-20T12:00:00Z" });
            window.editor.shadowRoot.querySelector(".preview").replaceChildren(report);
            window.editor.capture();
            return JSON.parse(window.editor.value);
        });
        assert.equal(value.parameters, undefined);
        assert.equal(value.asOf, undefined);
        assert.equal(value.tables.base.schema, undefined);
        assert.equal(value.page.index, 1);
        assert.deepEqual(errors, []);
    } finally { await page.close(); }
});

test("at the narrowest grid span a report, its parameter bar and a CSV button stay inside their column", async () => {
    // A span of 4 of 12 in a Forms container about 1000 pixels wide.
    const width = 300;
    const { page, release, errors } = await mount({ width });
    try {
        release();
        await page.waitForFunction(() => !document.getElementById("app-report-csv")?.shadowRoot?.querySelector("button")?.disabled);
        await page.locator("#app-report-summary").getByRole("button", { name: "Apply" }).waitFor();
        if (process.env.REPORT_SCREENSHOT) await page.screenshot({ path: process.env.REPORT_SCREENSHOT, fullPage: true });
        // Nothing the reader needs reaches past its column: the parameter bar's fields and buttons, the toolbar and the CSV button.
        // A table wider than the column scrolls inside its own box.
        const overflow = await page.evaluate(() => [...document.querySelectorAll(".column")].flatMap(column => {
            const right = column.getBoundingClientRect().right + 1;
            const report = column.querySelector("interactive-report");
            const controls = [...report.shadowRoot.querySelectorAll("input, select, button, label")]
                .filter(control => control.getClientRects().length > 0 && !control.closest("table, [role=grid]"));
            return controls.filter(control => control.getBoundingClientRect().right > right)
                .map(control => `${report.id}: ${control.tagName} ${control.textContent?.trim() || control.getAttribute("aria-label") || ""} ends at ${Math.round(control.getBoundingClientRect().right)} > ${Math.round(right)}`);
        }));
        assert.deepEqual(overflow, []);
        assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), "the page does not scroll sideways");
        const button = await csvButton(page).boundingBox();
        assert.ok(button.width <= width && button.height < 80, JSON.stringify(button));
        assert.deepEqual(errors, []);
    } finally { await page.close(); }
});
