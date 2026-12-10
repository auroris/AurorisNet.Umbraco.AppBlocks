import assert from "node:assert/strict";
import { test } from "node:test";
import { existsSync } from "node:fs";
import { runtimeAsset } from "./runtime-assets.mjs";
import { chromium } from "@playwright/test";

const launch = () => chromium.launch({ headless: true, ...(existsSync(chromium.executablePath()) ? {} : { executablePath: process.env.BROWSER_PATH || "C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe" }) });

// A form page as Block.cshtml and BasicField.cshtml draw it: a text field with a Copy button, a select with one, a date field
// with a Today button that a rule can lock, each button in a row with its control, and the Form block's opt-out when asked for.
function formPage({ optOut = false } = {}) {
    const rules = [{ field: "due", action: "Make read only", match: "All", message: "", conditions: [{ field: "status", comparison: "Is", literal: "Closed", otherField: "", kind: "text" }] }];
    return '<html><head><meta name="appblocks-time-zone" content="Pacific/Kiritimati"></head><body>'
        + `<form data-app-form data-api="/api/forms/test" data-key-parameter="id" data-field-rules='${JSON.stringify(rules)}'${optOut ? ' data-unsaved-warning="off"' : ""} novalidate>`
        + '<div class="app-form-message" role="status" aria-live="polite"></div><div class="app-form-errors"></div><fieldset class="app-form-body" disabled>'
        + '<div class="app-form-field"><label for="ref">Reference</label><div class="app-field-control"><input id="ref" data-field="ref" data-kind="text" data-readonly="false" type="text">'
        + '<button type="button" class="app-field-copy" form="" data-copy-field="ref" hidden aria-label="Copy Reference">Copy</button></div></div>'
        + '<div class="app-form-field"><label for="status">Status</label><div class="app-field-control"><select id="status" data-field="status" data-kind="text" data-readonly="false">'
        + '<option value=""></option><option value="Open">Open case</option><option value="Closed">Closed case</option></select>'
        + '<button type="button" class="app-field-copy" form="" data-copy-field="status" hidden aria-label="Copy Status">Copy</button></div></div>'
        + '<div class="app-form-field"><label for="due">Due</label><div class="app-field-control"><input id="due" data-field="due" data-kind="date" data-readonly="false" type="date">'
        + '<button type="button" class="app-field-today" form="" data-today-for="due" aria-label="Today: Due">Today</button></div></div>'
        + '<button data-save>Save</button></fieldset></form><a id="away" href="/elsewhere">Away</a>'
        + '<script type="module" src="/App_Plugins/ApplicationBlocks/runtime.js"></script></body></html>';
}

async function open(browser, options) {
    // The browser's own clock is Pago Pago's, UTC-11, and the site's Kiritimati's, UTC+14: their dates always differ.
    const context = await browser.newContext({ permissions: ["clipboard-read", "clipboard-write"], timezoneId: "Pacific/Pago_Pago" });
    const page = await context.newPage();
    const errors = [], saves = [], loads = [];
    page.on("pageerror", error => errors.push(error.message));
    const record = { key: "1", values: { ref: "DOA-2026-0042", status: "Open", due: "" }, capabilities: { update: true } };
    await page.route("**/*", async route => {
        const path = new URL(route.request().url()).pathname;
        const asset = await runtimeAsset(path);
        if (asset) return route.fulfill(asset);
        if (path.startsWith("/api/forms/")) {
            if (route.request().method() !== "GET") { saves.push(route.request().postDataJSON().values); Object.assign(record.values, saves.at(-1)); }
            else loads.push(path);
            return route.fulfill({ json: { record, antiforgeryToken: "token", definitionVersion: "1" } });
        }
        if (path === "/elsewhere") return route.fulfill({ contentType: "text/html", body: "<p>Elsewhere</p>" });
        return route.fulfill({ contentType: "text/html", body: formPage(options) });
    });
    await page.goto("http://localhost/form?id=1");
    await page.waitForFunction(() => document.querySelector("#ref").value === "DOA-2026-0042");
    return { page, errors, saves, loads, record };
}

// Whether leaving the page now asks first, answered by dismissing the prompt if there is one. Without a prompt the page leaves.
async function asksBeforeLeaving(page) {
    let asked = false;
    const answer = dialog => { asked = dialog.type() === "beforeunload"; return dialog.dismiss(); };
    page.once("dialog", answer);
    await page.locator("#away").click();
    await page.waitForTimeout(300);
    page.off("dialog", answer);
    return asked;
}

test("a Copy button copies the field as it shows it, and Today fills in the site's date", async () => {
    const browser = await launch();
    try {
        const { page, errors } = await open(browser);
        assert.equal(await page.locator("[data-copy-field=ref]").isVisible(), true);
        await page.locator("[data-copy-field=ref]").click();
        assert.equal(await page.evaluate(() => navigator.clipboard.readText()), "DOA-2026-0042");
        assert.equal(await page.locator(".app-form-message").textContent(), "Copied.");
        await page.locator("[data-copy-field=status]").click();
        assert.equal(await page.evaluate(() => navigator.clipboard.readText()), "Open case");
        // A select's empty choice is no value: copying it leaves the clipboard as it was and says nothing.
        await page.locator("#status").selectOption("");
        await page.evaluate(() => { document.querySelector(".app-form-message").textContent = ""; return navigator.clipboard.writeText("kept"); });
        await page.locator("[data-copy-field=status]").click();
        assert.equal(await page.evaluate(() => navigator.clipboard.readText()), "kept");
        assert.equal(await page.locator(".app-form-message").textContent(), "");

        // Kiritimati is UTC+14, so its date is the site's today, a day or more ahead of the browser's own in Pago Pago.
        const expected = new Date(Date.now() + 14 * 3600000).toISOString().slice(0, 10);
        assert.notEqual(await page.evaluate(() => new Date().toLocaleDateString("en-CA")), expected);
        await page.locator("[data-today-for=due]").click();
        assert.equal(await page.locator("#due").inputValue(), expected);
        // A rule that locks the field takes its Today button away.
        await page.locator("#status").selectOption("Closed");
        assert.equal(await page.locator("[data-today-for=due]").isHidden(), true);
        assert.deepEqual(errors, []);
    } finally { await browser.close(); }
});

test("leaving with unsaved changes asks first, unless the form opts out or the changes are saved", async () => {
    const browser = await launch();
    try {
        let { page } = await open(browser);
        assert.equal(await asksBeforeLeaving(page), false, "an untouched form lets the visitor go");

        ({ page } = await open(browser));
        await page.locator("#ref").fill("DOA-2026-0043");
        assert.equal(await asksBeforeLeaving(page), true, "an edited form asks");
        await page.locator("#ref").fill("DOA-2026-0042");
        assert.equal(await asksBeforeLeaving(page), false, "a value set back is no change");

        ({ page } = await open(browser));
        await page.locator("#ref").fill("DOA-2026-0044");
        const saved = page.waitForResponse(response => response.request().method() === "PUT");
        await page.locator("[data-save]").click();
        await saved;
        await page.waitForFunction(() => document.querySelector(".app-form-message").textContent === "Saved.");
        assert.equal(await asksBeforeLeaving(page), false, "saved changes are not unsaved");

        ({ page } = await open(browser, { optOut: true }));
        await page.locator("#ref").fill("DOA-2026-0045");
        assert.equal(await asksBeforeLeaving(page), false, "a form that opts out never asks");
    } finally { await browser.close(); }
});

test("a refresh reads the record again only when the form has no unsaved edits", async () => {
    const browser = await launch();
    try {
        const { page, errors, loads, record } = await open(browser);
        assert.equal(loads.length, 1);
        record.values.ref = "DOA-2026-0050";
        await page.evaluate(() => document.dispatchEvent(new CustomEvent("app-form:refresh")));
        await page.waitForFunction(() => document.querySelector("#ref").value === "DOA-2026-0050");
        assert.equal(loads.length, 2);

        // Edits are kept: the form does not ask the server again.
        await page.locator("#status").selectOption("Closed");
        record.values.ref = "DOA-2026-0051";
        await page.evaluate(() => document.dispatchEvent(new CustomEvent("app-form:refresh")));
        await page.waitForTimeout(300);
        assert.equal(loads.length, 2);
        assert.equal(await page.locator("#ref").inputValue(), "DOA-2026-0050");
        assert.equal(await page.locator("#status").inputValue(), "Closed");
        assert.deepEqual(errors, []);
    } finally { await browser.close(); }
});

// A form with a Tabular block, as master-detail.browser.test.mjs draws it: rows are changes the prompt counts.
test("rows added by a click count, and still count after a save that kept the record but refused them", async () => {
    const browser = await launch();
    try {
        const page = await browser.newPage();
        const errors = [];
        page.on("pageerror", error => errors.push(error.message));
        const block = "0c1d2e3f-4a5b-4c6d-8e7f-901234567890";
        const record = { key: "1", checksum: "1", values: { customer: "Initech" }, capabilities: { update: true } };
        const list = { owner: { alias: "orders", key: "1" }, dataSource: "orders.lines", revision: "tabular:v1", canAdd: true, canUpdate: true, canDelete: true, maxRows: 10,
            fields: [{ key: "item", label: "Item", kind: "text", required: false, readOnly: false, maxLength: 50 }], rows: [], antiforgeryToken: "rows-token",
            newRow: { key: null, checksum: null, values: { item: null }, capabilities: { create: true } } };
        await page.route("**/*", async route => {
            const request = route.request(), path = new URL(request.url()).pathname;
            const asset = await runtimeAsset(path);
            if (asset) return route.fulfill(asset);
            if (path.startsWith(`/api/tabular/page/${block}`)) return route.fulfill({ json: list });
            if (path.startsWith("/api/forms/") && request.method() === "GET") return route.fulfill({ json: { record, antiforgeryToken: "token", definitionVersion: "1" } });
            if (path.startsWith("/api/forms/")) return route.fulfill({ status: 422, json: { status: 422, block, index: 0, errors: { item: ["Use a part number."] }, record: { ...record, checksum: "2" } } });
            if (path === "/elsewhere") return route.fulfill({ contentType: "text/html", body: "<p>Elsewhere</p>" });
            return route.fulfill({ contentType: "text/html", body: '<html><body><form data-app-form data-api="/api/forms/test" data-key-parameter="id" novalidate>'
                + '<div class="app-form-message" role="status"></div><div class="app-form-errors" hidden></div><fieldset class="app-form-body" disabled>'
                + '<label for="customer">Customer</label><input id="customer" data-field="customer" data-kind="text" data-readonly="false">'
                + `<section class="app-tabular" data-app-tabular data-api="/api/tabular/page/${block}" data-block="${block}" data-owner="form" data-key-parameter="id" data-read-only="false" data-max-rows="10" data-empty-message="No lines.">`
                + '<div class="app-tabular-message" role="status"></div><div class="app-tabular-errors" role="alert" tabindex="-1" hidden></div>'
                + '<table class="app-tabular-table"><thead><tr><th class="app-tabular-actions-head">Actions</th></tr></thead><tbody aria-busy="true"></tbody></table>'
                + '<div class="app-tabular-toolbar" hidden><button type="button" form="" data-tabular-add>Add line</button><button type="button" form="" data-tabular-save>Save lines</button></div></section>'
                + '<button data-save>Save order</button></fieldset></form><a id="away" href="/elsewhere">Away</a>'
                + '<script type="module" src="/App_Plugins/ApplicationBlocks/tabular.js"></script><script type="module" src="/App_Plugins/ApplicationBlocks/runtime.js"></script></body></html>' });
        });
        await page.goto("http://localhost/order?id=1");
        await page.getByRole("button", { name: "Add line" }).waitFor();
        await page.getByRole("button", { name: "Add line" }).click();
        assert.equal(await asksBeforeLeaving(page), true, "a row added with nothing typed asks");

        await page.locator('tbody [data-column="item"] input').fill("Bolt");
        await page.getByRole("button", { name: "Save order" }).click();
        await page.locator(".app-tabular-errors").getByText("Use a part number.").waitFor();
        assert.equal(await page.locator('tbody [data-column="item"] input').inputValue(), "Bolt");
        assert.equal(await asksBeforeLeaving(page), true, "rows refused after the record saved still ask");
        assert.deepEqual(errors, []);
    } finally { await browser.close(); }
});

// A form with a text field and a searchable select that takes free text, as BasicListFormComponents draws it, and a link outside
// the form to hold the focus. viewOnly draws the Save button hidden, as Form.cshtml does for a view-only form.
function shortcutPage({ viewOnly = false } = {}) {
    return '<html><body><a id="outside" href="#">Outside</a>'
        + '<form data-app-form data-api="/api/forms/test" data-key-parameter="id" novalidate>'
        + '<div class="app-form-message" role="status" aria-live="polite"></div><div class="app-form-errors" hidden></div><fieldset class="app-form-body" disabled>'
        + '<label for="ref">Reference</label><input id="ref" data-field="ref" data-kind="text" data-readonly="false" type="text">'
        + '<div class="app-form-field"><label for="unit-picker">Unit</label><div data-app-search-select class="app-search-select">'
        + '<input type="hidden" id="unit" data-field="unit" data-kind="text"><select id="unit-picker" data-allow-free-text="true">'
        + '<option value="4W">4 Wing</option><option value="1CAD">1 Canadian Air Division</option></select></div></div>'
        + `<button data-save${viewOnly ? " hidden" : ""}>Save</button></fieldset></form>`
        + '<script type="module" src="/App_Plugins/AppBlocks.BasicListFormComponents/search-select-field.js"></script>'
        + '<script type="module" src="/App_Plugins/ApplicationBlocks/runtime.js"></script></body></html>';
}

async function openShortcut(browser, options = {}) {
    const page = await browser.newPage();
    const errors = [], saves = [];
    let release = () => {};
    page.on("pageerror", error => errors.push(error.message));
    const record = { key: "1", values: { ref: "DOA-2026-0042", unit: "4W" }, capabilities: { update: !options.viewOnly } };
    await page.route("**/*", async route => {
        const path = new URL(route.request().url()).pathname;
        const asset = await runtimeAsset(path);
        if (asset) return route.fulfill(asset);
        if (path.startsWith("/api/forms/")) {
            if (route.request().method() !== "GET") {
                saves.push(route.request().postDataJSON().values);
                Object.assign(record.values, saves.at(-1));
                // A save waits until the test lets it answer, so a second shortcut can arrive while it is under way.
                if (options.hold) await new Promise(resolve => { release = resolve; });
            }
            return route.fulfill({ json: { record, antiforgeryToken: "token", definitionVersion: "1" } });
        }
        return route.fulfill({ contentType: "text/html", body: shortcutPage(options) });
    });
    await page.goto("http://localhost/form?id=1");
    await page.waitForFunction(() => document.querySelector("#ref").value === "DOA-2026-0042" && !document.querySelector(".app-form-body").disabled);
    return { page, errors, saves, release: () => release() };
}

// Whether the page's listeners prevented a Ctrl+S sent to the focused element, the browser's own Save dialog being what runs otherwise.
const shortcutPrevented = (page, meta = false) => page.evaluate(meta => {
    const event = new KeyboardEvent("keydown", { key: "s", ctrlKey: !meta, metaKey: meta, bubbles: true, cancelable: true });
    (document.activeElement ?? document.body).dispatchEvent(event);
    return event.defaultPrevented;
}, meta);

test("Ctrl+S and Cmd+S save the form being edited, with what was typed into a searchable select", async () => {
    const browser = await launch();
    try {
        const { page, errors, saves } = await openShortcut(browser);
        await page.locator("#ref").fill("DOA-2026-0043");
        await page.keyboard.press("Control+KeyS");
        await page.waitForFunction(() => document.querySelector(".app-form-message").textContent === "Saved.");
        assert.equal(saves.length, 1);
        assert.equal(saves[0].ref, "DOA-2026-0043");

        // Text typed into a searchable select that takes free text is committed before the form reads its values.
        const unit = page.getByRole("combobox", { name: "Unit" }).and(page.locator("input"));
        await unit.focus();
        await page.keyboard.type("19 Wing");
        await page.keyboard.press("Control+KeyS");
        await page.waitForFunction(() => document.querySelector(".app-form-message").textContent === "Saved.");
        assert.equal(saves.length, 2);
        assert.equal(saves[1].unit, "19 Wing");

        // With the focus outside the form, the shortcut saves the form displayed on the page.
        await page.locator("#ref").fill("DOA-2026-0044");
        await page.locator("#outside").focus();
        assert.equal(await shortcutPrevented(page, true), true);
        await page.waitForFunction(() => document.querySelector("#ref").value === "DOA-2026-0044" && document.querySelector(".app-form-message").textContent === "Saved.");
        assert.equal(saves.length, 3);
        assert.equal(saves[2].ref, "DOA-2026-0044");
        assert.deepEqual(errors, []);

        // A second shortcut while a save is under way sends nothing and keeps the browser's Save dialog closed.
        const held = await openShortcut(browser, { hold: true });
        await held.page.locator("#ref").fill("DOA-2026-0045");
        await held.page.keyboard.press("Control+KeyS");
        await held.page.waitForFunction(() => document.querySelector(".app-form-body").disabled);
        assert.equal(await shortcutPrevented(held.page), true);
        await held.page.waitForTimeout(200);
        assert.equal(held.saves.length, 1);
        held.release();
        await held.page.waitForFunction(() => document.querySelector(".app-form-message").textContent === "Saved.");
        assert.equal(held.saves.length, 1);
        assert.deepEqual(held.errors, []);
    } finally { await browser.close(); }
});

test("Ctrl+S leaves the browser's shortcut alone on a form with no Save button to show", async () => {
    const browser = await launch();
    try {
        const { page, errors, saves } = await openShortcut(browser, { viewOnly: true });
        await page.locator("#ref").focus();
        assert.equal(await shortcutPrevented(page), false);
        await page.waitForTimeout(200);
        assert.equal(saves.length, 0);
        assert.deepEqual(errors, []);
    } finally { await browser.close(); }
});

// A form page as Form.cshtml draws it, with its Return page in data-return and on its Cancel link, a Delete button, and a sidebar
// form beside it whose own Cancel closes it.
function returnPage() {
    const form = (api, inner) => `<form data-app-form data-api="${api}" data-key-parameter="id" data-return="/done" novalidate>`
        + '<div class="app-form-message" role="status"></div><div class="app-form-errors" hidden></div><fieldset class="app-form-body" disabled>'
        + `${inner}<div class="app-form-actions"><button type="submit" data-save>Save</button><a href="/done" data-app-cancel>Cancel</a>`
        + '<button type="button" data-delete hidden>Delete</button></div></fieldset></form>';
    return '<html><body>'
        + form("/api/forms/case", '<label for="ref">Reference</label><input id="ref" data-field="ref" data-kind="text" data-readonly="false" type="text">')
        + '<button type="button" data-open-panel="panel">Edit note</button><dialog id="panel" data-app-form-panel><header class="app-panel-header"><button data-panel-close>Close</button></header>'
        + form("/api/forms/note", '<label for="note">Note</label><input id="note" data-field="note" data-kind="text" data-readonly="false" type="text">') + '</dialog>'
        + '<script type="module" src="/App_Plugins/ApplicationBlocks/runtime.js"></script></body></html>';
}

async function openReturn(browser, search) {
    const page = await browser.newPage();
    const errors = [];
    page.on("pageerror", error => errors.push(error.message));
    const record = { key: "1", checksum: "1", values: { ref: "DOA-2026-0042", note: "" }, capabilities: { update: true, delete: true } };
    await page.route("**/*", async route => {
        const path = new URL(route.request().url()).pathname;
        const asset = await runtimeAsset(path);
        if (asset) return route.fulfill(asset);
        if (path.startsWith("/api/forms/")) return route.request().method() === "DELETE" ? route.fulfill({ status: 204 })
            : route.fulfill({ json: { record, antiforgeryToken: "token", definitionVersion: "1" } });
        if (path === "/done" || path.startsWith("/staff/")) return route.fulfill({ contentType: "text/html", body: `<p id="arrived">${path}</p>` });
        return route.fulfill({ contentType: "text/html", body: returnPage() });
    });
    await page.goto("http://localhost/case" + search);
    await page.waitForFunction(() => document.querySelector("#ref").value === "DOA-2026-0042");
    return { page, errors };
}

test("a same-site return parameter is where Cancel and a delete lead; anything else leaves the Return page", async () => {
    const browser = await launch();
    try {
        let { page, errors } = await openReturn(browser, "?id=1&return=" + encodeURIComponent("/staff/all/?status=open"));
        const cancel = page.locator("form[data-api='/api/forms/case'] [data-app-cancel]");
        assert.equal(await cancel.getAttribute("href"), "/staff/all/?status=open");
        // The sidebar closes on Cancel, so its link keeps the Return page.
        await page.getByRole("button", { name: "Edit note" }).click();
        await page.locator("#note").waitFor();
        assert.equal(await page.locator("#panel [data-app-cancel]").getAttribute("href"), "/done");
        await page.locator("#panel [data-panel-close]").click();

        // Cancel is a link, so it asks first when the form has changes not yet saved.
        await page.locator("#ref").fill("DOA-2026-0043");
        let asked = false;
        page.once("dialog", dialog => { asked = dialog.type() === "beforeunload"; return dialog.dismiss(); });
        await cancel.click();
        await page.waitForTimeout(300);
        assert.equal(asked, true);
        assert.equal(new URL(page.url()).pathname, "/case");

        // A delete leads there too, and does not ask about the changes it discards.
        page.on("dialog", dialog => dialog.type() === "confirm" ? dialog.accept() : (asked = "again", dialog.dismiss()));
        await page.locator("form[data-api='/api/forms/case'] [data-delete]").click();
        await page.locator("#arrived").waitFor();
        assert.equal(new URL(page.url()).pathname + new URL(page.url()).search, "/staff/all/?status=open");
        assert.equal(asked, true, "leaving after the delete did not ask");
        assert.deepEqual(errors, []);

        for (const value of ["//other.example/", "/\\other.example/", "https://other.example/", "/\t/other.example/", "staff/all/", null]) {
            ({ page, errors } = await openReturn(browser, "?id=1" + (value === null ? "" : "&return=" + encodeURIComponent(value))));
            assert.equal(await page.locator("form[data-api='/api/forms/case'] [data-app-cancel]").getAttribute("href"), "/done", String(value));
            assert.deepEqual(errors, []);
        }
    } finally { await browser.close(); }
});
