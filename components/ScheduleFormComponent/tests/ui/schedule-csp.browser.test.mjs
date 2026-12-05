import assert from 'node:assert/strict';
import { test, before, after } from 'node:test';
import { existsSync } from 'node:fs';
import { chromium } from "@playwright/test";
import { runtimeAsset } from '../../../../tests/ui/runtime-assets.mjs';

// The blocks' markup under a strict nonce-based Content Security Policy. The page copies what Items.cshtml, Layout.cshtml
// and ScheduleBody.cshtml render: grid geometry in data attributes, a block a Visibility condition hides as hidden plus
// app-block-invisible, and a schedule's positions and colours in one style element carrying the nonce. Any
// securitypolicyviolation fails the test. ScheduleStylesTests verifies the rules the server writes.
let browser;
before(async () => { browser = await chromium.launch({ headless: true, ...(existsSync(chromium.executablePath()) ? {} : { executablePath: process.env.BROWSER_PATH || 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe' }) }); });
after(async () => browser?.close());

const nonce = 'c3RyaWN0LW5vbmNl';
const policy = `default-src 'self'; script-src 'self' 'nonce-${nonce}'; style-src 'self' 'nonce-${nonce}'; img-src 'self' data:; object-src 'none'; base-uri 'none'`;
const columns = Array.from({ length: 10 }, (_, index) => index);
const cell = (tag, column) => {
    const marked = column === 1;
    const attributes = tag === 'th' ? ` scope="col" class="app-schedule-col${marked ? ' app-schedule-col--marked' : ''}"` : ` class="app-schedule-cell${marked ? ' app-schedule-col--marked' : ''}"`;
    const bar = tag === 'td' && column === 3
        ? '<span id="schedule-csp-bar-1" class="app-schedule-bar" data-key="k1"><span class="app-schedule-bar__label">Ada</span><span class="app-schedule-bar__details">: Room 1, 4 Nov 2026 to 5 Nov 2026</span></span>'
        : tag === 'th' ? `<span class="app-schedule-day">${column + 1}</span>` : '';
    return `<${tag}${attributes}${marked ? ' data-column="1"' : ''}>${bar}</${tag}>`;
};
// A theme that sets display on grid items, which must not reveal a hidden block.
const page = `<!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width"><title>Strict policy</title>
    <link rel="stylesheet" href="/App_Plugins/ApplicationBlocks/runtime.css" nonce="${nonce}"><link rel="stylesheet" href="/App_Plugins/ApplicationBlocks/schedule.css" nonce="${nonce}">
    <style nonce="${nonce}">.ah-grid { display: grid; grid-template-columns: repeat(var(--umb-block-grid--grid-columns, 1), minmax(0, 1fr)); }
        .ah-grid__item { display: block; grid-column-end: span min(var(--umb-block-grid--item-column-span, 1), var(--umb-block-grid--grid-columns, 1)); }</style></head>
    <body><main class="application-blocks">
    <div class="ah-grid umb-block-grid__layout-container" data-grid-columns="12">
        <div id="half" class="ah-grid__item umb-block-grid__layout-item" data-content-element-type-alias="appRichText" data-col-span="6" data-row-span="1"><p>Half</p></div>
        <div id="hidden-item" class="ah-grid__item app-block-invisible umb-block-grid__layout-item" data-content-element-type-alias="appRichText" data-col-span="6" data-row-span="1" hidden="hidden"><p>Hidden</p></div>
        <div id="hidden-markup" class="app-block-invisible" hidden><p>Hidden markup</p></div>
        <div id="wide" class="ah-grid__item umb-block-grid__layout-item" data-content-element-type-alias="appColumns" data-col-span="40" data-row-span="30">
            <div id="layout" class="ah-layout ah-layout--two-columns ah-layout--split-4-8 umb-block-grid__area-container" data-layout="appColumns" data-area-grid-columns="12">
                <div id="area" class="ah-area ah-area--left umb-block-grid__area" data-area-alias="left" data-area-col-span="4" data-area-row-span="1">
                    <div class="ah-grid umb-block-grid__layout-container" data-grid-columns="6"><p>Left</p></div>
                </div>
            </div>
            <section class="app-schedule ah-schedule" id="schedule-csp" data-app-schedule data-scale="days"><style nonce="${nonce}">#schedule-csp [data-column="1"] { --ah-mark: #123456; }
#schedule-csp-row-1 { --ah-lanes: 2; --ah-row: #b00020; --ah-row-text: #fff; }
#schedule-csp-bar-1 { --ah-span: 2; --ah-lane: 1; --ah-bar: #00ff00; }
</style><div class="app-schedule-scroll ah-schedule__scroll"><table class="app-schedule-table app-schedule-table--days"><caption class="app-schedule-caption">Rooms</caption>
                <thead><tr><th scope="col" class="app-schedule-corner"><span class="app-schedule-label"></span></th>${columns.map(column => cell('th', column)).join('')}</tr></thead>
                <tbody class="app-schedule-group"><tr id="schedule-csp-row-1" class="app-schedule-row" data-row-key="r1"><th scope="row" class="app-schedule-row-label"><span class="app-schedule-label">Room 1</span></th>${columns.map(column => cell('td', column)).join('')}</tr></tbody>
            </table></div></section>
        </div>
    </div></main>
    <script type="module" src="/App_Plugins/ApplicationBlocks/runtime.js" nonce="${nonce}"></script><script type="module" src="/App_Plugins/ApplicationBlocks/schedule.js" nonce="${nonce}"></script></body></html>`;

test('the rendered blocks work under a strict nonce policy without one violation', async () => {
    const tab = await browser.newPage({ viewport: { width: 1000, height: 700 } });
    const errors = [];
    tab.on('pageerror', error => errors.push(error.message));
    await tab.addInitScript(() => {
        window.violations = [];
        document.addEventListener('securitypolicyviolation', event => window.violations.push({ directive: event.violatedDirective, blocked: event.blockedURI, sample: event.sample }));
    });
    await tab.route('**/*', async route => {
        const url = new URL(route.request().url());
        const asset = await runtimeAsset(url.pathname);
        if (asset) return route.fulfill(asset);
        if (url.pathname === '/strict/') return route.fulfill({ contentType: 'text/html; charset=utf-8', headers: { 'Content-Security-Policy': policy }, body: page });
        return route.fulfill({ status: 404, body: '' });
    });
    try {
        await tab.goto('http://localhost/strict/');
        await tab.locator('#schedule-csp .app-schedule-tooltip').waitFor({ state: 'attached' });
        const seen = await tab.evaluate(() => {
            const read = (selector, property) => getComputedStyle(document.querySelector(selector)).getPropertyValue(property).trim();
            return {
                columns: read('.ah-grid', '--umb-block-grid--grid-columns'),
                half: read('#half', '--umb-block-grid--item-column-span'),
                halfWidth: Math.round(document.querySelector('#half').getBoundingClientRect().width / document.querySelector('.ah-grid').getBoundingClientRect().width * 100),
                hiddenItem: getComputedStyle(document.querySelector('#hidden-item')).display,
                hiddenMarkup: getComputedStyle(document.querySelector('#hidden-markup')).display,
                // A span and a row span above runtime.css's cap take its defaults: the grid's columns and one row.
                wideSpan: read('#wide', '--umb-block-grid--item-column-span'),
                wideRowSpan: read('#wide', '--umb-block-grid--item-row-span'),
                wideWidth: Math.round(document.querySelector('#wide').getBoundingClientRect().width),
                gridWidth: Math.round(document.querySelector('.ah-grid').getBoundingClientRect().width),
                areaColumns: read('#layout', '--umb-block-grid--area-grid-columns'),
                areaSpan: read('#area', '--umb-block-grid--area-column-span'),
                areaRowSpan: read('#area', '--umb-block-grid--area-row-span'),
                barSpan: read('#schedule-csp-bar-1', '--ah-span'),
                barLane: read('#schedule-csp-bar-1', '--ah-lane'),
                barColor: getComputedStyle(document.querySelector('#schedule-csp-bar-1')).backgroundColor,
                lanes: read('#schedule-csp-row-1', '--ah-lanes'),
                rowColor: getComputedStyle(document.querySelector('#schedule-csp-row-1 th')).backgroundColor,
                mark: read('#schedule-csp td[data-column="1"]', '--ah-mark'),
                tabStops: document.querySelectorAll('#schedule-csp .app-schedule-bar[tabindex]').length,
            };
        });
        assert.deepEqual(await tab.evaluate(() => window.violations), []);
        assert.deepEqual(errors, []);
        assert.deepEqual([seen.columns, seen.half, seen.hiddenItem, seen.hiddenMarkup], ['12', '6', 'none', 'none']);
        assert.ok(Math.abs(seen.halfWidth - 50) <= 1, `a six-column item takes half of twelve columns: ${seen.halfWidth}%`);
        assert.deepEqual([seen.wideSpan, seen.wideRowSpan], ['12', '1']);
        assert.equal(seen.wideWidth, seen.gridWidth, 'an item whose span is above the cap fills its row');
        assert.deepEqual([seen.areaColumns, seen.areaSpan, seen.areaRowSpan], ['12', '4', '1']);
        assert.deepEqual([seen.barSpan, seen.barLane, seen.barColor, seen.lanes, seen.rowColor, seen.mark], ['2', '1', 'rgb(0, 255, 0)', '2', 'rgb(176, 0, 32)', '#123456']);
        assert.equal(seen.tabStops, 0);

        // The policy is enforced: a style attribute in markup is reported, so the empty list above means something.
        await tab.evaluate(() => { document.querySelector('main').insertAdjacentHTML('beforeend', '<p id="control" style="color: red">Control</p>'); });
        await tab.waitForFunction(() => window.violations.length > 0);
        assert.match((await tab.evaluate(() => window.violations))[0].directive, /^style-src/);
    } finally { await tab.close(); }
});
