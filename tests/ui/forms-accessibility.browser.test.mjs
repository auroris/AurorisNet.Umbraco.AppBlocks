import assert from 'node:assert/strict';
import { test } from 'node:test';
import { json, record, formAnswer, form, tabular, mount, runtime } from './runtime-page.mjs';

const requiredForm = form('').replace('data-field="title"', 'data-field="title" required');
const activeIs = (page, selector) => page.evaluate(selector => document.activeElement?.matches(selector) ?? false, selector);

test('client checks go through the form\'s alert summary, mark the field, move focus to it and clear when it changes', async () => {
    const { page, requests, errors } = await mount(requiredForm + runtime(''), ({ method, body }) => formAnswer(record(method === 'GET' ? null : '1', method === 'GET' ? { title: '' } : body.values)));
    try {
        await page.locator('#title:enabled').waitFor();
        await page.getByRole('button', { name: 'Save', exact: true }).click();
        const summary = page.locator('[data-app-form]').getByRole('alert');
        await summary.waitFor({ state: 'visible' });
        assert.equal(requests.filter(request => request.method !== 'GET').length, 0, 'nothing is sent while a field fails its check');
        assert.equal(await page.locator('#title').getAttribute('aria-invalid'), 'true');
        assert.equal(await summary.locator('a').getAttribute('href'), '#title');
        assert.ok((await summary.locator('a').textContent()).trim(), 'the summary says what is wrong');
        await page.waitForFunction(() => document.activeElement?.id === 'title');
        assert.equal(await activeIs(page, '.app-form-errors'), false, 'the alert is read as it appears, so it does not also take focus');
        // The link moves to the field without touching the address or the history.
        await page.locator('[data-save]').focus();
        const length = await page.evaluate(() => history.length);
        await summary.locator('a').click();
        assert.equal(await activeIs(page, '#title'), true);
        assert.equal(await page.evaluate(() => location.hash), '');
        assert.equal(await page.evaluate(() => history.length), length);
        await page.locator('#title').fill('Report');
        assert.equal(await page.locator('#title').getAttribute('aria-invalid'), null);
        assert.equal(await summary.isHidden(), true, 'the summary hides once nothing is left in it');
        await page.getByRole('button', { name: 'Save', exact: true }).click();
        await page.getByText('Saved.', { exact: true }).waitFor();
        assert.deepEqual(errors, []);
    } finally { await page.close(); }
});

test('a failed check speaks the page\'s language, not the browser\'s, in a form and in its rows', async () => {
    const french = JSON.stringify({ fieldRequired: 'Une valeur est requise.', fieldRangeBetween: 'Entrez un nombre de {minimum} à {maximum}.', rowNumber: 'Rangée {number}', fieldNumber: 'Entrez un nombre.' });
    const markup = requiredForm.replace('</fieldset>', '<input id="size" type="number" step="any" min="1" max="2.5" data-field="size"></fieldset>') + tabular;
    const list = { rows: [{ key: '7', checksum: '1', values: { amount: '2' }, capabilities: { update: true, delete: true } }], canAdd: true, canUpdate: true, canDelete: true, revision: 'r', antiforgeryToken: 'rows-token',
        fields: [{ key: 'amount', label: 'Montant', kind: 'number', required: true }], newRow: { values: {} } };
    const { page, requests } = await mount(markup + `<script type="application/json" data-appblocks-strings>${french}</script>` + runtime(''),
        ({ path }) => path.startsWith('/api/tabular') ? json(list) : formAnswer(record('1', { title: 'Report', size: '2' })), { lang: 'fr-CA' });
    try {
        await page.locator('#title:enabled').fill('');
        await page.locator('#size').fill('9');
        await page.locator('[data-save]').click();
        const summary = page.locator('.app-form-errors');
        await summary.waitFor({ state: 'visible' });
        assert.deepEqual(await summary.locator('li').allTextContents(), ['Une valeur est requise.', 'Entrez un nombre de 1 à 2,5.']);
        await page.locator('input[data-column="amount"]').fill('');
        await page.locator('[data-tabular-save]').click();
        const rowErrors = page.locator('.app-tabular-errors');
        await rowErrors.waitFor({ state: 'visible' });
        assert.deepEqual(await rowErrors.locator('li').allTextContents(), ['Rangée 1, Montant: Une valeur est requise.']);
        assert.equal(requests.filter(request => request.method !== 'GET').length, 0);
    } finally { await page.close(); }
});

test('saving another field preserves a required value that was already blank', async () => {
    const body = requiredForm.replace('</fieldset>', '<input id="notes" data-field="notes"></fieldset>');
    const { page, requests } = await mount(body + runtime(''), ({ method, body }) => formAnswer(record('1', method === 'GET' ? { title: '', notes: '' } : body.values)));
    try {
        await page.locator('#notes:enabled').fill('Changed');
        await page.locator('[data-save]').click();
        await page.getByText('Saved.', { exact: true }).waitFor();
        assert.deepEqual(requests.find(request => request.method === 'PUT').body.values, { title: '', notes: 'Changed' });
    } finally { await page.close(); }
});

test('an error on a field inside a hidden container leaves focus on the visible field', async () => {
    const markup = form('<div hidden><input id="concealed" data-field="concealed"></div>');
    const { page } = await mount(markup + runtime(''), ({ method }) => method === 'GET' ? formAnswer(record('1'))
        : json({ errors: { concealed: ['Check the stored value.'], title: ['Enter the title.'] } }, 422));
    try {
        await page.locator('#title:enabled').waitFor();
        await page.locator('[data-save]').click();
        await page.locator('.app-form-errors').waitFor({ state: 'visible' });
        assert.equal(await page.locator('.app-form-errors a[href="#concealed"]').count(), 0);
        await page.waitForFunction(() => document.activeElement?.id === 'title');
    } finally { await page.close(); }
});

test('a form that fails to load announces it without taking focus', async () => {
    const { page, errors } = await mount(form('') + runtime(''), () => json({}, 500));
    try {
        const summary = page.locator('.app-form-errors');
        await summary.getByText('The form could not be loaded.').waitFor();
        assert.equal(await summary.getAttribute('role'), 'alert');
        assert.equal(await activeIs(page, '.app-form-errors'), false);
        assert.deepEqual(errors, []);
    } finally { await page.close(); }
});

test('markup added after the page loaded mounts through the runtime\'s mount, once however often it is called', async () => {
    const { page, requests, errors } = await mount('<div id="later"></div>' + runtime(''), () => formAnswer(record('4', { title: 'Late' })));
    try {
        await page.evaluate(async markup => {
            const { mount } = await import('/App_Plugins/ApplicationBlocks/runtime.js');
            const place = document.getElementById('later');
            place.innerHTML = markup;
            mount(place); mount(place); mount(document);
        }, form(''));
        await page.waitForFunction(() => document.querySelector('#title').value === 'Late');
        assert.equal(requests.filter(request => request.method === 'GET' && request.path.startsWith('/api/forms/')).length, 1);
        assert.deepEqual(errors, []);
    } finally { await page.close(); }
});

const list = (required = false) => ({ owner: { alias: 'orders', key: 'page' }, revision: 'r1', canAdd: true, canUpdate: true, canDelete: true, maxRows: 10,
    antiforgeryToken: 'rows-token', fields: [{ key: 'item', label: 'Item', kind: 'text', required, readOnly: false }],
    rows: [{ key: '1', checksum: null, values: { item: 'Bolt' }, capabilities: { update: true, delete: true } }],
    newRow: { key: null, checksum: null, values: { item: null }, capabilities: { create: true } } });

test('tabular cells and row buttons name their row, required columns are exposed, and a deleted row says so', async () => {
    const { page, requests, errors } = await mount(tabular + runtime(''), ({ method }) => method === 'GET' ? json(list(true)) : json(list(true)));
    try {
        const first = page.getByRole('textbox', { name: 'Item, row 1', exact: true });
        await first.waitFor();
        assert.equal(await first.getAttribute('aria-required'), 'true');
        assert.equal(await page.locator('thead th[data-column="item"] [aria-hidden="true"]').textContent(), ' *');
        await page.getByRole('button', { name: 'Delete row 1', exact: true }).click();
        await page.getByRole('button', { name: 'Undo deleting row 1', exact: true }).waitFor();
        await page.locator('.app-tabular-message').getByText('Row 1 will be deleted when you save.').waitFor();
        assert.equal(await page.locator('tbody tr').first().getByText('Row 1 will be deleted when you save.').count(), 1);
        await page.getByRole('button', { name: 'Undo deleting row 1', exact: true }).click();
        // An empty required cell is refused here, every failure at once, before anything is sent.
        await page.getByRole('button', { name: 'Add row' }).click();
        await page.getByRole('button', { name: 'Save rows', exact: true }).click();
        await page.locator('[data-app-tabular]').getByRole('alert').getByText(/^Row 2, Item: /).waitFor();
        const invalid = page.getByRole('textbox', { name: 'Item, row 2', exact: true });
        assert.equal(await invalid.getAttribute('aria-invalid'), 'true');
        await page.waitForFunction(() => document.activeElement?.getAttribute('aria-label') === 'Item, row 2');
        assert.equal(await activeIs(page, '.app-tabular-errors'), false);
        assert.equal(requests.filter(request => request.method === 'POST').length, 0);
        assert.deepEqual(errors, []);
    } finally { await page.close(); }
});

test('rows that fail to load are announced without taking focus', async () => {
    const { page, errors } = await mount(tabular + runtime(''), () => json({}, 500));
    try {
        const summary = page.locator('.app-tabular-errors');
        await summary.waitFor({ state: 'visible' });
        assert.equal(await summary.getAttribute('role'), 'alert');
        assert.equal(await activeIs(page, '.app-tabular-errors'), false);
        assert.deepEqual(errors, []);
    } finally { await page.close(); }
});
