import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';

const runtime = '../../src/AppBlocks/wwwroot/App_Plugins/ApplicationBlocks/';
globalThis.location ??= new URL('http://site.test/page?id=1');
const { matchesCondition } = await import(runtime + 'field-rules.js');
// The rows FieldRuleTests checks the server against, so the browser and the server agree on every one.
const rows = JSON.parse(await readFile(new URL('../shared/field-patterns.json', import.meta.url), 'utf8'));
const pattern = (literal, value) => matchesCondition(
    { field: 'code', comparison: 'Matches pattern', literal, otherField: '', kind: 'text' }, new Map([['code', value]]));

test('a pattern matches the whole value, as the server does', () => {
    for (const row of rows) assert.equal(pattern(row.pattern, row.value), row.matches, `${row.pattern} against ${JSON.stringify(row.value)}`);
});

test('a pattern the browser cannot read, and an empty pattern, match nothing', () => {
    assert.equal(pattern('[0-9', '1'), false);
    assert.equal(pattern('', 'anything'), false);
});
