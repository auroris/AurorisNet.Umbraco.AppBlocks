import assert from 'node:assert/strict';
import { test } from 'node:test';
import { json, record, formAnswer, form, tabular, mount, runtime } from './runtime-page.mjs';

const picker = (name, multiple, maxOptions, freeText = false, maxLength) => `<div class="app-form-field"><label for="${name}-picker">${name}</label>
        <div data-app-search-select class="app-search-select" data-required="true">
            <input type="hidden" id="${name}" data-field="${name}" data-kind="${multiple ? 'csv' : 'text'}">
            <select id="${name}-picker" ${multiple ? 'multiple' : ''} data-allow-free-text="${freeText}" ${maxOptions !== undefined ? `data-max-options="${maxOptions}"` : ''} ${maxLength !== undefined ? `data-max-length="${maxLength}"` : ''} aria-describedby="${name}-help">
              <option value="a,b">North East</option><option value="hasOwnProperty">West</option><option value="say &quot;yes&quot;">South</option>
            </select></div><small id="${name}-help">Choose a region</small></div>
        <script type="module" src="/App_Plugins/AppBlocks.BasicListFormComponents/search-select-field.js"></script>`;

test('searchable selects filter by label and save scalar and ordered CSV values', async () => {
    const { page, requests, errors } = await mount(form(picker('Primary', false, 2) + picker('Regions', true, 0)) + runtime(''),
        ({ method, body }) => formAnswer(method === 'GET' ? record('1', { Primary: '', Regions: 'Retired' })
            : { ...record('1', body.values), readOnlyFields: ['Regions'] }));
    try {
        const primary = page.getByRole('combobox', { name: 'Primary' }).and(page.locator('input'));
        const regions = page.getByRole('combobox', { name: 'Regions' });
        await primary.waitFor();
        assert.equal(await page.locator('link[href$="tom-select.css"]').count(), 1);
        await page.locator('[data-save]').click();
        assert.equal(await primary.evaluate(el => el.validationMessage), 'Select an available choice.');
        assert.equal(requests.filter(r => r.method === 'PUT').length, 0);
        // Primary caps visible dropdown options at 2; Regions (0) shows all 3.
        await primary.press('ArrowDown');
        const primaryMatches = page.getByRole('listbox', { name: 'Primary' });
        await primaryMatches.getByRole('option', { name: 'North East' }).waitFor();
        assert.equal(await primaryMatches.getByRole('option').count(), 2);
        await primary.fill('north');
        await primaryMatches.getByRole('option', { name: 'North East' }).waitFor();
        await primaryMatches.getByRole('option', { name: 'West' }).waitFor({ state: 'hidden' });
        await primary.press('Enter');
        assert.equal(await page.locator('#Primary').inputValue(), 'a,b');

        await page.locator('.item').filter({ hasText: 'Retired (current value)' }).getByRole('button').click();
        await regions.fill('retired');
        await page.getByText('No matching choices').waitFor();
        await regions.fill('');
        assert.equal(await page.getByRole('listbox', { name: 'Regions' }).getByRole('option').count(), 3);
        for (const label of ['West', 'North East', 'South']) {
            await regions.fill(label);
            await page.getByRole('listbox', { name: 'Regions' }).getByRole('option', { name: label, exact: true }).click();
        }
        await regions.press('Escape');
        await page.locator('[data-save]').click();
        await page.getByText('Saved.', { exact: true }).waitFor();
        assert.deepEqual(requests.at(-1).body.values, { title: null, Primary: 'a,b', Regions: 'hasOwnProperty,"a,b","say ""yes"""' });
        assert.deepEqual(requests.at(-1).body.formData, {});
        assert.equal(await page.locator('.app-search-select .item').count(), 4);
        assert.ok(await regions.isDisabled());
        assert.deepEqual(errors, []);
    } finally { await page.close(); }
});

test('free-text selects commit typed entries, keep suggested keys, and reload mixed CSV values', async () => {
    let current = record(null, { Primary: 'Initial custom unit', Regions: '' });
    const { page, requests, errors } = await mount(form(picker('Primary', false, 50, true, 40) + picker('Regions', true, 50, true, 40)) + runtime(''),
        ({ method, body }) => {
            if (method !== 'GET') current = record('1', body.values);
            return formAnswer(current);
        });
    try {
        const primary = page.getByRole('combobox', { name: 'Primary' });
        const regions = page.getByRole('combobox', { name: 'Regions' });
        const choices = page.getByRole('listbox', { name: 'Regions' });
        await page.locator('.item').filter({ hasText: 'Initial custom unit' }).waitFor();
        assert.equal(await primary.getAttribute('maxlength'), '40');
        assert.equal(await regions.getAttribute('maxlength'), null);
        await regions.fill('North East');
        await choices.getByRole('option', { name: 'North East', exact: true }).click();
        const custom = 'New, "West" <tag>';
        await regions.fill(`  ${custom}  `);
        await choices.getByRole('option', { name: `Use “${custom}”` }).waitFor();
        await regions.press('Enter');
        await regions.press('Escape');
        await page.getByText('Primary', { exact: true }).click();
        await primary.fill('  __proto__  ');
        await page.locator('[data-save]').click();
        await page.getByText('Saved.', { exact: true }).waitFor();
        assert.deepEqual(requests.at(-1).body.values, { title: null, Primary: '__proto__', Regions: '"a,b","New, ""West"" <tag>"' });
        await page.reload();
        await page.locator('.item').filter({ hasText: '__proto__' }).waitFor();
        assert.equal(await page.locator('.item').filter({ hasText: custom }).count(), 1);
        assert.equal(await page.locator('.item tag').count(), 0);
        await page.getByText('Primary', { exact: true }).click();
        await primary.fill('  west  ');
        await primary.press('Tab');
        assert.equal(await page.locator('#Primary').inputValue(), 'hasOwnProperty');
        // A label can give the input focus and a fast edit can leave it in the same browser task.
        await primary.evaluate(input => {
            input.labels[0].click();
            input.value = 'New unit';
            input.dispatchEvent(new Event('input', { bubbles: true }));
            document.querySelector('#title').focus();
        });
        assert.equal(await page.locator('#Primary').inputValue(), 'New unit');
        assert.deepEqual(errors, []);
    } finally { await page.close(); }
});

test('a directory can prefill an unlisted unit and lock or unlock the visible free-text control', async () => {
    const { page, errors } = await mount(form(picker('Unit', false, 50, true)) + runtime(''), () => formAnswer(record(null, { Unit: '' })));
    try {
        const combo = page.getByRole('combobox', { name: 'Unit' });
        await combo.waitFor();
        const field = page.locator('[data-field="Unit"]');
        await field.evaluate(input => {
            input.value = '401 Sqn';
            input.readOnly = true;
            input.dispatchEvent(new Event('change', { bubbles: true }));
        });
        await page.locator('.item').filter({ hasText: '401 Sqn' }).waitFor();
        assert.equal(await combo.isEditable(), false);
        await page.locator('.item [role=button]').click({ force: true });
        assert.equal(await field.inputValue(), '401 Sqn');
        await field.evaluate(input => { input.readOnly = false; });
        assert.ok(await combo.isEditable());
        await field.evaluate(input => { input.value = ''; input.dispatchEvent(new Event('change', { bubbles: true })); });
        assert.equal(await page.locator('.item').count(), 0);
        assert.deepEqual(errors, []);
    } finally { await page.close(); }
});

test('an unchanged date-time keeps its seconds and offset, while an edit or clear uses the control', async () => {
    for (const [timezoneId, original, shown, typed, edited] of [
        ['UTC', '2026-11-09T14:30:45.678+00:00', '2026-11-09T14:30', '2026-11-09T10:45', '2026-11-09T10:45:00.000Z'],
        // The second 01:30 at the autumn clock change must not become the first 01:30. The change of 2024 is used because it
        // is settled: from 2026 the time-zone data keeps Edmonton at -06:00 all year, so a date there no longer has two 01:30s.
        ['America/Edmonton', '2024-11-03T01:30:45.678-07:00', '2024-11-03T01:30', '2024-11-09T10:45', '2024-11-09T17:45:00.000Z'],
    ]) {
        const { page, requests, errors } = await mount(form('<input id="when" type="datetime-local" data-field="when">') + runtime(''),
            ({ method, body }) => formAnswer(record('7', method === 'GET' ? { title: 'Report', when: original } : body.values)), { timezoneId });
        try {
            await page.locator('#title').fill('Changed title');
            assert.equal(await page.locator('#when').inputValue(), shown);
            await page.getByRole('button', { name: 'Save', exact: true }).click();
            await page.getByText('Saved.', { exact: true }).waitFor();
            assert.equal(requests.at(-1).body.values.when, original);

            await page.locator('#when').fill(typed);
            await page.getByRole('button', { name: 'Save', exact: true }).click();
            await page.getByText('Saved.', { exact: true }).waitFor();
            assert.equal(requests.at(-1).body.values.when, edited);

            await page.locator('#title').fill('Another title');
            await page.getByRole('button', { name: 'Save', exact: true }).click();
            await page.getByText('Saved.', { exact: true }).waitFor();
            assert.equal(requests.at(-1).body.values.when, edited, 'the saved answer becomes the new baseline');

            await page.locator('#when').fill('');
            await page.getByRole('button', { name: 'Save', exact: true }).click();
            await page.getByText('Saved.', { exact: true }).waitFor();
            assert.equal(requests.at(-1).body.values.when, null);
            assert.deepEqual(errors, []);
        } finally { await page.close(); }
    }
});

test('a new form preserves the precision of its date-time default and leaves an empty date-time null', async () => {
    const original = '2026-11-09T14:30:45.678+00:00';
    const { page, requests } = await mount(form(`<input type="datetime-local" data-field="when" data-default="${original}">
        <input type="datetime-local" data-field="empty">`) + runtime(''),
        ({ method, body }) => formAnswer(record(method === 'GET' ? null : '7', method === 'GET' ? { title: '', when: null, empty: null } : body.values)), { timezoneId: 'UTC' });
    try {
        await page.locator('#title').fill('New report');
        await page.getByRole('button', { name: 'Save', exact: true }).click();
        await page.getByText('Saved.', { exact: true }).waitFor();
        assert.deepEqual(requests.at(-1).body.values, { title: 'New report', when: original, empty: null });
    } finally { await page.close(); }
});

test('a delete answered with a body but no record goes back, as no content does', async () => {
    const { page, requests } = await mount(form('') + runtime(''), ({ method }) => method === 'GET' ? formAnswer(record('7')) : json({ record: null }));
    try {
        await page.getByRole('button', { name: 'Delete' }).click();
        await page.waitForURL('http://localhost/done');
        assert.equal(requests.at(-1).method, 'DELETE');
    } finally { await page.close(); }
});

test('a refusal without its own words shows the server\'s detail, and the statuses with words of their own keep them', async () => {
    let status = 422;
    const { page } = await mount(form('') + runtime(''), ({ method }) => method === 'GET' ? formAnswer(record('7'))
        : json(status === 422 ? { title: 'Unprocessable', detail: 'The form definition is not valid.' } : { title: 'Too Many Requests' }, status));
    try {
        await page.getByRole('button', { name: 'Save' }).waitFor({ state: 'visible' });
        await page.getByRole('button', { name: 'Save' }).click();
        await page.locator('.app-form-errors').getByText('The form definition is not valid.').waitFor();
        status = 429;
        await page.getByRole('button', { name: 'Save' }).click();
        await page.locator('.app-form-errors').getByText('That was too many tries. Wait a minute and try again.').waitFor();
    } finally { await page.close(); }
});

test('a tabular save refused for the whole batch shows the messages among its errors', async () => {
    const list = { owner: { alias: 'orders', key: 'page' }, revision: 'r1', canAdd: true, canUpdate: true, canDelete: true, maxRows: 10, antiforgeryToken: 'rows-token',
        fields: [{ key: 'item', label: 'Item', kind: 'text', required: false, readOnly: false }],
        rows: [], newRow: { key: null, checksum: null, values: { item: null }, capabilities: { create: true } } };
    const { page } = await mount(tabular + runtime(''), ({ method }) => method === 'GET' ? json(list) : json({ errors: { x: ["'x' is not a field of the data source."] } }, 400));
    try {
        await page.getByRole('button', { name: 'Add row' }).click();
        await page.locator('tbody input').fill('Bolt');
        await page.getByRole('button', { name: 'Save rows' }).click();
        await page.locator('.app-tabular-errors').getByText("'x' is not a field of the data source.").waitFor();
    } finally { await page.close(); }
});

test('tabular saves disable editing and row actions until success or failure, preserving deleted rows on failure', async () => {
    for (const succeeds of [true, false]) {
        let finishSave;
        const held = new Promise(resolve => { finishSave = resolve; });
        const row = (key, item) => ({ key, checksum: null, values: { item }, capabilities: { update: true, delete: true } });
        const list = { owner: { alias: 'orders', key: 'page' }, revision: 'r1', canAdd: true, canUpdate: true, canDelete: true, maxRows: 10,
            antiforgeryToken: 'rows-token', fields: [{ key: 'item', label: 'Item', kind: 'text', required: false, readOnly: false }],
            rows: [row('1', 'Original'), row('2', 'Remove me')], newRow: { key: null, values: { item: '' }, capabilities: { create: true } } };
        const { page, requests, errors } = await mount(tabular + runtime(''), async ({ method }) => {
            if (method === 'GET') return json(list);
            await held;
            return succeeds ? json({ ...list, rows: [row('1', 'Submitted')] }) : json({ index: 0, errors: { item: ['Try again.'] } }, 422);
        });
        try {
            await page.locator('tbody input').first().fill('Submitted');
            await page.getByRole('button', { name: 'Delete row 2', exact: true }).click();
            const sent = page.waitForRequest(request => request.method() === 'POST');
            await page.getByRole('button', { name: 'Save rows', exact: true }).click();
            await sent;
            for (const control of await page.locator('tbody input, tbody button, [data-tabular-add], [data-tabular-save]').all())
                assert.equal(await control.isDisabled(), true, 'nothing in the submitted table can change while saving');
            assert.equal(await page.locator('tbody input').first().inputValue(), 'Submitted');
            assert.equal(requests.at(-1).body.changes[0].values.item, 'Submitted');
            finishSave();
            await page.getByText(succeeds ? 'Saved.' : 'Row 1, Item: Try again.', { exact: true }).waitFor();
            assert.equal(await page.locator('tbody input').first().isEnabled(), true);
            assert.equal(await page.locator('[data-tabular-save]').isEnabled(), true);
            assert.equal(await page.locator('[data-tabular-add]').isEnabled(), true);
            if (!succeeds) {
                assert.equal(await page.locator('tbody input').nth(1).isDisabled(), true, 'a deleted row stays disabled');
                await page.getByRole('button', { name: 'Undo deleting row 2', exact: true }).click();
                assert.equal(await page.locator('tbody input').nth(1).isEnabled(), true);
            }
            assert.deepEqual(errors, []);
        } finally { finishSave(); await page.close(); }
    }
});

test('the API root comes from the page, and a Member\'s changes carry the antiforgery token fetched once', async () => {
    for (const [head, expected] of [['<meta name="appblocks-api-root" content="/site/services/">', '/site/services'], ['', '/site/api']]) {
        const { page, requests } = await mount(`<script type="module">import * as api from "/site/App_Plugins/ApplicationBlocks/data-api.js"; window.api = api;</script>`,
            ({ path }) => path.endsWith('/antiforgery/token') ? json({ token: 'member-token', headerName: 'X-Member-Token' }) : json({ ok: true }), { head, base: '/site' });
        try {
            await page.waitForFunction(() => window.api);
            assert.equal(await page.evaluate(() => window.api.apiRoot), expected);
            await page.evaluate(async () => {
                await window.api.memberRequest('/things', { method: 'POST', body: { a: 1 } });
                await window.api.memberRequest('/things', { method: 'delete' });
                await window.api.memberRequest('/things');
            });
            const tokens = requests.filter(r => r.path.endsWith('/antiforgery/token'));
            assert.deepEqual(tokens.map(r => r.path), [`${expected}/antiforgery/token`]);
            const things = requests.filter(r => r.path === '/site/things');
            assert.deepEqual(things.map(r => [r.method, r.headers['x-member-token'] ?? null]), [['POST', 'member-token'], ['DELETE', 'member-token'], ['GET', null]]);
        } finally { await page.close(); }
    }
});

test('a site\'s tokens win over the stylesheet\'s defaults wherever they load, the form\'s frame is tokens, and rich text keeps the site\'s box model', async () => {
    const head = `<style>:root { --app-accent: rgb(1, 2, 3); } .flat { --app-form-padding: 0; --app-form-border: 0; --app-form-shadow: none; }</style>`;
    const body = `<div class="app-form" id="card"></div><div class="flat"><div class="app-form" id="flat"></div></div>
        <div class="ah-rich-text"><p id="text" style="width: 100px; padding: 10px">Text</p></div><div class="app-form-message" id="own" style="width: 100px; padding: 10px"></div>`;
    const { page } = await mount(body, () => json({}, 404), { head });
    try {
        await page.locator('#card').waitFor({ state: 'attached' });
        const styles = await page.evaluate(() => {
            const style = id => getComputedStyle(document.getElementById(id));
            return {
                accent: getComputedStyle(document.documentElement).getPropertyValue('--app-accent').trim(),
                surface: getComputedStyle(document.documentElement).getPropertyValue('--app-surface').trim(),
                card: [style('card').paddingTop, style('card').borderTopWidth, style('card').boxShadow !== 'none'],
                flat: [style('flat').paddingTop, style('flat').borderTopWidth, style('flat').boxShadow],
                text: style('text').boxSizing, own: style('own').boxSizing,
            };
        });
        assert.deepEqual(styles, { accent: 'rgb(1, 2, 3)', surface: '#fff', card: ['28px', '1px', true], flat: ['0px', '0px', 'none'], text: 'content-box', own: 'border-box' });
    } finally { await page.close(); }
});

test('a block registers before the first form record arrives in either script order', async () => {
    const plugin = `<script type="module">
        import { registerBlock } from '/App_Plugins/ApplicationBlocks/form-coordination.js';
        registerBlock('[data-example]', block => block.closest('form').addEventListener('app-form:loaded',
            event => { block.textContent = event.detail.record.key; }));
    </script>`;
    for (const scripts of [runtime('') + plugin, plugin + runtime('')]) {
        const { page, errors } = await mount(form('<output data-example></output>') + scripts, () => formAnswer(record('1')));
        try {
            await page.getByText('1', {exact: true}).waitFor();
            assert.deepEqual(errors, []);
        } finally { await page.close(); }
    }
});

test('a late registration mounts once in each active root and releases the panel on close', async () => {
    const { page } = await mount('<div data-example="page"></div>' + runtime(''), () => json({}));
    try {
        const result = await page.evaluate(async () => {
            const { registerBlock, mountBlocks } = await import('/App_Plugins/ApplicationBlocks/form-coordination.js');
            const panel = document.createElement('section');
            panel.innerHTML = '<div data-example="panel"></div>';
            document.body.append(panel);
            const close = mountBlocks(panel);
            const events = [];
            registerBlock('[data-example]', block => {
                events.push('mount ' + block.dataset.example);
                return () => events.push('dispose ' + block.dataset.example);
            });
            close();
            panel.remove();
            return events;
        });
        assert.deepEqual(result, ['mount page', 'mount panel', 'dispose panel']);
    } finally { await page.close(); }
});
