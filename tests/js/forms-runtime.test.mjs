import test from 'node:test';
import assert from 'node:assert/strict';
import { registerHooks } from 'node:module';

const runtime = '../../src/AppBlocks/wwwroot/App_Plugins/ApplicationBlocks/';
globalThis.location ??= new URL('http://site.test/page?id=1');
const { t } = await import(runtime + 'runtime-text.js');
const { siteUrl, pathBase } = await import(runtime + 'data-api.js');
const { setBlockHidden, drawnHidden, revealSummary, validityText } = await import(runtime + 'runtime-controls.js');
const { clientErrors } = await import(runtime + 'forms.js');
const { registerBlock, mountBlocks, claimElement, releaseElement, formPartsFor, formPartsOf } = await import(runtime + 'form-coordination.js');
// The site serves component and core modules from the same ApplicationBlocks directory.
const tabular = new URL('../../src/AppBlocks/wwwroot/App_Plugins/ApplicationBlocks/tabular.js', import.meta.url);
const hooks = registerHooks({
    resolve(specifier, context, nextResolve) {
        if (context.parentURL === tabular.href && specifier.startsWith('./')) {
            return nextResolve(new URL(runtime + specifier.slice(2), import.meta.url).href, context);
        }
        return nextResolve(specifier, context);
    },
});
const { guardedSave } = await import(tabular);
hooks.deregister();

test('a Tabular block\'s own save carries the anti-spam controls only inside a guarded form and only for added or changed rows', () => {
    const guardedForm = { querySelector: selector => selector === '[data-app-antispam]' ? {} : null };
    const openForm = { querySelector: () => null };
    const create = { operation: 'create' }, update = { operation: 'update' }, remove = { operation: 'delete' };
    assert.equal(guardedSave(guardedForm, [create]), true);
    assert.equal(guardedSave(guardedForm, [remove, update]), true);
    assert.equal(guardedSave(guardedForm, [remove]), false, 'a batch that only deletes is not checked');
    assert.equal(guardedSave(openForm, [create]), false, 'a form with no Anti-spam block sends nothing extra');
    assert.equal(guardedSave(null, [create]), false, 'a block on its own sends nothing extra');
});

test('a block inside a form reaches the parts the form mounted without mounting them again', () => {
    const form = { querySelectorAll: () => [] };
    assert.equal(formPartsOf(form), null);
    const parts = formPartsFor(form);
    assert.equal(formPartsOf(form), parts);
    parts.dispose();
    assert.equal(formPartsOf(form), null);
});

/** Just enough of an element for the helpers: a class list, a style, attributes and a parent for closest. */
function element({ classes = [], style = '', parent = null, hidden = false } = {}) {
    const list = new Set(classes), attributes = new Map();
    const node = {
        hidden, parent, focused: false,
        style: { display: /display:\s*none/.test(style) ? 'none' : '' },
        classList: { contains: name => list.has(name), toggle: (name, on) => { if (on) list.add(name); else list.delete(name); return on; } },
        setAttribute: (name, value) => attributes.set(name, String(value)), removeAttribute: name => attributes.delete(name), getAttribute: name => attributes.get(name) ?? null,
        focus() { node.focused = true; },
        closest(selector) {
            for (let at = node; at; at = at.parent) {
                if (selector.includes('.app-block-invisible') && at.classList.contains('app-block-invisible')) return at;
                if (selector.includes('display: none') && at.style.display === 'none') return at;
            }
            return null;
        },
    };
    return node;
}

test('an unknown text id shows as itself instead of throwing', () => {
    assert.equal(t('noSuchTextAnywhere'), 'noSuchTextAnywhere');
    assert.equal(t('constructor'), 'constructor');
    assert.equal(t('rowNumber', { number: 3 }), 'Row 3');
    assert.equal(t('cellInRow', { column: 'Item', number: 2 }), 'Item, row 2');
    assert.equal(t('deleteRowNumber', { number: 2 }), 'Delete row 2');
});

test('a path that already carries the path base does not get it twice', () => {
    assert.equal(siteUrl('/api/data/orders').pathname, `${pathBase}/api/data/orders`);
    assert.equal(siteUrl(`${pathBase}/api/data/orders`).pathname, `${pathBase}/api/data/orders`);
    assert.equal(siteUrl(`${pathBase}?x=1`).pathname, pathBase || '/');
    // A sibling path that merely starts with the same letters is still from the site's root.
    assert.equal(siteUrl(`${pathBase}x/api`).pathname, `${pathBase}${pathBase}x/api`);
    assert.equal(siteUrl('https://example.com/a').href, 'https://example.com/a');
});

test('showing a block undoes both the hidden attribute and the older inline display, and hiding marks it', () => {
    const old = element({ classes: ['app-block-invisible'], style: 'display: none;' });
    assert.equal(drawnHidden(old), true);
    setBlockHidden(old, false);
    assert.deepEqual([old.hidden, old.classList.contains('app-block-invisible'), old.style.display], [false, false, '']);
    const drawn = element({ classes: ['app-block-invisible'], hidden: true });
    assert.equal(drawnHidden(drawn), true);
    setBlockHidden(drawn, false);
    assert.deepEqual([drawn.hidden, drawn.classList.contains('app-block-invisible')], [false, false]);
    const shown = element();
    assert.equal(drawnHidden(shown), false);
    setBlockHidden(shown, true);
    assert.deepEqual([shown.hidden, shown.classList.contains('app-block-invisible')], [true, true]);
    // A cell inside a block the server hid counts as drawn hidden.
    assert.equal(drawnHidden(element({ parent: element({ style: 'display: none;' }) })), true);
});

test('a summary is always an alert and never takes focus itself; focus goes to the control given, if any', () => {
    const asked = element({ hidden: true }), field = element();
    revealSummary(asked, field);
    assert.deepEqual([asked.hidden, asked.getAttribute('role'), asked.focused, field.focused], [false, 'alert', false, true]);
    const unasked = element({ hidden: true });
    revealSummary(unasked);
    assert.deepEqual([unasked.hidden, unasked.getAttribute('role'), unasked.focused], [false, 'alert', false]);
});

test('client checks are collected for every field at once, from the control a field pack mounted', () => {
    const control = (valid, validationMessage = '', extra = {}) => ({ checkValidity: () => valid, validationMessage, ...extra });
    const title = { ...control(false, 'Fill in this field.'), dataset: { field: 'title' } };
    const end = { ...control(false, 'Check the end date.'), dataset: { field: 'end' } };
    const fine = { ...control(true), dataset: { field: 'fine' } };
    const hiddenField = { ...control(true), dataset: { field: 'items' } };
    const list = control(false, 'Select at least one item.');
    const honeypot = control(false, 'Too long.', { labels: [{ textContent: ' Website ' }] });
    const controlOf = field => field === hiddenField ? { control: list } : undefined;
    assert.deepEqual(clientErrors([title, end, fine, hiddenField], controlOf, [title, end, fine, list, honeypot, control(true)]), {
        title: ['Fill in this field.'], end: ['Check the end date.'], items: ['Select at least one item.'], '': ['Website: Too long.'],
    });
    assert.deepEqual(clientErrors([fine], () => undefined, [fine]), {});
});

test('a failed check is worded by the page, never by the browser, unless the page set the message itself', () => {
    const failing = (kinds, extra = {}) => ({ checkValidity: () => false, validationMessage: 'Browser wording', title: '', min: '', max: '', step: '', ...extra,
        validity: Object.fromEntries([].concat(kinds).map(kind => [kind, true])) });
    const text = (...control) => validityText(failing(...control));
    assert.equal(text('valueMissing'), 'A value is required.');
    assert.equal(text('tooLong', { maxLength: 100 }), 'Use at most 100 characters.');
    assert.equal(text('tooShort', { minLength: 3 }), 'Use at least 3 characters.');
    assert.equal(text('rangeUnderflow', { type: 'number', min: '1', max: '10' }), 'Enter a number from 1 to 10.');
    assert.equal(text('rangeUnderflow', { type: 'number', min: '0.25' }), 'Enter 0.25 or more.');
    assert.equal(text('rangeOverflow', { type: 'number', max: '10' }), 'Enter 10 or less.');
    assert.equal(text('rangeOverflow', { type: 'date', max: '2026-12-31' }), 'Enter a valid value.');
    assert.equal(text('badInput', { type: 'number' }), 'Enter a number.');
    assert.equal(text(['badInput', 'valueMissing'], { type: 'date' }), 'Enter a complete date.');
    assert.equal(text('badInput', { type: 'time' }), 'Enter a complete time.');
    assert.equal(text('badInput', { type: 'datetime-local' }), 'Enter a complete date and time.');
    assert.equal(text('patternMismatch', { title: 'Enter a color.' }), 'Enter a color.');
    assert.equal(text('patternMismatch'), 'Enter a valid value.');
    assert.equal(text('typeMismatch', { type: 'email' }), 'Enter an email address, such as name@example.com.');
    assert.equal(text('typeMismatch', { type: 'url' }), 'Enter a web address, such as https://example.com.');
    assert.equal(text('stepMismatch', { type: 'time' }), 'Enter a time in whole minutes, without seconds.');
    assert.equal(text('stepMismatch', { type: 'number', step: '5' }), 'Enter a valid value.');
    assert.equal(text(['customError', 'valueMissing'], { validationMessage: 'Select at least one item.' }), 'Select at least one item.');
    const title = { ...failing('valueMissing'), dataset: { field: 'title' } };
    assert.deepEqual(clientErrors([title], () => undefined, [failing('valueMissing', { labels: [{ textContent: 'Website' }] })]),
        { title: ['A value is required.'], '': ['Website: A value is required.'] });
});

test('mounting a root again, or a root inside one mounted, mounts only what is new', () => {
    const block = name => ({ name, matches: () => false });
    const first = block('first'), second = block('second'), late = block('late');
    const found = [first];
    const page = { isConnected: true, matches: () => false, querySelectorAll: selector => selector === '[data-test-block]' ? [...found] : [], contains: node => node === late || found.includes(node) };
    const events = [];
    registerBlock('[data-test-block]', element => { events.push('mount ' + element.name); return () => events.push('dispose ' + element.name); });
    mountBlocks(page);
    found.push(second);
    mountBlocks(page);
    const region = { isConnected: true, matches: () => false, querySelectorAll: selector => selector === '[data-test-block]' ? [late] : [], contains: node => node === late };
    const release = mountBlocks(region);
    mountBlocks(region);
    release();
    assert.deepEqual(events, ['mount first', 'mount second', 'mount late', 'dispose late']);
    assert.equal(claimElement(first, 'form'), true);
    assert.equal(claimElement(first, 'form'), false);
    releaseElement(first, 'form');
    assert.equal(claimElement(first, 'form'), true);
});
