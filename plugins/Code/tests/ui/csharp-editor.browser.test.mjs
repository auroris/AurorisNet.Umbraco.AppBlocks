import { umbracoAssets } from "../../../../tests/ui/umbraco-assets.mjs";
import { backofficeRoute } from "../../../../tests/ui/backoffice-harness.mjs";
import assert from "node:assert/strict";
import { test, before, after } from "node:test";
import { readFile } from "node:fs/promises";
import { existsSync } from "node:fs";
import { resolve } from "node:path";
import { fileURLToPath } from "node:url";

const root = fileURLToPath(new URL("../../../../", import.meta.url));
import { chromium } from "@playwright/test";
const assets = umbracoAssets;
let browser;
before(async () => {
    browser = await chromium.launch({ headless: true, ...(existsSync(chromium.executablePath()) ? {} : { executablePath: process.env.BROWSER_PATH || "C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe" }) });
});
after(async () => browser?.close());

const generated = "// A backing class, made by the AppBlocks C# wizard.\nnamespace SiteCode;\n\npublic sealed class OrdersRules : IDataSourceHandler\n{\n    public string Alias => \"orders.rules\";\n}\n";

/** The four-tab Procedures & C# workspace and a backing-class picker on one page, against an in-memory management API. */
async function mount({ view = "", canEdit = true, files = [], extraEntries = [], failedDeployment, procedureState = {}, importable = [],
    replacement = false,
    usages = [{ key: "12345678-1234-1234-1234-123456789012", name: "Orders source", operation: "read", direct: true, trashed: false, versionId: 42, publishedVersionId: 40 }],
    testResponse = { status: 200, rows: [] } } = {}) {
    const page = await browser.newPage();
    const errors = [], requests = [];
    const contents = new Map(files);
    const procedures = {
        revision: "r1", entries: [], connections: [{ name: "Business", provider: "sqlServer", label: "Business" }],
        groups: ["Buyers"], canCompile: canEdit, readOnly: !canEdit, basePath: "/api/data", ...procedureState
    };
    let saves = 0;
    const state = {
        canEdit, package: "Microsoft.CodeAnalysis.CSharp", folder: "AppBlocks/Code",
        procedures: procedures.entries.map(e => ({ name: e.definition.name, location: e.definition.location, codePath: e.definition.codePath })),
        entries: [...extraEntries, ...files.map(([path]) => ({ path, isFolder: false, size: 10, modified: "2026-11-02T10:00:00Z" }))],
        compile: { succeeded: true, attempted: null, generation: 0, compiled: null, diagnostics: [], classes: [] },
    };
    page.on("pageerror", error => errors.push(error.message));
    await page.route("**/*", async route => {
        if (await backofficeRoute(route, assets, "code-token")) return;
        const url = new URL(route.request().url());
        const path = url.pathname;
        const js = body => route.fulfill({ contentType: "text/javascript", body });
        const json = (body, status = 200) => route.fulfill({ status, contentType: "application/json", body: JSON.stringify(body) });
        if (path === "/sub/section") return route.fulfill({ contentType: "text/html", body: `<script type="importmap">{"imports":{ "@umbraco-cms/backoffice/http-client":"/http-client.js", "@umbraco-cms/backoffice/repository":"/repository.js",
            "@umbraco-cms/backoffice/lit-element":"/umb.js", "@umbraco-cms/backoffice/external/lit":"/lit.js", "@umbraco-cms/backoffice/event":"/umb.js", "@umbraco-cms/backoffice/auth":"/umb.js",
            "@umbraco-cms/backoffice/components":"/empty.js", "@umbraco-cms/backoffice/code-editor":"/code-editor.js"
        }}</script><div data-workspace-outlet></div><script type="module" src="/workspace-harness.js?workspace=AppBlocks.Code.Workspace"></script><script type="module">
            import "/sub/App_Plugins/ApplicationBlocks/backing-class-picker.js";
            window.picker = () => document.body.appendChild(document.createElement("appblocks-backing-class-picker"));
            window.picker();
        </script>` });
        if (path === "/lit.js") return js(await readFile(resolve(assets, "umbraco/backoffice/external/lit/index.js"), "utf8"));
        if (path === "/empty.js") return js("");
        // Monaco stands in as a labelled text area: the section only sets and reads its code.
        if (path === "/code-editor.js") return js(`import { LitElement, html } from "/lit.js";
            customElements.define("umb-code-editor", class extends LitElement {
                static properties = { code: {}, language: {}, label: {}, readonly: { type: Boolean } };
                render() { return html\`<textarea aria-label=\${this.label} data-language=\${this.language} .value=\${this.code ?? ""} ?readonly=\${this.readonly}
                    @input=\${event => { this.code = event.target.value; }}></textarea>\`; }
            });`);
        if (path === "/umb.js") return js(`import { LitElement } from "/lit.js";
            const auth = { isAuthorized: { subscribe(callback) { callback(true); } } };
            export class UmbLitElement extends LitElement { consumeContext(token, callback) { queueMicrotask(() => callback(auth)); } }
            export const UMB_AUTH_CONTEXT = "auth";
            export class UmbChangeEvent extends Event { constructor() { super("change", { bubbles: true }); } }`);
        if (path.includes("/App_Plugins/")) return js(await readFile(resolve(root, "src/AppBlocks/wwwroot", path.slice("/sub/".length)), "utf8"));
        const body = route.request().postData();
        requests.push({ path: path + url.search, method: route.request().method(), body: body ? JSON.parse(body) : undefined, authorization: route.request().headers().authorization });
        const api = path.replace("/sub/umbraco/management/api/v1/", "");
        if (api === "application-blocks/catalogue") return json({ formClasses: [], lists: [], resources: [],
            dataSourceHandlers: [{ alias: "site.rules" }, ...state.compile.classes.filter(c => c.extensionPoint === "IDataSourceHandler").map(c => ({ alias: c.alias }))] });
        if (api === "appblocks/code") return json(state);
        if (api === "appblocks/procedures") return json(procedures);
        if (api === "appblocks/procedures/limit") return json({ limit: 30 });
        if (api === "appblocks/procedures/import" && route.request().method() === "GET") return json(importable);
        if (api === "appblocks/procedures/import") {
            const change = JSON.parse(body);
            procedures.entries = [{ definition: change.definition, state: "Ready", revision: "imported-r1" }];
            return json(procedures);
        }
        if (api === "appblocks/procedures/usages") return json(usages);
        if (api === "appblocks/procedures/rename") {
            const change = JSON.parse(body);
            procedures.entries = procedures.entries.map(e => e.definition.name === change.name
                ? { ...e, definition: { ...e.definition, name: change.newName } } : e);
            return json(procedures);
        }
        if (api === "appblocks/procedures/delete") { procedures.entries = []; return json(procedures); }
        if (api === "appblocks/procedures/deploy-all") return json({ ...procedures, outcomes: ["Deployed Orders"] });
        if (api === "appblocks/procedures/test") return json(testResponse);
        if (api === "appblocks/procedures/save" || api === "appblocks/procedures/register" || api === "appblocks/procedures/overwrite") {
            const change = JSON.parse(body);
            if (replacement && !change.replacementToken) return json({ replacementPreview: {
                token: "preview-token", currentIdentity: "public.orders(integer)", proposedIdentity: "public.orders(text)"
            } });
            if (failedDeployment && saves++ === 0) {
                procedures.revision = "r2";
                procedures.entries = failedDeployment === "unrelated"
                    ? [{ definition: { name: "Other", location: "Database" }, state: "Ready" }]
                    : [{ definition: { ...change.definition, pendingSource: change.code }, state: "NotDeployed",
                        ...(failedDeployment === "collision" ? { revision: "live-revision", observedTarget: { name: "Orders", location: "Database", objectName: "Orders",
                            schema: "sales", connection: "Business", objectKind: "FUNCTION", catalogSha256: "live" } } : {}) }];
                return json({ detail: "Database deployment failed." }, 422);
            }
            procedures.revision = "r3";
            procedures.entries = [{ definition: change.definition, state: "Ready" }];
            state.procedures = procedures.entries.map(e => ({ name: e.definition.name, location: e.definition.location, codePath: e.definition.codePath }));
            return json(procedures);
        }
        if (api === "appblocks/procedures/source") return json({
            code: "public class Orders {}", revision: procedures.revision, sourceSha256: "hash"
        });
        if (api === "appblocks/connections") return json([{ name: "Business", label: "Business", provider: "sqlServer" }]);
        if (api === "appblocks/tables") return json([{ name: "sales.Orders", value: '"sales"."Orders"' }]);
        if (api === "appblocks/code/wizard/groups") return json({ memberGroups: ["Buyers", "Crew"], userGroups: [{ alias: "editor", name: "Editors" }, { alias: "writer", name: "Writers" }] });
        if (api === "appblocks/code/wizard/suggest") return json(url.searchParams.get("recipe") === "backingClass" ? { className: "OrdersRules", alias: "orders.rules" } : { className: "OrdersForm", alias: "orders" });
        if (api === "appblocks/code/wizard/data-sources") return json([{ alias: "orders", name: "Orders", handler: null, fields: [] }]);
        if (api === "appblocks/code/wizard/preview") return json({ path: "Orders/OrdersRules.cs", content: generated });
        if (api === "appblocks/code/folder") {
            const created = JSON.parse(body);
            state.entries.push({ path: created.path, isFolder: true, size: 0, modified: "2026-11-02T10:00:00Z" });
            return json(state);
        }
        if (api === "appblocks/code/rename") {
            const { from, to } = JSON.parse(body);
            contents.set(to, contents.get(from) ?? "");
            contents.delete(from);
            state.entries = state.entries.map(e => e.path === from ? { ...e, path: to } : e);
            return json(state);
        }
        if (api === "appblocks/code/file" && route.request().method() === "GET") return json({ path: url.searchParams.get("path"), content: contents.get(url.searchParams.get("path")), sourceSha256: "file-hash" });
        if (api === "appblocks/code/file/new") {
            const created = JSON.parse(body);
            contents.set(created.path, created.content);
            state.entries = [{ path: "Orders", isFolder: true, size: 0, modified: "2026-11-02T10:00:00Z" }, { path: created.path, isFolder: false, size: created.content.length, modified: "2026-11-02T10:00:00Z" }];
            state.compile = { succeeded: true, attempted: "2026-11-02T10:00:00Z", generation: 1, compiled: "2026-11-02T10:00:01Z",
                diagnostics: [{ severity: "warning", id: "CS0168", message: "The variable 'unused' is declared but never used", file: created.path, line: 12, column: 13, isError: false }],
                classes: [{ type: "SiteCode.OrdersRules", extensionPoint: "IDataSourceHandler", alias: "orders.rules", file: created.path, line: 4 }] };
            return json(state);
        }
        return json({ detail: "Not found" }, 404);
    });
    await page.goto("http://app.test/sub/section" + (view ? `?view=${view}` : ""));
    await page.waitForFunction(() => {
        const host = document.querySelector("appblocks-code");
        return host?.ready && (host.tab === "procedures"
            ? !!host.shadowRoot?.querySelector("appblocks-procedures")?.state
            : host.loading === false);
    });
    return { page, errors, requests };
}

test("four workspace tabs separate Procedures, C# classes, Class wizard and Compilation with smooth cross-tab handoffs", async () => {
    const { page, errors, requests } = await mount();
    assert.deepEqual(await page.getByRole("tab").allTextContents(), ["Procedures", "C# classes", "Class wizard", "Compilation"]);
    assert.equal(await page.getByRole("tab", { name: "Procedures", exact: true }).getAttribute("aria-selected"), "true");

    const firstPicker = page.locator("appblocks-backing-class-picker").first().getByLabel("Backing class");
    await firstPicker.locator("option", { hasText: "site.rules" }).waitFor({ state: "attached" });
    assert.deepEqual(await firstPicker.locator("option").allTextContents(), ["Select backing class", "site.rules"]);

    await page.getByRole("tab", { name: "C# classes", exact: true }).click();
    await page.getByRole("navigation", { name: "C# files" }).waitFor();
    assert.match(await page.getByRole("navigation", { name: "C# files" }).textContent(), /No C# files yet/);

    await page.getByRole("navigation", { name: "C# files" }).getByRole("button", { name: "New file" }).click();
    await page.getByRole("button", { name: "Use the wizard" }).click();
    assert.equal(await page.getByRole("tab", { name: "Class wizard", exact: true }).getAttribute("aria-selected"), "true");
    await page.getByLabel("Connection").locator("option", { hasText: "Business" }).waitFor({ state: "attached" });
    await page.getByLabel("Connection").selectOption("Business");
    await page.getByLabel("Table or view").locator("option", { hasText: "sales.Orders" }).waitFor({ state: "attached" });
    await page.getByLabel("Table or view").selectOption({ label: "sales.Orders" });
    await page.getByRole("radio", { name: /^Backing class/ }).check();
    await page.getByLabel("Data source").locator("option", { hasText: "Orders (orders)" }).waitFor({ state: "attached" });
    assert.equal(await page.getByLabel("Class name").inputValue(), "OrdersRules");
    assert.equal(await page.getByLabel("Alias").inputValue(), "orders.rules");
    await page.getByRole("radio", { name: /^Specific groups/ }).check();
    await page.getByRole("group", { name: "Read Member groups" }).getByLabel("Buyers").check();
    await page.getByRole("group", { name: "Write User groups" }).getByLabel("Editors (editor)").check();
    await page.getByLabel("Folder").fill("Orders");
    await page.getByRole("button", { name: "Preview" }).click();
    const preview = page.getByLabel("Preview of the generated class");
    await preview.waitFor();
    assert.equal(await preview.inputValue(), generated);
    assert.deepEqual(requests.find(r => r.path.endsWith("/code/wizard/preview")).body, {
        connection: "Business", table: '"sales"."Orders"', recipe: "backingClass", access: "specificGroups", className: "OrdersRules", alias: "orders.rules", folder: "Orders",
        readMemberGroups: ["Buyers"], readUserGroups: [], writeMemberGroups: [], writeUserGroups: ["editor"], allowAnonymousWrites: false, dataSource: "orders",
    });

    await page.getByRole("button", { name: "Create file" }).click();
    await page.getByRole("status").filter({ hasText: "Created Orders/OrdersRules.cs." }).waitFor();
    assert.equal(await page.getByRole("tab", { name: "C# classes", exact: true }).getAttribute("aria-selected"), "true");
    assert.match(await page.getByRole("status").textContent(), /The folder compiled; 1 class in use\./);
    assert.deepEqual(requests.find(r => r.path.endsWith("/code/file/new")).body, { path: "Orders/OrdersRules.cs", content: generated });
    assert.equal(await page.getByLabel("C# source of Orders/OrdersRules.cs").inputValue(), generated);
    assert.equal(await page.getByRole("button", { name: "OrdersRules.cs", exact: true }).getAttribute("aria-current"), "true");

    await page.getByRole("tab", { name: "Compilation", exact: true }).click();
    const messages = page.getByRole("table", { name: "Compiler messages" });
    await messages.waitFor();
    assert.match(await messages.textContent(), /warning.*Orders\/OrdersRules\.cs\(12,13\).*CS0168.*declared but never used/s);
    assert.match(await page.getByRole("table", { name: "Classes in use" }).textContent(), /SiteCode\.OrdersRules\s*IDataSourceHandler\s*orders\.rules/);

    // Clicking a compiler diagnostic jumps back to C# classes with that file open.
    await messages.getByRole("button", { name: "Orders/OrdersRules.cs(12,13)" }).click();
    assert.equal(await page.getByRole("tab", { name: "C# classes", exact: true }).getAttribute("aria-selected"), "true");
    await page.getByLabel("C# source of Orders/OrdersRules.cs").waitFor();

    // The catalogue cached for the first picker is dropped by the compile, so a picker opened now offers the compiled class.
    await page.evaluate(() => window.picker());
    const secondPicker = page.locator("appblocks-backing-class-picker").nth(1).getByLabel("Backing class");
    await secondPicker.locator("option", { hasText: "orders.rules" }).waitFor({ state: "attached" });
    assert.deepEqual(await secondPicker.locator("option").allTextContents(), ["Select backing class", "site.rules", "orders.rules"]);
    assert.equal(requests.filter(r => r.path.endsWith("/catalogue")).length, 2);
    assert.ok(requests.every(r => r.authorization === "Bearer code-token"));
    assert.deepEqual(errors, []);
    await page.close();
});

test("when compilation is disabled the tabs list and show files read-only", async () => {
    const { page, errors, requests } = await mount({ view: "classes", canEdit: false, files: [["Orders.cs", "namespace SiteCode;\n"]] });
    assert.match(await page.getByRole("note").textContent(), /Read-only\./s);
    assert.ok(await page.getByRole("button", { name: "New file" }).isDisabled());
    assert.ok(await page.getByRole("button", { name: "New folder" }).isDisabled());
    await page.getByRole("button", { name: "Orders.cs", exact: true }).click();
    const source = page.getByLabel("C# source of Orders.cs");
    await source.waitFor();
    assert.equal(await source.inputValue(), "namespace SiteCode;\n");
    assert.equal(await source.getAttribute("readonly"), "");
    for (const name of ["Save", "Rename", "Register as procedure", "Delete"])
        assert.ok(await page.getByRole("button", { name, exact: true }).isDisabled());

    await page.getByRole("tab", { name: "Compilation", exact: true }).click();
    await page.getByRole("heading", { name: "Compilation", exact: true }).waitFor();
    assert.equal(await page.getByRole("button", { name: "Compile again" }).count(), 0);
    assert.ok(requests.every(r => r.method === "GET"));
    assert.deepEqual(errors, []);
    await page.close();
});

test("a procedure can be named, routed to a member group and saved", async () => {
    const { page, errors, requests } = await mount();
    await page.getByRole("button", { name: "New procedure" }).click();
    await page.getByLabel("Procedure name").fill("Orders");
    await page.getByLabel("Expose an HTTP route").check();
    await page.getByLabel("Route", { exact: true }).fill("orders/:customerId");
    await page.getByLabel("Callers").selectOption("MemberGroups");
    await page.getByLabel("Buyers").check();
    await page.getByRole("button", { name: "Save", exact: true }).click();
    await page.getByText("Saved.", { exact: true }).waitFor();
    const request = requests.find(r => r.path.endsWith("/procedures/save"));
    assert.equal(request.body.definition.name, "Orders");
    assert.equal(request.body.definition.method, "GET");
    assert.deepEqual(request.body.definition.memberGroups, ["Buyers"]);
    assert.deepEqual(errors, []);
    await page.close();
});

test("new routes default to signed in and internal callers can defer or retain groups", async () => {
    const { page, requests } = await mount();
    await page.getByRole("button", { name: "New procedure" }).click();
    assert.ok(await page.getByLabel("Expose an HTTP route").isChecked());
    assert.equal(await page.getByLabel("Callers").inputValue(), "SignedIn");
    await page.getByLabel("Procedure name").fill("Orders");
    await page.getByLabel("Callers").selectOption("MemberGroups");
    await page.getByLabel("Expose an HTTP route").uncheck();
    assert.equal(await page.getByLabel("Callers").inputValue(), "MemberGroups");
    assert.ok(await page.getByRole("button", { name: "Save", exact: true }).isDisabled());
    await page.getByLabel("Buyers").check();
    await page.getByLabel("Callers").selectOption("");
    await page.getByRole("button", { name: "Save", exact: true }).click();
    await page.getByText("Saved.", { exact: true }).waitFor();
    const definition = requests.find(r => r.path.endsWith("/procedures/save")).body.definition;
    assert.equal(definition.callers, null);
    assert.equal(definition.route, null);
    await page.close();
});

test("a query from the SQL plugin arrives as a new function without a route", async () => {
    const { page, requests, errors } = await mount();
    const code = "CREATE OR ALTER FUNCTION OpenOrders(@id int) RETURNS TABLE AS RETURN\nSELECT @id AS Id;";
    await page.evaluate(kept => sessionStorage.setItem("appblocks-new-procedure", kept), JSON.stringify({ name: "OpenOrders", connection: "Business", code }));
    await page.reload();
    const source = page.locator("appblocks-procedures umb-code-editor textarea");
    await source.waitFor();
    assert.equal(await source.inputValue(), code);
    assert.equal(await page.evaluate(() => sessionStorage.getItem("appblocks-new-procedure")), null);
    await page.getByRole("button", { name: "Save", exact: true }).click();
    await page.getByText("Saved.", { exact: true }).waitFor();
    const { definition, code: sent } = requests.find(request => request.path.endsWith("/procedures/save")).body;
    assert.deepEqual([definition.name, definition.location, definition.connection, definition.route, definition.method, definition.callers, sent], ["OpenOrders", "Database", "Business", null, null, null, code]);
    assert.deepEqual(errors, []);
});

test("registration hands off from C# classes to Procedures with the original file hash", async () => {
    const { page, requests } = await mount({ view: "classes", files: [["Orders.cs", "public sealed class Orders {}"]] });
    await page.getByRole("button", { name: "Orders.cs", exact: true }).click();
    await page.getByRole("button", { name: "Register as procedure" }).click();
    assert.equal(await page.getByRole("tab", { name: "Procedures", exact: true }).getAttribute("aria-selected"), "true");
    // The Classes tab's editor is labelled "C# source of Orders.cs" until the hand-off replaces it, so match the whole label.
    const source = page.getByLabel("C# source of Orders", { exact: true });
    await source.waitFor();
    await source.fill("public sealed class Orders { public int Execute() => 1; }");
    await page.getByText("Unsaved changes", { exact: true }).waitFor();
    await page.getByRole("button", { name: "Save", exact: true }).click();
    await page.getByText("Saved.", { exact: true }).waitFor();
    const body = requests.find(r => r.path.endsWith("/procedures/register")).body;
    assert.equal(body.expectedSourceSha256, "file-hash");
    assert.match(body.code, /Execute\(\) => 1/);
    assert.equal(body.definition.route, null);
    await page.close();
});

test("PostgreSQL recreation requires confirmation and edits invalidate the preview", async () => {
    const { page, requests } = await mount({ replacement: true });
    await page.getByRole("button", { name: "New procedure" }).click();
    await page.getByLabel("Procedure name").fill("Orders");
    await page.getByLabel("Location").selectOption("Database");
    await page.getByRole("button", { name: "Save", exact: true }).click();
    await page.getByRole("heading", { name: "Confirm PostgreSQL routine recreation" }).waitFor();
    await page.getByLabel("Route", { exact: true }).fill("other");
    assert.equal(await page.getByRole("button", { name: "Confirm recreation" }).count(), 0);
    await page.getByRole("button", { name: "Save", exact: true }).click();
    await page.getByRole("button", { name: "Confirm recreation" }).click();
    await page.getByText("Saved.", { exact: true }).waitFor();
    const saves = requests.filter(r => r.path.endsWith("/procedures/save"));
    assert.equal(saves.length, 3);
    assert.equal(saves[2].body.replacementToken, "preview-token");
    assert.equal(saves[2].body.definition.route, "other");
    await page.close();
});

test("new procedure previews the configured route and generates path inputs without replacing edited code", async () => {
    const { page, errors } = await mount({ procedureState: { basePath: "/custom/api" } });
    await page.getByRole("button", { name: "New procedure" }).click();
    await page.getByLabel("Procedure name").fill("Orders");
    await page.getByLabel("Expose an HTTP route").check();
    await page.getByLabel("Route", { exact: true }).fill("orders/:customerId");
    assert.equal(await page.getByLabel("Callers").inputValue(), "SignedIn");
    await page.getByText("/sub/custom/api/orders/:customerId", { exact: false }).waitFor();
    const source = page.locator("umb-code-editor textarea");
    assert.match(await source.inputValue(), /Execute\(string customerId\)/);
    await source.fill("public sealed class Orders { /* authored */ }");
    await page.getByLabel("Location").selectOption("Database");
    await page.getByLabel("Schema (optional)").fill("sales");
    assert.match(await source.inputValue(), /authored/);
    page.on("dialog", dialog => dialog.accept());
    await page.getByRole("button", { name: "Generate starter" }).click();
    assert.match(await source.inputValue(), /CREATE OR ALTER FUNCTION \[sales\]\.Orders\(@customerId nvarchar\(100\)\)/);
    await page.getByLabel("Starter type").selectOption("procedure");
    assert.match(await source.inputValue(), /CREATE OR ALTER PROCEDURE \[sales\]\.Orders @customerId/);
    assert.deepEqual(errors, []);
    await page.close();
});

test("Oracle names use the connection limit and show the target", async () => {
    const { page, requests } = await mount({ procedureState: {
        connections: [{ name: "Oracle", provider: "oracle11g", label: "Oracle" }]
    } });
    await page.getByRole("button", { name: "New procedure" }).click();
    await page.getByLabel("Location").selectOption("Database");
    await page.getByLabel("Procedure name").fill("A".repeat(31));
    await page.getByText(/up to 30 characters/).waitFor();
    assert.ok(await page.getByRole("button", { name: "Save", exact: true }).isDisabled());
    await page.getByLabel("Procedure name").fill("orders");
    await page.getByText("Oracle.ORDERS", { exact: true }).waitFor();
    assert.match(await page.locator("umb-code-editor textarea").inputValue(), /CREATE OR REPLACE PROCEDURE ORDERS/);
    assert.ok(requests.some(r => r.path.includes("/procedures/limit?connection=Oracle")));
    await page.close();
});

test("rename and delete preview references and send their versions", async () => {
    const definition = { name: "Orders", location: "Database", connection: "Business", parameters: [
        { name: "customerId", source: "Path", kind: "String", direction: "In", required: true, hasDefault: false }
    ] };
    const { page, requests, errors } = await mount({ procedureState: {
        entries: [{ definition, state: "Ready", revision: "entry-r1", error: "Inspection warning" }],
        problems: ["Registry warning"]
    } });
    await page.getByText("Registry warning").waitFor();
    const directory = page.getByRole("table", { name: "Registered procedures" });
    assert.match(await directory.textContent(), /Orders.*Ready/s);
    await directory.getByRole("button", { name: "Orders", exact: true }).click();
    await page.getByRole("heading", { name: "Saved parameters" }).waitFor();
    assert.deepEqual(await page.getByRole("row").nth(1).getByRole("cell").allTextContents(), ["customerId", "Path", "String", "In", "Yes", "No"]);
    await page.getByRole("button", { name: "Rename", exact: true }).click();
    const link = page.getByRole("link", { name: "Orders source" });
    await link.waitFor();
    assert.match(await link.getAttribute("href"), /\/section\/content\/workspace\/document\/edit\/12345678-/);
    await page.getByLabel("New name").fill("OrderList");
    await page.getByRole("button", { name: "Confirm rename" }).click();
    const rename = requests.find(r => r.path.endsWith("/procedures/rename"));
    assert.equal(rename.body.usages[0].versionId, 42);
    assert.equal(rename.body.usages[0].publishedVersionId, 40);
    await page.getByRole("button", { name: "Delete", exact: true }).click();
    await page.getByRole("link", { name: "Orders source" }).waitFor();
    assert.ok(await page.getByRole("button", { name: "Confirm delete" }).isDisabled());
    await page.getByLabel("Confirm name").fill("OrderList");
    await page.getByRole("button", { name: "Confirm delete" }).click();
    assert.equal(requests.find(r => r.path.endsWith("/procedures/delete")).body.confirmation, "OrderList");
    assert.deepEqual(errors, []);
    await page.close();
});

test("deploy all previews targets and live tests support member groups", async () => {
    const { page, requests } = await mount({ procedureState: { entries: [
        { definition: { name: "Orders", location: "Database", parameters: [] }, state: "Drifted", revision: "entry-r1" }
    ] } });
    await page.getByRole("button", { name: /^Deploy all/ }).click();
    await page.getByRole("button", { name: "Deploy listed procedures" }).click();
    assert.deepEqual(requests.find(r => r.path.endsWith("/procedures/deploy-all")).body.targets, { Orders: "entry-r1" });
    const directory = page.getByRole("table", { name: "Registered procedures" });
    assert.match(await directory.textContent(), /Orders.*Drifted/s);
    await directory.getByRole("button", { name: "Orders", exact: true }).click();
    await page.getByRole("button", { name: "Test live" }).click();
    await page.getByLabel("Run as").selectOption("MemberGroups");
    await page.getByLabel("Buyers").check();
    page.on("dialog", dialog => dialog.accept());
    await page.getByRole("button", { name: "Run live test" }).click();
    const request = requests.find(r => r.path.endsWith("/procedures/test"));
    assert.equal(request.body.testAs, "MemberGroups");
    assert.deepEqual(request.body.groups, ["Buyers"]);
    await page.close();
});

test("import distinguishes routines with the same name in different schemas", async () => {
    const importable = ["sales", "archive"].map(schema => ({ name: "Orders", objectName: "Orders", schema,
        location: "Database", connection: "Business", catalogSha256: schema }));
    const { page, requests, errors } = await mount({ importable });
    await page.getByRole("button", { name: "Import from database" }).click();
    await page.getByRole("button", { name: "Find routines" }).click();
    await page.getByLabel("Routine").selectOption(JSON.stringify(["archive", "Orders"]));
    await page.getByRole("button", { name: "Import", exact: true }).click();
    const request = requests.find(r => r.path.endsWith("/procedures/import") && r.method === "POST");
    assert.equal(request.body.definition.schema, "archive");
    assert.deepEqual(request.body.targets, {});
    assert.deepEqual(errors, []);
    await page.close();
});

for (const [failure, expectedRevision] of [["own", "r2"], ["unrelated", "r1"]]) {
    test(`a ${failure} failed deployment ${failure === "own" ? "can retry" : "keeps the original revision"}`, async () => {
        const { page, requests } = await mount({ failedDeployment: failure });
        await page.getByRole("button", { name: "New procedure" }).click();
        await page.getByLabel("Procedure name").fill("Orders");
        await page.getByLabel("Location").selectOption("Database");
        await page.getByRole("button", { name: "Save", exact: true }).click();
        await page.getByRole("alert").filter({ hasText: "Database deployment failed" }).waitFor();
        await page.getByRole("button", { name: "Save", exact: true }).click();
        await page.getByText("Saved.", { exact: true }).waitFor();
        const saves = requests.filter(request => request.path.endsWith("/procedures/save"));
        assert.equal(saves.length, 2);
        assert.equal(saves[1].body.revision, expectedRevision);
        await page.close();
    });
}

test("a failed first deployment exposes the existing target for import", async () => {
    const { page, requests } = await mount({ failedDeployment: "collision" });
    await page.getByRole("button", { name: "New procedure" }).click();
    await page.getByLabel("Procedure name").fill("Orders");
    await page.getByLabel("Location").selectOption("Database");
    await page.getByRole("button", { name: "Save", exact: true }).click();
    await page.getByText("Business.sales.Orders", { exact: true }).waitFor();
    assert.ok(await page.getByRole("button", { name: "Rename", exact: true }).isDisabled());
    page.on("dialog", dialog => dialog.accept());
    await page.getByRole("button", { name: "Import current definition" }).click();
    const body = requests.find(r => r.path.endsWith("/procedures/import") && r.method === "POST").body;
    assert.equal(body.definition.catalogSha256, "live");
    assert.equal(body.definition.schema, "sales");
    assert.deepEqual(body.targets, { Orders: "live-revision" });
    await page.close();
});

test("directory overview, guided test inputs, structured status output and unreferenced delete work smoothly", async () => {
    const entries = [
        {
            definition: {
                name: "OrderSummary", location: "CSharp", codePath: "Procedures/OrderSummary.cs",
                method: "GET", route: "orders/:orderId", callers: "SignedIn",
                parameters: [
                    { name: "orderId", source: "Path", kind: "Int32", direction: "In", required: true, hasDefault: false },
                    { name: "currency", source: "Query", kind: "String", direction: "In", required: false, hasDefault: true }
                ],
                columns: [{ name: "Id", kind: "Int32" }, { name: "Total", kind: "Decimal" }]
            },
            state: "Ready", revision: "r-summary"
        }
    ];
    const { page, requests, errors } = await mount({
        extraEntries: [{ path: "Procedures", isFolder: true, size: 0, modified: "2026-11-02T10:00:00Z" }],
        files: [["Procedures/OrderSummary.cs", "public sealed class OrderSummary {}"], ["Rules.cs", "namespace SiteCode;\n"]],
        procedureState: { entries },
        usages: [],
        testResponse: { status: 422, body: { status: 422, title: "Order closed.", errors: { orderId: ["Order closed."] } }, error: "Order closed." }
    });
    const directory = page.getByRole("table", { name: "Registered procedures" });
    await directory.waitFor();
    assert.match(await directory.textContent(), /OrderSummary.*GET.*\/sub\/api\/data\/orders\/:orderId.*Signed in.*Ready/s);

    // Procedure-owned files and procedure-only folders are omitted from C# classes while unregistered files remain visible.
    await page.getByRole("tab", { name: "C# classes", exact: true }).click();
    const nav = page.getByRole("navigation", { name: "C# files" });
    await nav.waitFor();
    assert.equal(await nav.getByRole("button", { name: "Procedures", exact: true }).count(), 0);
    assert.equal(await nav.getByRole("button", { name: "OrderSummary.cs", exact: true }).count(), 0);
    assert.equal(await nav.getByRole("button", { name: "Rules.cs", exact: true }).count(), 1);

    await page.getByRole("tab", { name: "Procedures", exact: true }).click();
    await directory.getByRole("button", { name: "OrderSummary" }).click();
    await page.getByRole("heading", { name: "Saved parameters" }).waitFor();
    assert.match(await page.getByText("Discovered result columns").locator("..").textContent(), /Id.*Int32.*Total.*Decimal/s);

    await page.getByRole("button", { name: "Test live" }).click();
    await page.getByLabel(/orderId/).fill("13");
    await page.getByLabel(/currency/).fill("CAD");
    page.on("dialog", dialog => dialog.accept());
    await page.getByRole("button", { name: "Run live test" }).click();
    await page.getByText("HTTP 422").waitFor();
    await page.getByText("Order closed.").first().waitFor();
    assert.deepEqual(requests.find(r => r.path.endsWith("/procedures/test")).body.arguments, { orderId: 13, currency: "CAD" });

    // Opening Delete closes the live Test panel so panels do not stack.
    await page.getByRole("button", { name: "Delete", exact: true }).click();
    assert.equal(await page.getByRole("heading", { name: "Test saved procedure" }).count(), 0);
    await page.getByText("No referencing content was found.").waitFor();
    assert.equal(await page.getByLabel("Confirm name").count(), 0);
    await page.getByRole("button", { name: "Confirm delete" }).click();
    assert.equal(requests.find(r => r.path.endsWith("/procedures/delete")).body.name, "OrderSummary");
    assert.deepEqual(errors, []);
    await page.close();
});

test("inline folder creation, inline file rename and procedure policy starter work without browser prompts", async () => {
    const { page, requests, errors } = await mount({ view: "classes", files: [["Draft.cs", "namespace SiteCode;\n"]] });
    await page.getByRole("button", { name: "New folder" }).click();
    await page.getByLabel("Folder path").fill("Policies");
    await page.getByRole("button", { name: "Create", exact: true }).click();
    await page.getByRole("status").filter({ hasText: "Created the folder Policies." }).waitFor();
    assert.deepEqual(requests.find(r => r.path.endsWith("/code/folder")).body, { path: "Policies" });

    await page.getByRole("navigation", { name: "C# files" }).getByRole("button", { name: "New file" }).click();
    assert.ok((await page.getByLabel("Starter").locator("option").allTextContents()).includes("Procedure policy"));

    await page.getByRole("button", { name: "Draft.cs", exact: true }).click();
    await page.getByRole("button", { name: "Rename", exact: true }).click();
    await page.getByLabel("Move or rename Draft.cs to").fill("Policies/OrderPolicy.cs");
    await page.getByRole("button", { name: "Confirm rename" }).click();
    await page.getByRole("status").filter({ hasText: "Renamed Draft.cs to Policies/OrderPolicy.cs." }).waitFor();
    assert.deepEqual(requests.find(r => r.path.endsWith("/code/rename")).body, { from: "Draft.cs", to: "Policies/OrderPolicy.cs" });
    assert.deepEqual(errors, []);
    await page.close();
});
