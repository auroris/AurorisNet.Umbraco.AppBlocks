import assert from "node:assert/strict";
import { test } from "node:test";
import { answer, mount, outcome } from "./sql-workspace.mjs";

const query = "SELECT NAME FROM CUSTOMERS WHERE REGION = 'N'";
/** The workspace with a query, and its Save as menu. */
async function saving(sql, run, options) {
    const site = await mount(run, options), { page, editor } = site;
    await editor.fill(sql);
    const dialog = page.locator("appblocks-sql-save");
    return {
        ...site, dialog, name: dialog.getByRole("textbox", { name: "Name" }), press: name => dialog.getByRole("button", { name }).click(),
        as: async kind => { await page.getByRole("button", { name: "Save as" }).click(); await page.locator("uui-menu-item", { hasText: kind }).click(); await dialog.waitFor(); },
    };
}
const field = (module, tag, value) => `import "/uui.js"; import "/sub/App_Plugins/${module}"; const editor = document.createElement("${tag}"); editor.value = ${JSON.stringify(value)};`;

test("a query is saved as an unpublished data source, which then opens", async () => {
    const { page, as, name, press, sent, errors, editor } = await saving(`DELETE FROM x;\n${query};`, undefined, { answers: { "/sql/folders": [{ id: "f1", name: "Data sources" }, { id: "f2", name: "Shop / Data sources" }] } });
    await as("Data source");
    await name.fill("Customers, north");
    assert.equal(await page.getByRole("textbox", { name: "Alias" }).inputValue(), "customersNorth");
    await page.locator("appblocks-sql-save select").selectOption("f2");
    await press("Save");
    await page.waitForURL(/\/sub\/umbraco\/section\/content\/workspace\/document\/edit\/[0-9a-f-]{36}$/);
    const [check, { path, body }] = sent;
    assert.deepEqual(check, { path: "appblocks/sql/check", body: { connection: "AppBlocksDb", sql: query } });
    assert.equal(path, "document");
    assert.equal(body.id, page.url().split("/").at(-1));
    assert.deepEqual([body.parent.id, body.variants[0].name, body.template], ["f2", "Customers, north", null]);
    assert.deepEqual(Object.fromEntries(body.values.map(({ alias, value }) => [alias, value])), { alias: "customersNorth", connection: "AppBlocksDb", source: query, access: "Public" });
    assert.equal(await editor.inputValue(), `DELETE FROM x;\n${query};`);
    assert.deepEqual(errors, []);
});

test("what publishing would refuse is said before anything is saved", async () => {
    const { as, name, press, sent, dialog } = await saving(query, undefined, { answers: { "/sql/check": ["On SQL Server a row source cannot start with WITH"] } });
    await as("Data source");
    await name.fill("Customers");
    await press("Save");
    assert.match(await dialog.getByRole("alert").textContent(), /cannot start with WITH/);
    assert.equal(sent.length, 1);
    assert.ok(await dialog.getByRole("button", { name: "Save" }).isEnabled());
});

test("a view shows its statement, runs it, and the builder then lists it", async () => {
    let fails = true;
    const { page, as, name, press, runs, dialog, show } = await saving(query, body => answer(fails ? [outcome({ text: "CREATE VIEW", error: "view v_north already exists" })] : ["BEGIN;", "DROP VIEW", "CREATE VIEW", "COMMIT;"].map(text => outcome({ text }))));
    const reads = [];
    page.on("request", request => { if (request.url().includes("/sql/catalog")) reads.push(request.url()); });
    await show("Builder");
    await as("View");
    assert.ok(await dialog.getByRole("button", { name: "Save" }).isDisabled());
    await name.fill("v_north");
    assert.equal(await dialog.locator("pre").textContent(), `CREATE VIEW v_north AS\n${query}`);
    await press("Save");
    assert.equal(await dialog.getByRole("alert").textContent(), "view v_north already exists");
    fails = false;
    await dialog.getByText("Replace").click();
    await name.press("Enter");
    await dialog.waitFor({ state: "detached" });
    assert.equal(runs[1].sql, `BEGIN;\nDROP VIEW IF EXISTS v_north;\nCREATE VIEW v_north AS\n${query};\nCOMMIT;`);
    assert.deepEqual([runs[1].from, runs[1].to], [0, runs[1].sql.length]);
    await page.getByText("Done · 12 ms").waitFor();
    assert.equal(reads.length, 1);
});

test("a view cannot hold a bind variable, and only a query can be saved", async () => {
    const { page, as, name, dialog, editor } = await saving("SELECT :PARAM.a, :USER_KEY, :PARAM.a");
    await as("View");
    assert.equal(await dialog.getByRole("alert").textContent(), "A view cannot hold :PARAM.a, :USER_KEY.");
    await name.fill("v");
    assert.ok(await dialog.getByRole("button", { name: "Save" }).isDisabled());
    await dialog.getByRole("button", { name: "Cancel" }).click();
    await dialog.waitFor({ state: "detached" });
    await editor.fill("DELETE FROM x");
    await page.getByRole("button", { name: "Save as" }).click();
    await page.locator("uui-menu-item", { hasText: "View" }).click();
    await page.getByText("Only a query can be saved.").waitFor();
    assert.equal(await page.locator("uui-menu-item", { hasText: "Function" }).count(), 0, "SQLite has no functions");
});

test("a function goes to the Procedures editor with its parameters and columns", async () => {
    const { page, as, name, press, runs } = await saving("SELECT NAME AS \"name\" FROM CUSTOMERS WHERE CUSTOMER_ID = :PARAM.id", () => answer([outcome({ results: [{ columns: [{ name: "name", type: "text", number: false }], rows: [], more: false }] })]),
        { answers: { "/sql/catalog": { dialect: "postgres", tables: [], links: [] } } });
    await page.getByLabel("Connection").selectOption("Orders");
    await as("Function");
    await name.fill("ByCustomer");
    await press("Continue");
    await page.waitForURL(/\/section\/settings\/workspace\/appblocks-code\/view\/procedures$/);
    assert.deepEqual([runs[0].connection, runs[0].rows, runs[0].samples], ["Orders", 1, { ":PARAM.id": null }]);
    assert.deepEqual(JSON.parse(await page.evaluate(() => sessionStorage.getItem("appblocks-new-procedure"))), { name: "ByCustomer", connection: "Orders",
        code: "CREATE OR REPLACE FUNCTION bycustomer(id INTEGER) RETURNS TABLE (name text)\nLANGUAGE sql STABLE AS $$\nSELECT NAME AS \"name\" FROM CUSTOMERS WHERE CUSTOMER_ID = bycustomer.id\n$$;" });
});

test("Build starts on the table a row source names, and Use brings the query back", async () => {
    const { page, sent, errors } = await mount(undefined, { field: field("AppBlocks/table-picker.js", "appblocks-table-picker", "orders") });
    const builder = page.locator("appblocks-sql-builder"), press = name => page.getByRole("button", { name, exact: true }).click();
    await press("Build");
    await builder.getByRole("group", { name: "ORDERS" }).waitFor();
    assert.equal(await page.getByLabel("Connection").inputValue(), "Orders");
    assert.ok(await page.getByLabel("Connection").isDisabled());
    await press("Use");
    await builder.waitFor({ state: "detached" });
    assert.deepEqual(await page.evaluate(() => window.changes), [], "Nothing was changed, so the name stays");
    await press("Build");
    await builder.locator('.column[data-column="STATUS"] input').check();
    await press("Use");
    await builder.waitFor({ state: "detached" });
    assert.deepEqual(await page.evaluate(() => window.changes), ["SELECT STATUS\nFROM ORDERS"]);
    assert.equal(await page.getByLabel("Table name or SELECT").inputValue(), "SELECT STATUS\nFROM ORDERS");
    assert.deepEqual(sent.map(({ path }) => path), ["appblocks/sql/check"]);
    await press("Build");
    await builder.getByRole("group", { name: "ORDERS" }).waitFor();
    await page.evaluate(() => document.querySelector("dialog").focus());
    await page.keyboard.press("Escape");
    await builder.getByRole("group", { name: "ORDERS" }).click({ button: "right", position: { x: 20, y: 10 } });
    for (let i = 0; i < 2; i++) await page.keyboard.press("Escape");
    await builder.getByRole("group", { name: "ORDERS" }).click({ button: "right", position: { x: 20, y: 10 } });
    await builder.getByRole("menuitem", { name: "Properties" }).click();
    await builder.getByRole("dialog").waitFor();
    await page.keyboard.press("Escape");
    await builder.getByRole("dialog").waitFor({ state: "hidden" });
    assert.ok(await builder.isVisible(), "Escape leaves the builder open");
    await page.getByRole("button", { name: "Cancel" }).click();
    await builder.waitFor({ state: "detached" });
    assert.equal((await page.evaluate(() => window.changes)).length, 1);
    assert.equal(await page.evaluate(() => sessionStorage.getItem("appblocks-sql")), null, "The workspace keeps its own text");
    assert.deepEqual(errors, []);
});

test("a field whose database refuses the query can have a view of it instead", async () => {
    const sql = "WITH t AS (SELECT 1 AS a)\nSELECT a FROM t";
    const { page, runs, show } = await mount(() => answer([outcome()]), { field: field("ApplicationBlocks/report-source.js", "appblocks-report-source", JSON.stringify({ kind: "sql", connection: "AppBlocksDb", source: sql })), answers: { "/sql/check": ["On SQL Server a row source cannot start with WITH"] } });
    await page.getByRole("button", { name: "Build", exact: true }).click();
    await page.getByRole("button", { name: "Use" }).click();
    await page.getByRole("alert").getByText(/cannot start with WITH/).waitFor();
    await page.getByRole("button", { name: "Save as view" }).click();
    await page.locator("appblocks-sql-save").getByRole("textbox", { name: "Name" }).fill("v_t");
    await page.locator("appblocks-sql-save").getByRole("button", { name: "Save" }).click();
    await page.locator("appblocks-sql-save").waitFor({ state: "detached" });
    assert.equal(runs[0].sql, `CREATE VIEW v_t AS\n${sql}`);
    await show("SQL");
    assert.equal(await page.getByRole("textbox", { name: "SQL", exact: true }).last().inputValue(), "SELECT *\nFROM v_t");
});

test("a plain SQL field has the builder too, without the rules of a row source", async () => {
    const { page, sent, show } = await mount(undefined, { field: field("AppBlocks/sql-text.js", "appblocks-sql-text", "SELECT NAME\nFROM STAFF") });
    await page.getByRole("button", { name: "Build", exact: true }).click();
    await show("SQL");
    await page.locator("umb-code-editor textarea").fill("SELECT NAME\nFROM STAFF\nORDER BY NAME;\n");
    await page.getByRole("button", { name: "Use" }).click();
    await page.waitForFunction(() => window.changes.length);
    assert.deepEqual(await page.evaluate(() => window.changes), ["SELECT NAME\nFROM STAFF\nORDER BY NAME"]);
    assert.deepEqual(sent, []);
});
