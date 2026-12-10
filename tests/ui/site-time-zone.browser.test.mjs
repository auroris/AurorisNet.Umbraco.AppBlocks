import assert from "node:assert/strict";
import { test } from "node:test";
import { existsSync } from "node:fs";
import { runtimeAsset } from "./runtime-assets.mjs";
import { chromium } from "@playwright/test";

// A form on a site whose time zone is New York, opened in a browser whose own clock is Tokyo's: the fields read and write New York
// wall time, a Display value shows the moment on that clock, and an untouched field saves the value it was given.
test("date-and-time fields follow the site's time zone, not the browser's", async () => {
    const browser = await chromium.launch({ headless: true, ...(existsSync(chromium.executablePath()) ? {} : { executablePath: process.env.BROWSER_PATH || "C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe" }) });
    try {
        const context = await browser.newContext({ timezoneId: "Asia/Tokyo", locale: "en-US" });
        const page = await context.newPage();
        const errors = [], submissions = [];
        page.on("pageerror", error => errors.push(error.message));
        // 05:30Z on 1 November 2026 is 01:30 in New York, the first of the two; 14:00Z on 1 July is 10:00 there.
        const record = { key: "1", values: { starts: "2026-11-01T05:30:00Z", filed: "2026-07-01T14:00:00Z" }, capabilities: { update: true } };
        await page.route("**/*", async route => {
            const path = new URL(route.request().url()).pathname;
            const asset = await runtimeAsset(path);
            if (asset) return route.fulfill(asset);
            if (path.startsWith("/api/forms/")) {
                if (route.request().method() !== "GET") submissions.push(route.request().postDataJSON().values);
                return route.fulfill({ json: { record, antiforgeryToken: "token", definitionVersion: "1" } });
            }
            return route.fulfill({ contentType: "text/html", body: '<html><head><meta name="appblocks-time-zone" content="America/New_York"></head><body>'
                + '<form data-app-form data-api="/api/forms/test" data-key-parameter="id" novalidate><div class="app-form-message"></div><div class="app-form-errors"></div>'
                + '<fieldset class="app-form-body" disabled><div class="app-form-field"><label for="starts">Starts</label>'
                + '<input id="starts" data-field="starts" data-kind="datetime" data-readonly="false" type="datetime-local" aria-describedby="starts-help"><small id="starts-help"></small></div>'
                + '<div class="app-form-field"><label for="filed">Filed</label><input id="filed" data-field="filed" data-kind="datetime" data-readonly="true" type="text" readonly></div>'
                + '<button data-save>Save</button></fieldset></form><script type="module" src="/App_Plugins/ApplicationBlocks/runtime.js"></script></body></html>' });
        });
        await page.goto("http://site.test/form?id=1");
        await page.waitForFunction(() => document.querySelector("#starts").value !== "");
        assert.equal(await page.locator("#starts").inputValue(), "2026-11-01T01:30");
        assert.equal(await page.locator("#starts-zone").textContent(), "America/New_York");
        assert.equal(await page.locator("#starts").getAttribute("aria-describedby"), "starts-help starts-zone");
        assert.match(await page.locator("#filed").inputValue(), /^7\/1\/2026, 10:00:00\sAM$/);

        // Untouched, the field saves the stored moment, not 01:30 read back as some other instant.
        let saved = page.waitForResponse(response => response.request().method() === "PUT");
        await page.locator("[data-save]").click();
        await saved;
        assert.equal(submissions.at(-1).starts, "2026-11-01T05:30:00Z");
        assert.equal("filed" in submissions.at(-1), false);

        // Typed, the wall time is New York's: 09:15 in July is 13:15Z, whatever the browser's own zone.
        await page.locator("#starts").fill("2026-07-02T09:15");
        saved = page.waitForResponse(response => response.request().method() === "PUT");
        await page.locator("[data-save]").click();
        await saved;
        assert.equal(submissions.at(-1).starts, "2026-07-02T13:15:00.000Z");
        assert.deepEqual(errors, []);
    } finally {
        await browser.close();
    }
});
