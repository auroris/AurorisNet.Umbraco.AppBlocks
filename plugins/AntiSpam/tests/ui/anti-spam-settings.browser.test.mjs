import { umbracoAssets } from "../../../../tests/ui/umbraco-assets.mjs";
import { backofficeRoute } from "../../../../tests/ui/backoffice-harness.mjs";
import assert from 'node:assert/strict';
import { test, before, after } from 'node:test';
import { readFile } from 'node:fs/promises';
import { existsSync } from 'node:fs';
import { resolve } from 'node:path';
import { chromium } from "@playwright/test";
const assets = resolve(umbracoAssets, 'umbraco/backoffice');

let browser;
before(async () => { browser = await chromium.launch({ headless: true, ...(existsSync(chromium.executablePath()) ? {} : { executablePath: process.env.BROWSER_PATH || 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe' }) }); });
after(async () => { await browser?.close(); });

// The settings screen, with only the dashboard's own code and a server that answers as told.
async function mountDashboard(services, onSave) {
    const page = await browser.newPage();
    const errors = [], saves = [];
    page.on('pageerror', error => errors.push(error.message));
    await page.route('**/*', async route => {
        if (await backofficeRoute(route, assets, "a-token")) return;
        const url = new URL(route.request().url()), path = url.pathname;
        const js = body => route.fulfill({ contentType: 'text/javascript', body });
        if (path === '/sub/dashboard') return route.fulfill({ contentType: 'text/html', body: `<script type="importmap">{"imports":{ "@umbraco-cms/backoffice/http-client":"/http-client.js", "@umbraco-cms/backoffice/repository":"/repository.js",
            "@umbraco-cms/backoffice/lit-element":"/umb.js", "@umbraco-cms/backoffice/auth":"/umb.js", "@umbraco-cms/backoffice/components":"/components.js",
            "@umbraco-cms/backoffice/extension-registry":"/extension-registry.js",
            "@umbraco-cms/backoffice/external/lit":"/vendor/lit/index.js", "@umbraco-cms/backoffice/external/marked":"/vendor/marked/index.js",
            "@umbraco-cms/backoffice/external/dompurify":"/vendor/dompurify/index.js"
        }}</script><script type="module" src="/workspace-harness.js"></script><appblocks-dashboard></appblocks-dashboard>` });
        if (path.startsWith('/vendor/')) return js(await readFile(resolve(assets, 'external', path.slice('/vendor/'.length)), 'utf8'));
        if (path === '/umb.js') return js(`import {LitElement} from '/vendor/lit/index.js';
            export class UmbLitElement extends LitElement { consumeContext(token, callback) { queueMicrotask(() => callback({getLatestToken: async () => 'a-token'})); } }
            export const UMB_AUTH_CONTEXT='auth';`);
        if (path === '/components.js') return js(`customElements.define('uui-tab', class extends HTMLElement { connectedCallback() { this.setAttribute('role', 'tab'); } });`);
        if (path.endsWith('/anti-spam')) {
            if (route.request().method() === 'POST') { saves.push(route.request().postDataJSON()); services = onSave(saves.at(-1), services); }
            return route.fulfill({ contentType: 'application/json', body: JSON.stringify(services) });
        }
        return route.fulfill({ contentType: 'application/json', body: JSON.stringify(path.endsWith('/forms') ? { forms: [], problems: [] } : []) });
    });
    await page.goto('http://localhost/sub/dashboard');
    await page.waitForFunction(() => document.querySelector('appblocks-dashboard')?.loading === false);
    return { page, errors, saves };
}

test('the settings screen shows whether a secret is set and what is wrong, never a value, and takes new keys', async () => {
    const services = [
        { alias: 'turnstile', name: 'Cloudflare Turnstile', secret: 'none', siteKey: null, siteKeyManaged: false, problem: 'No secret key is set.', problemSince: '2026-10-31T00:00:00Z' },
        { alias: 'hcaptcha', name: 'hCaptcha', secret: 'saved', siteKey: 'public-site-key', siteKeyManaged: false, problem: null, problemSince: null },
        { alias: 'recaptchaV2', name: 'Google reCAPTCHA v2', secret: 'configuration', siteKey: 'configured-key', siteKeyManaged: true, problem: null, problemSince: null },
    ];
    const { page, errors, saves } = await mountDashboard(services, (save, current) => current.map(row => row.alias === save.service ? { ...row, secret: 'saved', problem: null, siteKey: save.siteKey || row.siteKey } : row));
    await page.getByRole('tab', { name: 'Anti-spam' }).click();
    const row = alias => page.locator(`tr[data-service="${alias}"]`);
    await row('turnstile').waitFor();
    assert.match(await row('turnstile').textContent(), /Not set/);
    assert.match(await row('turnstile').getByRole('alert').textContent(), /No secret key is set/);
    assert.match(await row('hcaptcha').textContent(), /Set here, encrypted/);
    assert.match(await row('hcaptcha').textContent(), /public-site-key/);
    assert.match(await row('recaptchaV2').textContent(), /Set in site configuration/);
    // Everything configuration holds, so there is nothing to change here.
    assert.equal(await row('recaptchaV2').getByRole('button').count(), 0);

    await row('hcaptcha').getByRole('button', { name: 'Set keys' }).click();
    const secret = page.getByLabel('Secret key');
    assert.equal(await secret.getAttribute('type'), 'password');
    assert.equal(await secret.inputValue(), '');
    assert.match(await secret.getAttribute('placeholder'), /Leave blank/);
    await page.getByRole('button', { name: 'Remove the saved secret key' }).waitFor();
    await page.getByRole('button', { name: 'Cancel' }).click();

    await row('turnstile').getByRole('button', { name: 'Set keys' }).click();
    await page.getByLabel('Site key').fill('new-site-key');
    await page.getByLabel('Secret key').fill('a-new-secret');
    await page.getByRole('button', { name: 'Save keys' }).click();
    await page.getByText('Cloudflare Turnstile keys saved.').waitFor();
    assert.deepEqual(saves, [{ service: 'turnstile', siteKey: 'new-site-key', secretKey: 'a-new-secret' }]);
    assert.doesNotMatch(await page.locator('appblocks-anti-spam-workspace').evaluate(element => element.shadowRoot.innerHTML), /a-new-secret/);
    assert.match(await row('turnstile').textContent(), /new-site-key/);
    assert.deepEqual(errors, []);
    await page.close();
});
