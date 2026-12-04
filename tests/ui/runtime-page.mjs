import { runtimeAsset } from './runtime-assets.mjs';
import { before, after } from 'node:test';
import { existsSync } from 'node:fs';
import { chromium } from "@playwright/test";
let browser;
before(async () => { browser = await chromium.launch({ headless: true, ...(existsSync(chromium.executablePath()) ? {} : { executablePath: process.env.BROWSER_PATH || 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe' }) }); });
after(async () => browser?.close());

const json = (body, status = 200) => ({ status, contentType: 'application/json', body: JSON.stringify(body) });
const record = (key, values = { title: 'Report' }) => ({ key, checksum: key ? '1' : null, values, capabilities: { create: true, update: true, delete: true } });
const formAnswer = rec => json({ record: rec, definitionVersion: 'v1', antiforgeryToken: 'form-token' });
const form = (inner, { anonymous = false } = {}) => `<form class="app-form" data-app-form data-api="/api/forms/page/form" data-key-parameter="id" data-return="/done"
    ${anonymous ? 'data-anonymous="true"' : ''} novalidate><div class="app-form-message" role="status"></div><div class="app-form-errors" role="alert" tabindex="-1" hidden></div>
    <fieldset class="app-form-body" disabled><label for="title">Title</label><input id="title" name="title" data-field="title">${inner}
    <div class="app-form-actions"><button type="submit" data-save>Save</button><button type="button" data-delete hidden>Delete</button></div></fieldset></form>`;
const tabular = `<section class="app-tabular" data-app-tabular data-api="/api/tabular/page/rows" data-block="rows" data-owner="page" data-key-parameter="id"
    data-read-only="false" data-max-rows="10"><div class="app-tabular-message" role="status"></div><div class="app-tabular-errors" role="alert" tabindex="-1" hidden></div>
    <table class="app-tabular-table"><thead><tr><th scope="col" class="app-tabular-actions-head">Actions</th></tr></thead><tbody></tbody></table>
    <div class="app-tabular-toolbar" hidden><button type="button" form="" data-tabular-add>Add row</button><button type="button" form="" data-tabular-save>Save rows</button></div></section><script type="module" src="/App_Plugins/ApplicationBlocks/tabular.js"></script>`;

/** A page with the given body and head under the path base, whose API is the answer function; every API request is recorded. */
async function mount(body, answer, { head = '', lang = 'en', base = '', timezoneId } = {}) {
    const page = await browser.newPage({ viewport: { width: 1000, height: 700 }, timezoneId });
    const requests = [], errors = [];
    page.on('pageerror', error => errors.push(error.message));
    page.on('dialog', dialog => dialog.accept());
    await page.route('**/*', async route => {
        const request = route.request(), url = new URL(request.url()), path = url.pathname;
        const asset = await runtimeAsset(path); if (asset) return route.fulfill(asset);
        if (path === `${base}/` || path === `${base}/done`) return route.fulfill({ contentType: 'text/html; charset=utf-8', body: `<!doctype html><html lang="${lang}"><head>
            <meta charset="utf-8"><title>Page</title>${head}<link rel="stylesheet" href="${base}/App_Plugins/ApplicationBlocks/runtime.css"></head>
            <body><main class="application-blocks">${path.endsWith('/done') ? '<p>Done</p>' : body}</main></body></html>` });
        const entry = { method: request.method(), path, search: url.search, headers: request.headers(), raw: request.postData(), body: request.headers()['content-type']?.includes('json') ? request.postDataJSON() : null };
        requests.push(entry);
        return route.fulfill(await answer(entry));
    });
    await page.goto(`http://localhost${base}/`);
    return { page, requests, errors };
}
const runtime = base => `<script type="module" src="${base}/App_Plugins/ApplicationBlocks/runtime.js"></script>`;

export { json, record, formAnswer, form, tabular, mount, runtime };
