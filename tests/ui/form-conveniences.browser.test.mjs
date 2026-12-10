import assert from "node:assert/strict";
import { test } from "node:test";
import { existsSync } from "node:fs";
import { runtimeAsset } from "./runtime-assets.mjs";
import { chromium } from "@playwright/test";

const launch = () => chromium.launch({ headless: true, ...(existsSync(chromium.executablePath()) ? {} : { executablePath: process.env.BROWSER_PATH || "C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe" }) });

// A form page as Block.cshtml and BasicField.cshtml draw it: a text field with a Copy button, a select with one, a date field
// with a Today button that a rule can lock, and the Form block's opt-out when asked for.
function formPage({ optOut = false } = {}) {
    const rules = [{ field: "due", action: "Make read only", match: "All", message: "", conditions: [{ field: "status", comparison: "Is", literal: "Closed", otherField: "", kind: "text" }] }];
    return '<html><head><meta name="appblocks-time-zone" content="Pacific/Kiritimati"></head><body>'
        + `<form data-app-form data-api="/api/forms/test" data-key-parameter="id" data-field-rules='${JSON.stringify(rules)}'${optOut ? ' data-unsaved-warning="off"' : ""} novalidate>`
        + '<div class="app-form-message" role="status" aria-live="polite"></div><div class="app-form-errors"></div><fieldset class="app-form-body" disabled>'
        + '<div class="app-form-field"><label for="ref">Reference</label><input id="ref" data-field="ref" data-kind="text" data-readonly="false" type="text">'
        + '<button type="button" class="app-field-copy" form="" data-copy-field="ref" hidden aria-label="Copy Reference">Copy</button></div>'
        + '<div class="app-form-field"><label for="status">Status</label><select id="status" data-field="status" data-kind="text" data-readonly="false">'
        + '<option value=""></option><option value="Open">Open case</option><option value="Closed">Closed case</option></select>'
        + '<button type="button" class="app-field-copy" form="" data-copy-field="status" hidden aria-label="Copy Status">Copy</button></div>'
        + '<div class="app-form-field"><label for="due">Due</label><input id="due" data-field="due" data-kind="date" data-readonly="false" type="date">'
        + '<button type="button" class="app-field-today" form="" data-today-for="due" aria-label="Today: Due">Today</button></div>'
        + '<button data-save>Save</button></fieldset></form><a id="away" href="/elsewhere">Away</a>'
        + '<script type="module" src="/App_Plugins/ApplicationBlocks/runtime.js"></script></body></html>';
}

async function open(browser, options) {
    const context = await browser.newContext({ permissions: ["clipboard-read", "clipboard-write"] });
    const page = await context.newPage();
    const errors = [], saves = [];
    page.on("pageerror", error => errors.push(error.message));
    const record = { key: "1", values: { ref: "DOA-2026-0042", status: "Open", due: "" }, capabilities: { update: true } };
    await page.route("**/*", async route => {
        const path = new URL(route.request().url()).pathname;
        const asset = await runtimeAsset(path);
        if (asset) return route.fulfill(asset);
        if (path.startsWith("/api/forms/")) {
            if (route.request().method() !== "GET") { saves.push(route.request().postDataJSON().values); Object.assign(record.values, saves.at(-1)); }
            return route.fulfill({ json: { record, antiforgeryToken: "token", definitionVersion: "1" } });
        }
        if (path === "/elsewhere") return route.fulfill({ contentType: "text/html", body: "<p>Elsewhere</p>" });
        return route.fulfill({ contentType: "text/html", body: formPage(options) });
    });
    await page.goto("http://localhost/form?id=1");
    await page.waitForFunction(() => document.querySelector("#ref").value === "DOA-2026-0042");
    return { page, errors, saves };
}

// Whether leaving the page now asks first, answered by dismissing the prompt if there is one.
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

        // Kiritimati is UTC+14, so its date is the site's today whatever the browser's own zone.
        const expected = new Date(Date.now() + 14 * 3600000).toISOString().slice(0, 10);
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
