import { umbracoAssets } from "./umbraco-assets.mjs";
import { backofficeRoute } from "./backoffice-harness.mjs";
import assert from 'node:assert/strict';
import { test, before, after } from 'node:test';
import { readFile } from 'node:fs/promises';
import { existsSync } from 'node:fs';
import { resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('../../', import.meta.url));
import { chromium } from "@playwright/test";
const assets = resolve(umbracoAssets, 'umbraco/backoffice');
let browser;
before(async () => { browser = await chromium.launch({ headless: true, ...(existsSync(chromium.executablePath()) ? {} : { executablePath: process.env.BROWSER_PATH || 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe' }) }); });
after(async () => browser?.close());

const uploads = {
    alias: 'uploads', title: 'File uploads', connection: 'AppBlocks database (AppBlocksDb)', provider: 'sqlServer', databaseType: 'SQL Server', state: 'action',
    summary: 'The tables are missing and this account is not allowed to create them.', lost: 'Without them, Attachments blocks show a notice.',
    tables: [{ name: 'APP_ATTACHMENT', state: 'missing', required: true }, { name: 'APP_ATTACHMENT_LINK', state: 'missing', required: true }],
    grantText: 'Run this in the database as its owner.', grantSql: 'GRANT CREATE TABLE TO [site];\n', hasScript: true,
};
const saved = {
    alias: 'saved-views', title: 'Saved report views', connection: 'AppBlocks database (AppBlocksDb)', provider: 'sqlServer', databaseType: 'SQL Server', state: 'ready',
    summary: 'The tables are in place and this account can use them.', lost: 'Without them, people cannot save views.',
    tables: [{ name: 'IR_SAVED_REPORTS', state: 'ready', required: true }, { name: 'IR_ADMINISTRATORS', state: 'missing', required: false }],
    grantText: 'Run this in the database as its owner.', grantSql: 'GRANT CREATE TABLE TO [site];\n', hasScript: true,
};
const unsupported = { ...uploads, provider: 'postgres', databaseType: 'PostgreSQL', state: 'unsupported', summary: 'File uploads run on SQLite and SQL Server only. Set Attachments:Connection.', grantText: null, grantSql: null, hasScript: false };

async function mountDashboard({ features = [uploads, saved], search = '', forbidden = false } = {}) {
    const page = await browser.newPage();
    const errors = [], calls = [];
    page.on('pageerror', error => errors.push(error.message));
    await page.route('**/*', async route => {
        if (await backofficeRoute(route, assets, "setup-token")) return;
        const url = new URL(route.request().url()), path = url.pathname;
        const js = body => route.fulfill({contentType:'text/javascript', body});
        if (path === '/sub/dashboard') return route.fulfill({contentType:'text/html', body:`<script type="importmap">{"imports":{ "@umbraco-cms/backoffice/http-client":"/http-client.js", "@umbraco-cms/backoffice/repository":"/repository.js",
            "@umbraco-cms/backoffice/lit-element":"/umb.js", "@umbraco-cms/backoffice/auth":"/umb.js", "@umbraco-cms/backoffice/components":"/components.js",
            "@umbraco-cms/backoffice/extension-registry":"/extension-registry.js",
            "@umbraco-cms/backoffice/external/lit":"/vendor/lit/index.js", "@umbraco-cms/backoffice/external/marked":"/vendor/marked/index.js",
            "@umbraco-cms/backoffice/external/dompurify":"/vendor/dompurify/index.js"
        }}</script><script type="module" src="/workspace-harness.js"></script><appblocks-dashboard></appblocks-dashboard>`});
        if (path.startsWith('/vendor/')) return js(await readFile(resolve(assets, 'external', path.slice('/vendor/'.length)), 'utf8'));
        if (path === '/umb.js') return js(`import {LitElement} from '/vendor/lit/index.js';
            export class UmbLitElement extends LitElement { consumeContext(token, callback) { queueMicrotask(() => callback({getLatestToken: async () => 'setup-token'})); } }
            export const UMB_AUTH_CONTEXT='auth';`);
        if (path === '/components.js') return js(`customElements.define('uui-tab', class extends HTMLElement { connectedCallback() { this.setAttribute('role', 'tab'); } });`);
        if (path.includes('/App_Plugins/')) return js(await readFile(resolve(root, 'src/AppBlocks/wwwroot', path.slice('/sub/'.length)), 'utf8'));
        if (path.includes('/database-setup')) {
            calls.push({ path, authorization: route.request().headers().authorization, method: route.request().method() });
            if (forbidden) return route.fulfill({status:403, contentType:'application/json', body:'{}'});
            if (path.endsWith('/script')) return route.fulfill({contentType:'text/plain', body:'-- AppBlocks: File uploads\nCREATE TABLE dbo.APP_ATTACHMENT;\n'});
            return route.fulfill({contentType:'application/json', body:JSON.stringify(features)});
        }
        const data = path.endsWith('/forms') ? {forms:[], problems:[]} : [];
        return route.fulfill({contentType:'application/json', body:JSON.stringify(data)});
    });
    await page.goto('http://localhost/sub/dashboard' + search);
    await page.waitForFunction(() => document.querySelector('appblocks-dashboard')?.loading === false);
    return {page, errors, calls};
}

test('the setup tab shows each feature, both remedies, and a script to view and download', async () => {
    const {page, errors, calls} = await mountDashboard();
    assert.equal(calls.length, 0, 'The databases are not looked at until the tab is opened');
    await page.getByRole('tab', {name:'Database setup', exact:true}).click();
    const box = page.locator('[data-feature="uploads"]');
    await box.getByRole('heading', {name:'File uploads', exact:true}).waitFor();
    assert.equal(calls[0].path, '/sub/umbraco/management/api/v1/appblocks/database-setup');
    assert.equal(calls[0].authorization, 'Bearer setup-token');
    assert.equal(calls[0].method, 'GET');
    await box.getByText('AppBlocks database (AppBlocksDb)', {exact:true}).waitFor();
    await box.getByText('SQL Server', {exact:true}).waitFor();
    await box.getByText('Needs setup', {exact:true}).waitFor();
    await box.getByText('APP_ATTACHMENT_LINK', {exact:true}).waitFor();
    assert.equal(await box.getByText('Not found', {exact:true}).count(), 2);
    await box.getByText('Without them, Attachments blocks show a notice.', {exact:true}).waitFor();

    // Needing setup, both remedies are open.
    await box.getByRole('heading', {name:'Option 1: let AppBlocks create the tables', exact:true}).waitFor();
    assert.match(await box.locator('pre code').first().textContent(), /GRANT CREATE TABLE TO \[site\]/);
    await box.getByRole('button', {name:'View script', exact:true}).click();
    await box.getByLabel('Script', {exact:true}).waitFor();
    assert.match(await box.getByLabel('Script', {exact:true}).textContent(), /CREATE TABLE dbo\.APP_ATTACHMENT/);
    assert.equal(calls.at(-1).path, '/sub/umbraco/management/api/v1/appblocks/database-setup/uploads/script');
    const downloaded = page.waitForEvent('download');
    await box.getByRole('button', {name:'Download script', exact:true}).click();
    assert.equal((await downloaded).suggestedFilename(), 'appblocks-uploads-sqlServer.sql');

    // A ready feature keeps them folded away, and says what its optional table is for.
    const ready = page.locator('[data-feature="saved-views"]');
    await ready.getByText('Ready', {exact:true}).waitFor();
    await ready.getByText('Used only by the saved report administration page.', {exact:true}).waitFor();
    assert.equal(await ready.locator('details').evaluate(element => element.open), false);
    assert.deepEqual(errors, []);
    await page.close();
});

test('an unsupported upload store shows why and no remedies it cannot use', async () => {
    const {page, errors} = await mountDashboard({ features:[unsupported] });
    await page.getByRole('tab', {name:'Database setup', exact:true}).click();
    const box = page.locator('[data-feature="uploads"]');
    await box.getByText('Not supported here', {exact:true}).waitFor();
    await box.getByText('PostgreSQL', {exact:true}).waitFor();
    await box.getByText(/Set Attachments:Connection/).waitFor();
    assert.equal(await box.getByRole('button', {name:'View script', exact:true}).count(), 0);
    assert.equal(await box.locator('details').count(), 0);
    assert.deepEqual(errors, []);
    await page.close();
});

test('the tab opens from the address the notices link to, and refreshes', async () => {
    const {page, errors, calls} = await mountDashboard({ search:'?view=setup' });
    await page.locator('[data-feature="uploads"]').getByRole('heading', {name:'File uploads', exact:true}).waitFor();
    assert.equal(calls.length, 1);
    await page.getByRole('button', {name:'Refresh'}).or(page.locator('uui-button[label="Refresh"]')).first().click();
    for (let i = 0; i < 100 && calls.length < 2; i++) await page.waitForTimeout(50);
    assert.equal(calls.length, 2);
    assert.deepEqual(errors, []);
    await page.close();
});

test('someone who is not an administrator gets the screen\'s refusal, not a broken page', async () => {
    const {page, errors} = await mountDashboard({ forbidden:true });
    await page.getByRole('tab', {name:'Database setup', exact:true}).click();
    await page.getByRole('alert').getByText(/You do not have permission/).waitFor();
    assert.deepEqual(errors, []);
    await page.close();
});
