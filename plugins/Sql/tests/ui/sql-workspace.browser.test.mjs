import assert from "node:assert/strict";
import { test } from "node:test";
import { answer, grid, mount, outcome } from "./sql-workspace.mjs";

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
