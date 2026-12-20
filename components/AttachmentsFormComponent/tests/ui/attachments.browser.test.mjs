import assert from 'node:assert/strict';
import { test } from 'node:test';
import { json, record, formAnswer, form, tabular, mount, runtime } from '../../../../tests/ui/runtime-page.mjs';

const files = (items, canWrite = true) => ({ items, canWrite, antiforgeryToken: 'files-token' });
const file = (id, size) => ({ id, fileName: `${id}.pdf`, size, purpose: '', label: '', notes: '', uploadedBy: 'ada', uploadedAt: '2026-11-08T14:30:00Z' });
const attachments = (owner, extra = '') => `<section class="app-attachments" data-app-attachments data-api="/api/attachments/page/block" data-owner="${owner}"
    data-key-parameter="id" data-read-only="false" ${extra}><div class="app-attachments-message" role="status"></div>
    <div class="app-attachments-errors" role="alert" tabindex="-1" hidden></div><ul class="app-attachments-list"></ul>
    <button type="button" form="" data-attachment-add hidden><span class="app-attachments-progress" aria-hidden="true" hidden></span><span data-attachment-add-label>Upload</span></button>
    <dialog class="app-attachments-dialog" aria-label="Add files"><div class="app-attachments-dialog-header"><h3>Add files</h3><button type="button" form="" data-attachment-close>Close</button></div>
    <div class="app-attachments-upload-errors" role="alert" hidden></div>
    <div class="app-attachments-upload">
    <label><span>Label</span> <input type="text" form="" data-attachment-label></label><label><span>Notes</span> <input type="text" form="" data-attachment-notes></label>
    <p class="app-attachments-upload-help">Files upload as soon as you add them. These details apply to files added next.</p>
    <div class="app-attachments-dashboard" data-attachment-dashboard></div>
    <button type="button" form="" data-attachment-retry hidden>Retry failed uploads</button></div></dialog></section><script type="module" src="/App_Plugins/ApplicationBlocks/attachments.js"></script><link rel="stylesheet" href="/App_Plugins/ApplicationBlocks/attachments.css">`;
async function openUploader(page, index = 0) {
    const block = page.locator('[data-app-attachments]').nth(index);
    if (!await block.locator('dialog').evaluate(dialog => dialog.open)) await block.locator('[data-attachment-add]').click();
    await block.locator('.uppy-Dashboard').waitFor();
}
async function closeUploader(page) {
    const close = page.locator('dialog[open] [data-attachment-close]');
    if (await close.count()) await close.click();
}
/** Answers the block's own rename or remove question: text to enter, true to accept, or null to cancel with Escape. */
async function answer(page, value) {
    const box = page.locator('dialog.app-attachments-ask[open]');
    await box.waitFor();
    if (value === null) await page.keyboard.press('Escape');
    else {
        if (typeof value === 'string') await box.locator('input').fill(value);
        await box.locator('[data-ask-accept]').click();
    }
    await box.waitFor({ state: 'detached' });
}

test('a page\'s strings replace the English by id, and sizes and dates follow its language', async () => {
    const strings = { saved: 'Enregistré.', sizeKilobytes: '{size} Ko', sizeMegabytes: '{size} Mo', noRows: 5, unknownId: 'ignored' };
    const { page, errors } = await mount(attachments('page') + runtime(''), ({ path }) => path.startsWith('/api/attachments')
        ? json(files([file('small', 1536), file('large', 1572864)])) : json({}, 404),
        { lang: 'fr-CA', head: `<script type="application/json" data-appblocks-strings>${JSON.stringify(strings)}</script>` });
    try {
        await page.locator('.app-attachment').nth(1).waitFor();
        const meta = await page.locator('.app-attachment-meta').allTextContents();
        assert.match(meta[0], /^2 Ko · ada, /);
        assert.match(meta[1], /^1,5 Mo · ada, /);
        assert.match(meta[0], /2026/);
        assert.equal(await page.getByRole('button', { name: 'Remove' }).count(), 2, 'an id the page leaves out keeps its English');
        assert.deepEqual(errors, []);
    } finally { await page.close(); }
});

test('a broken strings table or an unknown language leaves the blocks working in English', async () => {
    const { page, errors } = await mount(attachments('page') + runtime(''), () => json(files([])),
        { lang: 'not a language!', head: '<script type="application/json" data-appblocks-strings>{ not json</script>' });
    try {
        await page.getByText('No files yet.').waitFor();
        assert.deepEqual(errors, []);
    } finally { await page.close(); }
});

test('a 401 asks a signed-in caller whose session ended to sign in, on a form\'s save and on each block\'s load', async () => {
    const { page } = await mount(form('') + runtime(''), ({ method }) => method === 'GET' ? formAnswer(record('7')) : json({}, 401));
    try {
        await page.getByRole('button', { name: 'Save' }).waitFor({ state: 'visible' });
        await page.locator('#title').fill('Changed');
        await page.getByRole('button', { name: 'Save' }).click();
        await page.locator('.app-form-message').getByText('Sign in to use this form.').waitFor();
        assert.equal(await page.locator('#title').inputValue(), 'Changed');
    } finally { await page.close(); }
    const blocks = await mount(attachments('page') + tabular + runtime(''), () => json({}, 401));
    try {
        await blocks.page.getByRole('status').getByText('Sign in to see the files.').waitFor();
        await blocks.page.getByRole('status').getByText('Sign in to see the rows.').waitFor();
        assert.equal(await blocks.page.locator('[data-app-attachments], [data-app-tabular]').count(), 0);
    } finally { await blocks.page.close(); }
});

test('a new record\'s files go up under the form\'s submission key and join the record when the form saves it', async () => {
    let pending = [];
    const { page, requests, errors } = await mount(form(attachments('form', 'data-new-uploads="allowed"')) + runtime(''), ({ method, path, search }) => {
        if (path === '/api/forms/page/form') return method === 'GET' ? formAnswer(record(null, { title: '' })) : formAnswer(record('7'));
        if (/^\/api\/attachments\/page\/block\/new\/[\w-]+$/.test(path)) {
            if (method === 'POST') pending = [file('ahead', 2048)];
            return json(files(pending));
        }
        if (/\/new\/[\w-]+\/ahead$/.test(path) && method === 'DELETE') { pending = []; return { status: 204 }; }
        if (path.endsWith('/adopt')) return json(files([file('ahead', 2048)]));
        if (path === '/api/attachments/page/block' && search.includes('id=7')) return json(files([file('ahead', 2048)]));
        return json({}, 404);
    });
    try {
        await openUploader(page);
        await page.locator('.uppy-Dashboard-input').first().setInputFiles({ name: 'ahead.pdf', mimeType: 'application/pdf', buffer: Buffer.from('%PDF-1.4') });
        await page.locator('.app-attachment').waitFor();
        assert.match(await page.locator('a.app-attachment-name').getAttribute('href'), /\/new\/[^/]+\/ahead$/);
        await closeUploader(page);
        await page.locator('#title').fill('Report');
        await page.getByRole('button', { name: 'Save' }).click();
        await page.waitForFunction(() => document.querySelector('a.app-attachment-name')?.href.includes('id=7'));
        const save = requests.find(r => r.method === 'POST' && r.path === '/api/forms/page/form');
        const upload = requests.find(r => r.method === 'POST' && r.path.includes('/new/'));
        const adopt = requests.find(r => r.path.endsWith('/adopt'));
        assert.equal(save.body.formData.listedFileIds0, 'ahead');
        assert.equal(upload.path, `/api/attachments/page/block/new/${save.body.submissionKey}`);
        assert.equal(upload.headers.requestverificationtoken, 'files-token');
        assert.equal(adopt.path, `/api/attachments/page/block/new/${save.body.submissionKey}/adopt`);
        assert.deepEqual(adopt.body, { key: '7' });
        assert.ok(requests.indexOf(adopt) < requests.findIndex(r => r.path === '/api/attachments/page/block' && r.search.includes('id=7')), 'the record\'s list is read after its files joined it');
        assert.deepEqual(errors, []);
    } finally { await page.close(); }
});

test('without the server\'s leave a new record\'s files wait for its save, as before', async () => {
    for (const extra of ['data-new-uploads="save-first"', '']) {
        const { page, requests } = await mount(form(attachments('form', extra)) + runtime(''), ({ path }) => path === '/api/forms/page/form' ? formAnswer(record(null, { title: '' })) : json({}, 404));
        try {
            await page.getByText('Save the record before adding files.').waitFor();
            assert.equal(requests.filter(r => r.path.startsWith('/api/attachments')).length, 0);
        } finally { await page.close(); }
    }
});

test('files upload immediately, drain the queue in the background, and the progress button reopens the same dialog', async () => {
    let finishFirst, finishSecond;
    const first = new Promise(resolve => { finishFirst = resolve; });
    const second = new Promise(resolve => { finishSecond = resolve; });
    const stored = [];
    const { page, requests, errors } = await mount(form(attachments('form', 'data-new-uploads="allowed"')) + runtime(''), async ({ method, path, raw }) => {
        if (path.includes('/forms/')) return formAnswer(record(method === 'GET' ? null : '7'));
        if (path.endsWith('/adopt')) return json(files(stored));
        if (method === 'POST') {
            const name = raw.includes('first.pdf') ? 'first' : 'second';
            await (name === 'first' ? first : second);
            const item = file(name, 1000); stored.push(item); return json(item, 201);
        }
        return json(files(stored));
    }, { head: '<script>const send = XMLHttpRequest.prototype.send; window.uploadRequests = []; XMLHttpRequest.prototype.send = function(...args) { window.uploadRequests.push(this); return send.apply(this, args); };</script>' });
    try {
        await page.getByRole('button', { name: 'Upload', exact: true }).click();
        await page.locator('.uppy-Dashboard').waitFor();
        const sentFirst = page.waitForRequest(r => r.method() === 'POST' && r.url().includes('/attachments/'));
        await page.locator('.uppy-Dashboard-input').first().setInputFiles({ name: 'first.pdf', mimeType: 'application/pdf', buffer: Buffer.alloc(1000) });
        await sentFirst;
        await closeUploader(page);
        const button = page.locator('[data-attachment-add]');
        assert.equal(await button.isEnabled(), true);
        assert.equal(await button.locator('.app-attachments-progress').isVisible(), true);
        await page.evaluate(() => window.uploadRequests[0].upload.dispatchEvent(new ProgressEvent('progress', { lengthComputable: true, loaded: 500, total: 1000 })));
        await page.waitForFunction(() => document.querySelector('[data-attachment-add-label]').textContent === 'Uploading 50%');
        assert.equal(await button.locator('.app-attachments-progress').evaluate(circle => circle.style.getPropertyValue('--upload-progress')), '50%');
        const warning = page.waitForEvent('dialog');
        await page.getByRole('button', { name: 'Save', exact: true }).click();
        assert.match((await warning).message(), /Wait for file changes to finish/);
        assert.equal(requests.filter(r => r.path.includes('/forms/') && r.method !== 'GET').length, 0);
        await button.click();
        await page.locator('.uppy-DashboardContent-addMore').click();
        await page.locator('.uppy-Dashboard-input').first().setInputFiles({ name: 'second.pdf', mimeType: 'application/pdf', buffer: Buffer.alloc(1000) });
        assert.equal(await page.locator('.uppy-Dashboard-Item').count(), 2);
        await closeUploader(page);
        const sentSecond = page.waitForRequest(r => r.method() === 'POST' && r.postData().includes('second.pdf'));
        finishFirst(); await sentSecond;
        assert.equal(await page.locator('dialog').isVisible(), false);
        assert.equal(await button.locator('.app-attachments-progress').isVisible(), true);
        finishSecond();
        await page.locator('.app-attachment').nth(1).waitFor();
        await page.waitForFunction(() => document.querySelector('[data-attachment-add-label]').textContent === 'Upload');
        assert.equal(await button.locator('.app-attachments-progress').isVisible(), false);
        assert.equal(requests.filter(r => r.path.includes('/forms/') && r.method !== 'GET').length, 0, 'completion never submits the form automatically');
        await page.getByRole('button', { name: 'Save', exact: true }).click();
        await page.waitForFunction(() => document.querySelector('a.app-attachment-name')?.href.includes('id=7'));
        assert.equal(requests.filter(r => r.path.endsWith('/adopt')).length, 1);
        assert.deepEqual(errors, []);
    } finally { finishFirst(); finishSecond(); await page.close(); }
});

test('immediate uploads snapshot metadata and antiforgery, new files do not retry failures, and explicit retries preserve metadata', async () => {
    let reject = true;
    const stored = [];
    const { page, requests, errors } = await mount(form(attachments('form')) + runtime(''), ({ method, path, raw }) => {
        if (path.includes('/forms/')) return formAnswer(record('7'));
        if (method === 'POST') {
            const name = raw.includes('second.pdf') ? 'second' : raw.includes('third.pdf') ? 'third' : 'first';
            if (name === 'second' && reject) return json({ detail: 'The document was refused.' }, 503);
            const item = file(name, 8); stored.push(item); return json(item, 201);
        }
        return json(files(stored));
    });
    try {
        await page.evaluate(() => { window.changed = []; document.addEventListener('app-attachments:changed', event => window.changed.push(event.detail)); });
        await openUploader(page);
        await page.locator('[data-attachment-label]').fill('Evidence');
        await page.locator('[data-attachment-notes]').fill('For review');
        await page.locator('.uppy-Dashboard-input').first().setInputFiles(['first', 'second'].map(name => ({ name: name + '.pdf', mimeType: 'application/pdf', buffer: Buffer.from(name) })));
        await page.getByRole('button', { name: 'Retry failed uploads', exact: true }).waitFor();
        await page.waitForFunction(() => !document.querySelector('[data-attachment-retry]').disabled);
        const uploads = () => requests.filter(r => r.method === 'POST' && r.path.includes('/attachments/'));
        assert.equal(uploads().length, 2);
        for (const request of uploads()) {
            assert.equal(request.headers.requestverificationtoken, 'files-token');
            assert.match(request.raw, /name="label"\r\n\r\nEvidence/);
            assert.match(request.raw, /name="notes"\r\n\r\nFor review/);
            assert.ok(request.search.includes('id=7'));
        }
        await page.locator('[data-attachment-label]').fill('New files');
        await page.locator('.uppy-DashboardContent-addMore').click();
        await page.locator('.uppy-Dashboard-input').first().setInputFiles({ name: 'third.pdf', mimeType: 'application/pdf', buffer: Buffer.from('third') });
        await page.locator('.app-attachment', { hasText: 'third.pdf' }).waitFor();
        await page.waitForFunction(() => !document.querySelector('[data-attachment-retry]').disabled);
        assert.equal(uploads().length, 3, 'adding a new file does not retry the failed file');
        assert.match(uploads()[2].raw, /name="label"\r\n\r\nNew files/);
        await closeUploader(page);
        const button = page.locator('[data-attachment-add]');
        assert.equal(await button.textContent(), '!Upload failed');
        assert.equal(await button.locator('.app-attachments-progress').getAttribute('data-state'), 'failed');
        const warning = page.waitForEvent('dialog');
        await page.getByRole('button', { name: 'Save', exact: true }).click();
        assert.match((await warning).message(), /Finish uploading or remove any pending or failed files/);
        await button.click();
        await page.locator('.app-attachments-upload-errors').getByText('The document was refused.').waitFor();
        assert.equal(await page.locator('.uppy-Dashboard-Item').count(), 1);
        reject = false;
        await page.getByRole('button', { name: 'Retry failed uploads', exact: true }).click();
        await page.locator('.app-attachment').nth(2).waitFor();
        await closeUploader(page);
        assert.equal(uploads().length, 4);
        assert.match(uploads()[3].raw, /second.pdf/);
        assert.match(uploads()[3].raw, /name="label"\r\n\r\nEvidence/, 'retry keeps the metadata captured when the file was added');
        assert.equal(await button.textContent(), 'Upload');
        assert.equal(await button.locator('.app-attachments-progress').isVisible(), false);
        assert.deepEqual(await page.evaluate(() => window.changed), Array.from({ length: 3 }, () => ({ id: null, operation: 'upload' })));
        await page.getByRole('button', { name: 'Save', exact: true }).click();
        await page.getByText('Saved.', { exact: true }).waitFor();
        assert.deepEqual(errors, []);
    } finally { await page.close(); }
});

test('a failed list refresh survives completed-upload cleanup and removal of a failed file with the same error', async () => {
    for (const uploadFails of [false, true]) {
        let uploaded = false;
        const problem = 'The service is temporarily unavailable.';
        const { page, requests, errors } = await mount(attachments('page') + runtime(''), ({ method }) => {
            if (method === 'POST') {
                uploaded = true;
                return uploadFails ? json({ detail: problem }, 503) : json(file('sent', 4), 201);
            }
            return uploaded ? json({ detail: problem }, 503) : json(files([]));
        });
        try {
            await openUploader(page);
            const refresh = page.waitForResponse(response => response.request().method() === 'GET'
                && response.url().includes('/api/attachments/') && response.status() === 503);
            await page.locator('.uppy-Dashboard-input').first().setInputFiles({ name: 'sent.pdf', mimeType: 'application/pdf', buffer: Buffer.from('file') });
            await refresh;
            await page.waitForFunction(() => !document.querySelector('[data-attachment-add]').disabled
                && !document.querySelector('[data-attachment-add-label]').textContent.startsWith('Uploading'));
            assert.equal(requests.filter(request => request.method === 'GET').length, 2);
            if (uploadFails) await page.locator('.uppy-Dashboard-Item-action--remove').click();
            assert.equal(await page.locator('.uppy-Dashboard-Item').count(), uploadFails ? 0 : 1);
            assert.equal(await page.locator('.app-attachments-upload-errors').isVisible(), true);
            assert.equal(await page.locator('.app-attachments-upload-errors').textContent(), problem);
            await closeUploader(page);
            assert.equal(await page.locator('.app-attachments-errors').isVisible(), true);
            assert.equal(await page.locator('.app-attachments-errors').textContent(), problem);
            await openUploader(page);
            assert.equal(await page.locator('.uppy-Dashboard-Item').count(), 0);
            assert.equal(await page.locator('.app-attachments-upload-errors').isVisible(), true);
            assert.equal(requests.filter(request => request.method === 'POST').length, 1, 'refresh failure never retries the upload');
            assert.deepEqual(errors, []);
        } finally { await page.close(); }
    }
});

test('the upload dialog stays usable while finished uploads are listed, and files added meanwhile are listed once more', async () => {
    let releaseList = null, lists = 0;
    const stored = [];
    const { page, requests, errors } = await mount(attachments('page') + runtime(''), async ({ method, raw }) => {
        if (method === 'POST') { const item = file(raw.includes('second.pdf') ? 'second' : 'first', 4); stored.push(item); return json(item, 201); }
        // Each list answers with what was stored when it was asked; the one read after the first upload waits for the test.
        const answer = json(files([...stored]));
        if (++lists === 2) await new Promise(resolve => { releaseList = resolve; });
        return answer;
    });
    try {
        await page.evaluate(() => { window.changed = []; document.addEventListener('app-attachments:changed', event => window.changed.push(event.detail)); });
        await openUploader(page);
        await page.locator('.uppy-Dashboard-input').first().setInputFiles({ name: 'first.pdf', mimeType: 'application/pdf', buffer: Buffer.from('first') });
        while (!releaseList) await page.waitForTimeout(20);
        // The details for the next files are typed while the list is read: nothing is lost and focus stays put.
        await page.locator('[data-attachment-label]').click();
        await page.keyboard.type('For March');
        assert.equal(await page.locator('[data-attachment-label]').inputValue(), 'For March');
        assert.ok(await page.evaluate(() => document.activeElement?.matches('[data-attachment-label]')));
        await page.locator('.uppy-DashboardContent-addMore').click();
        await page.locator('.uppy-Dashboard-input').first().setInputFiles({ name: 'second.pdf', mimeType: 'application/pdf', buffer: Buffer.from('second') });
        await page.waitForFunction(() => document.querySelector('[data-attachment-add-label]').textContent === 'Upload');
        assert.equal(requests.filter(r => r.method === 'POST').length, 2, 'a file added while the list is read goes up at once');
        releaseList();
        await page.locator('.app-attachment', { hasText: 'second.pdf' }).waitFor();
        assert.equal(await page.locator('.uppy-Dashboard-Item').count(), 2);
        assert.equal(await page.locator('.uppy-Dashboard-Item', { hasText: 'first.pdf' }).isVisible(), true);
        assert.equal(requests.filter(r => r.method === 'GET').length, 3, 'the list is read once more for the file that finished meanwhile');
        assert.deepEqual(await page.evaluate(() => window.changed), [{ id: null, operation: 'upload' }, { id: null, operation: 'upload' }]);
        assert.equal(await page.locator('[data-attachment-label]').inputValue(), 'For March', 'an open dialog keeps its details');
        await closeUploader(page);
        await openUploader(page);
        assert.equal(await page.locator('.uppy-Dashboard-Item').count(), 0);
        assert.equal(await page.locator('.app-attachment').count(), 2);
        assert.deepEqual(errors, []);
    } finally { releaseList?.(); await page.close(); }
});

test('a refused rename is told beside the list and never in the upload dialog', async () => {
    const refusal = 'The filename must use a file type this block accepts.';
    const { page, errors } = await mount(attachments('page') + runtime(''), ({ method }) => method === 'PATCH' ? json({ detail: refusal }, 415) : json(files([file('report', 4)])));
    try {
        await page.locator('.app-attachment').waitFor();
        await page.getByRole('button', { name: 'Rename' }).click();
        await answer(page, 'report.exe');
        await page.locator('.app-attachments-errors').getByText(refusal).waitFor();
        await openUploader(page);
        assert.equal(await page.locator('.app-attachments-upload-errors').isVisible(), false);
        assert.deepEqual(errors, []);
    } finally { await page.close(); }
});

test('removing a failed file from either attachment block clears its save guard', async () => {
    const blocks = attachments('form', 'data-new-uploads="allowed"') + attachments('form', 'data-new-uploads="allowed"').replace('/page/block', '/page/other');
    const { page, requests, errors } = await mount(form(blocks) + runtime(''), ({ path, method }) => path.includes('/forms/')
        ? formAnswer(record(method === 'GET' ? null : '7')) : method === 'POST' ? json({ detail: 'Refused.' }, 422) : json(files([])));
    try {
        await openUploader(page, 1);
        await page.locator('[data-app-attachments]').nth(1).locator('.uppy-Dashboard-input').first()
            .setInputFiles({ name: 'queued.pdf', mimeType: 'application/pdf', buffer: Buffer.from('file') });
        await page.waitForFunction(() => document.querySelectorAll('[data-attachment-add-label]')[1].textContent === 'Upload failed');
        const dialog = page.waitForEvent('dialog');
        await closeUploader(page);
        await page.getByRole('button', { name: 'Save', exact: true }).click();
        await dialog;
        assert.equal(requests.filter(r => r.method === 'POST').length, 1);
        await openUploader(page, 1);
        await page.locator('.uppy-Dashboard-Item-action--remove').click();
        assert.equal(await page.locator('[data-app-attachments]').nth(1).locator('.app-attachments-upload-errors').isVisible(), false, 'removing the failed file clears its own error');
        await closeUploader(page);
        await page.getByRole('button', { name: 'Save', exact: true }).click();
        await page.getByText('Saved.', { exact: true }).waitFor();
        assert.equal(requests.filter(r => r.method === 'POST').length, 2);
        assert.deepEqual(errors, []);
    } finally { await page.close(); }
});

test('the attachment list renames and removes files without loading Uppy', async () => {
    let current = { ...file('old', 8), label: 'Keep this label' };
    const { page, requests, errors } = await mount(attachments('page') + runtime(''), ({ method, body }) => {
        if (method === 'PATCH') { current = { ...current, fileName: body.fileName }; return json(current); }
        if (method === 'DELETE') { current = null; return { status: 204 }; }
        return json(files(current ? [current] : []));
    });
    try {
        await page.locator('.app-attachment').waitFor();
        assert.equal(await page.locator('.uppy-Dashboard').count(), 0);
        assert.equal(await page.locator('dialog').isVisible(), false);
        assert.match(await page.locator('a.app-attachment-name').getAttribute('href'), /\/old$/);
        await page.evaluate(() => { window.fileChanges = []; document.addEventListener('app-attachments:changed', event => window.fileChanges.push(event.detail)); });
        // The browser's own prompt and confirm are never used.
        page.removeAllListeners('dialog');
        const native = [];
        page.on('dialog', dialog => { native.push(dialog.type()); dialog.dismiss(); });
        const rename = () => page.locator('.app-attachment-actions').getByRole('button', { name: 'Rename', exact: true });
        await rename().click();
        assert.equal(await page.locator('dialog.app-attachments-ask input').inputValue(), 'old.pdf');
        await answer(page, null);
        await rename().click();
        await answer(page, 'old.pdf');
        assert.equal(requests.filter(r => r.method === 'PATCH').length, 0, 'cancel and unchanged names do nothing');
        await rename().click();
        await answer(page, '  renamed.pdf  ');
        await page.getByRole('link', { name: 'renamed.pdf', exact: true }).waitFor();
        const renamed = requests.find(r => r.method === 'PATCH');
        assert.equal(renamed.path, '/api/attachments/page/block/old');
        assert.deepEqual(renamed.body, { fileName: 'renamed.pdf' });
        assert.equal(renamed.headers.requestverificationtoken, 'files-token');
        assert.match(await page.locator('.app-attachment-meta').textContent(), /Keep this label/);
        await page.getByRole('button', { name: 'Remove', exact: true }).click();
        await answer(page, true);
        await page.getByText('No files yet.').waitFor();
        assert.deepEqual(await page.evaluate(() => window.fileChanges), [{ id: 'old', operation: 'rename' }, { id: 'old', operation: 'remove' }]);
        assert.deepEqual(native, []);
        assert.deepEqual(errors, []);
    } finally { await page.close(); }
});

test('pending files can be renamed and a refused rename preserves the file and blocks Save only while working', async () => {
    let finishRename;
    const held = new Promise(resolve => { finishRename = resolve; });
    const { page, requests, errors } = await mount(form(attachments('form', 'data-new-uploads="allowed"')) + runtime(''), async ({ method, path }) => {
        if (path.includes('/forms/')) return formAnswer(record(null));
        if (method === 'PATCH') { await held; return json({ detail: 'Use an accepted filename.' }, 422); }
        return json(files([file('pending', 8)]));
    });
    try {
        await page.locator('.app-attachment').waitFor();
        const sent = page.waitForRequest(request => request.method() === 'PATCH');
        await page.getByRole('button', { name: 'Rename', exact: true }).click();
        await answer(page, 'wrong.exe');
        await sent;
        assert.equal(await page.locator('[data-attachment-add]').isDisabled(), true);
        const warning = page.waitForEvent('dialog');
        await page.getByRole('button', { name: 'Save', exact: true }).click();
        assert.match((await warning).message(), /Wait for file changes to finish/);
        assert.equal(requests.filter(request => request.path.includes('/forms/') && request.method !== 'GET').length, 0);
        const rename = requests.find(request => request.method === 'PATCH');
        assert.match(rename.path, /\/new\/[^/]+\/pending$/);
        assert.deepEqual(rename.body, { fileName: 'wrong.exe' });
        finishRename();
        await page.locator('.app-attachments-errors').getByText('Use an accepted filename.').waitFor();
        assert.equal(await page.getByRole('link', { name: 'pending.pdf' }).count(), 1);
        assert.equal(await page.getByRole('button', { name: 'Rename', exact: true }).isEnabled(), true);
        assert.deepEqual(errors, []);
    } finally { finishRename(); await page.close(); }
});

test('the upload dialog traps focus, Escape keeps the queue, and Enter in metadata does not submit the form', async () => {
    const { page, requests, errors } = await mount(form(attachments('form', 'data-new-uploads="allowed"')) + runtime(''), ({ path, method }) =>
        path.includes('/forms/') ? formAnswer(record(null)) : method === 'POST' ? json({ detail: 'Refused.' }, 422) : json(files([])));
    try {
        await openUploader(page);
        await page.locator('[data-attachment-label]').fill('Evidence');
        await page.locator('[data-attachment-label]').press('Enter');
        assert.equal(requests.filter(request => request.method !== 'GET').length, 0);
        await page.locator('.uppy-Dashboard-input').first().setInputFiles({ name: 'queued.pdf', mimeType: 'application/pdf', buffer: Buffer.from('file') });
        await page.waitForFunction(() => document.querySelector('[data-attachment-add-label]').textContent === 'Upload failed');
        await page.locator('[data-attachment-label]').focus();
        await page.keyboard.press('Tab');
        assert.equal(await page.evaluate(() => !!document.activeElement.closest('dialog')), true);
        await page.keyboard.press('Escape');
        assert.equal(await page.locator('dialog').isVisible(), false);
        assert.equal(await page.locator('[data-attachment-add]').evaluate(button => button === document.activeElement), true);
        await openUploader(page);
        assert.equal(await page.locator('.uppy-Dashboard-Item').count(), 1);
        assert.equal(await page.locator('[data-attachment-label]').inputValue(), 'Evidence');
        assert.deepEqual(errors, []);
    } finally { await page.close(); }
});

test('attachments cannot queue a new upload while the form save is in progress', async () => {
    let finishSave;
    const held = new Promise(resolve => { finishSave = resolve; });
    const { page, requests, errors } = await mount(form(attachments('form', 'data-new-uploads="allowed"')) + runtime(''), async ({ path, method }) => {
        if (path.includes('/forms/')) {
            if (method !== 'GET') await held;
            return formAnswer(record(method === 'GET' ? null : '7'));
        }
        return json(files([]));
    });
    try {
        await openUploader(page);
        await closeUploader(page);
        const sent = page.waitForRequest(r => r.method() === 'POST' && r.url().includes('/forms/'));
        await page.getByRole('button', { name: 'Save', exact: true }).click();
        await sent;
        // The list says it is busy; the block is not made inert, so nothing in it loses focus.
        assert.equal(await page.locator('[data-app-attachments]').evaluate(root => root.inert), false);
        assert.equal(await page.locator('.app-attachments-list').getAttribute('aria-busy'), 'true');
        const document = { name: 'later.pdf', mimeType: 'application/pdf', buffer: Buffer.from('file') };
        assert.equal(await page.locator('[data-attachment-add]').isDisabled(), true);
        await page.locator('.uppy-Dashboard-input').first().setInputFiles(document);
        assert.equal(await page.locator('.uppy-Dashboard-Item').count(), 0);
        assert.equal(requests.filter(r => r.path.includes('/attachments/') && r.method !== 'GET').length, 0);
        finishSave();
        await page.waitForFunction(() => !document.querySelector('[data-attachment-add]').disabled);
        await openUploader(page);
        const sentFile = page.waitForRequest(r => r.method() === 'POST' && r.url().includes('/attachments/'));
        await page.locator('.uppy-Dashboard-input').first().setInputFiles(document);
        await sentFile;
        assert.deepEqual(errors, []);
    } finally { finishSave(); await page.close(); }
});

test('cancelling an active Uppy upload releases the Save guard', async () => {
    let finishUpload;
    const held = new Promise(resolve => { finishUpload = resolve; });
    const { page, requests, errors } = await mount(form(attachments('form', 'data-new-uploads="allowed"')) + runtime(''), async ({ path, method }) => {
        if (path.includes('/forms/')) return formAnswer(record(method === 'GET' ? null : '7'));
        if (method === 'POST') { await held; return json(file('cancelled', 8)); }
        return json(files([]));
    });
    try {
        await openUploader(page);
        const sent = page.waitForRequest(r => r.method() === 'POST' && r.url().includes('/attachments/'));
        await page.locator('.uppy-Dashboard-input').first().setInputFiles({ name: 'cancelled.pdf', mimeType: 'application/pdf', buffer: Buffer.from('file') });
        await sent;
        await page.getByRole('button', { name: 'Cancel', exact: true }).first().click();
        finishUpload();
        await page.waitForFunction(() => !document.querySelector('[data-attachment-add]').disabled);
        await closeUploader(page);
        await page.getByRole('button', { name: 'Save', exact: true }).click();
        await page.getByText('Saved.', { exact: true }).waitFor();
        assert.equal(requests.filter(r => r.method === 'POST' && r.path.includes('/forms/')).length, 1);
        assert.deepEqual(errors, []);
    } finally { finishUpload(); await page.close(); }
});

test('an empty file-type setting allows an attachment to upload', async () => {
    let uploaded = false;
    const { page, requests, errors } = await mount(attachments('page', 'data-accept=""') + runtime(''), ({ method }) => {
        if (method === 'POST') {
            uploaded = true;
            return json({}, 201);
        }
        return json({ ...files(uploaded ? [file('report', 4)] : []), accept: null });
    });
    try {
        await openUploader(page);
        await page.locator('.uppy-Dashboard-input').first().setInputFiles({ name: 'report.pdf', mimeType: 'application/pdf', buffer: Buffer.from('file') });
        await page.locator('a.app-attachment-name', { hasText: 'report.pdf' }).waitFor({ timeout: 5000 });
        assert.deepEqual(requests.map(r => r.method), ['GET', 'POST', 'GET']);
        assert.equal(requests[1].path, '/api/attachments/page/block');
        assert.match(requests[1].headers['content-type'], /^multipart\/form-data; boundary=/);
        assert.deepEqual(errors, []);
    } finally { await page.close(); }
});

test('Uppy honours upload limits and add-only permissions and fits mobile and desktop widths', async () => {
    const { page, requests, errors } = await mount(attachments('page') + runtime(''), ({ method }) => method === 'POST' ? json({ detail: 'Refused.' }, 422) : json({ ...files([file('existing', 8)], false), canAdd: true, maxFileSize: 10, accept: '.pdf' }));
    try {
        await openUploader(page);
        await page.locator('.uppy-Dashboard-input').first().setInputFiles({ name: 'large.pdf', mimeType: 'application/pdf', buffer: Buffer.alloc(11) });
        assert.equal(await page.locator('.uppy-Dashboard-Item').count(), 0);
        await openUploader(page);
        await page.locator('.uppy-Dashboard-input').first().setInputFiles({ name: 'wrong.txt', mimeType: 'text/plain', buffer: Buffer.from('file') });
        assert.equal(await page.locator('.uppy-Dashboard-Item').count(), 0);
        await openUploader(page);
        assert.equal(requests.filter(r => r.method !== 'GET').length, 0);
        await page.locator('.uppy-Dashboard-input').first().setInputFiles({ name: 'fine.pdf', mimeType: 'application/pdf', buffer: Buffer.from('file') });
        await page.locator('.uppy-Dashboard-Item').waitFor();
        assert.equal(await page.locator('.app-attachment-actions').count(), 0);
        await page.locator('.app-attachments-upload-errors').getByText('Refused.').waitFor();
        assert.equal(requests.filter(r => r.method !== 'GET').length, 1);
        for (const width of [1100, 390]) {
            await page.setViewportSize({ width, height: 800 });
            assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), `fits ${width}px viewport`);
            assert.ok(await page.locator('dialog').evaluate(dialog => dialog.scrollWidth <= dialog.clientWidth), `dialog fits ${width}px viewport`);
        }
        assert.deepEqual(errors, []);
    } finally { await page.close(); }
    const readOnly = await mount(attachments('page').replace('data-read-only="false"', 'data-read-only="true"') + runtime(''), () => json(files([file('existing', 8)])));
    try {
        await readOnly.page.locator('.app-attachment').waitFor();
        assert.equal(await readOnly.page.locator('.uppy-Dashboard').count(), 0);
        assert.equal(await readOnly.page.locator('.app-attachment-actions').count(), 0);
        assert.deepEqual(readOnly.errors, []);
    } finally { await readOnly.page.close(); }
});



test('the uploader shows the page\'s translations and the block\'s own size limit', async () => {
    const strings = {
        uploaderDropOrBrowse: 'Déposez des fichiers ici ou {browse}', uploaderBrowse: 'parcourez', uploaderRemoveFile: 'Retirer le fichier',
        uploaderFileSelected: '{count} fichier choisi', fileTooLarge: 'Le fichier dépasse les {size} Mo de ce bloc.',
        uploaderUploadFailed: 'Échec du téléversement',
    };
    const { page, errors } = await mount(attachments('page') + runtime(''), ({ method }) => method === 'POST' ? json({ detail: 'Refusé.' }, 422) : json({ ...files([]), maxFileSize: 2 * 1048576 }),
        { lang: 'fr-CA', head: `<script type="application/json" data-appblocks-strings>${JSON.stringify(strings)}</script>` });
    try {
        await openUploader(page);
        const title = page.locator('.uppy-Dashboard-AddFiles-title');
        await title.waitFor();
        assert.equal((await title.textContent()).replace(/\s+/g, ' ').trim(), 'Déposez des fichiers ici ou parcourez');
        await openUploader(page);
        await page.locator('.uppy-Dashboard-input').first().setInputFiles({ name: 'large.pdf', mimeType: 'application/pdf', buffer: Buffer.alloc(3 * 1048576) });
        await page.getByText('Le fichier dépasse les 2 Mo de ce bloc.').first().waitFor();
        await openUploader(page);
        await page.locator('.uppy-Dashboard-input').first().setInputFiles({ name: 'small.pdf', mimeType: 'application/pdf', buffer: Buffer.from('file') });
        await page.waitForFunction(() => document.querySelector('[data-attachment-add-label]').textContent === 'Échec du téléversement');
        assert.equal(await page.getByRole('button', { name: 'Retirer le fichier' }).count(), 1);
        assert.deepEqual(errors, []);
    } finally { await page.close(); }
});

test('a record can be deleted once its background upload finishes, but not while it is under way', async () => {
    let finishUpload;
    const held = new Promise(resolve => { finishUpload = resolve; });
    const { page, requests, errors } = await mount(form(attachments('form')) + runtime(''), async ({ method, path }) => {
        if (path.startsWith('/api/forms/')) return method === 'DELETE' ? { status: 204 } : formAnswer(record('7'));
        if (method === 'POST') { await held; return json(file('sent', 8), 201); }
        return json(files(requests.some(r => r.method === 'POST' && r.path.includes('/attachments/')) ? [file('sent', 8)] : []));
    });
    const dialogs = [];
    page.on('dialog', dialog => dialogs.push(dialog.message()));
    try {
        const deletes = () => requests.filter(r => r.method === 'DELETE');
        await openUploader(page);
        const sent = page.waitForRequest(r => r.method() === 'POST' && r.url().includes('/attachments/'));
        await page.locator('.uppy-Dashboard-input').first().setInputFiles({ name: 'sent.pdf', mimeType: 'application/pdf', buffer: Buffer.from('sent') });
        await sent;
        const working = page.waitForEvent('dialog');
        await closeUploader(page);
        await page.getByRole('button', { name: 'Delete', exact: true }).click();
        assert.match((await working).message(), /Wait for file changes to finish/);
        assert.equal(deletes().length, 0);
        finishUpload();
        await page.locator('.app-attachment', { hasText: 'sent.pdf' }).waitFor();
        await page.waitForFunction(() => !document.querySelector('[data-attachment-add]').disabled);
        await closeUploader(page);
        await page.getByRole('button', { name: 'Delete', exact: true }).click();
        await page.getByText('Done', { exact: true }).waitFor();
        assert.equal(deletes().length, 1, 'deletion is allowed once the upload finishes');
        assert.equal(dialogs.length, 2, 'the wait, then the deletion\'s own confirmation');
        assert.deepEqual(errors, []);
    } finally { finishUpload(); await page.close(); }
});

test('an unavailable uploader shows its error in the dialog while the saved file list remains usable', async () => {
    // Opening the dialog again asks again, under the retry's own address, which is just as unavailable here.
    const map = { imports: { 'http://localhost/App_Plugins/ApplicationBlocks/uppy.js': 'http://localhost/missing/uppy.js',
        'http://localhost/App_Plugins/ApplicationBlocks/uppy.js?attempt=1': 'http://localhost/missing/uppy.js?attempt=1' } };
    const { page, errors } = await mount(attachments('page') + runtime(''), ({ path }) => path.startsWith('/missing/') ? { status: 404, body: '' } : json(files([file('existing', 8)])),
        { head: `<script type="importmap">${JSON.stringify(map)}</script>` });
    try {
        await page.locator('[data-attachment-add]').click();
        const problem = page.locator('.app-attachments-upload-errors');
        await problem.getByText('The file uploader could not load. Reload the page to try again.').waitFor();
        await closeUploader(page);
        await page.getByRole('link', { name: 'existing.pdf' }).waitFor();
        assert.equal(await page.getByRole('button', { name: 'Rename', exact: true }).isEnabled(), true);
        await page.locator('[data-attachment-add]').click();
        await page.waitForFunction(() => document.querySelectorAll('link[data-attachments-uppy]').length <= 1);
        await problem.getByText('The file uploader could not load. Reload the page to try again.').waitFor();
        assert.equal(await page.locator('.uppy-Dashboard').count(), 0);
        assert.deepEqual(errors, []);
    } finally { await page.close(); }
});

test('an uploader that failed to load loads on the next attempt, its stylesheet carrying the page\'s nonce', async () => {
    const map = { imports: { 'http://localhost/App_Plugins/ApplicationBlocks/uppy.js': 'http://localhost/missing/uppy.js' } };
    const block = attachments('page').replace('<script type="module" src="/App_Plugins/ApplicationBlocks/attachments.js">',
        '<script type="module" nonce="page-nonce" src="/App_Plugins/ApplicationBlocks/attachments.js">');
    const { page, errors } = await mount(block + runtime(''), ({ path }) => path.startsWith('/missing/') ? { status: 404, body: '' } : json(files([file('existing', 8)])),
        { head: `<script type="importmap">${JSON.stringify(map)}</script>` });
    try {
        await page.locator('[data-attachment-add]').click();
        const problem = page.locator('.app-attachments-upload-errors');
        await problem.getByText('The file uploader could not load. Reload the page to try again.').waitFor();
        await closeUploader(page);
        await openUploader(page);
        assert.equal(await problem.isVisible(), false, 'the loaded uploader takes back the failed attempt\'s notice');
        const stylesheet = page.locator('link[data-attachments-uppy]');
        assert.equal(await stylesheet.count(), 1);
        assert.equal(await stylesheet.evaluate(link => link.nonce), 'page-nonce');
        assert.deepEqual(errors, []);
    } finally { await page.close(); }
});

test('after a rename focus returns to the file\'s own control, and after a removal to the list with what happened', async () => {
    let items = [file('first', 8), file('second', 8)];
    const { page, errors } = await mount(attachments('page') + runtime(''), ({ method, path, body }) => {
        const id = path.split('/').pop();
        if (method === 'PATCH') { items = items.map(item => item.id === id ? { ...item, fileName: body.fileName } : item); return json(items.find(item => item.id === id)); }
        if (method === 'DELETE') { items = items.filter(item => item.id !== id); return { status: 204 }; }
        return json(files(items));
    });
    try {
        await page.locator('.app-attachment').first().waitFor();
        const row = id => page.locator(`.app-attachment[data-id="${id}"]`);
        await row('second').getByRole('button', { name: 'Rename', exact: true }).click();
        await answer(page, 'second-renamed.pdf');
        await page.getByRole('link', { name: 'second-renamed.pdf', exact: true }).waitFor();
        await page.waitForFunction(() => document.activeElement?.closest('.app-attachment')?.dataset.id === 'second'
            && document.activeElement.dataset.attachmentAction === 'rename');
        assert.equal(await page.locator('[data-app-attachments]').evaluate(root => root.inert), false);
        await row('first').getByRole('button', { name: 'Remove', exact: true }).click();
        // Cancelling changes nothing and leaves focus on the same control.
        await answer(page, null);
        assert.equal(await row('first').count(), 1);
        await row('first').getByRole('button', { name: 'Remove', exact: true }).click();
        await answer(page, true);
        await row('first').waitFor({ state: 'detached' });
        await page.waitForFunction(() => document.activeElement?.classList.contains('app-attachments-list'));
        assert.equal(await page.locator('.app-attachments-message').textContent(), 'first.pdf was removed.');
        assert.deepEqual(errors, []);
    } finally { await page.close(); }
});

function mountBlock(answer) {
    return mount(attachments('page', 'data-max-size="1000"') + runtime(''), () => json(answer));
}

const message = "File storage isn't set up on this site, so files can't be shown or added here yet.";

test('without file storage a visitor gets a plain notice, no controls and no pointer', async () => {
    const {page, errors} = await mountBlock({ owner:{alias:'a', key:'1'}, canWrite:false, purposes:[], maxFileSize:1000, accept:null, items:[], storage:{ message, setupUrl:null } });
    await page.getByRole('status').getByText(message, {exact:true}).waitFor();
    assert.equal(await page.locator('.app-attachments-errors').isVisible(), false, 'It is a notice, not an error');
    assert.equal(await page.locator('[data-attachment-add]').isVisible(), false);
    assert.equal(await page.locator('[data-app-attachments] a').count(), 0);
    assert.deepEqual(errors, []);
    await page.close();
});

test('without file storage an administrator also gets the way to the setup screen', async () => {
    const setupUrl = '/umbraco/section/settings/workspace/appblocks/view/setup';
    const {page, errors} = await mountBlock({ owner:{alias:'a', key:'1'}, canWrite:false, purposes:[], maxFileSize:1000, accept:null, items:[], storage:{ message, setupUrl } });
    const link = page.getByRole('status').getByRole('link', {name:'Open database setup', exact:true});
    await link.waitFor();
    assert.equal(await link.getAttribute('href'), setupUrl);
    assert.equal(await page.locator('.app-attachments-errors').isVisible(), false);
    assert.deepEqual(errors, []);
    await page.close();
});

test('with file storage the block is what it always was', async () => {
    const {page, errors} = await mountBlock({ owner:{alias:'a', key:'1'}, canWrite:true, purposes:[], maxFileSize:1000, accept:null, items:[], antiforgeryToken:'t' });
    await page.getByRole('status').getByText('No files yet.', {exact:true}).waitFor();
    assert.equal(await page.locator('[data-attachment-add]').isVisible(), true);
    assert.deepEqual(errors, []);
    await page.close();
});

test('an Attachments block whose record refuses an anonymous visitor shows the notice', async () => {
    const { page } = await mount(attachments('page', 'data-anonymous="true"') + runtime(''),
        () => json({ detail: 'You do not have access to these files.' }, 403));
    try {
        await page.getByRole('status').getByText('Sign in to see the files.').waitFor();
        assert.equal(await page.locator('[data-app-attachments]').count(), 0);
    } finally { await page.close(); }
});
