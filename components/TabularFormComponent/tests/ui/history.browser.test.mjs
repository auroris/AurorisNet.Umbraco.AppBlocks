import assert from 'node:assert/strict';
import { test } from 'node:test';
import { form, formAnswer, json, mount, record, runtime, tabular } from '../../../../tests/ui/runtime-page.mjs';

const conversation = form(tabular.replace('data-owner="page"', 'data-owner="form"')) + runtime('');
const line = key => ({ key, values: { body: 'Message ' + key }, capabilities: {} });
const list = (rows, earlierThan = null) => ({
    history: true, earlierThan, rows, revision: 'v1', canAdd: true, canUpdate: false, canDelete: false,
    maxRows: 2, fields: [{ key: 'body', label: 'Message', kind: 'text', required: true, readOnly: false }],
    newRow: { key: null, values: { body: null }, capabilities: { create: true } }, antiforgeryToken: 'token'
});

test('a refused save leaves earlier entries available even when an older list request is pending', async () => {
    const parent = record('5');
    parent.capabilities.update = false;
    const pending = Promise.withResolvers();
    const { page, errors } = await mount(conversation, async ({ path, method }) => {
        if (path.startsWith('/api/forms')) return formAnswer(parent);
        if (method === 'POST') return json({ errors: { body: ['Not saved'] } }, 422);
        if (path.endsWith('/earlier/2')) {
            await pending.promise;
            return json(list([line('1')]));
        }
        return json(list([line('2')], '2'));
    });
    try {
        page.setDefaultTimeout(5000);
        await page.locator('[data-tabular-add]').click();
        await page.locator('tbody input').fill('Draft');
        const earlier = page.getByRole('button', { name: 'Load earlier entries' });
        const requested = page.waitForRequest('**/earlier/2*');
        await earlier.click();
        await requested;
        await page.locator('[data-tabular-save]').click();
        await page.locator('.app-tabular-errors').waitFor();
        assert.equal(await earlier.isEnabled(), true);
        pending.resolve();
        await earlier.click();
        await earlier.waitFor({ state: 'hidden' });
        assert.equal(await page.locator('tbody input').inputValue(), 'Draft');
        assert.equal(await page.getByText('Message 1').count(), 1);
        assert.deepEqual(errors, []);
    } finally { pending.resolve(); await page.close(); }
});

test('paging an append-only conversation preserves a draft and only a successful reply clears the warning', async () => {
    const parent = record('5');
    parent.capabilities.update = false;
    let posts = 0;
    const { page, requests, errors } = await mount(conversation, ({ path, method }) => {
        if (path.startsWith('/api/forms')) return formAnswer(parent);
        if (method === 'POST') return ++posts === 1
            ? json({ errors: { body: ['Not saved'] } }, 422) : json(list([line('3'), line('4')], '3'));
        return path.endsWith('/earlier/2') ? json(list([line('1')])) : json(list([line('2'), line('3')], '2'));
    });
    try {
        page.setDefaultTimeout(5000);
        const prompt = () => page.evaluate(() => !window.dispatchEvent(new Event('beforeunload', { cancelable: true })));
        await page.locator('[data-tabular-add]').click();
        const draft = page.locator('tbody input');
        await draft.fill('A new reply');
        assert.equal(await prompt(), true);
        const earlier = page.getByRole('button', { name: 'Load earlier entries' });
        await earlier.click();
        await earlier.waitFor({ state: 'hidden' });
        assert.equal(await draft.inputValue(), 'A new reply');
        assert.deepEqual(await page.locator('tbody tr:not(.app-tabular-row--new) td:first-child').allTextContents(),
            ['Message 1', 'Message 2', 'Message 3']);
        const query = new URLSearchParams(requests.at(-1).search);
        assert.equal(query.get('id'), '5');
        assert.ok(requests.at(-1).path.endsWith('/earlier/2'));
        assert.match(await draft.getAttribute('aria-label'), /4/);
        const save = page.locator('[data-tabular-save]');
        await save.click();
        await page.locator('.app-tabular-errors').waitFor();
        assert.equal(await prompt(), true);
        await save.click();
        await page.locator('.app-tabular-message').getByText('Saved.').waitFor();
        assert.equal(await prompt(), false);
        assert.equal(posts, 2);
        assert.deepEqual(errors, []);
    } finally { await page.close(); }
});
